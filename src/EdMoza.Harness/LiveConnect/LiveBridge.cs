// LIVE-diag bridge (requirement 5a): wire real telemetry into the engine.
// Uses the vendored-in BCL telemetry (JournalTailer + StatusMonitor), piping
// causes into the EffectEngine and recording to the EventLog while ED runs.
//
// TWO-SPEED ARCHITECTURE (Scott 2026-09-25, t_277c3858)
//   * INPUT INGEST path is EVENT-DRIVEN: a FileSystemWatcher on the ED Saved
//     Games dir fires Created/Changed the instant ED appends, so the engine
//     reacts within ~1 tick of an OS write (sub-ms), NOT on a poll cadence.
//     Latency here is what the pilot FEELS, so it must be as-fast-as-the-OS.
//   * The retained poll is a FIXED INTERNAL reliability net (FallbackPollSec,
//     200ms, NOT user-tunable): if the OS watcher misses a write (rotated
//     journal, buffer overflow, network/fuse FS), the reactor still drains on
//     its own timer. It is never the latency driver while the watcher works.
//   * The UI Live Log is HARD-DECOUPLED from this channel: it drains the
//     EventLog on its own independent cadence (MainWindow DispatcherTimer), so
//     the FFB engine is never throttled by UI rendering and the UI is never
//     flooded at high event rates.
//
// Developed features preserved through the t_277c3858 rebase (78b14b7 onto
// develop): the atmosphere/glide state-tracker feeds (t_37863d97, t_a5017a23),
// the SessionBoundarySuppressor burst gate (t_db04bb99 + t_f255ee6e baseline),
// and fresh-start tail seeding (edmoza-gui-v3 + t_de46df71) all ride on the
// same single reactor thread that the watcher wakes.

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Telemetry;

namespace EdMoza.Harness.LiveConnect;

/// <summary>
/// Bridges live ED telemetry (journal + Status.json) into the harness engine
/// and event log. Hardware-free: it only observes files and computes signals.
/// </summary>
public sealed class LiveBridge : IDisposable
{
    public const string StatusFileName = "Status.json";

    /// <summary>
    /// The fixed internal reliability-poll interval (200ms). If a write slips
    /// past the FileSystemWatcher, the reactor re-drains on this cadence so
    /// ingest never stalls — but this timer is internal and constant; it is
    /// deliberately NOT user-configurable and NOT the latency driver (the
    /// Status Poll Hz knob and its units bug were removed with the poll).
    /// </summary>
    public const double FallbackPollSec = 0.2;

    private readonly EffectEngine _engine;
    private readonly EventLog _log;
    private readonly VehicleModeTracker? _vehicle;   // M3-MEM-WIRE mode lock
    private readonly double _fallbackPoll;           // reliability net; tests widen it to prove event-driven ingest
    private TailPosition? _resumeFrom;               // journal watermark from a prior run
    private CancellationTokenSource? _cts;
    private FileSystemWatcher? _watcher;
    private AutoResetEvent? _gate;                   // coalesced "a write happened" signal for the reactor
    private Task? _reactorTask;                      // event-driven + fallback reactor; awaited on Stop
    private JournalTailer? _tailer;
    private StatusMonitor? _monitor;
    private TailPosition? _stoppedPosition;          // watermark captured once the reactor quiesced

    // Developed features (preserved through the rebase): the planet-state and
    // glide-sway gates are fed by the same events, and the session-boundary
    // suppressor absorbs the exit-to-menu teardown burst (t_db04bb99).
    private readonly AtmosphereStateTracker? _atmosphere; // t_37863d97 planet-state lock
    private readonly GlideStateTracker? _glide;      // t_a5017a23 glide-sway gate
    private readonly SessionBoundarySuppressor _session = new(); // t_db04bb99 burst guard
    private bool _drainingInitialHistory;            // t_f255ee6e baseline-clear boundary

    public LiveBridge(EffectEngine engine, EventLog log,
        VehicleModeTracker? vehicle = null, TailPosition? resumeFrom = null,
        AtmosphereStateTracker? atmosphere = null,   // t_37863d97 planet-state feed
        GlideStateTracker? glide = null,             // t_a5017a23 glide-sway gate feed
        double fallbackPollSec = FallbackPollSec, bool watcherEnabled = true,
        // W13-DEV (t_6bd03ec5): surfaced on every drained Fileheader/LoadGame whose
        // gameversion CHANGED (newest-observed tracked). The harness logs its one-line
        // verdict and re-selects a version-matched offset table from it.
        Action<string?>? onGameVersion = null)
    {
        _engine = engine;
        _log = log;
        _vehicle = vehicle;
        _resumeFrom = resumeFrom;
        _atmosphere = atmosphere;
        _glide = glide;
        _fallbackPoll = fallbackPollSec > 0 ? fallbackPollSec : FallbackPollSec;
        _watcherEnabled = watcherEnabled;
        _onGameVersion = onGameVersion;
    }

    private readonly bool _watcherEnabled;           // tests disable it to prove the fallback path
    // W13-DEV (t_6bd03ec5): newest gameversion observed in drained journal events.
    private string? _lastJournalGameVersion;
    private readonly Action<string?>? _onGameVersion;

    /// <summary>The telemetry directory the bridge resolved and is tailing.</summary>
    public string? TelemetryDir { get; private set; }

    /// <summary>The last parsed Status.json snapshot (null until the first read).</summary>
    public StatusSnapshot? StatusSnapshot => _monitor?.Snapshot;

    /// <summary>
    /// ED writes telemetry to %USERPROFILE%\Saved Games\Frontier Developments\
    /// Elite Dangerous. Resolution order: an explicit override (env-expanded),
    /// then EDMOZA_TELEMETRY_DIR, then the platform default.
    /// </summary>
    public static string? ResolveTelemetryDir(string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Environment.ExpandEnvironmentVariables(overrideDir);
        var env = Environment.GetEnvironmentVariable("EDMOZA_TELEMETRY_DIR");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        var userProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        if (string.IsNullOrWhiteSpace(userProfile))
            userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile)) return null;
        var candidate = Path.Combine(userProfile, "Saved Games",
            "Frontier Developments", "Elite Dangerous");
        return Directory.Exists(candidate) ? candidate : null;
    }

    /// <summary>Begin monitoring. Throws if no telemetry dir resolves.</summary>
    public void Start(string? telemetryDir)
    {
        var dir = ResolveTelemetryDir(telemetryDir)
            ?? throw new InvalidOperationException(
                "no telemetry directory resolved; pass --dir or set EDMOZA_TELEMETRY_DIR");
        TelemetryDir = dir;

        // t_de46df71: a Stop->Start while deployed (e.g. in an SRV on a planet) must
        // NOT reset the journal-driven state trackers to their blanket defaults
        // (Ship / Unknown). The tailer below resumes AFTER the carried watermark and
        // will never re-see the mode/planet events that happened before it. Seed the
        // fresh trackers from that pre-watermark journal history FIRST so the initial
        // mode/planet-state matches what the journal had already established. The seed
        // folds the same event names through the trackers' OWN HandleEvent — the single
        // source of journal->state truth, never a telemetry-value heuristic.
        SeedStateFromJournalHistory(dir);

        _cts = new CancellationTokenSource();
        _gate = new AutoResetEvent(false);
        // CRITICAL fresh-start fix (edmoza-gui-v3): on a FRESH start (no resume
        // watermark) the tailer must begin at the CURRENT END of the newest journal,
        // NOT at offset 0. Opening at 0 (JournalTailer.StartOffset's default when there
        // is no matching watermark) drains the entire pre-bridge file as HISTORY on the
        // first Step, and the reactor dispatches every one of those old statements to
        // _engine.HandleJournalEvent — the spurious stick-jump + X-axis sine on first
        // engine start. By positioning the tailer at the live tail, pre-bridge history
        // is NEVER replayed into the engine: only lines appended AFTER the bridge starts
        // fire FFB. The calculation happens only here (dir already resolved), so a real
        // Stop→Start resume (_resumeFrom set, t_de46df71 track seeding intact below) is
        // passed through untouched and starts at its recorded watermark.
        var startPosition = _resumeFrom ?? LiveEndOfNewestJournal(dir);
        // No pre-bridge history is ever drained now: a FRESH start lands at the live
        // tail, and a RESUME starts at its recorded watermark. There is therefore no
        // stale teardown burst in a drained history to clear (t_f255ee6e baseline no
        // longer applies on this path — the fresh history that caused it is never read).
        _drainingInitialHistory = false;
        _tailer = new JournalTailer(dir, resumeFrom: startPosition);
        _resumeFrom = null;   // consumed; only this tailer resumes

        var statusPath = Path.Combine(dir, StatusFileName);
        _monitor = new StatusMonitor(statusPath);
        _monitor.OnTransition(OnFlagTransition);

        if (_watcherEnabled && Directory.Exists(dir))
            StartWatcher(dir);

        // Single reactor thread funnels BOTH journal and status drains, so all
        // writes reach the engine in file order on one thread (no ingest races).
        _reactorTask = Task.Run(() => Reactor(_cts.Token));
    }

    private void StartWatcher(string dir)
    {
        // Watch the whole ED Saved Games dir so journal rotation AND Status.json
        // rewrites both raise Created/Changed the instant ED writes. Filtered in
        // the handler to only the files we ingest (journal + Status).
        _watcher = new FileSystemWatcher(dir)
        {
            Filter = "*",
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            IncludeSubdirectories = false,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += OnFsEvent;
        _watcher.Created += OnFsEvent;
        _watcher.Renamed += OnFsRenamed;
        // If the OS watcher drops events (buffer overflow / FS layer), swallow
        // it — the fixed fallback poll still drains, so ingest never stalls.
        _watcher.Error += (_, _) => { };
    }

    private void OnFsEvent(object source, FileSystemEventArgs e)
    {
        if (IsRelevant(e.Name)) RequestDrain();
    }

    private void OnFsRenamed(object source, RenamedEventArgs e)
    {
        // Journal rotation renames the active file into place (ED writes *.tmp
        // then renames); treat either side of the rename as relevant.
        if (IsRelevant(e.Name) || IsRelevant(e.OldName)) RequestDrain();
    }

    private static bool IsRelevant(string? name)
    {
        // Safety: a name we cannot classify must never be skipped, because a
        // skipped write could stall ingest (e.g. journal rotation we misread).
        if (string.IsNullOrEmpty(name)) return true;
        var n = Path.GetFileName(name);
        return string.Equals(n, StatusFileName, StringComparison.OrdinalIgnoreCase)
            || (n.StartsWith("Journal", StringComparison.OrdinalIgnoreCase)
                && n.EndsWith(".log", StringComparison.OrdinalIgnoreCase));
    }

    private void RequestDrain() => _gate?.Set();

    private void Reactor(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            // Wake on the FIRST OS write (event-driven, sub-ms) OR on the fixed
            // fallback timeout (reliability net). A burst of watcher events
            // coalesces: re-signalling a set AutoResetEvent just wakes once, and
            // one drain pass consumes everything available, preserving order.
            if (_gate is null) throw new InvalidOperationException("bridge not started");
            _gate.WaitOne(TimeSpan.FromSeconds(_fallbackPoll));
            if (token.IsCancellationRequested) break;
            try { Drain(); }
            catch (Exception) { /* keep the reactor alive */ }
        }
    }

    private void Drain()
    {
        DrainJournal();
        DrainStatus();
    }

    private void DrainJournal()
    {
        var tailer = _tailer;
        if (tailer is null) return;
        var lines = tailer.Step();
        foreach (var line in lines)
        {
            JournalEvent ev;
            try { ev = JournalEvent.FromLine(line, tailer.CurrentSource, 0); }
            catch (Exception) { continue; } // malformed line → skip (FR-14)
            // W13-DEV (t_6bd03ec5): every Fileheader/LoadGame carries the game
            // build; surface a CHANGED version so the harness can re-verify its
            // version-matched offset table mid-session. Fires before the suppress
            // gate because a Fileheader IS the session-start signal.
            if (ev.EventName is "Fileheader" or "LoadGame")
            {
                var gv = ev.GameVersion();
                if (gv is not null && gv != _lastJournalGameVersion)
                {
                    _lastJournalGameVersion = gv;
                    _onGameVersion?.Invoke(gv);
                }
            }

            // t_db04bb99: absorb the exit-to-menu / game-close journal
            // burst. Once a "Shutdown" is seen the session is tearing
            // down; every trailing event is a teardown artifact, NOT a
            // live transition — it must not log a cause, mutate the
            // mode/planet trackers, or fire FFB — until the next
            // session starts (a new file's Fileheader, or a LoadGame).
            // This gate also applies mid-drain so a burst living entirely
            // in pre-bridge HISTORY is absorbed the same way.
            if (_session.Absorb(ev.EventName)) continue;

            _log.AddCause(ev.EventName, "journal event");
            // M3-MEM-WIRE: journal drives the Ship/SRV mode lock for the
            // memory reader (the reader never infers it from values).
            _vehicle?.HandleEvent(ev.EventName, ev.SrvFlag());
            // t_37863d97: journal also locks the planet-state the atmosphere
            // haptic gate samples (same never-infer discipline).
            _atmosphere?.HandleEvent(ev.EventName);
            // IMPORTANT: Anchor latency to journal WRITE time, not READ time.
            // Use journal timestamp field (ED's seconds-epoch timestamp) or fallback to file mtime.
            var anchorTime = ev.SourceTimestampSeconds();
            // t_90bac8f4: forward JumpType so the engine can tell a
            // Hyperspace start (engages the space-turbulence tunnel sway)
            // from a Supercruise start (charge buzz only).
            var sig = _engine.HandleJournalEvent(ev.EventName, observedAt: anchorTime,
                extra: ev.JumpTypeExtra());
            if (sig is not null) _log.AddSignal(sig);
        }

        // The first no-resume Step drained the pre-bridge HISTORY (events that
        // happened before the bridge started). A stale "Shutdown" drained there
        // must NOT leave the teardown-burst suppressor armed for the live tail —
        // otherwise every live journal event that follows (StartJump /
        // SupercruiseEntry) is swallowed until a new Fileheader/LoadGame clears
        // it, while Status-flag events (which bypass the suppressor) keep firing
        // — the live in-game no-FFB defect. So once the bridge has caught up to
        // the live tail, clear to the not-teardowning baseline. A teardown ED
        // performs WHILE the bridge is live is still observed as a Shutdown here
        // (each subsequent Step is live) and arms suppression as before, so the
        // genuine exit-to-menu burst (t_db04bb99) keeps getting absorbed. The
        // flag is also cleared so this boundary reset happens exactly once.
        if (_drainingInitialHistory)
        {
            _session.StartLiveBaseline();
            _drainingInitialHistory = false;
        }
    }

    private void DrainStatus()
    {
        var monitor = _monitor;
        if (monitor is null) return;
        // PollOnce() invokes the registered OnTransition callback (OnFlagTransition)
        // itself, so do NOT also loop the returned transitions — that would fire each
        // flag transition twice (once from the callback, once from the loop).
        monitor.PollOnce();
    }

    // internal so the NFR-1 wiring (mtime-anchored observedAt) is testable from
    // the test assembly without duplicating the bridge's handler.
    internal void OnFlagTransition(FlagTransition tr)
    {
        _log.AddCause(tr.Name, $"bit {tr.Flag}");
        // t_a5017a23: the authoritative GlideMode Status flag drives the glide-sway
        // gate (same never-infer discipline as mode/planet-state). Routed to the
        // tracker BEFORE the engine sees it so the gate is current for the tick.
        _glide?.HandleFlagTransition(tr.Flag, tr.On);
        // NFR-1: anchor the Status cause to the file WRITE time (mtime), which
        // StatusMonitor stamps onto FlagTransition.ReadAtSec — not harness read time.
        var sig = _engine.HandleFlagTransition(tr.Flag, tr.On, observedAt: tr.ReadAtSec);
        if (sig is not null) _log.AddSignal(sig);
    }

    /// <summary>
    /// t_de46df71: fold the journal history that a (re)starting tailer will NOT re-read —
    /// every event at or before the seed boundary — into the fresh state trackers (vehicle
    /// mode + planet state) via their OWN HandleEvent. This is the only source of their
    /// initial value at Start: journal event history, never a Ship/Unknown blanket default
    /// and never an inference from telemetry values.
    ///
    /// The boundary is chosen to match exactly the history the tailer resumes past:
    ///   * Stop->Start resume (_resumeFrom set): the carried resume watermark. The tailer
    ///     resumes AFTER it, so everything at/before it is what a fresh tracker must learn.
    ///   * FRESH start (_resumeFrom null): the LIVE END of the newest journal. The
    ///     edmoza-gui-v3 critical fresh-start fix opens the tailer at the live tail and
    ///     NEVER re-drains pre-bridge history (the boot-stick-jump protection). Without a
    ///     matching seed that pre-bridge history is lost to the fresh trackers — most
    ///     importantly a LaunchSRV that established SRV mode BEFORE the engine started
    ///     would never be seen, leaving VehicleModeTracker at Ship for the whole session
    ///     (killing the v3.4 SRV surge scale and the SRV memory-reader chain). So a fresh
    ///     start seeds from the live-end byte position: the same journal history the tailer
    ///     will not re-read. This is STATE-ONLY — it never fires FFB / never sends effects,
    ///     so the boot stick-jump protection is intact for effect fire.
    /// </summary>
    private void SeedStateFromJournalHistory(string dir)
    {
        if (_vehicle is null && _atmosphere is null) return;
        // t_de46df71 fresh DRY: a Stop->Start resume uses the carried watermark; a FRESH
        // start (no watermark) uses the live-end of the newest journal — the same boundary
        // the tailer's fresh-start fix consumes, so the seed folds exactly the history the
        // tailer will never re-read. (LiveEndOfNewestJournal returns null when no journal
        // exists yet; then there is no history to recover either.)
        var boundary = _resumeFrom ?? LiveEndOfNewestJournal(dir);
        if (boundary is null) return;

        foreach (var (eventName, srv) in JournalTailer.EventsBefore(boundary))
        {
            _vehicle?.HandleEvent(eventName, srv);
            _atmosphere?.HandleEvent(eventName);
        }
    }

    /// <summary>
    /// edmoza-gui-v3 CRITICAL fresh-start fix: the offset into the CURRENT tail of
    /// the newest Journal*.log (file + byte length). A FRESH start (no resume
    /// watermark) passes this as the tailer's start position so the tailer opens at
    /// the LIVE END of the newest journal instead of offset 0 — never re-draining the
    /// pre-bridge history into the engine (the spurious stick-jump + X-axis sine).
    /// Returns null when no journal file exists yet (the tailer then waits for the
    /// first real session file, which is genuinely new and safe to read).
    /// </summary>
    private static TailPosition? LiveEndOfNewestJournal(string dir)
    {
        try
        {
            var newest = ActiveJournalPath(dir);
            if (newest is null) return null;
            var fi = new FileInfo(newest);
            return new TailPosition(newest, fi.Exists ? fi.Length : 0);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Newest Journal*.log in <paramref name="dir"/>, or null when none.</summary>
    internal static string? ActiveJournalPath(string dir)
    {
        try
        {
            return Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "Journal*.log")
                    .Where(p => File.Exists(p))
                    .OrderByDescending(p => new FileInfo(p).LastWriteTimeUtc)
                    .ThenByDescending(p => p, StringComparer.Ordinal)
                    .FirstOrDefault()
                : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Current journal read watermark (file + byte offset), for resuming the next
    /// bridge without re-draining history. After Stop this is the position captured
    /// once the reactor fully quiesced (never a mid-drain snapshot); while
    /// running it is the tailer's live position. Call after Stop to resume cleanly.
    /// </summary>
    public TailPosition? JournalPosition()
    {
        if (_stoppedPosition is not null) return _stoppedPosition;
        return _tailer is not null ? _tailer.Position() : null;
    }

    public void Stop()
    {
        _cts?.Cancel();
        // Stop the watcher first so no new events are raised.
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnFsEvent;
            _watcher.Created -= OnFsEvent;
            _watcher.Renamed -= OnFsRenamed;
            _watcher.Dispose();
            _watcher = null;
        }
        // Wake the reactor so it breaks out of WaitOne promptly on cancel.
        _gate?.Set();

        // Quiesce the reactor BEFORE tearing anything down. A line already
        // drained by DrainJournal/Status may still be mid-write (AddCause /
        // HandleJournalEvent / AddSignal) after cancellation; awaiting the task
        // guarantees every write from the last drained batch lands before Stop
        // returns — so a stray signal cannot leak into the NEXT run after
        // HarnessHost resets engine+log (Stop→Start idempotence, t_ddb7cfe8).
        var task = _reactorTask;
        _reactorTask = null;
        if (task is not null)
        {
            try { task.Wait(); }
            catch (Exception) { /* the reactor is self-contained */ }
        }
        // The reactor has fully quiesced and the tailer is no longer advancing: record
        // its exact watermark so a restarted bridge resumes here without re-draining
        // history we already consumed. A tailer that never opened a file (Stop raced
        // ahead of its first Step) has NO real watermark — its Position() is (null, 0).
        // Falling that, the next Start would misread the (null,0) as "re-drain from
        // offset 0" and replay the whole journal as duplicate causes. So when the
        // tailer never actually consumed anything, capture the live tail at NOW
        // (TelemetryDir is this bridge's dir; LiveEndOfNewestJournal resolves it) —
        // i.e. "nothing consumed yet, the next run continues from the live end",
        // the same safe landing a brand-new bridge uses. Either branch yields a
        // resume watermark that never replays already-skipped history.
        var position = _tailer?.Position();
        _stoppedPosition =
            position is not null && !string.IsNullOrEmpty(position.Source)
                ? position
                : (TelemetryDir is not null ? LiveEndOfNewestJournal(TelemetryDir) : null);
        _cts?.Dispose();
        _cts = null;
        _gate?.Dispose();
        _gate = null;
        _monitor?.Dispose();   // no-op; reactor already quiesced
        _monitor = null;
        _tailer?.Dispose();
        _tailer = null;
    }

    public void Dispose() => Stop();
}
