using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;

namespace EdMoza.Weapons;

/// <summary>
/// W7 (t_e313bf76): options for the live <see cref="WeaponsRuntime"/>.
/// Blank override paths mean "use the repo's resolution conventions"; the runtime
/// is created but inert (no threads, no file handles, no log noise) when
/// <see cref="Enabled"/> is false.
/// </summary>
public sealed class WeaponsRuntimeOptions
{
    /// <summary>Master gate. False => the factory returns null and nothing is started.</summary>
    public bool Enabled { get; init; }

    /// <summary>Blank = %LOCALAPPDATA%\EDMozaTap\tap.log (overridable via EDMOZA_TAP_LOG).</summary>
    public string TapLogPath { get; init; } = "";

    /// <summary>Blank = EDMOZA_JOURNAL_DIR / EDMOZA_TELEMETRY_DIR / platform default.</summary>
    public string JournalDir { get; init; } = "";

    /// <summary>Cue map the runtime gates on; default matches the CLI's shipped map.</summary>
    public string CueMapPath { get; init; } = "data/cue-map-20261219.json";

    /// <summary>
    /// Live convention (same as LiveBridge's fresh-start fix): open at the END of the existing
    /// tap log so pre-bridge history is never replayed. Offline tests set this false to read a
    /// whole capture from the start.
    /// </summary>
    public bool StartAtTail { get; init; } = true;

    /// <summary>
    /// Tests only: no reactor thread, the caller drives <see cref="WeaponsRuntime.Step"/>.
    /// </summary>
    public bool ManualStep { get; init; }

    /// <summary>Fixed internal reliability-poll interval, mirroring LiveBridge.FallbackPollSec.</summary>
    public double FallbackPollSec { get; init; } = LiveBridge.FallbackPollSec;
}

/// <summary>
/// The live weapon-haptics loop (W7, t_e313bf76): tails the tap log incrementally, gates every
/// cue through the journal Loadout fit, and drives the shared EffectEngine through the same
/// pipeline the offline `simulate` uses:
///
///     tap log (incremental tail) -> WeaponEngine -> SessionGuard -> VoicePlan
///         -> HapticScheduler -> IHapticSink
///
/// The runtime is a reactor on LiveBridge's two-speed pattern (FileSystemWatcher wake +
/// fixed fallback poll). Every failure is survivable: a missing tap log, a missing journal
/// dir, or an unreadable cue map logs ONE clear line and the rest of the bridge keeps
/// running — the runtime never throws out of its public surface.
/// </summary>
public sealed class WeaponsRuntime : IDisposable
{
    private readonly EffectEngine _engine;
    private readonly IHapticSink _sink;
    private readonly Action<string>? _log;
    private readonly WeaponsRuntimeOptions _options;
    private readonly double _fallbackPoll;

    private CueMap? _map;                 // null => cue map failed to load; the runtime stays inert
    private JournalFit? _fit;
    private WeaponRuntime? _weaponRuntime;
    private HapticScheduler? _scheduler;
    private string[] _installedVoiceIds = Array.Empty<string>();

    private long _tapOffset;              // byte watermark into the tap log (complete lines only)
    private DateTime _tapStampUtc;        // last-write stamp at the watermark (replacement detection)
    private long _lastTickMs;
    private string? _journalSig;          // (newest journal file, length, mtime) change detector
    private int _commandCount;
    private int _auditionCount;           // manual voice-audition plays (kept SEPARATE from live traffic)
    private DateTime? _lastEventUtc;      // last time a tap event produced haptic traffic (staleness)

    private bool _tapMissingLogged;
    private bool _journalMissingLogged;
    private bool _stopped;

    private CancellationTokenSource? _cts;
    private FileSystemWatcher? _watcher;
    private AutoResetEvent? _wake;
    private Task? _reactorTask;

    private WeaponsRuntime(WeaponsRuntimeOptions options, EffectEngine engine, IHapticSink sink, Action<string>? log)
    {
        _options = options;
        _engine = engine;
        _sink = sink;
        _log = log;
        _fallbackPoll = options.FallbackPollSec > 0 ? options.FallbackPollSec : LiveBridge.FallbackPollSec;
    }

    /// <summary>The resolved tap log path.</summary>
    public string TapLog => ResolveTapLog(_options.TapLogPath);

    /// <summary>The resolved journal dir (null when nothing resolves — no fit then).</summary>
    public string? JournalDir => ResolveJournalDir(_options.JournalDir);

    /// <summary>The fit currently gating cues (null = map trusted as-is).</summary>
    public JournalFit? Fit => _fit;

    /// <summary>The sink all haptic traffic lands on (a RecordingSink in offline tests).</summary>
    public IHapticSink Sink => _sink;

    /// <summary>The live scheduler (null while inert).</summary>
    public HapticScheduler? Scheduler => _scheduler;

    /// <summary>True when the cue map failed to load — the runtime is deliberately inert.</summary>
    public bool Inert => _map is null;

    /// <summary>Number of haptic commands submitted — the offline `simulate` parity counter.</summary>
    public int CommandCount => _commandCount;

    /// <summary>Manual voice-audition plays (W15). Kept separate from live-traffic counters.</summary>
    public int AuditionCount => _auditionCount;

    /// <summary>Current ship name from the fit, or null.</summary>
    public string? Ship => _fit?.Ship;

    /// <summary>The cue map path the runtime is gating on (as configured).</summary>
    public string CueMapPath => _options.CueMapPath;

    /// <summary>Number of distinct voices installed from the cue map (the map's voice count).</summary>
    public int VoiceCount => _installedVoiceIds.Length;

    /// <summary>The distinct cue families in map order — the voice-audition button set.</summary>
    public IReadOnlyList<string> Families =>
        _map?.Cues.Select(c => c.Family).Distinct().ToArray() ?? Array.Empty<string>();

    /// <summary>The last time a tap event produced haptic traffic (null = never — a stale stream reads as null).</summary>
    public DateTime? LastEventUtc => _lastEventUtc;

    /// <summary>Human-readable fit summary for the status block, or empty when no fit is known.</summary>
    public string FitSummary => _fit is null
        ? ""
        : $"{_fit.Ship} \"{_fit.ShipName}\" - {_fit.Weapons.Count} hardpoints";

    /// <summary>
    /// Read-only snapshot of everything the weapons panel shows: the ACTIVE/OFF state plus the
    /// exact reason when off, the live pipeline counters, and the running engine/guard/scheduler
    /// tallies. The UI reads this whole struct once per refresh tick — no crawling internals.
    /// </summary>
    public sealed record StatusSnapshot(
        bool Active,            // !Inert && running and wired
        string? OffReason,      // why it is off when !Active (else null)
        string CueMapPath,
        int VoiceCount,
        string? Ship,           // from the live fit, may be null
        string FitSummary,      // e.g. anaconda "DAUNTLESS" - 8 hardpoints ("" = no fit)
        string TapLog,
        DateTime? LastEventUtc, // null = no traffic yet / stale stream
        int ShotsSeen,          // WeaponEngine.Fired
        int CommandsEmitted,    // runtime command counter
        int Auditions,          // manual voice-audition plays (separate from live traffic)
        int DuplicatesCollapsed,// WeaponEngine.Deduped
        int Unmapped,           // WeaponEngine.Unmapped
        int RateCapped,         // WeaponEngine.RateCapped
        int Suppressed,         // SessionGuard.Suppressed
        int Confirmed,          // SessionGuard.Confirmed
        int Started,            // HapticScheduler.Started
        int Stopped);           // HapticScheduler.Stopped

    /// <summary>Build today's status snapshot. Never throws from an inert/stopped runtime.</summary>
    public StatusSnapshot SnapshotStatus()
    {
        var engine = _weaponRuntime?.Engine;
        var guard = _weaponRuntime?.Guard;
        return new StatusSnapshot(
            Active: !Inert && !_stopped && _scheduler is not null && _weaponRuntime is not null,
            OffReason: Inert
                ? "cue map unreadable"
                : _stopped ? "runtime stopped" : null,
            CueMapPath,
            VoiceCount,
            Ship,
            FitSummary,
            TapLog,
            _lastEventUtc,
            engine?.Fired ?? 0,
            _commandCount,
            _auditionCount,
            engine?.Deduped ?? 0,
            engine?.Unmapped ?? 0,
            engine?.RateCapped ?? 0,
            guard?.Suppressed ?? 0,
            guard?.Confirmed ?? 0,
            _scheduler?.Started ?? 0,
            _scheduler?.Stopped ?? 0);
    }

    /// <summary>Zero the engine, guard, scheduler and runtime command counters (W15 Reset button).</summary>
    public void ResetCounters()
    {
        _weaponRuntime?.Engine.ResetCounters();
        _weaponRuntime?.Guard.ResetCounters();
        _scheduler?.ResetCounters();
        _commandCount = 0;
        _auditionCount = 0;
    }

    /// <summary>
    /// Voice audition (W15): play one cue family's voice through the EXACT force path a real shot
    /// takes — pick the family's most representative cue, classify it as a fired hit, and submit it
    /// through the same HapticScheduler / sink / EffectEngine the live loop uses (not a test tone).
    /// A beam (continuous shape) is held for a short demo window then released through the scheduler
    /// — but ONLY when this call actually STARTED it, so an audition can never release a voice the
    /// operator is live-firing.
    ///
    /// Auditions stay out of the live indicators: they do NOT set <see cref="LastEventUtc"/> (a
    /// stale tap stream must still read as stale) and do NOT increment <see cref="CommandCount"/>;
    /// they only bump <see cref="AuditionCount"/>. Returns the voice id played, or null if the
    /// family is not in the map / the runtime is off.
    /// </summary>
    public string? Audition(string family)
    {
        if (_stopped || _map is null || _scheduler is null || _weaponRuntime is null) return null;
        var cue = RepresentativeCue(family);
        if (cue is null) { _log?.Invoke($"weapons: audition '{family}' - no such family"); return null; }

        long atMs = Math.Max(_lastTickMs, 0);
        var hit = new WeaponHit(atMs, cue.EventId, 0, cue.Voice, cue.Family, cue.Size,
            cue.Continuous ? "start" : cue.Kind, cue.Magnitude, "fired");
        var cmd = VoicePlan.Plan(hit);
        if (cmd is null) { _log?.Invoke($"weapons: audition '{family}' - no plan"); return null; }

        bool started = _scheduler.Submit(cmd.Value);
        _auditionCount++;
        _log?.Invoke(started
            ? $"weapons: audition '{family}' started {cmd.Value.Voice} ({cmd.Value.Shape})"
            : $"weapons: audition '{family}' skipped - {cmd.Value.Voice} already live, untouched");

        // Only release a voice this call STARTED. If the voice is already running (real fire), the
        // submit was swallowed as a refresh and a release here would kill the live beam — don't.
        if (started && cmd.Value.Shape == "continuous")
            ScheduleAuditionRelease(cmd.Value.Voice, atMs);
        return cue.Voice;
    }

    /// <summary>
    /// The single most representative cue of a family for audition: prefer the literal 'fire'/'discharge'
    /// cue (rail's staged charge is a ramp toward the discharge, not the shot the operator wants to
    /// evaluate), otherwise the strongest single shot in the family (e.g. burst medium over small).
    /// Deterministic tie-break: the first such cue in map order. Null when the family is absent.
    /// </summary>
    private Cue? RepresentativeCue(string family)
    {
        var cues = _map?.Cues.Where(c => c.Family == family).ToList();
        if (cues is null || cues.Count == 0) return null;
        var fire = cues.FirstOrDefault(c => c.Voice.EndsWith("_fire", StringComparison.Ordinal));
        if (fire is not null) return fire;
        return cues.MaxBy(c => c.Magnitude) ?? cues[0];
    }

    private async void ScheduleAuditionRelease(string voice, long atMs)
    {
        try
        {
            await Task.Delay(AuditionHoldMs).ConfigureAwait(false);
            if (_stopped) return;
            _scheduler?.Release(voice, atMs + AuditionHoldMs);
            _log?.Invoke($"weapons: audition '{voice}' released after {AuditionHoldMs} ms");
        }
        catch (Exception) { /* the release must never crash the UI */ }
    }

    private const int AuditionHoldMs = 700;

    /// <summary>
    /// Start the live weapon runtime. Returns null when the feature is disabled — the bridge then
    /// behaves exactly as it does today: no threads, no file handles, no log noise.
    /// </summary>
    public static WeaponsRuntime? TryStart(
        WeaponsRuntimeOptions options,
        EffectEngine engine,
        IHapticSink? sink = null,
        Action<string>? log = null)
    {
        if (options is null || !options.Enabled) return null;
        var runtime = new WeaponsRuntime(options, engine, sink ?? new MozaHapticSink(engine), log);
        runtime.Start();
        return runtime;
    }

    private void Start()
    {
        _log?.Invoke($"weapons: runtime starting (tap '{TapLog}', journal '{JournalDir ?? "(none)"}')");

        // 1. Cue map first: unreadable => one clear line, stay inert, never crash the app.
        try
        {
            _map = CueMap.Load(_options.CueMapPath);
        }
        catch (Exception e)
        {
            _log?.Invoke($"weapons: cue map '{_options.CueMapPath}' unreadable ({e.Message}) - weapon haptics off");
            return; // inert: Step() and Stop() become no-ops
        }

        // 2. Register the map's voices through the catalog (the only seam; EffectEngine is untouched).
        _installedVoiceIds = _map.Cues.Select(c => c.Voice).Distinct().ToArray();
        try
        {
            WeaponVoiceCatalog.Install(_engine, _installedVoiceIds);
        }
        catch (Exception e)
        {
            _log?.Invoke($"weapons: voice registration failed ({e.Message}) - weapon haptics off");
            _map = null; // stay inert rather than fire voices that cannot resolve
            return;
        }

        // 3. Fit from the newest journal Loadout. A missing journal dir logs once and the
        //    guard trusts the map until a journal appears.
        _fit = LoadFit(logMissing: true);
        if (_fit is not null)
            _log?.Invoke($"weapons: fit {_fit.Ship} \"{_fit.ShipName}\" {_fit.ShipIdent} - {_fit.Weapons.Count} hardpoints");
        RebuildRuntime();

        // 4. Tail watermark: live starts at the current end (never replay pre-bridge history);
        //    tests start at 0 to read a whole capture.
        if (_options.StartAtTail && File.Exists(TapLog))
        {
            try
            {
                var fi = new FileInfo(TapLog);
                _tapOffset = fi.Length;
                _tapStampUtc = fi.LastWriteTimeUtc; // pair with the watermark so the first poll is "quiet"
            }
            catch (Exception) { _tapOffset = 0; }
        }
        _journalSig = JournalSignature();

        // 5. The reactor (skipped in ManualStep so tests drive Step() deterministically).
        if (!_options.ManualStep) StartReactor();
    }

    /// <summary>
    /// One drain pass: read every NEW complete line of the tap log and feed it through the
    /// pipeline, then check the journal for a fit change (ship swap / re-fit). In ManualStep
    /// mode the caller drives this; in live mode the reactor calls it on every wake.
    /// </summary>
    public void Step()
    {
        if (_stopped || _map is null || _scheduler is null || _weaponRuntime is null) return;
        DrainTap();
        CheckJournalChange();
    }

    private void DrainTap()
    {
        var events = ReadNewEvents();
        if (events is null) return; // missing/unreadable tap log: logged once, keep waiting
        foreach (var e in events) ProcessEvent(e);
    }

    /// <summary>
    /// Read the bytes appended since the watermark, advancing it over COMPLETE lines only so a
    /// partial trailing write is re-read when the writer finishes it. Returns null when the
    /// file is missing/unreadable (one clear log line, then keep polling for it to appear).
    /// </summary>
    private List<TapEvent>? ReadNewEvents()
    {
        var path = TapLog;
        if (!File.Exists(path))
        {
            LogOnce(ref _tapMissingLogged, $"weapons: tap log '{path}' not found - waiting for it to appear");
            return null;
        }
        try
        {
            var fi = new FileInfo(path);
            var len = fi.Length;
            var stamp = fi.LastWriteTimeUtc;

            // Nothing new only when BOTH the length is unchanged AND the file was not rewritten:
            // a replaced log of the same byte length is otherwise indistinguishable from a quiet
            // poll and its events would be silently skipped forever.
            if (len == _tapOffset && stamp == _tapStampUtc) return new List<TapEvent>();
            if (len < _tapOffset || (len == _tapOffset && stamp != _tapStampUtc))
                _tapOffset = 0; // truncated or rewritten in place: the file is a fresh session, read from its start
            _tapStampUtc = stamp;

            var bytes = new byte[len - _tapOffset];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(_tapOffset, SeekOrigin.Begin);
                int got = 0;
                while (got < bytes.Length)
                {
                    int n = fs.Read(bytes, got, bytes.Length - got);
                    if (n <= 0) break;
                    got += n;
                }
                if (got < bytes.Length) Array.Resize(ref bytes, got);
            }

            var text = Encoding.UTF8.GetString(bytes);
            int lastNl = text.LastIndexOf('\n');
            if (lastNl < 0) return new List<TapEvent>(); // only a partial line so far: wait
            var complete = text[..(lastNl + 1)];
            _tapOffset += Encoding.UTF8.GetByteCount(complete);

            var events = new List<TapEvent>();
            foreach (var chunk in complete.Split('\n'))
            {
                var line = chunk.TrimEnd('\r');
                if (Replay.TryParseLine(line, out var ev)) events.Add(ev);
            }
            return events;
        }
        catch (Exception e)
        {
            LogOnce(ref _tapMissingLogged, $"weapons: tap log '{path}' unreadable ({e.Message}) - waiting for it to appear");
            return null;
        }
    }

    /// <summary>
    /// The exact per-event pipeline the CLI `simulate` uses, so the live and offline paths
    /// produce identical traffic: scheduler.Tick first, refreshes forwarded without restart,
    /// only planned commands submitted.
    /// </summary>
    private void ProcessEvent(TapEvent e)
    {
        _lastTickMs = e.TickMs;
        var scheduler = _scheduler!;
        scheduler.Tick(e.TickMs);
        foreach (var hit in _weaponRuntime!.Process(e))
        {
            if (hit.Disposition == "refreshed")
            {
                scheduler.Refresh(hit.Voice, e.TickMs);
                continue;
            }
            var cmd = VoicePlan.Plan(hit);
            if (cmd is null) continue;
            _commandCount++;
            _lastEventUtc = DateTime.UtcNow;
            scheduler.Submit(cmd.Value);
        }
    }

    /// <summary>
    /// Ship-change detection: when the newest journal file's identity changes (new file, size,
    /// or write time), reload the fit from the newest Loadout. A different hull or a re-fit
    /// stops everything the previous fit was driving and rebuilds the gate — the old hull's
    /// weapons never keep firing after a mid-session ship swap.
    /// </summary>
    private void CheckJournalChange()
    {
        var sig = JournalSignature();
        if (sig == _journalSig) return;
        _journalSig = sig;

        var fit = LoadFit(logMissing: false);
        if (SameFit(fit, _fit)) return;

        _log?.Invoke($"weapons: fit changed {_fit?.Ship ?? "(none)"} -> {fit?.Ship ?? "(none)"} - previous hull's weapons stopped");
        _fit = fit;
        try { _scheduler?.Flush(_lastTickMs); }
        catch (Exception) { /* flushing must never kill the loop */ }
        RebuildRuntime();
    }

    private string? JournalSignature()
    {
        var dir = JournalDir;
        if (dir is null || !Directory.Exists(dir)) return null;
        try
        {
            var newest = Directory.EnumerateFiles(dir, "Journal*.log")
                .Where(p => File.Exists(p))
                .OrderByDescending(p => new FileInfo(p).LastWriteTimeUtc)
                .ThenByDescending(p => p, StringComparer.Ordinal)
                .FirstOrDefault();
            if (newest is null) return null;
            var fi = new FileInfo(newest);
            return $"{newest}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception) { return null; }
    }

    private JournalFit? LoadFit(bool logMissing)
    {
        var dir = JournalDir;
        if (dir is null || !Directory.Exists(dir))
        {
            if (logMissing) LogOnce(ref _journalMissingLogged,
                $"weapons: journal dir '{dir ?? "(none)"}' not found - running without a fit (cue map trusted)");
            return null;
        }
        try { return JournalFit.LoadLatest(dir); }
        catch (Exception e)
        {
            if (logMissing) _log?.Invoke($"weapons: journal Loadout unreadable ({e.Message}) - running without a fit");
            return null;
        }
    }

    private void RebuildRuntime()
    {
        _weaponRuntime = new WeaponRuntime(_map!, _fit);
        _scheduler = new HapticScheduler(_sink);
        _lastTickMs = 0;
    }

    private static bool SameFit(JournalFit? a, JournalFit? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return a.Ship == b.Ship && a.ShipIdent == b.ShipIdent && a.Timestamp == b.Timestamp;
    }

    /// <summary>
    /// Re-register the weapon voices on the shared engine. The GUI re-applies the config
    /// (SetVoices) on every live edit, which would otherwise drop the weapon set mid-session;
    /// the wiring calls this right after ApplyConfig.
    /// </summary>
    public void ReinstallVoices()
    {
        if (_stopped || _map is null || _installedVoiceIds.Length == 0) return;
        try { WeaponVoiceCatalog.Install(_engine, _installedVoiceIds); }
        catch (Exception e) { _log?.Invoke($"weapons: voice re-registration failed ({e.Message})"); }
    }

    /// <summary>
    /// Stop the loop and release anything still running: cancel the reactor, drop the watcher,
    /// then flush the scheduler so the base is left silent. Safe to call twice and on an inert
    /// runtime; never throws.
    /// </summary>
    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;

        _cts?.Cancel();
        if (_watcher is not null)
        {
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
            }
            catch (Exception) { /* disposal must not throw on shutdown */ }
            _watcher = null;
        }
        _wake?.Set();
        var task = _reactorTask;
        _reactorTask = null;
        if (task is not null)
        {
            try { task.Wait(); }
            catch (Exception) { /* the reactor is self-contained */ }
        }
        _cts?.Dispose();
        _cts = null;
        _wake?.Dispose();
        _wake = null;

        try { _scheduler?.Flush(_lastTickMs); }
        catch (Exception) { /* flushing must never throw on shutdown */ }
        _log?.Invoke("weapons: runtime stopped");
    }

    public void Dispose() => Stop();

    private void StartReactor()
    {
        _cts = new CancellationTokenSource();
        _wake = new AutoResetEvent(false);

        // Watch only the tap log's directory for the tap file itself. If the directory does not
        // exist yet (or the watcher fails to arm), the fixed fallback poll still drains.
        var dir = Path.GetDirectoryName(TapLog);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            try
            {
                _watcher = new FileSystemWatcher(dir)
                {
                    Filter = Path.GetFileName(TapLog),
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    EnableRaisingEvents = true,
                };
                _watcher.Changed += OnFsEvent;
                _watcher.Created += OnFsEvent;
                _watcher.Renamed += OnFsRenamed;
                _watcher.Error += (_, _) => { }; // watcher loss is covered by the fallback poll
            }
            catch (Exception) { /* fallback poll still drains */ }
        }

        _reactorTask = Task.Run(() => Reactor(_cts.Token));
    }

    private void Reactor(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            _wake?.WaitOne(TimeSpan.FromSeconds(_fallbackPoll));
            if (token.IsCancellationRequested) break;
            try { Step(); }
            catch (Exception) { /* keep the reactor alive */ }
        }
    }

    private void OnFsEvent(object _, FileSystemEventArgs e) => _wake?.Set();
    private void OnFsRenamed(object _, RenamedEventArgs e) => _wake?.Set();

    private void LogOnce(ref bool latched, string line)
    {
        if (latched) return;
        latched = true;
        _log?.Invoke(line);
    }

    /// <summary>
    /// Tap log resolution: explicit override (env-expanded), then EDMOZA_TAP_LOG, then the
    /// platform default %LOCALAPPDATA%\EDMozaTap\tap.log.
    /// </summary>
    public static string ResolveTapLog(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Environment.ExpandEnvironmentVariables(overridePath);
        var env = Environment.GetEnvironmentVariable("EDMOZA_TAP_LOG");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(local))
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) return Path.Combine("EDMozaTap", "tap.log");
        return Path.Combine(local, "EDMozaTap", "tap.log");
    }

    /// <summary>
    /// Journal dir resolution, reusing the repo's conventions: explicit override (env-expanded),
    /// then EDMOZA_JOURNAL_DIR (the weapons CLI's variable), then the live bridge's
    /// EDMOZA_TELEMETRY_DIR / platform default.
    /// </summary>
    public static string? ResolveJournalDir(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Environment.ExpandEnvironmentVariables(overridePath);
        var journal = Environment.GetEnvironmentVariable("EDMOZA_JOURNAL_DIR");
        if (!string.IsNullOrWhiteSpace(journal)) return journal;
        return LiveBridge.ResolveTelemetryDir(null);
    }
}
