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

    /// <summary>
    /// Fixed poll interval. The weapons runtime deliberately does not inherit LiveBridge's lazy fallback:
    /// a FileSystemWatcher wake is OS-scheduled and may be delayed or coalesced by tens of milliseconds,
    /// and on a 156 ms autocannon cadence that jitter is exactly the "close but not exactly in sync" the
    /// operator reports. The tap file is tiny and local, so an 8 ms poll costs nothing and removes the
    /// watcher's latency from the path.
    /// </summary>
    public double FallbackPollSec { get; init; } = 0.008;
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
    private DateTime _lastEventWall = DateTime.UtcNow;   // wall clock of the last tap event
    private DateTime _lastClockLog = DateTime.MinValue;  // throttles the tick<->clock heartbeat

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
        _fallbackPoll = options.FallbackPollSec > 0 ? options.FallbackPollSec : 0.008;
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

    /// <summary>Layer events merged into shots this session (the duplicate commands removed).</summary>
    public int Collapsed => _weaponRuntime?.Collapsed ?? 0;

    /// <summary>Fired shots with no free hardpoint of their family — cue size + counted (unmapped).</summary>
    public int SizeUnmapped => _weaponRuntime?.SizeUnmapped ?? 0;

    /// <summary>Of the unmapped: no fit was available to resolve sizes from.</summary>
    public int NoFitUnmapped => _weaponRuntime?.NoFitUnmapped ?? 0;

    /// <summary>Of the unmapped: the fit defined hardpoints but none for the base family.</summary>
    public int NotPairedUnmapped => _weaponRuntime?.NotPairedUnmapped ?? 0;

    /// <summary>Of the unmapped: a hardpoint existed but every slot was already bound.</summary>
    public int ExhaustedUnmapped => _weaponRuntime?.ExhaustedUnmapped ?? 0;

    /// <summary>Current ship name from the fit, or null.</summary>
    public string? Ship => _fit?.Ship;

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

        // 2. Register the map's voices through the catalog (the only seam; EffectEngine is
        //    untouched). W14 (t_435679a9): the mount binder rewrites a cue voice to the journal
        //    hardpoint's size (weapon_cannon_huge -> weapon_cannon_small), so every size variant
        //    of every cue voice must be installed or a bound small cannon would play nothing.
        _installedVoiceIds = _map.Cues.Select(c => c.Voice)
            .SelectMany(v => WeaponVoiceCatalog.SizeVariants(v).Append(v))
            .Distinct(StringComparer.Ordinal).ToArray();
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
        // Start silent: a previous process killed mid-hold can leave a block engaged in the base.
        if (_sink is MozaHapticSink sweeper)
        {
            try { sweeper.SilenceAll(_installedVoiceIds, 0); }
            catch (Exception e) { _log?.Invoke($"weapons: startup silence sweep failed ({e.Message})"); }
        }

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
        // Live only: in ManualStep the caller owns the clock (and the offline parity tests compare this
        // path against `simulate`, which has no wall clock to advance).
        if (!_options.ManualStep) IdleTick();
    }

    /// <summary>
    /// Release what stopped being refreshed. The engine can only expire a held voice when it is asked,
    /// and until now it was only asked while other events arrived - so letting go of the beam left it
    /// running until the next shot of any weapon. The reactor calls this every ~100 ms on its own.
    /// </summary>
    private void IdleTick()
    {
        if (_weaponRuntime is null || _scheduler is null) return;
        var elapsed = (long)(DateTime.UtcNow - _lastEventWall).TotalMilliseconds;
        var now = _lastTickMs + elapsed;

        // Tick<->wall-clock heartbeat. The tap only records game ticks, so a journal event (which has a
        // real timestamp) could never be matched to a tap id - that is why "which id is the docking
        // denied sound" could not be answered from the logs. One line a second makes it answerable.
        if ((DateTime.UtcNow - _lastClockLog).TotalSeconds >= 1)
        {
            _lastClockLog = DateTime.UtcNow;
            var line = $"clock tick={now} wall={DateTime.Now:HH:mm:ss.fff}\n";
            _log?.Invoke(line.TrimEnd());
            try
            {
                // The runtime's log callback only reaches the UI panel, so the heartbeat also goes to a
                // file next to the tap capture - that is what makes a journal timestamp matchable.
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EDMozaTap");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "weapons-clock.log"), line);
            }
            catch (Exception) { /* diagnostics must never kill the loop */ }
        }

        _scheduler.Tick(now);
        foreach (var hit in _weaponRuntime.ReleaseExpired(now))
        {
            var cmd = VoicePlan.Plan(hit);
            if (cmd is null) continue;
            _commandCount++;
            _scheduler.Submit(cmd.Value);
        }
    }

    private void DrainTap()
    {
        var events = ReadNewEvents();
        if (events is null) return; // missing/unreadable tap log: logged once, keep waiting
        foreach (var e in events) ProcessEvent(e);
        // W14 (t_435679a9): shots waiting for a possible layer pair are emitted at the end of the
        // drain, so a lone cannon shot never lags behind its own feed clunk (+3.8 s later).
        foreach (var hit in _weaponRuntime!.FlushCollapsed()) HandleHit(hit, _lastTickMs);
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
        _lastEventWall = DateTime.UtcNow;
        _scheduler!.Tick(e.TickMs);
        foreach (var hit in _weaponRuntime!.Process(e)) HandleHit(hit, e.TickMs);
    }

    /// <summary>The shared per-hit pipeline (live events and drain-end collapsed flushes).</summary>
    private void HandleHit(WeaponHit hit, long atMs)
    {
        // Fired-voice trail: which tap id produced which voice, with a real clock. Without this, a
        // haptic felt at a known moment (a docking denial, say) cannot be traced back to its id.
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EDMozaTap");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "weapons-fires.log"),
                $"{DateTime.Now:HH:mm:ss.fff} id={hit.EventId} voice={hit.Voice} disp={hit.Disposition} tick={atMs}\n");
        }
        catch (Exception) { /* diagnostics must never kill the loop */ }

        var scheduler = _scheduler!;
        if (hit.Disposition == "refreshed")
        {
            scheduler.Refresh(hit.Voice, atMs);
            // Held voices must vary as they refresh (the beam alternates its two emitters).
            if (_sink is MozaHapticSink moza) moza.RefreshContinuous(hit.Voice, atMs);
            return;
        }
        var cmd = VoicePlan.Plan(hit);
        if (cmd is null) return;
        _commandCount++;
        scheduler.Submit(cmd.Value);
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
        _weaponRuntime = new WeaponRuntime(_map!, _fit, log: _log);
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
            // 10 ms ceiling: the watcher wake handles the fast path, but a shot that lands between
            // wakes must not wait a whole poll interval - that lag is what the operator hears as "almost
            // in sync". The idle tick also needs to run often enough to stop a held voice promptly.
            _wake?.WaitOne(TimeSpan.FromSeconds(System.Math.Min(_fallbackPoll, 0.01)));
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
