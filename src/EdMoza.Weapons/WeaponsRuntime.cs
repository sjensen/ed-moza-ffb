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

    /// <summary>
    /// W16 (t_037b47fe): inline <c>{"voices":[...]}</c> table (the operator-facing config section).
    /// When present and valid it is the active table at startup; fallback is <see cref="TablePath"/>.
    /// </summary>
    public string TableJson { get; init; } = "";

    /// <summary>
    /// W16 (t_037b47fe): the voice profile table file, hot-reloaded on save. Used when
    /// <see cref="TableJson"/> is empty. Blank = the shipped default data/weapons-voices.json.
    /// An invalid save keeps the previous table running and logs the reason.
    /// </summary>
    public string TablePath { get; init; } = "data/weapons-voices.json";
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

    private VoiceProfileTable _table = VoiceProfileTable.FromProfiles(Array.Empty<VoiceProfile>());
    private string _tablePath = "";         // the resolved table file (hot-reloaded when set)
    private string? _voicesSig;             // (path, length, mtime) change detector for the table file
    private bool _voicesUnreadableLogged;

    private long _tapOffset;              // byte watermark into the tap log (complete lines only)
    private DateTime _tapStampUtc;        // last-write stamp at the watermark (replacement detection)
    private long _lastTickMs;
    private string? _journalSig;          // (newest journal file, length, mtime) change detector
    private int _commandCount;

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
        _tablePath = ResolveTablePath(options.TablePath);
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

    /// <summary>The active voice profile table (W16). Null while inert.</summary>
    public VoiceProfileTable? Table => _map is null ? null : _table;

    /// <summary>The resolved voice profile table file (blank when only inline config voices were used).</summary>
    public string TablePath => _tablePath;

    /// <summary>Number of haptic commands submitted — the offline `simulate` parity counter.</summary>
    public int CommandCount => _commandCount;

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

        // 1b. Voice profile table (W16): the inline config section wins, else the table file.
        //        Invalid or unreadable at startup logs once and runs the compiled defaults —
        //        the runtime still starts, it just doesn't know the operator's exact gains yet.
        _table = LoadTableAtStart();

        // 2. Register the map's voices through the catalog (banded for compat + literal profiles).
        _installedVoiceIds = _map.Cues.Select(c => c.Voice).Distinct().ToArray();
        try
        {
            WeaponVoiceCatalog.InstallLiteral(_engine, _installedVoiceIds, _table);
        }
        catch (Exception e)
        {
            _log?.Invoke($"weapons: voice registration failed ({e.Message}) - weapon haptics off");
            _map = null; // stay inert rather than fire voices that cannot resolve
            return;
        }
        _voicesSig = VoiceSignature();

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
        CheckVoicesChange();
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
        // The gain resolver reads the live _table field, so a hot-reload that swaps the table
        // changes the next fired command's gain without rebuilding the engine.
        _weaponRuntime = new WeaponRuntime(_map!, _fit,
            new WeaponEngine.Options { ProfileGain = (family, size) => _table.Resolve(family, size)?.Gain });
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
        try { WeaponVoiceCatalog.InstallLiteral(_engine, _installedVoiceIds, _table); }
        catch (Exception e) { _log?.Invoke($"weapons: voice re-registration failed ({e.Message})"); }
    }

    // ---- W16 (t_037b47fe): voice profile table load + hot reload --------------------------------

    /// <summary>Startup table: inline config section wins, else the table file. Never throws.</summary>
    private VoiceProfileTable LoadTableAtStart()
    {
        if (!string.IsNullOrWhiteSpace(_options.TableJson))
        {
            var inline = VoiceProfileTable.FromConfig(_options.TableJson);
            if (inline.IsValid) return inline;
            _log?.Invoke($"weapons: inline voices invalid - using the table file/compiled defaults ({inline.Error})");
        }

        var t = ReadTableFile();
        if (t is not null && t.IsValid) return t;
        return VoiceProfileTable.FromProfiles(Array.Empty<VoiceProfile>()); // compiled defaults
    }

    /// <summary>Read + validate the table file. Null only on a hard read failure (keep the old table).</summary>
    private VoiceProfileTable? ReadTableFile()
    {
        if (string.IsNullOrWhiteSpace(_tablePath))
            return VoiceProfileTable.FromProfiles(Array.Empty<VoiceProfile>());
        try
        {
            if (!File.Exists(_tablePath))
            {
                LogOnce(ref _voicesUnreadableLogged,
                    $"weapons: voices table '{_tablePath}' not found - running compiled defaults");
                return VoiceProfileTable.FromProfiles(Array.Empty<VoiceProfile>());
            }
            return VoiceProfileTable.FromConfig(File.ReadAllText(_tablePath));
        }
        catch (Exception e)
        {
            LogOnce(ref _voicesUnreadableLogged,
                $"weapons: voices table '{_tablePath}' unreadable ({e.Message}) - keeping previous table");
            return null;
        }
    }

    /// <summary>
    /// Hot reload: re-read the table file. When the new table is valid it is swapped in and the
    /// literal voices re-registered so the next shot feels it; an invalid table keeps the previous
    /// one running and logs the reason. Returns the accepted table, or null when unreadable/invalid.
    /// </summary>
    public VoiceProfileTable? ReloadVoices()
    {
        if (_stopped || _map is null) return null;
        var t = ReadTableFile();
        if (t is null) return null;                       // unreadable: keep everything, log once
        if (!t.IsValid)
        {
            _log?.Invoke($"weapons: voices change rejected - keeping previous table ({t.Error})");
            return null;
        }

        var changed = DiscoverChanged(_table, t);
        _table = t;
        _voicesUnreadableLogged = false;
        try { WeaponVoiceCatalog.InstallLiteral(_engine, _installedVoiceIds, _table); }
        catch (Exception e) { _log?.Invoke($"weapons: voice re-registration failed ({e.Message})"); }
        _log?.Invoke(changed.Length == 0
            ? "weapons: voices hot-reloaded (accepted; no profile fields changed)"
            : $"weapons: voices hot-reloaded - {changed}");
        return t;
    }

    /// <summary>
    /// Apply a table directly (the GUI path: it owns config.json and calls this after ApplyConfig,
    /// exactly as it already calls <see cref="ReinstallVoices"/>). Same validate-then-swap contract.
    /// </summary>
    public VoiceProfileTable? ApplyVoices(VoiceProfileTable? table)
    {
        if (_stopped || _map is null) return null;
        if (table is null || !table.IsValid)
        {
            if (table is not null) _log?.Invoke($"weapons: voices rejected - keeping previous table ({table.Error})");
            return null;
        }
        var changed = DiscoverChanged(_table, table);
        _table = table;
        try { WeaponVoiceCatalog.InstallLiteral(_engine, _installedVoiceIds, _table); }
        catch (Exception e) { _log?.Invoke($"weapons: voice re-registration failed ({e.Message})"); }
        if (changed.Length > 0) _log?.Invoke($"weapons: voices applied - {changed}");
        return table;
    }

    /// <summary>Re-read the table file when its (path, length, mtime) identity changes.</summary>
    private void CheckVoicesChange()
    {
        if (_stopped || _map is null || string.IsNullOrWhiteSpace(_tablePath)) return;
        var sig = VoiceSignature();
        if (sig is null) return;                    // missing/unreadable now: retry next poll, stay quiet
        if (sig == _voicesSig) return;
        _voicesSig = sig;
        ReloadVoices();
    }

    private string? VoiceSignature()
    {
        try
        {
            if (!File.Exists(_tablePath)) return null;
            var fi = new FileInfo(_tablePath);
            return $"{_tablePath}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception) { return null; }
    }

    /// <summary>One compact line naming the entries whose profile changed (added or gain edited).</summary>
    private static string DiscoverChanged(VoiceProfileTable old, VoiceProfileTable newTable)
    {
        var lines = new List<string>();
        foreach (var p in newTable.Entries)
        {
            var before = old.Entries.FirstOrDefault(o => o.Family == p.Family && o.Size == p.Size);
            if (before is null) lines.Add($"{p.Key} added (gain {p.Gain:0.000})");
            else if (before.Gain != p.Gain) lines.Add($"{p.Key} gain {before.Gain:0.000}->{p.Gain:0.000}");
        }
        return string.Join(", ", lines);
    }

    /// <summary>Resolve the table file path (env-expanded override or the shipped default).</summary>
    public static string ResolveTablePath(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Environment.ExpandEnvironmentVariables(overridePath);
        return "data/weapons-voices.json";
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
