// M3-UI-WIRING seam host: owns the engine + event log and, in live mode, the
// LiveBridge that tails real ED telemetry plus (M3-MEM-WIRE) the MemoryBridge
// that feeds conditioned process-memory motion. The UI Start/Stop buttons drive
// this object; the Diagnostics tab drains its Snapshot(). Zero-HW: callers
// (tests / headless) can feed causes directly into Engine or run a replay.

using System;
using System.IO;
using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Harness.Replay;
using EdMoza.Harness.Telemetry;
using EdMoza.Memory.Mapping;
using EdMoza.Memory.Offsets;
using EdMoza.Memory.Reading;

namespace EdMoza.Harness.Host;

/// <summary>
/// A running harness instance bound to a single config. Start binds the engine
/// to live ED telemetry (or a replay feed) and, when the memory kill-switch is
/// on, to the process-memory motion source; Stop tears it all down. ApplyConfig
/// pushes the UI's latest effect/map/gain values into the running engine.
/// </summary>
public sealed class HarnessHost : IDisposable
{
    private readonly object _lock = new();
    private LiveBridge? _bridge;
    private MemoryBridge? _memoryBridge;
    private VehicleModeTracker _vehicle = new();
    private AtmosphereStateTracker _atmosphere = new(); // t_37863d97 planet-state
    private GlideStateTracker _glide = new();         // t_a5017a23 glide-sway gate
    private MemoryStatus _memoryStatus = MemoryStatus.Off();
    private RetryingMemorySource? _retrySource;
    private ChannelProfile? _memoryOverlap;
    // t_e1df8409: the LOCKED-STRUCT live readout (specific mem address set + the live
    // per-tick candidate table + game-state) surfaced through MemoryStatus so the
    // Diagnostics pane can render it. Set via SurfaceLockedCandidates, cleared on Stop.
    private long? _lockedBase;
    private string? _candidateReadout;
    private string? _gameState;
    private readonly MemorySampleSource? _memorySourceOverride;
    private readonly MemoryViewProvider _viewProvider;
    // t_e1df8409 (Review CRITICAL 1): the live path runs a MotionCandidateTracker at the
    // memory sample cadence and surfaces the narrowed readout through SurfaceLockedCandidates —
    // the ONLY production caller of that seam, so HasLockedCandidates becomes true from real data.
    // Survivor bases flow in through the PRODUCTION config feed (MemoryRuntimeConfig.SurvivorBases,
    // the operator's memscan --bases feed) and are stored here by StartMemory; when present the
    // tracker tracks exactly those bases, otherwise it scans the attached view like the memscan CLI.
    private IReadOnlyList<long> _survivorBases = Array.Empty<long>();
    private MotionCandidateTracker? _candidateTracker;
    private string _memProcessName = "EliteDangerous64";
    private double _memSampleHz = 0.0;
    // t_4538c22b: the mode-aware motion-channel deltas of the ENGINE-selected offset table.
    // Captured at StartMemory from the single-sourced section selection and threaded into the
    // locked-struct tracker so the production route uses the SAME game-mode layout as the
    // memscan route (no scanner divergence).
    private long[]? _selectedDeltas;
    private string _mode = "idle";
    private string? _telemetryDir;
    private TailPosition? _journalResume;   // journal watermark carried across Stop→Start
    private string? _lastFieldLine = "";    // R1: last per-field line emitted (change-gated)
    private double _lastFieldLogAt = double.NegativeInfinity; // R1 throttle
    private readonly object _fieldLock = new();

    private ClockCompensation _clockComp;
    // t_6bd03ec5 / W13-DEV: version-matched offsets at startup — the cache root and
    // the injectable fetch seam (tests inject fakes; production builds the real
    // WagnardOffsetsFetcher from the config's OffsetsSource). The picker is shared
    // so its per-version bounded "one attempt per session" set survives restarts
    // of the memory path within a host session.
    private readonly string? _offsetsCacheRoot;
    private readonly IOffsetFetcher? _offsetsFetcher;
    private VersionedOffsetPicker? _offsetPicker;
    private string? _liveGameVersion;       // journal Fileheader authority (null = unknown)
    private string? _selectedTableVersion;  // the picker's selected table (rejected candidate when refused)
    private MemoryRuntimeConfig? _liveMemConfig;   // snapshot for the mid-session hook
    // W13 rework (t_eab859f7): the version-gate outcome carried into MemoryStatus so the
    // refusal/unverified state is VISIBLE to the operator (a warn line was not enough).
    private string? _liveOffsetsVerdict;    // match / point-drift / assume-latest / stale / replay
    private bool _liveOffsetsVerified = true;
    private string? _liveOffsetsDetail;     // honest one-line reason for the Diagnostics readout
    private OffsetVersionMatch _servedOffsetsMatch = OffsetVersionMatch.Unknown;

    public HarnessHost(EffectEngine? engine = null, EventLog? log = null,
        MemorySampleSource? memorySourceOverride = null,
        MemoryViewProvider? viewProvider = null,
        ClockCompensation? clockComp = null,
        string? offsetsCacheRoot = null,
        IOffsetFetcher? offsetsFetcher = null)
    {
        _offsetsCacheRoot = offsetsCacheRoot;
        _offsetsFetcher = offsetsFetcher;
        // t_6f00a5e7: the journal->effect gate consults the SAME VehicleModeTracker
        // the memory path samples with. We read the tracker reference field DIRECTLY
        // (never via CurrentMode(), which takes this host's _lock): HandleJournalEvent
        // calls the mode provider already holding the engine's own _lock, and Stop()
        // holds this host's _lock while awaiting the journal loop — calling back into
        // CurrentMode() here would create an engine->host lock inversion (deadlock).
        // The tracker's Current getter is itself safe (it owns a private lock).
        // When tests inject their own engine they pass their own mode provider
        // (default Ship => no gate, preserving legacy behavior).
        // t_clockcomp: an enabled compensator measures the journal-Zulu drift in the
        // live path. If no compensator was supplied, build an enabled one and attach it
        // to the engine we create here so the production harness always gets the fix.
        // If the caller injected its own engine+compensator, those win unchanged.
        _clockComp = clockComp ?? new ClockCompensation();
        _clockComp.Enabled = true;
        Engine = engine ?? new EffectEngine(modeProvider: () => _vehicle.Current, clockComp: _clockComp);
        Log = log ?? new EventLog();
        // t_clockcomp: surface clock-drift warnings into bridge.log (level-gated info/warn).
        try { Engine.ClockAlertLog = msg => Log.LogLine(msg, "clock", "lifecycle", "warn"); } catch { /* wiring must never break ctor */ }
        _memorySourceOverride = memorySourceOverride;
        _viewProvider = viewProvider ?? NoMemoryView.Instance();
    }

    public EffectEngine Engine { get; }
    public EventLog Log { get; }

    public bool Running { get { lock (_lock) return _bridge is not null; } }

    /// <summary>"live" when bound to telemetry, "replay" for a zero-HW feed, "idle" otherwise.</summary>
    public string Mode { get { lock (_lock) return _mode; } }

    /// <summary>The resolved telemetry directory live mode is bound to, or null.</summary>
    public string? TelemetryDir { get { lock (_lock) return _telemetryDir; } }

    /// <summary>Diagnostics for the memory-motion path (M3-MEM-WIRE). For the
    /// live path this reflects the real-time attach state: the retrying source
    /// flips no-process → on/live the moment the process appears, so the UI
    /// reads a live rung, not a stale one.</summary>
    public MemoryStatus MemoryStatus
    {
        get
        {
            lock (_lock)
            {
                // The live path runs a retrying source whose attached state is
                // authoritative for the rung while the bridge is running. The
                // Signals readout is the bridge's REAL signal counter (increments
                // as the bridge emits motion forces), and the process PID surfaces
                // as its own AttachedPid field — never repurposed as a signal
                // count (the Diagnostics "Signals counted" must not show the PID).
                // The LOCKED-STRUCT live readout (t_e1df8409) rides every branch so a
                // specific mem address set via SurfaceLockedCandidates surfaces for the
                // Diagnostics pane regardless of the attach rung.
                var retry = _retrySource;
                var liveVersion = _liveGameVersion ?? _liveMemConfig?.GameVersion;
                var tableVersion = retry is not null && retry.ServedTableVersion is { Length: > 0 } served
                    ? served
                    : _selectedTableVersion;
                var verdict = _liveOffsetsVerdict;
                var verified = _liveOffsetsVerified;
                var detail = _liveOffsetsDetail;
                if (retry is not null && _memoryBridge is not null && retry.Refused)
                    // W13 rework (t_eab859f7): service was refused — either at start (no table
                    // for the live build) or mid-session (a version change with no table). No
                    // source is attached, and the reason is the retry source's when it has one.
                    return new MemoryStatus(true, "stale", "none", 0, null,
                        _lockedBase, _candidateReadout, _gameState,
                        _memoryBridge.LastSample,
                        liveVersion, _selectedTableVersion, "stale", false,
                        retry.RefusalReason ?? detail);
                if (retry is not null && _memoryBridge is not null && retry.Attached)
                    return new MemoryStatus(true, "on", "live",
                        _memoryBridge.Signals,
                        retry.Pid is long pid ? (int?)pid : null,
                        _lockedBase, _candidateReadout, _gameState,
                        _memoryBridge.LastSample,
                        liveVersion, tableVersion, verdict, verified, detail);
                if (retry is not null && _memoryBridge is not null)
                    return new MemoryStatus(true, "no-process", "none", 0, null,
                        _lockedBase, _candidateReadout, _gameState,
                        _memoryBridge.LastSample,
                        liveVersion, tableVersion, verdict, verified, detail);
                return new MemoryStatus(_memoryStatus.Enabled, _memoryStatus.State,
                    _memoryStatus.Source, _memoryStatus.Signals, _memoryStatus.AttachedPid,
                    _lockedBase, _candidateReadout, _gameState,
                    _memoryBridge is null ? null : _memoryBridge.LastSample,
                    liveVersion, tableVersion, verdict, verified, detail);
            }
        }
    }

    /// <summary>The resolved overlap profile of the running memory channel (the
    /// motion-surface the map correlates), or null when memory is off, the channel
    /// is not a recognized surface, or the harness has not started.</summary>
    public ChannelProfile? MemoryOverlap { get { lock (_lock) return _memoryOverlap; } }

    /// <summary>The process-memory attach provider in use. The composition root
    /// wires the real provider (reads /proc); tests inject NoMemoryView.</summary>
    public MemoryViewProvider MemoryProvider => _viewProvider;

    /// <summary>The journal-driven Ship/SRV mode lock (live only).</summary>
    public VehicleModeTracker Vehicle { get { lock (_lock) return _vehicle; } }

    /// <summary>
    /// t_37863d97: the journal-derived planet-state the atmosphere haptic gate samples.
    /// </summary>
    public AtmosphereStateTracker Atmosphere { get { lock (_lock) return _atmosphere; } }

    /// <summary>t_a5017a23: the glide-sway gate (readable for live diagnostics / tests).</summary>
    public GlideStateTracker Glide { get { lock (_lock) return _glide; } }

    /// <summary>
    /// t_e1df8409: surface the LOCKED-STRUCT live readout for the Diagnostics pane. Once a
    /// tracker has narrowed the survivors to a small set it reports the winner's lock address;
    /// when that "specific mem address is set" (and a readout is provided) the next Snapshot
    /// carries HasLockedCandidates=true so the Diagnostics "Locked Struct (live)" pane renders
    /// the per-tick Speed/Pitch/Roll/Yaw table. No-op's are idempotent; cleared by Stop.
    /// </summary>
    public void SurfaceLockedCandidates(long lockedBase, string readout, string? gameState = null)
    {
        lock (_lock)
        {
            _lockedBase = lockedBase;
            _candidateReadout = readout;
            _gameState = gameState;
        }
    }

    /// <summary>Push the UI's live config into the engine: effect overrides + master gain.</summary>
    public void ApplyConfig(EngineRuntimeConfig config)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));
        Engine.SetEffectOverrides(config.Effects);
        // t_85278799: the overlap suppression set — the engine must also
        // know which causes to drop so the EffectMap default can't re-emit a recipe
        // MOZA covers natively (fed from ConfigMapper; ours skips them by default).
        Engine.SetSuppressedEffects(config.SuppressedEffects);
        // t_b3e5a391: the Status Flag triggers section (per-flag voices + edge).
        Engine.SetStatusFlagTriggers(config.StatusFlagTriggers);
        // t_f2113616 V3: the named VOICE LIBRARY (id→Voice) + the voiceBindings map
        // (event-or-flag key → named voice id). Previously the library was ONLY
        // seeded in tests (they call SetVoices directly) — production never wired
        // it, so a V3 binding resolved against an empty library on the rig. This
        // closes that production-seeding gap: config voices/bindings now reach the
        // engine exactly like overrides/suppression/status-triggers do.
        Engine.SetVoices(config.Voices);
        Engine.SetVoiceBindings(config.VoiceBindings);
        Engine.MasterGain = config.MasterGain;
        Log.LogLine($"config applied: gain={config.MasterGain:F2} effects={config.Effects.Count}", "harness");
    }

    /// <summary>
    /// Start live mode: bind the engine to the configured telemetry directory
    /// (journal + Status) and, per the independent memory kill-switch, to the
    /// process-memory motion source. Returns an error message if no telemetry
    /// directory resolves; otherwise null. Memory init problems are non-fatal —
    /// they record a memory status (stale / no-process / no-signal) and the
    /// journal/status path keeps working (a broken memory import must not take
    /// down solid journal effects).
    /// </summary>
    public string? StartLive(EngineRuntimeConfig config)
    {
        ApplyConfig(config);
        var dir = LiveBridge.ResolveTelemetryDir(config.TelemetryDir);
        if (string.IsNullOrWhiteSpace(dir))
            return "No telemetry directory resolved. Set the Telemetry Directory field, EDMOZA_TELEMETRY_DIR, or the platform default.";

        lock (_lock)
        {
            // t_6bd03ec5 / W13-DEV: the LIVE ED version is read from the newest
            // journal's Fileheader BEFORE the bridge starts draining, so the first
            // drained Fileheader (same version) is a no-op and the verdict line is
            // logged exactly once, by StartMemory's version-matched selection.
            _liveGameVersion = GameVersionProbe.FromNewestJournal(dir);
            _vehicle = new VehicleModeTracker();
            _atmosphere = new AtmosphereStateTracker();
            _glide = new GlideStateTracker();
            _bridge = new LiveBridge(Engine, Log,
                vehicle: _vehicle,
                resumeFrom: _journalResume,
                atmosphere: _atmosphere,   // t_37863d97 planet-state feed
                glide: _glide,            // t_a5017a23 glide-sway gate feed
                // t_6bd03ec5: mid-session LoadGame/Fileheader with a CHANGED game
                // version re-runs the version-matched selection + bounded fetch.
                onGameVersion: OnJournalGameVersion);
            _bridge.Start(dir);
            _mode = "live";
            _telemetryDir = _bridge.TelemetryDir;
        }
        Log.LogLine($"engine LIVE START dir={dir}", "harness");
        StartMemory(config.Memory);
        return null;
    }

    /// <summary>
    /// Wire the memory-motion source per its independent config surface. Version
    /// staleness (PRD §8) is honoured first: a moved game reads as no-signal, never
    /// garbage. Unless a source was injected (zero-HW/replay) or a live process
    /// view is available, the path signals no-process rather than fabricating motion.
    /// </summary>
    private void StartMemory(MemoryRuntimeConfig? mem)
    {
        MemoryStatus status = MemoryStatus.Off();
        MemoryBridge? bridge = null;
        ChannelProfile? overlap = null;
        if (mem is not null && mem.Enabled)
        {
            // t_e1df8409 (Review CRITICAL 1): capture the operator's narrowed survivor set
            // from the PRODUCTION config feed (MemoryRuntimeConfig.SurvivorBases — the memscan
            // --bases route). The live tracker then tracks exactly those bases instead of a
            // full re-scan; empty means scan the attached view like a fresh pass.
            lock (_lock) _survivorBases = mem.SurvivorBases ?? Array.Empty<long>();
            if (_memorySourceOverride is not null)
            {
                // Zero-HW / captured-sample source (PRD §6 testability seam) bypasses
                // the version-gate and the live-process attach by design.
                var source = _memorySourceOverride;
                bridge = new MemoryBridge(Engine, Log, source, mem, clock: () => Now(),
                    planetState: () => CurrentAtmosphere(),
                    glideState: () => CurrentGlide());   // t_a5017a23 glide-sway gate
                bridge.Start();
                status = new MemoryStatus(true, "on", "replay", 0);
            }
            else
            {
                // W13 rework (t_eab859f7): gate service on the LIVE version + the picker
                // verdict. The LIVE version is the journal Fileheader (startup probe and every
                // drained Fileheader/LoadGame); the config text box is only the fallback when
                // no journal is readable — gating on the config alone was the audit's critical
                // failure (a live 4.6.0.1 was served the stale bundled 4.5.0.2 table).
                var liveGameVersion = _liveGameVersion ?? mem.GameVersion;
                // The overlap map is the authority on which channels the motion path
                // samples (PRD §7): an unknown channel is refused before any attach or pick.
                overlap = OverlapMap.ResolveChannel(mem.Force.Channel);
                if (overlap is null)
                {
                    status = new MemoryStatus(true, "no-overlap", "none", 0);
                }
                else
                {
                    var plan = PlanOffsets(mem, liveGameVersion);
                    if (!OffsetDataCatalog.WillServe(plan.Match))
                    {
                        // CRITICAL (t_eab859f7): a live version with NO known table must NOT be
                        // served the stale bundled table. Refuse: no live memory source is
                        // constructed, so the engine can never read wrong forces, and the refusal
                        // is VISIBLE through MemoryStatus (state=stale + live/table version +
                        // honest StatusDetail) instead of a warn line alone.
                        Log.LogLine("mem: " + plan.Detail, source: "mem", level: "warn");
                        status = new MemoryStatus(true, "stale", "none", 0);
                    }
                    else
                    {
                        var table = plan.Table;
                        // A servABLE but UNVERIFIED table (point drift, or no live version
                        // observed) must SAY so: the operator is never told a drifted table is
                        // a verified match (W13 requirement 2).
                        if (plan.Match != OffsetVersionMatch.Match && plan.Detail is not null)
                            Log.LogLine("mem: " + plan.Detail, source: "mem", level: "warn");
                        if (table is null)
                        {
                            // W12 (t_ea1c11b8): a missing bundled XML is the same silent
                            // failure class as a stale one — name it so the operator can
                            // tell the table never loaded (vs. loaded but stale).
                            Log.LogLine(
                                "mem: offsets NONE — bundled table missing (Offsets/Data/EliteDangerous64_Offsets.xml)",
                                source: "mem", level: "warn");
                            status = new MemoryStatus(true, "no-process", "none", 0);
                        }
                        else
                        {
                            // W12 (t_ea1c11b8): startup line naming the table version
                            // ACTUALLY loaded, at info level so the default-gated
                            // bridge.log carries it — the operator can tell what table
                            // is in play without a scan. (The 4.5.0.2 fix once shipped a
                            // new DLL beside a stale XML; this line makes that visible.)
                            Log.LogLine($"mem: offsets {table.GameVersion} ({table.Source})",
                                source: "mem");
                            // t_4538c22b: remember the ENGINE-selected table's mode layout so the
                            // locked-struct tracker (below) scans with the SAME game-mode deltas the
                            // memscan route uses — never the Horizons default for an Odyssey build.
                            lock (_lock) _selectedDeltas = table.ChannelDeltasForMotion();
                            var retry = new RetryingMemorySource(_viewProvider,
                                mem.ProcessName, table, () => CurrentMode(), Log,
                                clock: () => Now(), retryIntervalSec: 3.0,
                                validateOffsets: true,   // runtime per-field validation: catch a moved Surge in-flight
                                diagnosticLog: LogFieldDiag,
                                liveRegate: new LiveReGate(),   // R3: per-tick whole-struct liveness re-gate
                                // t_b97cc78a Phase 6 (authoritative cache key), W13-DEV
                                // t_6bd03ec5: the LIVE version is the journal Fileheader
                                // read, never the config text box — the union with the
                                // version-matched picker selection.
                                gameVersion: liveGameVersion,
                                versionGated: true);           // t_b97cc78a Phase 6: gate the recovery re-scan behind VersionGatedCache
                            lock (_lock) _retrySource = retry;
                            // t_f8ea1ddd: the LIVE memory path nulls the motion output to 0 while the
                            // game is AtRest (Docked/Landed) via a short-TTL game-state gate — a frozen
                            // non-zero leaf must never drive a constant FFB force. The replay/override
                            // path above intentionally passes no gate (captured samples are explicit).
                            var cachedGameState = new CachedGameStateReader(_telemetryDir, () => Now(), ttlSec: 1.0);
                            bridge = new MemoryBridge(Engine, Log, retry, mem,
                                clock: () => Now(),
                                gameState: () => cachedGameState.Current(),   // t_f8ea1ddd docked-null gate
                                planetState: () => CurrentAtmosphere(),      // t_37863d97 atmosphere channel
                                glideState: () => CurrentGlide());           // t_a5017a23 glide-sway gate
                            // t_e1df8409 (Review CRITICAL 1): advance the locked-struct candidate
                            // tracker at the sample cadence and surface the live readout once it
                            // narrows — this is the ONE production caller of SurfaceLockedCandidates,
                            // so HasLockedCandidates becomes true from real live data (Phase 4
                            // per-tick liveness re-gate drives the tracker, not the GUI timer).
                            _memProcessName = mem.ProcessName;
                            _memSampleHz = mem.SampleHz;
                            bridge.OnTick = _ => AdvanceLockedReadout();
                            bridge.Start();
                            status = new MemoryStatus(true, "no-process", "none", 0);
                        }
                    }
                    // t_6bd03ec5 / W13 rework (t_eab859f7): a live build with NO table + the
                    // operator's autoUpdateOffsets → BOUNDED background fetch: one attempt per
                    // version per picker session, off the UI thread, verified (sane live read)
                    // BEFORE caching. The fetch only CACHES a table — it never claims the
                    // refused start was served or that a running source was re-pointed.
                    if (plan.Match == OffsetVersionMatch.NoTable && mem.AutoUpdateOffsets)
                        ScheduleBoundedFetch(liveGameVersion, mem);
                }
            }
        }
        lock (_lock)
        {
            _memoryBridge = bridge;
            _memoryStatus = status;
            _memoryOverlap = overlap;
        }
    }

    /// <summary>The outcome of one version-matched selection: the pick, its service
    /// classification, the game-mode table to serve (null when nothing may be served) and the
    /// honest one-line detail for the Diagnostics readout.</summary>
    private sealed record OffsetServicePlan(
        OffsetPick Pick, OffsetVersionMatch Match, OffsetTable? Table, string? Detail);

    /// <summary>
    /// W13 rework (t_eab859f7): select a table for the LIVE game version, classify it against
    /// that version, and record the outcome for <see cref="MemoryStatus"/>. Selection order
    /// stays (a) data-dir beside the exe → (b) local-app-data cache → (c) bundled fallback,
    /// with the picker logging exactly ONE verdict line. The CLASSIFICATION is what gates
    /// service: <see cref="OffsetVersionMatch.NoTable"/> yields a null table, so the caller
    /// refuses instead of constructing a live source on the stale bundled set.
    /// </summary>
    private OffsetServicePlan PlanOffsets(MemoryRuntimeConfig mem, string? liveGameVersion)
    {
        var pick = OffsetPicker(mem).Select(liveGameVersion);
        var match = OffsetDataCatalog.Classify(liveGameVersion, pick.TableVersion);
        string? detail;
        OffsetTable? table = null;
        if (!OffsetDataCatalog.WillServe(match))
        {
            detail = string.IsNullOrWhiteSpace(liveGameVersion)
                ? $"no usable offset table (best available {pick.TableVersion}) — memory service refused"
                : $"no offset table for live {liveGameVersion} (best available {pick.TableVersion}) — " +
                  "memory service refused (a stale table would produce wrong forces); update offsets and restart";
        }
        else
        {
            // t_4538c22b: the engine's SINGLE source of the game-mode SECTION selection stays
            // intact — the picker supplies the candidate TABLES (by version), but this one
            // decision picks the SECTION; the module-base anchor is applied at ATTACH inside
            // RetryingMemorySource (single-sourced too).
            table = OffsetDataCatalog.SelectGameModeTable(pick.Tables);
            if (table is null)
            {
                detail = "offsets NONE — bundled table missing (Offsets/Data/EliteDangerous64_Offsets.xml)";
            }
            else if (match == OffsetVersionMatch.PointDrift)
            {
                detail = $"offsets UNVERIFIED: point drift live={liveGameVersion} table={pick.TableVersion} " +
                         "— served with runtime per-field validation only";
            }
            else if (match == OffsetVersionMatch.Unknown)
            {
                detail = $"offsets UNVERIFIED: no live ED version observed — bundled table {pick.TableVersion} assumed latest";
            }
            else
            {
                detail = null;   // exact build match: verified
            }
        }
        lock (_lock)
        {
            // _selectedTableVersion names the table the picker chose — for a refused start that
            // is the REJECTED candidate (surfaced so the operator sees what was rejected);
            // MemoryStatus.State/Source/OffsetsVerdict say whether it is actually served.
            _selectedTableVersion = pick.TableVersion;
            _liveMemConfig = mem;   // mid-session re-selection authority
            _liveOffsetsVerdict = OffsetDataCatalog.VerdictFor(match);
            _liveOffsetsVerified = OffsetDataCatalog.IsVerified(match);
            _liveOffsetsDetail = detail;
            _servedOffsetsMatch = match;
        }
        return new OffsetServicePlan(pick, match, table, detail);
    }

    /// <summary>Lazy, shared (per host session) picker — the bounded fetch set lives on
    /// it, so a version is attempted at most once even across memory-path restarts.</summary>
    private VersionedOffsetPicker OffsetPicker(MemoryRuntimeConfig mem)
    {
        var picker = _offsetPicker;
        if (picker is not null) return picker;
        lock (_lock)
        {
            if (_offsetPicker is not null) return _offsetPicker;
            // t_6bd03ec5: tests inject a fake fetcher through the host ctor; production
            // builds the real Wagnard fetcher from the config's OffsetsSource (null/empty
            // → the fetcher's own PinnedSourceUrl). A null fetcher simply never fetches
            // (autoUpdateOffsets=false → the picker logs "disabled", bundled stays served).
            var fetcher = _offsetsFetcher
                ?? (mem.AutoUpdateOffsets ? new WagnardOffsetsFetcher(mem.OffsetsSource) : null);
            var cacheRoot = _offsetsCacheRoot
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "EDMozaBridge", "offsets");
            picker = new VersionedOffsetPicker(
                cacheRoot: cacheRoot,
                fetcher: fetcher,
                // One-line verdict + fetch outcomes into bridge.log; every alarming
                // outcome surfaces as a WARNING so the operator sees drift immediately.
                log: msg => Log.LogLine(msg, "offsets", "lifecycle",
                    msg.Contains("verdict=stale") || msg.Contains("cannot verify")
                    || msg.Contains("discard") || msg.Contains("failed") ? "warn" : "info"));
            _offsetPicker = picker;
            return picker;
        }
    }

    /// <summary>
    /// t_6bd03ec5: the verify-before-adopt delegate. When no live ED process is
    /// visible it returns null — "cannot verify" — and the picker then refuses to
    /// adopt the downloaded table (never replaces a working table with an
    /// unverified one). With a live view it walks THE chain: anchor the module
    /// base, read Speed, require a sane physical envelope value (not NaN).
    /// </summary>
    private Func<OffsetTable, bool?>? MakeVerifier(MemoryRuntimeConfig mem)
    {
        MemoryView? view;
        try { view = _viewProvider.Attach(mem.ProcessName); }
        catch (Exception) { view = null; }
        if (view is null) return null;   // cannot verify now — do not adopt

        long baseAddress = 0;
        try
        {
            if (_viewProvider.ResolvePid(mem.ProcessName) is long pid)
            {
                var mod = ProcessModules.Find(pid, mem.ProcessName);
                if (mod is ModuleImage m) baseAddress = m.BaseAddress;   // struct: pattern-match
            }
        }
        catch (Exception) { baseAddress = 0; }

        return table =>
        {
            try
            {
                var anchored = table.WithBase(baseAddress);
                var speed = anchored.Find("Speed");
                if (speed is null) return false;   // no Speed channel = dead table
                var v = ChainWalker.Read(speed, view);
                return SanityLimits.PlaceholderDefaults().Plausible("Speed", v);
            }
            catch (Exception)
            {
                return false;   // walk/read failure ⇒ dead/NaN ⇒ reject
            }
        };
    }

    /// <summary>
    /// t_6bd03ec5: dispatch the bounded background fetch. Never blocks startup or
    /// the UI thread; the picker bounds attempts (one per version per session) and
    /// the fetcher carries a hard timeout; nothing here throws.
    /// </summary>
    private void ScheduleBoundedFetch(string liveVersion, MemoryRuntimeConfig mem)
    {
        var picker = OffsetPicker(mem);
        var verify = MakeVerifier(mem);
        _ = Task.Run(() =>
        {
            try
            {
                var adopted = picker.FetchAndAdopt(liveVersion, verify);
                if (adopted is not null)
                    // W13 rework (t_eab859f7): honest wording — the fetch CACHES a table; it is
                    // not applied to any running source. Service for the current build stays
                    // refused until the cached table is loaded by a memory (re)start.
                    Log.LogLine(
                        $"offsets fetched live={liveVersion} table={adopted.TableVersion} (cached, verified sane) " +
                        "— NOT applied to the running source; applies on the next memory start",
                        "offsets", "lifecycle", "info");
            }
            catch (Exception ex)
            {
                Log.LogLine("offsets fetch error: " + ex.Message, "offsets", "lifecycle", "warn");
            }
        });
    }

    /// <summary>
    /// t_6bd03ec5: mid-session LoadGame/Fileheader carried a CHANGED game version — re-run the
    /// version-matched selection and, when stale + autoUpdate, the bounded fetch for the new
    /// version. Runs on the journal reactor thread; takes this host's lock only for the version
    /// fields, never engine locks (t_6f00a5e7).
    ///
    /// W13 rework (t_eab859f7): the re-selection now ACTUALLY APPLIES. The old code recorded
    /// `_servedTableVersion` (which no one read) and logged "adopted" while the running
    /// RetryingMemorySource kept reading the OLD offsets. Now:
    /// <list type="bullet">
    /// <item>a servable table for the new version is swapped onto the live source
    /// (<see cref="RetryingMemorySource.AdoptTable"/>) and the log says it was applied to the
    /// live source — the next read uses the new offsets;</item>
    /// <item>a version with NO table REFUSES service (<see cref="RetryingMemorySource.Refuse"/>)
    /// and the log says plainly that a restart is required after updating offsets — it never
    /// claims an adoption that did not happen.</item>
    /// </list>
    /// </summary>
    private void OnJournalGameVersion(string? gv)
    {
        if (string.IsNullOrWhiteSpace(gv)) return;
        MemoryRuntimeConfig? mem;
        lock (_lock)
        {
            if (gv == _liveGameVersion) return;   // startup probe already won
            _liveGameVersion = gv;
            mem = _liveMemConfig;
        }
        if (mem is null || !mem.Enabled) return;
        try
        {
            var plan = PlanOffsets(mem, gv);   // logs the verdict line itself
            RetryingMemorySource? retry;
            lock (_lock) retry = _retrySource;
            if (retry is not null && _memoryBridge is not null)
            {
                if (OffsetDataCatalog.WillServe(plan.Match) && plan.Table is not null)
                {
                    // APPLY: swap the table the running source reads with and rebuild its
                    // attach. The next sample goes through the new offsets — this is what
                    // makes the word "adopted" true.
                    retry.AdoptTable(plan.Table, gv);
                    Log.LogLine(
                        $"offsets adopted live={gv} table={plan.Table.GameVersion} — applied to the live source " +
                        $"(verdict={OffsetDataCatalog.VerdictFor(plan.Match)}; no restart needed)",
                        "offsets", "lifecycle", "info");
                }
                else
                {
                    // No table for this build: stop reading rather than serve stale offsets,
                    // and say exactly what the operator must do.
                    var reason = plan.Detail ??
                        $"no offset table for live {gv} — memory service refused";
                    retry.Refuse(reason);
                    Log.LogLine(
                        $"offsets live={gv} has NO table (best available {plan.Pick.TableVersion}) — " +
                        "memory service refused; RESTART required after updating offsets " +
                        "(the stale table is NOT applied)",
                        "offsets", "lifecycle", "warn");
                }
            }
            if (!OffsetDataCatalog.WillServe(plan.Match) && mem.AutoUpdateOffsets)
                ScheduleBoundedFetch(gv, mem);
        }
        catch (Exception) { /* reactor thread must never die on a logging failure */ }
    }

    private EdMoza.Memory.Models.VehicleMode CurrentMode()
    {
        lock (_lock) return _vehicle.Current;
    }

    /// <summary>t_37863d97: current journal planet-state for the atmosphere haptic gate.</summary>
    private AtmosphereState CurrentAtmosphere()
    {
        lock (_lock) return _atmosphere.Current;
    }

    /// <summary>t_a5017a23: current authoritative glide-state for the glide-sway gate.</summary>
    private GlideState CurrentGlide()
    {
        lock (_lock) return _glide.Current;
    }

    // ------------------------------------------------------------------ t_e1df8409 locked live readout

    /// <summary>
    /// Per-tick locked-struct readout driver (Review CRITICAL 1 + CRITICAL 2). Called from the
    /// memory bridge's OnTick hook — i.e. the memory pipeline drives the tracker at the SAMPLE
    /// cadence, NOT the GUI's 500 ms refresh timer (Phase 4: the per-tick liveness re-gate lives
    /// here). Lazily builds the tracker the first tick the live process is attached, observes the
    /// survivor set at a decimated rate, and once it narrows to &lt;= LiveReadoutMaxCandidates
    /// streams a live Speed/Pitch/Roll/Yaw table through SurfaceLockedCandidates — the ONE
    /// production caller of that seam, so HasLockedCandidates becomes true from real live data.
    /// The accompanying game-state is the REAL journal-derived mode (VehicleModeTracker), NOT
    /// connection telemetry (Phase 5 game-state cross-check). Any failure is swallowed so a bad
    /// tracker can never break the sampling loop.
    /// </summary>
    private void AdvanceLockedReadout()
    {
        try
        {
            if (_candidateTracker is null)
            {
                // Build lazily on first ATTACHED tick (before attach there's nothing to scan).
                RetryingMemorySource? retry;
                lock (_lock) retry = _retrySource;
                if (retry is null || !retry.Attached) return;
                _candidateTracker = BuildLockedTracker();
                if (_candidateTracker is null) return;
            }

            if (!_candidateTracker.ShouldObserveThisTick()) return;
            _candidateTracker.ObserveTick();

            int count = _candidateTracker.CandidateCount;
            if (count < 1 || count > MotionCandidateTracker.LiveReadoutMaxCandidates) return;

            string gameState;
            lock (_lock)
                gameState = "mode=" + (_vehicle.Current == EdMoza.Memory.Models.VehicleMode.Srv ? "srv" : "ship");
            var readout = _candidateTracker.LiveReadoutTick(gameState);
            if (readout.Length == 0) return;

            var winner = _candidateTracker.PickWinner();
            long lockedBase = winner is not null
                ? winner.Base
                : _candidateTracker.Stats().Count > 0 ? _candidateTracker.Stats()[0].Base : 0;
            if (lockedBase == 0) return;
            SurfaceLockedCandidates(lockedBase, readout, gameState);
        }
        catch (Exception)
        {
            // A bad tracker must never silently kill the memory sampling loop; reset it so
            // the next tick retries (and diagnostics keep flowing).
            _candidateTracker = null;
        }
    }

    /// <summary>Build the locked-struct candidate tracker over the LIVE attached view: if a
    /// narrowing survivor set was injected (--bases / test seam) track exactly those bases;
    /// otherwise scan the view's readable regions for structural candidates, like the memscan
    /// CLI. Returns null when no live view or region enumeration is available.</summary>
    private MotionCandidateTracker? BuildLockedTracker()
    {
        var view = _viewProvider.Attach(_memProcessName);
        if (view is null) return null;
        int observeEvery = Math.Max(1, (int)Math.Round(_memSampleHz / 4.0));
        long[]? selectedDeltas;
        IReadOnlyList<long> survivorBases;
        lock (_lock)
        {
            survivorBases = _survivorBases;
            // t_4538c22b: the engine-selected table's game-mode layout — the SAME deltas the
            // memscan route derives from its (same, single-sourced) section selection. Threading
            // them into the tracker keeps the locked-struct readout on the real (Odyssey) layout:
            // without this the tracker fell back to the Horizons default and scanned the wrong
            // channel positions (the exact divergence the phase-6 architecture forbids).
            selectedDeltas = _selectedDeltas;
        }
        if (survivorBases.Count > 0)
            return new MotionCandidateTracker(view, survivorBases, observeEvery, selectedDeltas);
        var regions = EdMoza.Memory.Offsets.SmartOffsetLoader.ReadableRegionsOf(view);
        if (regions is null || regions.Count == 0) return null;
        var cfg = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500.0f, surgeRef: 0.0f);
        cfg.ReadableRegions = regions;
        cfg.LivenessProbeDelayMs = 0;
        cfg.ChannelDeltas = selectedDeltas;   // t_4538c22b: same game-mode layout as the memscan route
        return new MotionCandidateTracker(view, cfg, observeEvery);
    }

    internal const double FieldDiagHeartbeatSec = 2.0;

    /// <summary>R1 per-field diagnostic sink: forwards the reader's field-level line
    /// (chain walked, resolved address, RAW value, sanity gate + bound, refresh state)
    /// to the durable log, throttled like the sample line — change-gated plus a slow
    /// heartbeat — so a persistent state is ONE adjacent line, never a flood. Leaves the
    /// detail intact on every line (the card mandates full detail per line, throttled).</summary>
    private void LogFieldDiag(string line)
    {
        bool emit;
        lock (_fieldLock)
        {
            bool changed = line != _lastFieldLine;
            bool heartbeat = Now() >= _lastFieldLogAt + FieldDiagHeartbeatSec;
            emit = changed || heartbeat;
            if (emit) { _lastFieldLine = line; _lastFieldLogAt = Now(); }
        }
        if (emit) { try { Log.LogLine("field " + line, source: "mem", level: "debug"); } catch (Exception) { } }
    }

    internal static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;

    /// <summary>
    /// Zero-HW replay mode: feed a bundled scenario through the engine on a
    /// scripted clock. This is the test vehicle — proves the pipeline end to
    /// end with no telemetry and no hardware.
    /// </summary>
    public void RunReplay(string scenarioPath)
    {
        var scenario = ScenarioLoader.Parse(scenarioPath);
        var driver = new ReplayDriver(Engine, Log);
        driver.Run(scenario);
        lock (_lock) { _mode = "replay"; _telemetryDir = null; }
    }

    /// <summary>Feed a single cause directly (zero-HW / diagnostics probe).</summary>
    public Signal? FeedJournal(string eventName, double? observedAt = null)
        => Engine.HandleJournalEvent(eventName, observedAt);

    /// <summary>Feed a single Status flag transition directly (zero-HW).</summary>
    public Signal? FeedFlag(string flag, bool on, double? observedAt = null)
        => Engine.HandleFlagTransition(flag, on, observedAt);

    /// <summary>Drain live engine state for the diagnostics tab.</summary>
    public HarnessSnapshot Snapshot()
    {
        var recent = Engine.Latency.Recent();
        double live = recent.Length == 0 ? 0.0 : recent[^1];
        return new HarnessSnapshot(
            Running,
            Mode,
            TelemetryDir,
            Engine.TotalCauses,
            Engine.TotalSignals,
            Engine.DroppedNoEffect,
            Engine.Latency.Summary(),
            live,
            Log.Records(),
            MemoryStatus,
            Engine.ClockOffsetSeconds,
            Engine.ClockOffsetStatus.ToString());
    }

    public void Stop()
    {
        TailPosition? journal = null;
        lock (_lock)
        {
            _memoryBridge?.Dispose();
            _memoryBridge = null;
            _retrySource = null;
            _candidateTracker = null;
            // Stop first — it cancels AND awaits the journal loop, so no drained
            // line can still write into the state we're about to reset below.
            _bridge?.Stop();
            // Capture the journal watermark AFTER the loop fully quiesced, so the
            // recorded position is where consumption actually stopped (never a
            // mid-drain snapshot) and a later Stop→Start resumes cleanly instead
            // of re-draining the whole journal (re-firing old causes as dupes).
            journal = _bridge?.JournalPosition();
            if (journal is not null) _journalResume = journal;
            _bridge = null;
            _mode = "idle";
            _telemetryDir = null;
            _memoryStatus = MemoryStatus.Off();
            _memoryOverlap = null;
            // t_e1df8409: the locked-struct readout is per-run; clear it with the run boundary.
            _lockedBase = null;
            _candidateReadout = null;
            _gameState = null;
        }

        // Stop is the run boundary: reset per-run engine + log state so the next
        // StartLive/RunReplay starts clean. Without this, block allocation, held
        // effects, counters and log records leak across runs and a restarted
        // engine stops matching journal causes (Stop→Start bug, t_ddb7cfe8).
        Engine.Reset();
        Log.Reset();
        Log.LogLine("engine STOP", "harness");
    }

    public void Dispose() => Stop();
}