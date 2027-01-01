using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EdMoza.AvaloniaUI.Views;
using EdMoza.AvaloniaUI.Update;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Sdk;
using EdMoza.Sdk.Native;
using EdMoza.Sdk.Write;
using EdMoza.Weapons;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// Top-level view model for the two-tab shell. Owns the Configure/Diagnostics views,
    /// routes the window-level Save/Reset actions through the SDD-8 validation gate,
    /// and — since M3-UI-WIRING — drives a live <see cref="HarnessHost"/> engine from
    /// the exact config the editor edits.
    /// </summary>
    /// <summary>v3.5 ED connect state for the at-a-glance red/green status
    /// indicator. <see cref="ConnectionState.Connected"/> is DERIVED from real
    /// engine state (<see cref="MainViewModel.IsRunning"/> &amp;&amp; <see cref="MainViewModel.FfbWritePathActive"/>),
    /// never a separate bool that can drift.</summary>
    public enum ConnectionState
    {
        /// <summary>ED not running / no live journal, or the user stopped it
        /// (latched). RED. The supervisor keeps polling but does not start.</summary>
        Disconnected,

        /// <summary>ED process + journal present but the engine is not yet fully
        /// connected (auto-start in flight, or engine up but FFB write path
        /// pending). AMBER.</summary>
        Detecting,

        /// <summary>Engine live AND FFB write path live. GREEN.</summary>
        Connected
    }

    public class MainViewModel : INotifyPropertyChanged
    {
        /// <summary>One displayed Live-Log line plus the kind that drives filtering.
        /// "ui" lines are operational messages; the rest map to EventLog record kinds.
        /// Tracked separately from the string list so a filter toggle can re-render
        /// without losing operational messages.</summary>
        private sealed record LogLineDisplay(string Text, string Kind);

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private readonly HarnessHost _harness;

        // W7 (t_e313bf76): the live weapon-haptics runtime. Null unless the config's
        // weapons section is enabled — disabled stays a no-op (no threads, no file
        // handles, no log noise). Owned by this VM: started after StartLive, stopped
        // before HarnessHost.Stop, re-registered after every ApplyConfig.
        private WeaponsRuntime? _weaponsRuntime;

        /// <summary>The live weapons runtime, or null when it is not started (W15 UI reads this).
        /// W18: the internal setter is the headless-test seam for the stop-all path; production only
        /// ever assigns it through StartWeaponsRuntime.</summary>
        internal WeaponsRuntime? LiveWeaponsRuntime { get => _weaponsRuntime; set => _weaponsRuntime = value; }

        // ONE-PROCESS FFB write path (operator-preferred architecture): the GUI
        // reads, maps, WRITES, and displays in a single process. Instead of a
        // separate CLI bridge, the live engine's signals route through a
        // SignalRouter to the MOZA base (AdapterSink). Null until Start() opens
        // the base; released on Stop().
        private MozaSdkAdapter? _writeAdapter;
        private SignalRouter? _writeRouter;

        // WRITE-PATH RECOVERY SUPERVISOR (t_be6c148d): the original one-process
        // path attached ONCE at Start — if OpenFirstFlightBase failed inside the
        // ~5s discovery window (device/MOZA-service enumeration timing, contention
        // with MOZA Cockpit), the write path stayed OFF for the WHOLE session while
        // the engine kept computing → "engine computes forces, zero device writes"
        // (the 2026-10-15 adapter-trace silent gaps). This supervisor re-attempts a
        // base-open + router re-attach on a slow background cadence while the engine
        // runs but the write path is OFF, so a transiently-unavailable base recovers
        // MID-SESSION — no restart. Interval is null in tests/headless (never armed);
        // production App wires a real cadence.
        private readonly TimeSpan? _writeRecoveryInterval;
        private System.Threading.Timer? _writeRecoveryTimer;
        private bool _writeRecovering;

        // v3.5 ED AUTO-DETECT + AUTO-CONNECT SUPERVISOR: mirrors the write-path
        // recovery supervisor pattern above. Once the GUI is up, a slow background
        // timer polls "is Elite Dangerous running AND is a live journal present?"
        // and, when both become true, auto-starts the engine (identical to a
        // manual Start). Until ED is detected the status reads RED 'not connected'
        // with the retry state visible; once auto-connect fires the engine +
        // FFB write path are live and the status reads GREEN 'connected — engine
        // started'. The user can still Stop manually — Stop latches the
        // supervisor OFF until a manual Start (or app relaunch).
        //
        // CRITICAL design rule (must not fight the user): a manual Stop sets
        // _userStoppedAutoConnect and the supervisor then keeps polling detection
        // for the status readout but NEVER auto-starts until the user clicks Start
        // again (which clears the latch) or relaunches the app. Idempotent: a tick
        // on an already-connected engine (or an already-starting one) is a no-op.
        //
        // Interval is null/zero in tests/headless (never armed — tests drive
        // AutoConnectTick() directly); production App wires a real cadence.
        private readonly TimeSpan? _autoConnectInterval;
        private System.Threading.Timer? _autoConnectTimer;
        private bool _autoConnecting;              // re-entrancy guard (no double start)
        private bool _userStoppedAutoConnect;      // manual-Stop latch
        // Headless detection seam (production null => real OS enumeration).
        private readonly Func<bool>? _edProcessDetector;

        // MOZA Cockpit process probe (t_03a1dd52): confirms the operator's MOZA
        // Cockpit DeviceService is up BEFORE the UI sends test signals to the
        // stick, so a missing Cockpit gives an actionable operator message
        // instead of a blind base-open failure. Production null => real OS
        // process enumeration (never throws; any error = NOT running); tests
        // inject a predicate so the whole gate is drivable headless. Deliberately
        // OFF the emit path (only consulted from Test handlers, the Start-fail
        // branch, the auto-connect status tick, and the Diagnostics refresh).
        private readonly Func<bool>? _mozaCockpitDetector;

        /// <summary>v3.5 ED connect state for the at-a-glance red/green status
        /// indicator. <see cref="ConnectionState.Connected"/> is DERIVED from real
        /// engine state (<see cref="IsRunning"/> &amp;&amp; <see cref="FfbWritePathActive"/>),
        /// never a separate bool that can drift.</summary>
        private ConnectionState _connectionState = ConnectionState.Disconnected;

        /// <summary>v3.5 connect-state enum (change-notified, marshaled to the UI
        /// thread).</summary>
        public ConnectionState ConnectionState
        {
            get => _connectionState;
            private set
            {
                if (_connectionState == value) return;
                _connectionState = value;
                Ui(() =>
                {
                    OnPropertyChanged(nameof(ConnectionState));
                    OnPropertyChanged(nameof(IsConnected));
                    OnPropertyChanged(nameof(IsDisconnected));
                    OnPropertyChanged(nameof(IsDetecting));
                });
            }
        }

        /// <summary>True when GREEN (engine + FFB write path live). Drives the green dot.</summary>
        public bool IsConnected => _connectionState == ConnectionState.Connected;

        /// <summary>True when RED (waiting / user latched off). Drives the red dot.</summary>
        public bool IsDisconnected => _connectionState == ConnectionState.Disconnected;

        /// <summary>True when AMBER (detected but connecting / write path pending). Drives the amber dot.</summary>
        public bool IsDetecting => _connectionState == ConnectionState.Detecting;

        private string _connectionStatusText = "not connected — waiting for Elite Dangerous";

        /// <summary>v3.5 human connection readout beside the colored dot, e.g.
        /// "not connected — waiting for Elite Dangerous", "Elite Dangerous detected —
        /// starting engine…", "connected — engine started" (change-notified, marshaled).</summary>
        public string ConnectionStatusText
        {
            get => _connectionStatusText;
            private set
            {
                if (_connectionStatusText == value) return;
                _connectionStatusText = value;
                Ui(() => OnPropertyChanged(nameof(ConnectionStatusText)));
            }
        }

        // Serializes the write-path lifecycle (t_be6c148d, crash-proofing): the
        // recovery supervisor (background timer thread) and Stop()/Start() (UI
        // thread) and the emit-thread ErrorHandler all touch the adapter/router/
        // timer fields. Without serialization a recovery tick can race Stop's
        // teardown (re-attach after release, double open, timer field race) and the
        // emit thread can send to an adapter mid-shutdown — the crash signature the
        // fea5737 build showed on the rig. Monitor is re-entrant, so nested calls
        // (ReleaseFfbWritePath inside AttachFfbWritePath inside RecoverFfbWritePath)
        // are safe.
        private readonly object _writePathLock = new();
        // Set during teardown (Stop / release) so a late timer tick or a marshaled
        // ErrorHandler re-arm cannot resurrect the write path after the engine is
        // stopping. Cleared again at the start of the next Start.
        private bool _writePathClosing;

        /// <summary>Optional marshaling seam to the UI thread. When null (headless
        /// tests) UI mutations run on the calling thread directly; production passes
        /// a wrapper that posts to the Avalonia/WPF dispatcher (running inline when
        /// already on the UI thread). This makes the background recovery supervisor
        /// and the emit-thread ErrorHandler update bound collections/state on the UI
        /// thread — a background ObservableCollection append racing the UI's
        /// enumeration is the class of crash the fea5737 build hit on the rig.</summary>
        private readonly Action<Action>? _uiDispatch;

        private void Ui(Action action)
        {
            if (_uiDispatch is null) { action(); return; }
            _uiDispatch(action);
        }

        /// <summary>Optional native underlay for the write path's MozaSdkAdapter.
        /// Depersists the composition-root/headless seam: when null (production)
        /// the adapter binds the real MOZA SDK; tests inject a fake NativeMoza so
        /// the full Start→OpenFirstFlightBase→SignalRouter→AdapterSink→device
        /// write path is exercised headless (no hardware).</summary>
        private readonly NativeMoza? _writeNative;

        /// <summary>t_97efa630: optional override for the flight-session
        /// AdapterSink's adapter-trace path. Production (null) uses the real
        /// %LOCALAPPDATA%\EDMozaBridge\adapter-trace.log; tests inject a throwaway
        /// path to assert the success-trace toggle round-trip without touching the
        /// operator's real trace file.</summary>
        private readonly string? _adapterTracePath;

        /// <summary>True once the one-process FFB write path is LIVE (base open,
        /// SignalRouter attached). False before Start and whenever the base could
        /// not be opened — the visibility seam that turns a silent write-path
        /// regression into an observable, testable state.</summary>
        private bool _ffbWritePathActive;
        public bool FfbWritePathActive
        {
            get => _ffbWritePathActive;
            private set
            {
                // Logical state is updated synchronously (any thread — a bool write
                // is atomic) so Start/Recovery read the true value immediately; only
                // the PropertyChanged notification is marshaled to the UI thread.
                if (_ffbWritePathActive == value) return;
                _ffbWritePathActive = value;
                Ui(() =>
                {
                    OnPropertyChanged(nameof(FfbWritePathActive));
                    // W18 (t_4e2c3eaa): the panic control's enablement IS write-path availability —
                    // a press must be possible with no weapons runtime (a force stranded by an
                    // earlier session is exactly what FfbControl(StopAll) clears).
                    OnPropertyChanged(nameof(StopAllForcesEnabled));
                });
            }
        }

        // ===================== t_ed5f8a7b AUTO-UPDATE =====================
        // One-click self-update from GitHub Releases, surfaced in the Diagnostics tab
        // ("Update Available" button next to VERSION/BUILD). The checker
        // (UpdateSource) polls the latest release and compares against the running
        // version (BUILD.txt `version=` line via BuildIdentity); the installer
        // downloads, SHA-256 verifies, extracts to a NEW edmoza-live-<TS> dir, and —
        // per the standing config policy (UpdatePolicy.PreserveConfigOnUpdate, TRUE) —
        // carries the operator's config into the new build (schema migration happens at
        // load). The engine-running guard refuses an install while the engine is live,
        // mirroring the Test-button refuse guard (t_03a1dd52 / t_6764c9f2).
        private readonly UpdateSource _updateSource;
        private readonly Func<string?> _runningVersionProvider;
        private readonly Action<string>? _launchOverride;   // test seam (captures the new exe path)
        private readonly Action? _exitAppOverride;          // test seam (avoids Environment.Exit in CI)
        private readonly Func<UpdateInstallOptions> _installOptionsFactory;

        // ---- Update state, change-notified (marshaled via Ui) ----
        private bool _updateChecking;
        public bool UpdateChecking { get => _updateChecking; private set { _updateChecking = value; Ui(() => { OnPropertyChanged(nameof(UpdateChecking)); OnPropertyChanged(nameof(UpdateInstallEnabled)); OnPropertyChanged(nameof(UpdateCheckEnabled)); }); } }

        private bool _updating;
        public bool Updating { get => _updating; private set { _updating = value; Ui(() => { OnPropertyChanged(nameof(Updating)); OnPropertyChanged(nameof(UpdateInstallEnabled)); OnPropertyChanged(nameof(UpdateCheckEnabled)); OnPropertyChanged(nameof(UpdateProgressVisible)); }); } }

        private bool _updateAvailable;
        public bool UpdateAvailable { get => _updateAvailable; private set { _updateAvailable = value; Ui(() => { OnPropertyChanged(nameof(UpdateAvailable)); OnPropertyChanged(nameof(UpdateInstallEnabled)); }); } }

        private string _updateStatusText = "not checked";
        public string UpdateStatusText { get => _updateStatusText; private set { _updateStatusText = value; Ui(() => OnPropertyChanged(nameof(UpdateStatusText))); } }

        private double _updateProgressPercent = 0;
        public double UpdateProgressPercent { get => _updateProgressPercent; private set { _updateProgressPercent = value; Ui(() => OnPropertyChanged(nameof(UpdateProgressPercent))); } }

        private string _updateProgressText = "";
        public string UpdateProgressText { get => _updateProgressText; private set { _updateProgressText = value; Ui(() => OnPropertyChanged(nameof(UpdateProgressText))); } }

        private bool _updateReadyToRestart;
        public bool UpdateReadyToRestart { get => _updateReadyToRestart; private set { _updateReadyToRestart = value; Ui(() => { OnPropertyChanged(nameof(UpdateReadyToRestart)); OnPropertyChanged(nameof(UpdateInstallEnabled)); }); } }

        public bool UpdateInstallEnabled => UpdateAvailable && !UpdateChecking && !Updating && !UpdateReadyToRestart;
        public bool UpdateCheckEnabled => !UpdateChecking && !Updating && !UpdateReadyToRestart;
        public bool UpdateProgressVisible => _updating;

        /// <summary>Set the write-path live state and notify (private setter helper).</summary>
        private void SetFfbWritePathState(bool active) => FfbWritePathActive = active;

        public ConfigureViewModel ConfigureViewModel { get; }
        public DiagnosticsViewModel DiagnosticsViewModel { get; } = new();

        // ---- t_19d96e04: BUILD IDENTITY passthroughs -------------------------
        // Loaded once at construction (before the Diagnostics view binds) from the
        // SHIPPED package's BUILD.txt + MOZA_SDK.dll relative to the exe dir, so the
        // panel reflects exactly what deployed — not a hardcoded version constant.
        // Get-only getters re-read the DiagnosticsViewModel's LoadBuildIdentity result.
        public bool HasBuildIdentity { get => DiagnosticsViewModel.HasBuildIdentity; }
        public string BuildVersionReadout { get => DiagnosticsViewModel.BuildVersionReadout; }
        public string BuildIdReadout { get => DiagnosticsViewModel.BuildIdReadout; }
        public string BuildDateReadout { get => DiagnosticsViewModel.BuildDateReadout; }
        public string MozaSdkVersionReadout { get => DiagnosticsViewModel.MozaSdkVersionReadout; }

        /// <summary>What the Live Log pane renders (links to the Diagnostics tab).</summary>
        public ObservableCollection<string> LogEntries { get; } = new();

        /// <summary>DIAG live-log visibility: every displayed line is tracked with
        /// its kind so a filter toggle can re-render without losing UI messages.</summary>
        private readonly List<LogLineDisplay> _logLines = new();

        /// <summary>Convenience passthrough to the SDD-8 schema owned by the Configure view model.</summary>
        public Config Config => ConfigureViewModel.Config;

        // ---- UX: "applied (live)" vs "persisted (saved)" --------------------
        // Edits flow straight into the shared Config (the live state) and, when
        // the engine is running, are pushed to it by a debounced reconciliation
        // (PollConfigChanges) — with NO save required. Save is persistence only.
        // The always-visible banner + dirty indicator distinguish what the engine
        // is using live from what has actually been written to disk.
        private string _appliedJson = "";   // canonical JSON of the config last applied to the engine

        public bool IsDirty => ConfigureViewModel.IsDirty;
        public bool IsClean => ConfigureViewModel.IsClean;
        public bool HasLoadedFromFile => ConfigureViewModel.HasLoadedFromFile;
        public string LoadedConfigName => ConfigureViewModel.LoadedConfigName;

        // ---- Multi-config "profiles" (t_40ff8d10) passthroughs ---------------
        /// <summary>Sorted names of the saved profiles (for the profile dropdown).</summary>
        public System.Collections.ObjectModel.ObservableCollection<string> ProfileNames => ConfigureViewModel.ProfileNames;

        /// <summary>Name of the profile currently in use, or "" when none.</summary>
        public string ActiveProfileName => ConfigureViewModel.ActiveProfileName;

        /// <summary>True when the engine is running on the current in-memory config
        /// (any pending edit has already been applied live).</summary>
        public bool IsLiveApplied => IsRunning && !NeedsLiveApply;

        /// <summary>True when the current in-memory config differs from the last
        /// config pushed to the engine (an edit is pending a live-apply).</summary>
        public bool NeedsLiveApply
        {
            get
            {
                if (_appliedJson == "") return false;    // nothing applied yet
                return JsonString() != _appliedJson;
            }
        }

        /// <summary>Human live-apply readout for the banner: distinguishes the
        /// in-memory/live state from the persisted/saved state.</summary>
        public string LiveApplyState
        {
            get
            {
                if (!IsRunning) return "engine stopped — will apply on start";
                return NeedsLiveApply ? "applying live…" : "applied to engine (live)";
            }
        }

        /// <summary>One always-visible banner line for the Configure view: what is
        /// loaded/active, whether it is saved, and whether it is live on the engine.</summary>
        public string BannerSummary
        {
            get
            {
                var state = IsDirty ? "unsaved changes" : "saved";
                return $"Config: {LoadedConfigName} · {state} · {LiveApplyState}";
            }
        }

        private string JsonString() => ConfigureViewModel.JsonString(Config);

        // --- Diagnostics passthrough so the Diagnostics tab binds to a single DataContext ---
        public string StatusText { get => DiagnosticsViewModel.StatusText; }
        public string StatusDetails { get => DiagnosticsViewModel.StatusDetails; }
        public string DeviceState { get => DiagnosticsViewModel.DeviceState; }
        public string MozaCockpitStatus { get => DiagnosticsViewModel.MozaCockpitStatus; }
        public string EngineState { get => DiagnosticsViewModel.EngineState; }
        public string EngineDiagnostics { get => DiagnosticsViewModel.EngineDiagnostics; }
        public string LastUpdateTime { get => DiagnosticsViewModel.LastUpdateTime; }
        public string MemoryStatus { get => DiagnosticsViewModel.MemoryStatus; }
        // M3-MEM break-out: route the memory path's own readout out of System Status.
        public string MemoryStateRung { get => DiagnosticsViewModel.MemoryStateRung; }
        public string MemorySource { get => DiagnosticsViewModel.MemorySource; }
        public int MemorySignals { get => DiagnosticsViewModel.MemorySignals; }
        public bool MemoryEnabled { get => DiagnosticsViewModel.MemoryEnabled; }
        public string MemoryDetail { get => DiagnosticsViewModel.MemoryDetail; }
        // t_e1df8409: the LOCKED-STRUCT live readout surfaced by the Diagnostics pane when a
        // specific mem address is set (the tracker's winner) — live per-tick candidate table
        // + journal game-state, gated on HasLockedCandidates.
        public bool HasLockedCandidates { get => DiagnosticsViewModel.HasLockedCandidates; }
        public string LockedCandidateReadout { get => DiagnosticsViewModel.LockedCandidateReadout; }
        public string LockedGameState { get => DiagnosticsViewModel.LockedGameState; }
        // t_6c6bb70a: the ALWAYS-ON "Live Values" panel — current values the engine reads
        // (Yaw/Pitch/Roll, Surge/Sway/Heave, Speed), fed from the constant-monitor bridge.
        public bool HasLiveValues { get => DiagnosticsViewModel.HasLiveValues; }
        public string LiveValuesReadout { get => DiagnosticsViewModel.LiveValuesReadout; }
        // t_5122906f: the SHIP/SRV MODE indicator (which vehicle the live reader is
        // bound to), shown right after the Live Values panel.
        public string VehicleModeReadout { get => DiagnosticsViewModel.VehicleModeReadout; }
        // UX pass (t_26013d57): headline live data surfaced prominently on Diagnostics.
        public int EngineSignals { get => DiagnosticsViewModel.EngineSignals; }
        public string LatencyReadout { get => DiagnosticsViewModel.LatencyReadout; }
        // W18 (t_4e2c3eaa): the STOP ALL FORCES control's state + the runtime's own press record.
        // R2 §R2.5 wants a panic control that works on demand — including the stranded-force case
        // where weapons are disabled or the cue map failed to load. Enablement is therefore the
        // FFB WRITE PATH, not the weapons runtime; honesty about whether the control actually
        // reached the base is carried by the runtime's "sent / NOT sent" report.
        public bool StopAllForcesEnabled => _writeAdapter is not null;
        public string StopAllReadoutText => DiagnosticsViewModel.StopAllReadoutText;

        // ---- t_9f673a05: WEAPONS diagnostics passthroughs ----------------------------
        // The Diagnostics view is hosted with `DataContext = this` (MainViewModel), NOT with a
        // DiagnosticsViewModel — so every bound property must be forwarded here or the binding
        // resolves to nothing and the block renders BLANK. It forwarded the 26 readouts above but
        // none of the weapons readouts, which is exactly why the shipped block came up empty.
        // These are get-only (single source: DiagnosticsViewModel.ApplyWeapons) and every one of
        // them is re-raised in RaiseDiagnosticsChanged so the panel updates on the refresh tick.
        public string WeaponsRuntimeNote { get => DiagnosticsViewModel.WeaponsRuntimeNote; }
        public string TapStateText { get => DiagnosticsViewModel.TapStateText; }
        public string TapStateBadge { get => DiagnosticsViewModel.TapStateBadge; }
        public string TapStateDetail { get => DiagnosticsViewModel.TapStateDetail; }
        public string TapStateAction { get => DiagnosticsViewModel.TapStateAction; }
        public string TapStateAgeText { get => DiagnosticsViewModel.TapStateAgeText; }
        public string TapStateHeartbeatText { get => DiagnosticsViewModel.TapStateHeartbeatText; }
        public string TapStateEvidence { get => DiagnosticsViewModel.TapStateEvidence; }
        public bool TapStateHealthy { get => DiagnosticsViewModel.TapStateHealthy; }
        public bool TapStateWarning { get => DiagnosticsViewModel.TapStateWarning; }
        public bool TapStateError { get => DiagnosticsViewModel.TapStateError; }
        public bool TapStateUnknown { get => DiagnosticsViewModel.TapStateUnknown; }
        public string CueMapVersionText { get => DiagnosticsViewModel.CueMapVersionText; }
        public string GameBuildText { get => DiagnosticsViewModel.GameBuildText; }
        public string CueMapVerdictText { get => DiagnosticsViewModel.CueMapVerdictText; }
        public string CueMapDetail { get => DiagnosticsViewModel.CueMapDetail; }
        public bool CueMapMismatch { get => DiagnosticsViewModel.CueMapMismatch; }
        public bool CueMapIncomparable { get => DiagnosticsViewModel.CueMapIncomparable; }
        public string JournalFitVerdictText { get => DiagnosticsViewModel.JournalFitVerdictText; }
        public string JournalFitDetail { get => DiagnosticsViewModel.JournalFitDetail; }
        public bool JournalFitHealthy { get => DiagnosticsViewModel.JournalFitHealthy; }

        // ---- Live-log visibility (DIAG): filter toggle + line tracking ---------
        public enum LogFilterMode
        {
            All,         // causes (action candidates) + fires (signals) + lifecycle
            EventsOnly,  // causes only — the "signals you can set actions to"
            FiresOnly    // fired signals only (the pre-DIAG default)
        }

        private LogFilterMode _logFilter = LogFilterMode.All;
        public LogFilterMode LogFilter => _logFilter;

        /// <summary>Filter labels shown by the Live Log ComboBox, index-aligned with LogFilterIndex.</summary>
        public string[] LogFilterOptions { get; } = new[] { "All", "Events only", "Fires only" };

        /// <summary>ComboBox-friendly selection (0=All, 1=Events only, 2=Fires only).</summary>
        public int LogFilterIndex
        {
            get
            {
                switch (_logFilter)
                {
                    case LogFilterMode.EventsOnly: return 1;
                    case LogFilterMode.FiresOnly:  return 2;
                    default:                       return 0;
                }
            }
            set
            {
                switch (value)
                {
                    case 1:  SetLogFilter(LogFilterMode.EventsOnly); break;
                    case 2:  SetLogFilter(LogFilterMode.FiresOnly);  break;
                    default: SetLogFilter(LogFilterMode.All);        break;
                }
            }
        }

        private void SetLogFilter(LogFilterMode mode)
        {
            if (mode == _logFilter) return;
            _logFilter = mode;
            ReRenderLog();
            OnPropertyChanged(nameof(LogFilterIndex));
        }

        // ---- Live-log tailing (auto-scroll-to-end) ---------------------
        // A live log is useless if it stays pinned at the TOP while new events
        // sit out of view. FollowLiveLog is the user-facing "Follow" toggle and
        // defaults ON so a streaming feed tails out of the box. LogTailRevision
        // is the "content just changed" signal: it is bumped (and change-notified)
        // on every append to the RENDERED log, and the Diagnostics view reacts by
        // pinning the ScrollViewer to the bottom while following (and only while
        // the user is parked at the bottom — manual scroll-up reads history
        // without being yanked down).

        private bool _followLiveLog = true;

        /// <summary>True while the Live Log should auto-scroll to the newest line.
        /// Defaults ON so a live/streaming feed tails without any user action.</summary>
        public bool FollowLiveLog
        {
            get => _followLiveLog;
            set
            {
                if (_followLiveLog == value) return;
                _followLiveLog = value;
                OnPropertyChanged(nameof(FollowLiveLog));
            }
        }

        /// <summary>Monotonic revision counter for the rendered Live Log. Bumped
        /// (and notified) on every line appended to the visible list — the signal
        /// the Diagnostics view polls to decide "new content arrived, pin to end".</summary>
        private int _logTailRevision;
        public int LogTailRevision => _logTailRevision;

        private void AppendRenderedLine(string text)
        {
            LogEntries.Add(text);
            _logTailRevision++;
            OnPropertyChanged(nameof(LogTailRevision));
        }

        /// <summary>Push a non-record UI line (operational message) into the log;
        /// always visible regardless of the current filter and preserved across toggles.</summary>
        public void EmitLogLine(string text) => EmitLogLine(text, "ui");

        private void EmitLogLine(string text, string kind)
        {
            // Marshal the collection mutations to the UI thread (t_be6c148d,
            // crash-proofing): the recovery supervisor (background timer) and the
            // emit-thread ErrorHandler both append here. Mutating an
            // ObservableCollection that the UI is enumerating from a background
            // thread is an access-race that crashes the app — the rig crash. With
            // the production seam this runs on the UI thread; headless tests (null
            // seam) run it inline on the calling thread.
            Ui(() =>
            {
                _logLines.Add(new LogLineDisplay(text, kind));
                if (ShouldShowLine(kind, _logFilter))
                    AppendRenderedLine(text);
            });
        }

        /// <summary>Empty the live log (display + tracking) and leave a marker line.</summary>
        public void ClearLog()
        {
            _logLines.Clear();
            LogEntries.Clear();
            EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Logs cleared");
        }

        private static bool ShouldShowLine(string kind, LogFilterMode mode)
        {
            if (kind == "ui") return true;
            if (mode == LogFilterMode.All) return true;
            if (mode == LogFilterMode.EventsOnly) return kind == "cause";
            if (mode == LogFilterMode.FiresOnly) return kind == "signal";
            return true;
        }

        private void ReRenderLog()
        {
            LogEntries.Clear();
            foreach (var line in _logLines)
                if (ShouldShowLine(line.Kind, _logFilter))
                    LogEntries.Add(line.Text);
            // A re-render changes the rendered list (clear + re-add), so it is a
            // visible model change too — advance the tail revision so the view
            // re-pins to the bottom after a filter toggle.
            _logTailRevision++;
            OnPropertyChanged(nameof(LogTailRevision));
        }

        private ConfigureView? _configureView;
        public ConfigureView ConfigureView => _configureView ??= new ConfigureView { DataContext = ConfigureViewModel };

        // t_5663d1d8: the Voices & FFB tab hosts the voice + FFB config sections that were
        // moved out of the Configure tab. It shares the SAME ConfigureViewModel as its
        // DataContext, so every TwoWay binding (Master Gain, MOZA ED Events, Thrust Vectors,
        // Configured Actions/voices/flags/events) reads and writes the one shared Config.
        private VoicesFfbView? _voicesFfbView;
        public VoicesFfbView VoicesFfbView => _voicesFfbView ??= new VoicesFfbView { DataContext = ConfigureViewModel };

        private DiagnosticsView? _diagnosticsView;
        public DiagnosticsView DiagnosticsView => _diagnosticsView ??= new DiagnosticsView { DataContext = this };

        // W15 (t_e07ce1c5): the Weapons panel. Backed by a dedicated WeaponsViewModel that
        // reads the LIVE WeaponsRuntime snapshot + the shared Config on every refresh tick.
        private WeaponsViewModel? _weaponsViewModel;
        public WeaponsViewModel Weapons => _weaponsViewModel ??= new WeaponsViewModel(
            () => LiveWeaponsRuntime,
            () => Config,
            () => IsRunning,
            EmitLogLine);

        private WeaponsView? _weaponsView;
        public WeaponsView WeaponsView => _weaponsView ??= new WeaponsView { DataContext = Weapons };

        /// <summary>Refresh the Weapons panel from live sources. Safe to call every tick.</summary>
        public void RefreshWeapons() => Weapons.Refresh();

        public MainViewModel(HarnessHost? harness = null, NativeMoza? writeNative = null,
            TimeSpan? writeRecoveryInterval = null, Action<Action>? uiDispatch = null,
            string? profilesDir = null, TimeSpan? autoConnectInterval = null,
            Func<bool>? edProcessDetector = null, Func<bool>? mozaCockpitDetector = null,
            // t_97efa630: optional flight-session adapter-trace path seam (null =
            // the real %LOCALAPPDATA% file). Lets a headless test assert the
            // config-driven success-trace toggle without touching the operator's log.
            string? adapterTracePath = null,
            // t_ed5f8a7b auto-update seams (all optional so existing ctor callsites/tests
            // are untouched): a checker (default = real GitHub feed + Credential Manager
            // token store), the running-version source (default = the Diagnostics build
            // identity's explicit version), a launcher + exit override for CI (a test
            // injects these so InstallUpdate never launches/exits under the test host).
            UpdateSource? updateSource = null, Func<string?>? runningVersionProvider = null,
            Action<string>? launchOverride = null, Action? exitAppOverride = null,
            Func<UpdateInstallOptions>? installOptionsFactory = null)
        {
            // Composition root: the shipped app wires the LIVE process-memory attach
            // provider (reads the game's real memory) rather than NoMemoryView, so a
            // running game with the memory kill-switch on yields real FFB motion.
            _harness = harness ?? new HarnessHost(viewProvider: ProcessMemoryViewProvider.Instance());
            // Write-path native seam: production passes null (bind the real MOZA SDK);
            // tests inject a fake underlying NativeMoza to drive the write path headless.
            _writeNative = writeNative;
            _adapterTracePath = adapterTracePath;
            // Recovery supervisor cadence: null (tests/default) = never arm the timer;
            // production passes a real cadence so a transiently-unavailable base recovers.
            _writeRecoveryInterval = writeRecoveryInterval;
            // v3.5 AUTO-CONNECT supervisor cadence: null (tests/default) = never arm the
            // auto-connect timer; production passes a real ~2.5s cadence so the GUI keeps
            // polling for a just-launched Elite Dangerous and auto-starts the engine once
            // both the process and a live journal are present. Tests drive AutoConnectTick()
            // directly for determinism.
            _autoConnectInterval = autoConnectInterval;
            // v3.5 ED-process detection seam: null (production) = the real OS process
            // enumeration (the same name->pid resolution the live memory path uses); tests
            // inject a predicate so the whole auto-connect flow is drivable headless.
            _edProcessDetector = edProcessDetector;
            // t_03a1dd52 MOZA Cockpit presence probe: null (production) = the real OS
            // process enumeration; tests inject a predicate so the gate is drivable headless
            // (a headless runner does not have MOZA Cockpit running, so fire-path tests that
            // expect the base to open inject `() => true` — the production default is real).
            _mozaCockpitDetector = mozaCockpitDetector;
            // UI-thread marshaling seam: null (tests/default) = UI mutations run on the
            // calling thread; production passes a dispatcher wrapper (see App/MainWindow)
            // so the background recovery supervisor + emit-thread ErrorHandler never touch
            // bound collections off the UI thread (the fea5737 rig crash class).
            _uiDispatch = uiDispatch;
            // t_ed5f8a7b auto-update wiring: a nil checker (tests that only construct a VM)
            // falls back to the real GitHub feed + Credential Manager token store; the
            // running-version source defaults to the build identity's explicit version
            // (empty for a develop build ⇒ update never offered, per the unknown=>no-update
            // rule). Tests inject a file:// checker, a fixed running version, and launcher/
            // exit overrides so the whole flow is drivable headless under WSL.
            _updateSource = updateSource ?? new UpdateSource();
            _runningVersionProvider = runningVersionProvider
                ?? (() => DiagnosticsViewModel.BuildIdentity.Version);
            _launchOverride = launchOverride;
            _exitAppOverride = exitAppOverride;
            _installOptionsFactory = installOptionsFactory ?? (() => new UpdateInstallOptions());
            ConfigureViewModel = new ConfigureViewModel(profilesDir);
            // The removed Weapons tab's VM is shared, not duplicated: Configure binds its enable
            // toggle to it and Voices & FFB hosts the per-weapon settings control with it.
            ConfigureViewModel.Weapons = Weapons;
            // t_19d96e04: load the running build's identity once at construction (BEFORE
            // the Diagnostics view binds) from the shipped package's BUILD.txt + MOZA_SDK.dll
            // relative to the exe dir. Never throws; a missing/malformed BUILD.txt just leaves
            // the panel reading "unknown". The shipped App mounts the Diagnostics tab with this
            // VM as DataContext, so the bindings read the resolved values on first render.
            DiagnosticsViewModel.LoadBuildIdentity(AppContext.BaseDirectory);
            // t_e03753ef V4: per-voice Test buttons + the global Test pane raise
            // VoiceTestRequested; we fire the composed voice on the rig (no ED).
            ConfigureViewModel.VoiceTestRequested += HandleVoiceTest;
            // t_84d726f1 / per-action test: a flat (non-voice) Configured-Actions /
            // Status-Flag-Trigger row's Test button raises TestEffectRequested with the
            // row's CURRENT one-shot effect; we fire that exact effect on the rig now.
            ConfigureViewModel.TestEffectRequested += HandleTestEffect;
            // t_f697b212: ConfigureViewModel surfaces status-bar messages (e.g. "Deleted
            // voice 'X'") through this seam so the operator gets visible confirmation of
            // the merge/delete the Configure screen performed.
            ConfigureViewModel.StatusMessageRequested += msg => StatusBarText = msg;
        }

        /// <summary>
        /// t_e03753ef V4 — fire a WHOLE named voice on the rig for the operator to
        /// feel, no Elite Dangerous needed. Runs on a background thread so the UI
        /// never blocks on base-open/ffb (mirrors the harness emit-thread discipline);
        /// progress lands on the status bar. Reuses <see cref="VoiceTestFirer"/> (the
        /// Sdk's shared live-test session) so the UI and the CLI voice-test command
        /// exercise the exact same engine path: PlayVoice → cadence player → AdapterSink.
        /// </summary>
        private async void HandleVoiceTest(string voiceId)
        {
            // t_6764c9f2 crash guard: while the engine holds the base, opening a
            // SECOND test session here is a concurrent writer — it can trip
            // EnsureWriteRecoveryTimer → RecoverFfbWritePath → native
            // CommandSendSync and crash the whole UI process (AccessViolation
            // c0000005 in coreclr.dll, operator 2026-10-28). Refuse visibly.
            if (RefuseTestWhileEngineRunning()) return;
            var voices = Config.Voices ?? new Dictionary<string, EdMoza.Harness.Models.Voice>(
                EdMoza.Harness.Engine.VoiceLibrary.Seed(), StringComparer.OrdinalIgnoreCase);
            string? refusal = EdMoza.Sdk.Write.NamedVoiceCommands.RefusalFor(voices, voiceId);
            if (refusal is not null)
            {
                ErrorMessage = refusal;
                StatusBarText = $"Voice test blocked: {refusal}";
                return;
            }
            // t_03a1dd52: MOZA Cockpit gate AFTER input validation so a config error
            // (an unknown/refused voice) is reported on its own merits and not shadowed
            // by the hardware probe. With Cockpit's DeviceService down no signal can
            // reach the stick, so refuse with an actionable message instead of a blind
            // base-open that degrades to "base unavailable".
            if (RefuseTestWhileMozaCockpitDown()) return;
            StatusBarText = $"Voice test: '{voiceId}' — opening base…";
            await System.Threading.Tasks.Task.Run(() =>
            {
                // The injected NativeMoza seam (tests) flows through, so the whole
                // UI voice-test path is drivable headless; production (null) binds
                // the real MOZA SDK exactly like the ffb-fire CLI.
                using var firer = new EdMoza.Sdk.Write.VoiceTestFirer(_writeNative);
                try
                {
                    firer.Open();
                    var result = firer.Fire(voices, voiceId);
                    if (!result.Played)
                    {
                        Ui(() => { ErrorMessage = result.Refusal ?? "voice refused"; StatusBarText = $"Voice test failed: {voiceId}"; });
                        return;
                    }
                    if (result.Continuous)
                        Ui(() => StatusBarText = $"Voice test: '{voiceId}' (continuous) — holding 3s, then releasing…");
                    else
                        Ui(() => StatusBarText = $"Voice test: '{voiceId}' — playing {result.TotalMs}ms…");
                    firer.WaitAndRelease(result);
                    Ui(() => StatusBarText = $"Voice test complete: '{voiceId}' released.");
                }
                catch (IOException ex)
                {
                    Ui(() => { ErrorMessage = $"Voice test failed: {ex.Message}"; StatusBarText = "Voice test failed — base unavailable."; });
                }
            });
        }

        /// <summary>
        /// t_84d726f1 / per-action test — fire a FLAT one-shot effect (a Configured-Action
        /// row or Status-Flag-Trigger row whose Type is an SDK primitive, NOT a named
        /// voice) on the rig for the operator to FEEL exactly what that row does when the
        /// event/flag fires. Mirrors the ffb-fire CLI blast path: open one base session,
        /// register+program+start the effect via <see cref="EffectTestFirer"/> (which also
        /// auto-releases the block after its hold), then tear the session down. Runs on a
        /// background thread so the UI never blocks on base-open/ffb. The injected
        /// NativeMoza seam (tests) flows through, so this whole path is drivable headless
        /// exactly like the voice test; a host that never hits a row's Test button simply
        /// never subscribes (the null-safe delegate).
        /// </summary>
        private async void HandleTestEffect(EdMoza.Harness.Models.EffectSpec spec)
        {
            // t_6764c9f2 crash guard (see HandleVoiceTest): a second base session
            // while the engine is running is a concurrent writer — refuse visibly.
            if (RefuseTestWhileEngineRunning()) return;
            if (spec is null) return;
            // t_03a1dd52: send nothing to the stick when MOZA Cockpit is down.
            if (RefuseTestWhileMozaCockpitDown()) return;
            StatusBarText = $"Effect test: '{spec.Name}' — opening base…";
            await System.Threading.Tasks.Task.Run(() =>
            {
                var adapter = _writeNative is not null ? new MozaSdkAdapter(_writeNative) : new MozaSdkAdapter();
                try
                {
                    adapter.Initialize();
                    adapter.OpenFirstFlightBase();
                    try { adapter.ReadFfbEnable(); }
                    catch (Exception ex) { EmitLogLine($"[Effect test] FfbEnable read failed (non-fatal): {ex.Message}"); }
                    adapter.ResetAndStartFfb();
                    var firer = new EdMoza.Sdk.Write.EffectTestFirer(adapter);
                    int block = firer.Fire(spec);
                    int hold = spec.DurationMs <= 0 ? 1200 : Math.Clamp(spec.DurationMs, 400, 5000);
                    Ui(() => StatusBarText = $"Effect test: '{spec.Name}' on block #{block} — playing {hold}ms…");
                    // Keep the adapter alive until the auto-release actually fires, then
                    // release + tear down so no effect block or base handle is leaked.
                    System.Threading.Thread.Sleep(hold + 300);
                    try { firer.ReleaseNow(); } catch (Exception) { }
                    try { adapter.Shutdown(); } catch (Exception) { }
                }
                catch (IOException ex)
                {
                    try { adapter.Shutdown(); } catch (Exception) { }
                    Ui(() => { ErrorMessage = $"Effect test failed: {ex.Message}"; StatusBarText = "Effect test failed — base unavailable."; });
                }
            });
        }

        /// <summary>
        /// t_6764c9f2 — shared crash guard for EVERY Test entry point that opens
        /// its own base session (per-row effect Test, per-voice Test, voice-editor
        /// Test). While the live engine holds the base, a second concurrent writer
        /// (two MozaSdkAdapter sessions sending to the same MOZA DLL) can trip
        /// EnsureWriteRecoveryTimer → RecoverFfbWritePath → native CommandSendSync
        /// and crash the whole UI process — the operator's 2026-10-28 APPCRASH
        /// c0000005 in coreclr.dll (engine RUNNING, Elite Dangerous DOWN). Refuse
        /// VISIBLY instead: same message on the status bar and the error banner — a
        /// silent no-op would look like a dead button. No adapter, no Task.Run, no
        /// base touch of any kind. Returns true when the engine is running (the
        /// caller must return immediately); false lets the standalone stopped-engine
        /// fire path proceed exactly as before (single session, proven safe).
        /// </summary>
        private bool RefuseTestWhileEngineRunning()
        {
            if (!_harness.Running) return false;
            const string message = "Test unavailable while engine is running — press Stop first";
            ErrorMessage = message;
            StatusBarText = message;
            return true;
        }

        /// <summary>
        /// t_03a1dd52 — gate every base-opening Test entry point (voice / effect /
        /// voice-editor) on MOZA Cockpit's DeviceService being up. With the service
        /// down no signal can reach the stick, and a bare base-open would just degrade
        /// to "base unavailable"; instead surface an ACTIONABLE operator message on the
        /// status bar + error banner and return immediately — no adapter, no Task.Run,
        /// no base touch (same early-return shape as <see cref="RefuseTestWhileEngineRunning"/>).
        /// Returns true when Cockpit is down (the caller must return immediately);
        /// false lets the fire path proceed exactly as before.
        /// </summary>
        private bool RefuseTestWhileMozaCockpitDown()
        {
            if (IsMozaCockpitRunning()) return false;
            const string message = "MOZA Cockpit is not running — no signal can reach the stick. Start MOZA Cockpit, then retry.";
            ErrorMessage = message;
            StatusBarText = message;
            return true;
        }

        /// <summary>Real MOZA Cockpit presence check (production default when no
        /// detector is injected): enumerates the DeviceService + Cockpit app process
        /// stems. Dead-cheap, never throws (any OS error = NOT running), and only ever
        /// called from UI/refresh paths — NEVER on the engine's emit path.</summary>
        public static bool IsMozaCockpitRunningDefault()
        {
            try
            {
                foreach (var stem in new[] { "MOZADeviceService", "MOZA Cockpit" })
                {
                    System.Diagnostics.Process[] procs = System.Diagnostics.Process.GetProcessesByName(stem);
                    try { if (procs.Length > 0) return true; }
                    finally { foreach (var p in procs) p.Dispose(); }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>t_03a1dd52 seam accessor: injected predicate wins, else the real
        /// OS process enumeration. Reflection of <see cref="_mozaCockpitDetector"/>.</summary>
        private bool IsMozaCockpitRunning()
            => _mozaCockpitDetector?.Invoke() ?? IsMozaCockpitRunningDefault();

        /// <summary>The underlying harness (exposed for wiring/tests).</summary>
        public HarnessHost Harness => _harness;

        /// <summary>True when the engine is bound to live telemetry or a replay feed.</summary>
        public bool IsRunning => _harness.Running;

        public string EngineMode => _harness.Mode;

        private string _statusBarText = "Ready";
        public string StatusBarText
        {
            get => _statusBarText;
            set
            {
                if (_statusBarText == value) return;
                _statusBarText = value;
                Ui(() => OnPropertyChanged(nameof(StatusBarText)));
            }
        }

        private string _errorMessage = "";
        public string ErrorMessage
        {
            get => _errorMessage;
            set { _errorMessage = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasError)); }
        }

        /// <summary>
        /// True when there is a non-empty error to show. Drives the window error
        /// banner's IsVisible so the red strip disappears when clean (no phantom '!').
        /// </summary>
        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

        public bool IsErrorVisible => ConfigureViewModel.IsErrorVisible;

        /// <summary>
        /// M3-UI-WIRING (Start): validate + persist the config, then start the harness
        /// engine in-process on the EXACT config the editor shows. Returns true on success.
        /// Persists to <paramref name="path"/> (defaults to the CWD <c>config.json</c> the
        /// shipped app uses; tests pass an isolated temp path to avoid racing siblings).
        /// </summary>
        public bool Start(string path = "config.json")
        {
            // t_efd0c8a1: resolve the default config path to a user-writable home so
            // Start never tries to persist into a read-only Program Files install dir.
            path = ConfigPaths.ResolveConfigFile(path);
            if (!ConfigureViewModel.Save(path))
            {
                ErrorMessage = ConfigureViewModel.ErrorMessage;
                StatusBarText = "Start blocked by invalid configuration";
                RefreshBannerState();
                return false;
            }

            // Attach the durable file sink to the harness event log (single
            // choke point: every cause + signal + lifecycle line lands in the
            // configured file). A fresh sink is rebuilt per start so the
            // editor's chosen path/level/maxBytes apply on each run.
            AttachLogSink();

            // ONE-PROCESS FFB write path: open the MOZA base and route the live
            // engine's signals to it BEFORE StartLive begins draining, so no
            // signal emitted during the initial drain escapes the write path.
            // Non-fatal: with no base attached the GUI stays a display-only
            // diagnostics tool; with a base it drives FFB — all in one process.
            // Clear the teardown guard from a prior Stop so a fresh Start may
            // arm the write path + recovery supervisor again (t_be6c148d).
            lock (_writePathLock) { _writePathClosing = false; }
            // v3.5: a manual Start is the explicit "re-enable auto-connect" signal —
            // clearing the manual-Stop latch lets the supervisor resume auto behavior
            // (it will simply read Connected from here until the user stops again).
            _userStoppedAutoConnect = false;
            AttachFfbWritePath();
            // If the base could not be opened at Start, arm the recovery supervisor
            // so a transiently-unavailable device re-attaches MID-SESSION (the
            // reported silent zero-write mode) instead of staying display-only until
            // a manual restart. No-op when the path came up live.
            EnsureWriteRecoveryTimer();

            var error = _harness.StartLive(ConfigMapper.ToRuntime(Config));
            if (error is not null)
            {
                ErrorMessage = error;
                StatusBarText = "Start failed";
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Start failed: {error}");
                ReleaseFfbWritePath();   // don't leave a half-open base
                StopWriteRecoveryTimer();
                OnPropertyChanged(nameof(IsRunning));
                RefreshBannerState();
                return false;
            }

            // W7 (t_e313bf76): the live weapon runtime rides the same engine, so it is
            // armed AFTER StartLive has seeded the engine's voices. Disabled config,
            // missing tap log, missing journal dir, unreadable cue map: all degrade to
            // a log line — never a Start failure (the runtime itself never throws).
            StartWeaponsRuntime();

            ErrorMessage = "";
            StatusBarText = FfbWritePathActive
                ? $"Engine started ({_harness.Mode})"
                : $"Engine started ({_harness.Mode}) — FFB write path OFF (display only)";
            EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Engine started ({_harness.Mode})");
            // The running engine is now on the exact in-memory config.
            _appliedJson = JsonString();
            RefreshDiagnostics();
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(EngineMode));
            RefreshBannerState();
            return true;
        }

        /// <summary>
        /// ONE-PROCESS FFB write path (operator-preferred): open the MOZA base
        /// and route the harness engine's live signals to it via a SignalRouter →
        /// AdapterSink, so the GUI process reads, maps, WRITES, and displays in
        /// one process (no separate CLI bridge). Attach happens BEFORE
        /// HarnessHost.StartLive begins draining, so every emitted signal lands
        /// on the base. NON-FATAL: with no base attached the GUI remains a
        /// display-only diagnostics tool (journal path unaffected); with a base
        /// it drives FFB. A failed write path is logged, never fatal.
        /// <param name="recovery">true when invoked by the write-path recovery
        /// supervisor (t_be6c148d), false on the initial Start. In recovery mode
        /// a failed open does NOT overwrite the Start-time status message on
        /// every cadence tick (it would thrash the status bar while the device
        /// stays absent); only a SUCCESS advances the status text.</param>
        /// </summary>
        private bool AttachFfbWritePath(bool recovery = false)
        {
            lock (_writePathLock) { return AttachFfbWritePathLocked(recovery); }
        }

        /// <summary>Body of <see cref="AttachFfbWritePath"/>; caller holds <see cref="_writePathLock"/>.</summary>
        private bool AttachFfbWritePathLocked(bool recovery)
        {
            if (_writePathClosing) return false;   // teardown in progress — never re-attach
            ReleaseFfbWritePath();
            MozaSdkAdapter adapter;
            try
            {
                adapter = _writeNative is not null ? new MozaSdkAdapter(_writeNative) : new MozaSdkAdapter();
                adapter.Initialize();
                adapter.OpenFirstFlightBase();
            }
            catch (Exception ex)
            {
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] FFB: no MOZA base — write path off (display only): {ex.Message}");
                // Surface the degraded write path visibly (not just the live log):
                // a silently-dead FFB path is exactly the regression we are guarding
                // against, so the operator sees the state on the status bar.
                if (!recovery)
                    StatusBarText = IsMozaCockpitRunning()
                        ? "Engine start: NO MOZA base — FFB write path OFF (display only)"
                        : "Engine start: MOZA Cockpit not running — FFB write path OFF. Start MOZA Cockpit then Start again.";
                SetFfbWritePathState(false);
                return false;
            }

            try
            {
                // FfbEnable(312) read is a known non-fatal SDK-internal timeout;
                // log it but keep the write path live, exactly like the CLI.
                try { adapter.ReadFfbEnable(); }
                catch (Exception ex) { EmitLogLine($"[{DateTime.Now:HH:mm:ss}] FFB: FfbEnable read failed (non-fatal): {ex.Message}"); }

                adapter.ResetAndStartFfb();
            }
            catch (Exception ex)
            {
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] FFB: base open but reset failed — write path off (display only): {ex.Message}");
                if (!recovery)
                    StatusBarText = "Engine start: base open but reset FAILED — FFB write path OFF (display only)";
                SetFfbWritePathState(false);
                try { adapter.Shutdown(); } catch (Exception) { }
                return false;
            }

            _writeAdapter = adapter;
            // t_97efa630: the flight-session AdapterSink's success-trace gate comes
            // straight from the Configure Logging setting (logging.traceAdapterSuccesses).
            // Default false keeps adapter-trace.log quiet (only "-> FAIL" writes); the
            // operator opts in for an audited session via the Configure UI checkbox.
            // FAIL lines remain unconditional in AdapterSink regardless of this flag.
            var router = new SignalRouter(_harness.Engine,
                new AdapterSink(adapter, traceSuccesses: Config.Logging.TraceAdapterSuccesses, adapterTracePath: _adapterTracePath));
            router.Attach();       // subscribe BEFORE StartLive drains
            _writeRouter = router;
            // Surface any FFB send failure (AdapterSink rethrows → EffectEngine
            // catches → ErrorHandler) into the visible GUI log + durable bridge.log
            // AND flip the visible write-path state OFF so FfbWritePathActive
            // reflects SEND-success, not just attach-success (t_be6c148d). A stale
            // handle that neither the adapter self-heal nor the retry loop cleared
            // means the base is not receiving forces — the seam must say so. The
            // recovery timer is also re-armed so a dead write path re-attaches.
            _harness.Engine.ErrorHandler = (ex, sig) =>
            {
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] FFB-WRITE-FAIL on {sig.Operation} '{sig.EffectName}' block#{sig.EffectBlock}: {ex.Message}");
                StatusBarText = $"FFB write failed — write path down ({ex.Message})";
                SetFfbWritePathState(false);
                EnsureWriteRecoveryTimer();
            };
            SetFfbWritePathState(true);
            if (recovery)
            {
                StatusBarText = "FFB write path RECOVERED (base open) — device writes resumed";
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] FFB: write path RECOVERED (base open) — device writes resumed");
            }
            else
            {
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] FFB: write path live (MOZA base open) — one process reads+maps+writes+displays");
            }
            StopWriteRecoveryTimer();   // recovered: nothing left to watch
            return true;
        }

        /// <summary>
        /// WRITE-PATH RECOVERY SUPERVISOR tick (t_be6c148d): while the engine is
        /// running but the write path is OFF — because the base was not enumerated
        /// during the ~5s Start window, an unrecovered send failure flipped it off,
        /// or a prior release tore it down — re-attempt the base-open + router
        /// re-attach. When the device/MOZA service becomes available MID-SESSION the
        /// path re-lives and device writes resume WITHOUT a restart. No-op when the
        /// path is already live. Driven by a slow background timer in production and
        /// called directly by tests for determinism. Never throws.
        /// </summary>
        public void RecoverFfbWritePath()
        {
            lock (_writePathLock)
            {
                if (!IsRunning || FfbWritePathActive || _writeRecovering || _writePathClosing) return;
                _writeRecovering = true;
                try { AttachFfbWritePath(recovery: true); }
                catch (Exception ex) { EmitLogLine($"[{DateTime.Now:HH:mm:ss}] FFB: recovery attempt failed: {ex.Message}"); }
                finally { _writeRecovering = false; }
            }
        }

        private void EnsureWriteRecoveryTimer()
        {
            // Null/zero interval (test/headless default) = recovery never armed; a
            // system under test drives RecoverFfbWritePath() directly instead.
            lock (_writePathLock)
            {
                if (_writeRecoveryInterval is not TimeSpan iv) return;
                if (iv <= TimeSpan.Zero) return;
                // _writePathClosing: a marshaled ErrorHandler re-arm that lands after
                // Stop() must NOT resurrect a timer on a stopped engine.
                if (_writePathClosing || FfbWritePathActive || _writeRecoveryTimer is not null) return;
                _writeRecoveryTimer = new System.Threading.Timer(
                    _ => RecoverFfbWritePath(), null, iv, iv);
            }
        }

        private void StopWriteRecoveryTimer()
        {
            lock (_writePathLock)
            {
                var timer = _writeRecoveryTimer;
                _writeRecoveryTimer = null;
                timer?.Dispose();
            }
        }

        // ------------------------------------------------------------------ v3.5 auto-connect

        /// <summary>
        /// v3.5 ED AUTO-CONNECT supervisor tick. Polls "is Elite Dangerous running
        /// AND is a live journal present?" at the configured cadence and, once both
        /// are true, auto-starts the engine — the exact Start() a manual click would
        /// do (attach FFB write path + live harness). Until ED is detected the state
        /// stays Disconnected (RED, 'not connected — waiting for Elite Dangerous').
        /// Never throws (crash-proof, mirrors <see cref="RecoverFfbWritePath"/>:
        /// a handler failure must not escape the timer callback).
        ///
        /// Deterministic + idempotent:
        ///  * a tick on a Connected engine is a no-op (never re-Starts);
        ///  * a tick while an auto-start is already in flight (<see cref="_autoConnecting"/>)
        ///    is a no-op (no double start);
        ///  * a manual Stop latches <see cref="_userStoppedAutoConnect"/>: subsequent
        ///    ticks keep polling detection for the status readout but NEVER auto-start
        ///    until the user clicks Start again (which clears the latch) or relaunches.
        ///
        /// Connected state is single-sourced from REAL engine state
        /// (<see cref="IsRunning"/> &amp;&amp; <see cref="FfbWritePathActive"/>), never a
        /// separate bool. Written for headless tests (drive it directly) and the
        /// production background timer alike.
        /// </summary>
        public void AutoConnectTick()
        {
            try
            {
                // Single-source-verity connected state derived from the real engine.
                bool engineConnected = IsRunning && FfbWritePathActive;
                if (engineConnected)
                {
                    ConnectionState = ConnectionState.Connected;
                    ConnectionStatusText = "connected — engine started";
                    return;   // idempotent: already connected, never re-start
                }

                bool edRunning = _edProcessDetector?.Invoke()
                    ?? EdDetector.IsEliteDangerousRunning();
                bool journalLive = EdDetector.LiveJournalPresent(Config.TelemetryDir);

                // Manual Stop latch: keep polling for the readout, never auto-start.
                // The user deliberately stopped; the supervisor must not fight them.
                if (_userStoppedAutoConnect)
                {
                    ConnectionState = ConnectionState.Disconnected;
                    ConnectionStatusText = edRunning && journalLive
                        ? "stopped — auto-connect latched off (click Start to re-enable)"
                        : "stopped — waiting for Elite Dangerous (start manually to reconnect)";
                    return;
                }

                if (edRunning && journalLive)
                {
                    if (IsRunning)
                    {
                        // Engine up but FFB write path not live yet — the write-path
                        // recovery supervisor owns re-attach; do NOT re-Start the engine.
                        ConnectionState = ConnectionState.Detecting;
                        ConnectionStatusText = "engine started — FFB write path pending…";
                        return;
                    }
                    ConnectionState = ConnectionState.Detecting;
                    ConnectionStatusText = "Elite Dangerous detected — starting engine…";
                    if (_autoConnecting) return;   // already trying — no double start
                    _autoConnecting = true;
                    try { Start(); }
                    finally { _autoConnecting = false; }
                }
                else
                {
                    ConnectionState = ConnectionState.Disconnected;
                    if (edRunning)
                    {
                        ConnectionStatusText = "Elite Dangerous running — waiting for journal (telemetry not found)";
                    }
                    else if (!IsMozaCockpitRunning())
                    {
                        // t_03a1dd52: ED not detected AND MOZA Cockpit down — no signal
                        // can reach the stick either way, so tell the operator the
                        // actionable root cause instead of a generic ED-wait message.
                        ConnectionStatusText = "not connected — MOZA Cockpit not running; start it then press Start";
                    }
                    else
                    {
                        ConnectionStatusText = "not connected — waiting for Elite Dangerous";
                    }
                }
            }
            catch (Exception)
            {
                // Never let a detection/start failure escape the timer callback.
            }
        }

        private void EnsureAutoConnectTimer()
        {
            // Null/zero interval (test/headless default) = auto-connect never armed; a
            // system under test drives AutoConnectTick() directly instead.
            lock (_writePathLock)
            {
                if (_autoConnectInterval is not TimeSpan iv) return;
                if (iv <= TimeSpan.Zero) return;
                // A manual Stop does NOT disarm the timer (the supervisor must keep
                // polling for the status readout), so no _userStoppedAutoConnect guard
                // here — the latch lives inside AutoConnectTick, never restarting.
                if (_autoConnectTimer is not null) return;
                _autoConnectTimer = new System.Threading.Timer(
                    _ => AutoConnectTick(), null, iv, iv);
            }
        }

        // ===================== t_ed5f8a7b AUTO-UPDATE methods =====================
        /// <summary>
        /// Poll the update feed and refresh the panel state. Synchronous (the headless
        /// test seam drives it directly); the UI entry point runs it on a worker thread.
        /// An unknown/unparseable running version, an unreachable/private-without-token
        /// feed, or a release with no checksum all result in NO update offered (never a
        /// forced install). Never throws.
        /// </summary>
        public UpdateCheckResult RunUpdateCheck()
        {
            try
            {
                UpdateChecking = true;
                UpdateProgressText = "";
                UpdateReadyToRestart = false;
                UpdateStatusText = "Checking for updates...";
                var result = _updateSource.Check(_runningVersionProvider());
                UpdateAvailable = result.UpdateAvailable && !string.IsNullOrEmpty(result.ResolvedSha256) && result.Manifest is not null;
                UpdateStatusText = result.UpdateAvailable
                    ? $"Update v{result.LatestVersion} available"
                    : (result.Error is not null ? result.Status : result.Status);
                if (!string.IsNullOrEmpty(result.Error))
                    EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Update check: {result.Error}");
                return result;
            }
            catch (Exception ex)
            {
                UpdateAvailable = false;
                UpdateStatusText = "update check failed";
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Update check failed: {ex.Message}");
                return UpdateCheckResult.CheckFailed(ex.Message, _runningVersionProvider() ?? "");
            }
            finally
            {
                UpdateChecking = false;
            }
        }

        /// <summary>Async check for the UI thread (the real button handler always works this way).</summary>
        public async System.Threading.Tasks.Task<UpdateCheckResult> RunUpdateCheckAsync()
            => await System.Threading.Tasks.Task.Run(RunUpdateCheck);

        /// <summary>
        /// Install the newest release already chosen by <see cref="UpdateAvailable"/>.
        /// Downloads → SHA-256 verifies → extracts to a fresh edmoza-live-&lt;TS&gt; dir →
        /// (per UpdatePolicy.PreserveConfigOnUpdate) carries the running config → returns
        /// the new exe path. Refuses while the engine is running (mirrors the
        /// Test-button guard). When <paramref name="launchNewBuild"/> is true and the
        /// install succeeded, launches the new gui exe and (production only) exits the
        /// current process. Tests pass false / inject overrides so the test host is never
        /// launched-at or exited-from.
        /// </summary>
        public UpdateInstallResult RunUpdateInstall(bool launchNewBuild = false)
        {
            if (Updating) return new UpdateInstallResult { Outcome = InstallOutcome.EngineRunning, Message = "install already in progress" };
            var check = _updateSource.LastResult;
            if (check is null || !check.UpdateAvailable || check.Manifest is null)
                return new UpdateInstallResult { Outcome = InstallOutcome.DownloadFailed, Message = "no update selected" };

            var installer = new UpdateInstaller(
                new ReleaseFeedReader(),
                () => _harness.Running,
                options: _installOptionsFactory(),
                progress: (fraction, stage) => { UpdateProgressPercent = fraction; UpdateProgressText = stage; });

            Updating = true;
            UpdateProgressPercent = 0;
            UpdateProgressText = "starting install";
            UpdateStatusText = $"Installing v{check.LatestVersion}...";
            try
            {
                var result = installer.Install(check.Manifest, check.ResolvedSha256);
                switch (result.Outcome)
                {
                    case InstallOutcome.EngineRunning:
                        ErrorMessage = result.Message;
                        UpdateStatusText = result.Message;
                        EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Update blocked: {result.Message}");
                        break;
                    case InstallOutcome.VerifyFailed:
                        ErrorMessage = result.Message;
                        UpdateAvailable = false;
                        UpdateStatusText = result.Message;
                        EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Update verify failed: {result.Message}");
                        break;
                    case InstallOutcome.DownloadFailed:
                    case InstallOutcome.ExtractionFailed:
                        ErrorMessage = result.Message;
                        UpdateAvailable = false;
                        UpdateStatusText = $"Update failed: {result.Message}";
                        EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Update failed: {result.Message}");
                        break;
                    case InstallOutcome.Installed:
                        UpdateReadyToRestart = true;
                        UpdateStatusText = "Installed — ready to restart";
                        EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Update installed to {result.InstallDir}");
                        if (launchNewBuild && result.LaunchExePath is not null)
                            LaunchNewBuild(result.LaunchExePath);
                        break;
                }
                return result;
            }
            finally
            {
                Updating = false;
            }
        }

        /// <summary>Async install for the UI thread (all IO off the UI thread).</summary>
        public async System.Threading.Tasks.Task<UpdateInstallResult> RunUpdateInstallAsync(bool launchNewBuild = false)
            => await System.Threading.Tasks.Task.Run(() => RunUpdateInstall(launchNewBuild));

        /// <summary>
        /// Launch the newly-installed gui exe and exit the current process. Production
        /// does the real thing (Process.Start + Environment.Exit); a test injects
        /// <paramref name="launchOverride"/>/<paramref name="exitOverride"/> via the ctor
        /// so the test host is never launched-at or killed.
        /// </summary>
        private void LaunchNewBuild(string exePath)
        {
            if (_launchOverride is not null) { _launchOverride(exePath); return; }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Installed, but could not launch the new build: {ex.Message}";
                UpdateStatusText = $"Installed — launch failed ({ex.Message})";
                return;
            }
            if (_exitAppOverride is not null) { _exitAppOverride(); return; }
            Environment.Exit(0);
        }

        /// <summary>Release the one-process FFB write path (base + router).</summary>
        private void ReleaseFfbWritePath()
        {
            lock (_writePathLock)
            {
                var router = _writeRouter;
                _writeRouter = null;
                var adapter = _writeAdapter;
                _writeAdapter = null;
                // Detach BEFORE shutting the adapter down (t_be6c148d): a stale router
                // left subscribed routes every engine signal to a dead adapter — a
                // send-failure churn loop and a concurrent-native-access crash during
                // a recovered re-attach. Detach severs the subscription first.
                try { router?.Detach(); } catch (Exception) { }
                try { adapter?.Control(EdMoza.Sdk.Models.FfbControlCode.StopAll); } catch (Exception) { }
                try { adapter?.Shutdown(); } catch (Exception) { }
                SetFfbWritePathState(false);
            }
        }

        /// <summary>Point the harness event log's optional file sink at the
        /// SDD-8 logging config. Never throws: a bad path/level must not take
        /// the engine down with it.</summary>
        private void AttachLogSink()
        {
            try
            {
                var cfg = Config.Logging;
                _harness?.Log.AttachLogFile(new FileLogSink(
                    cfg.File, cfg.Level, cfg.MaxBytes, cfg.BackupCount));
            }
            catch (Exception ex)
            {
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Log sink disabled: {ex.Message}");
            }
        }

        /// <summary>
        /// W7 (t_e313bf76): arm the live weapon runtime from the config's weapons section.
        /// Disabled => nothing is created (the bridge stays exactly as it is today); a
        /// missing tap log / journal dir / cue map degrades inside the runtime to one
        /// clear log line and the rest of the bridge keeps running. Idempotent: any
        /// prior runtime is stopped first (also re-arms after a toggle).
        /// </summary>
        internal void StartWeaponsRuntime()
        {
            StopWeaponsRuntime();
            var w = Config.Weapons;
            if (w is null || !w.Enabled)
            {
                // t_e6bccf5e: record WHY the runtime is not attached, in the same file the runtime
                // uses. "Weapons off in config" and "weapons failed to attach" look identical from
                // outside (no fires, no clock), and the field report could not tell them apart.
                WeaponsRuntime.AppendRuntimeLog(
                    WeaponsRuntime.ResolveDiagnosticsPath(null, "weapons-runtime.log"),
                    $"weapons: not attached - disabled in config.json (tap keeps recording; " +
                    $"set weapons.enabled=true to attach) at {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                return;
            }
            var runtime = WeaponsRuntime.TryStart(new WeaponsRuntimeOptions
            {
                Enabled = true,
                TapLogPath = w.TapLog ?? "",
                JournalDir = w.JournalDir ?? "",
                CueMapPath = string.IsNullOrWhiteSpace(w.CueMap) ? "data/cue-map-20261219.json" : w.CueMap,
                TablePath = string.IsNullOrWhiteSpace(w.VoicesFile) ? "data/weapons-voices.json" : w.VoicesFile,
            }, _harness.Engine, null, EmitLogLine);
            // W18 (t_4e2c3eaa): give the runtime the base's StopAll control path so the
            // always-visible "Stop All Forces" control releases voices AND resets the base.
            if (runtime is not null) runtime.StopAllControl = SendStopAllControl;
            _weaponsRuntime = runtime;
        }

        /// <summary>
        /// W18: emit FfbControl(StopAll) on the bridge's own write path. Returns TRUE only when the
        /// op was actually handed to the base — no adapter means the runtime reports "NOT sent"
        /// rather than claiming a reset it never performed. Never throws.
        /// </summary>
        private bool SendStopAllControl()
        {
            lock (_writePathLock)
            {
                var adapter = _writeAdapter;
                if (adapter is null) return false;
                try
                {
                    adapter.Control(EdMoza.Sdk.Models.FfbControlCode.StopAll);
                    return true;
                }
                catch (Exception ex)
                {
                    EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Stop all forces: FfbControl(StopAll) failed: {ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>
        /// W18 (t_4e2c3eaa / R2 §R2.5): the always-visible STOP ALL FORCES control. Releases every
        /// voice the weapons runtime is holding and asks the base for FfbControl(StopAll). Safe with
        /// no runtime (reports the honest no-op) and safe to press repeatedly.
        /// </summary>
        public void StopAllForces()
        {
            var runtime = _weaponsRuntime;
            int released;
            bool controlSent;

            if (runtime is not null)
            {
                var result = runtime.StopAllForces();
                released = result.VoicesReleased;
                controlSent = result.ControlSent;
            }
            else
            {
                // W18 review round 1: NO weapons runtime is the NORMAL case when weapons are
                // disabled or the cue map failed to load — and it is exactly the stranded-force
                // case this control exists for. Nothing is held by the weapons path, but the
                // base control is still attempted on the bridge's write path.
                released = 0;
                controlSent = SendStopAllControl();
            }

            var held = runtime is null
                ? "weapons runtime not running - nothing held by the weapons path"
                : $"released {released} weapon voice(s)";
            StatusBarText = controlSent
                ? $"Stop all forces: {held}, FfbControl(StopAll) sent"
                : $"Stop all forces: {held}, FfbControl(StopAll) NOT sent (no live base control path)";
            EmitLogLine($"[{DateTime.Now:HH:mm:ss}] {StatusBarText}");
            // The readout comes from the runtime's own record; refresh so the block shows THIS press.
            RefreshDiagnostics();
        }

        /// <summary>W7 (t_e313bf76): tear the weapon runtime down (idempotent, no throw).</summary>
        private void StopWeaponsRuntime()
        {
            var runtime = _weaponsRuntime;
            _weaponsRuntime = null;
            runtime?.Stop();
        }

        /// <summary>M3-UI-WIRING (Stop): tear the engine down.</summary>
        public void Stop()
        {
            lock (_writePathLock)
            {
                // v3.5 manual-Stop latch: the user deliberately stopped — latch the
                // auto-connect supervisor OFF so subsequent detection ticks keep
                // polling for the status readout but NEVER auto-start (until a manual
                // Start clears the latch, or the app relaunches).
                _userStoppedAutoConnect = true;
                // Teardown guard (t_be6c148d, crash-proofing): set BEFORE stopping so
                // a recovery tick that was mid-flight, or a marshaled ErrorHandler that
                // lands on the UI thread after we release the lock, cannot re-attach the
                // write path or re-arm a timer on a stopping engine. The write path is
                // released here too (router detached + adapter shut down, serialized by
                // the adapter's own native lock against any in-flight send).
                _writePathClosing = true;
                StopWriteRecoveryTimer();   // no recovery while stopped
                ReleaseFfbWritePath();
            }
            // Stop the engine OUTSIDE the lock: _harness.Stop() may wait on the
            // emit thread, and the emit-thread ErrorHandler acquires _writePathLock
            // (via EnsureWriteRecoveryTimer). Holding the lock here would deadlock
            // Stop waiting on the emit thread that is in turn blocked on the lock.
            // W7: the weapon runtime is torn down first so its reactor cannot feed
            // events into an engine that is about to stop (no orphaned handles).
            StopWeaponsRuntime();
            _harness.Stop();
            StatusBarText = "Engine stopped";
            EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Engine stopped");
            DiagnosticsViewModel.Reset();
            RaiseDiagnosticsChanged();
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(EngineMode));
            RefreshBannerState();
        }

        /// <summary>
        /// M3-UI-WIRING: editing + saving is picked up by a RUNNING engine without a
        /// restart when it reaches the engine via ApplyConfig — but we keep it simple
        /// and deterministic: a running engine is stopped, reloaded, and restarted on
        /// the new config. (Master gain and telemetry dir apply live via re-Apply.)
        /// </summary>
        public void ApplyLiveConfig()
        {
            _harness.ApplyConfig(ConfigMapper.ToRuntime(Config));
            // W7: ApplyConfig re-seeds the engine's voices (SetVoices), which would drop
            // the weapon set mid-session — re-register it, and start/stop the runtime
            // when the operator flipped the weapons toggle live.
            if (_weaponsRuntime is not null)
            {
                _weaponsRuntime.ReinstallVoices();
                if (!Config.Weapons.Enabled) StopWeaponsRuntime();
                else if (_weaponsRuntime.Inert)
                {
                    // t_e6bccf5e: an inert runtime is waiting on something outside itself (the cue
                    // map, the voice registration). A live config apply - the operator fixing the
                    // path and pressing Apply - must re-arm it now rather than leave it dead until
                    // the next app restart. The runtime also retries on its own; this just makes the
                    // operator's apply immediate.
                    StartWeaponsRuntime();
                }
            }
            else if (Config.Weapons.Enabled)
            {
                StartWeaponsRuntime();
            }
            _appliedJson = JsonString();
            EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Live config applied to running engine");
            RefreshDiagnostics();
            OnPropertyChanged(nameof(NeedsLiveApply));
            RefreshBannerState();
        }

        /// <summary>
        /// Debounced reconciliation driven by the UI refresh tick. Because Avalonia
        /// TwoWay bindings write edits straight into the shared (non-observable)
        /// Config, this poll is what notices a field change: if the engine is running
        /// and the in-memory config differs from the last one applied, it pushes the
        /// change LIVE — with NO save required. It also keeps the dirty/banner state
        /// fresh whether or not the engine is running. Persistence stays exclusive to
        /// <see cref="Save"/>.
        /// </summary>
        public void PollConfigChanges()
        {
            if (IsRunning && NeedsLiveApply)
            {
                ApplyLiveConfig();
            }
            else
            {
                RefreshBannerState();
            }
        }

        /// <summary>Broadcast the live-apply / dirty / banner state so the Configure
        /// view's banner chips re-render after any state-changing operation.</summary>
        private void RefreshBannerState()
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(IsClean));
            OnPropertyChanged(nameof(HasLoadedFromFile));
            OnPropertyChanged(nameof(LoadedConfigName));
            OnPropertyChanged(nameof(ActiveProfileName));
            OnPropertyChanged(nameof(ProfileNames));
            OnPropertyChanged(nameof(IsLiveApplied));
            OnPropertyChanged(nameof(NeedsLiveApply));
            OnPropertyChanged(nameof(LiveApplyState));
            OnPropertyChanged(nameof(BannerSummary));
        }

        /// <summary>App-start auto-load: restore the last ACTIVE profile when one is
        /// set (persisted across restarts), otherwise fall back to config.json / defaults.
        /// This is the startup entry point (replaces the old unconditional Load()).</summary>
        public void LoadStartup(string configPath = "config.json")
        {
            // t_efd0c8a1: on a default (Program Files) install the CWD is read-only,
            // so first ensure a user-writable config home exists and migrate any
            // config that shipped next to the binaries into it before we try to load.
            ConfigPaths.EnsureConfigRoot();
            ConfigPaths.MigrateFromInstallDirIfNeeded();
            configPath = ConfigPaths.ResolveConfigFile(configPath);

            ConfigureViewModel.RefreshProfiles();
            var active = ConfigureViewModel.Profiles.ActiveProfile();
            if (active is not null && ConfigureViewModel.LoadProfile(active))
            {
                StatusBarText = $"Profile '{active}' loaded";
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Loaded active profile '{active}'");
                _appliedJson = JsonString();
                if (IsRunning) ApplyLiveConfig();
                RefreshBannerState();
                return;
            }

            // No active profile: fall back to config.json. Prefer one colocated with
            // the profiles directory if present (tests use an isolated dir), else the
            // relative default (the shipped CWD config.json).
            var configDir = ConfigureViewModel.Profiles.DirectoryPath;
            var colocated = Path.Combine(configDir, Path.GetFileName(configPath));
            Load(File.Exists(colocated) ? colocated : configPath);
            // v3.5: arm the ED auto-connect supervisor AFTER config/profile load so
            // the detection uses the real resolved telemetry dir (not the default).
            // Production (App wires a real cadence) begins polling for Elite
            // Dangerous immediately: RED 'not connected' readout until the game +
            // journal are live, then auto-start. No-op when interval is null (tests/
            // headless drive AutoConnectTick() directly) and idempotent on re-load.
            EnsureAutoConnectTimer();
        }

        /// <summary>Window-level: refresh the profile list after any disk change.</summary>
        public void RefreshProfiles() => ConfigureViewModel.RefreshProfiles();

        /// <summary>Window-level: save the current config as a named profile and apply
        /// it live if the engine is running.</summary>
        public bool SaveProfile(string name)
        {
            var ok = ConfigureViewModel.SaveProfile(name);
            RefreshBannerState();
            if (ok && IsRunning) ApplyLiveConfig();
            return ok;
        }

        /// <summary>Window-level: load a named profile's full config, applying it live
        /// if the engine is running (no manual restart required — existing semantics).</summary>
        public bool LoadProfile(string name)
        {
            var ok = ConfigureViewModel.LoadProfile(name);
            _appliedJson = JsonString();
            RefreshBannerState();
            if (ok && IsRunning) ApplyLiveConfig();
            return ok;
        }

        /// <summary>Window-level: delete a named profile.</summary>
        public bool DeleteProfile(string name)
        {
            var ok = ConfigureViewModel.DeleteProfile(name);
            RefreshBannerState();
            return ok;
        }

        /// <summary>Window-level Save: validates then persists via the Configure view model.
        /// Persistence is the ONLY thing Save does — it is not required for an edit to
        /// be in effect (edits already apply live via PollConfigChanges).</summary>
        public bool Save(string path = "config.json")
        {
            // t_efd0c8a1: route the default save to a user-writable home (neutrally
            // no-op when the CWD is writable — the dev/test default is unchanged).
            path = ConfigPaths.ResolveConfigFile(path);
            StatusBarText = "Saving configuration...";
            if (ConfigureViewModel.Save(path))
            {
                ErrorMessage = "";
                StatusBarText = "Configuration saved!";
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Configuration saved");
                if (IsRunning) ApplyLiveConfig();
                RefreshBannerState();
                return true;
            }
            ErrorMessage = ConfigureViewModel.ErrorMessage;
            StatusBarText = "Save blocked by validation";
            EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Save rejected: {ConfigureViewModel.ErrorMessage}");
            RefreshBannerState();
            return false;
        }

        public void Load(string path = "config.json")
        {
            path = ConfigPaths.ResolveConfigFile(path);
            try
            {
                if (!File.Exists(path))
                {
                    StatusBarText = "No saved configuration found, using defaults";
                    ConfigureViewModel.RecordDefaults();
                    RefreshBannerState();
                    return;
                }
                var json = File.ReadAllText(path);
                var loaded = Config.FromPersistedJson(json, out bool migratedLegacy, out string? migrationWarning);
                ConfigureViewModel.Config = loaded;
                ConfigureViewModel.RecordLoadedFrom(path, Path.GetFileName(path));
                ErrorMessage = "";
                StatusBarText = migratedLegacy
                    ? "Configuration loaded — legacy all-on MOZA config migrated to safe default (all MOZA toggles OFF)"
                    : "Configuration loaded!";
                EmitLogLine(migratedLegacy
                    ? $"[{DateTime.Now:HH:mm:ss}] Configuration loaded (migrated legacy single-source MOZA config: all toggles OFF)"
                    : $"[{DateTime.Now:HH:mm:ss}] Configuration loaded");
                // t_ed5f8a7b: surface a schema-upgrade / newer-schema warning (a config
                // carried across builds, e.g. via the self-updater, or written by a
                // newer build) so the operator never sees a silent field reset.
                if (migrationWarning is not null)
                    EmitLogLine($"[{DateTime.Now:HH:mm:ss}] {migrationWarning}");
                _appliedJson = JsonString();
                if (IsRunning) ApplyLiveConfig();
                RefreshBannerState();
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Failed to load configuration: {ex.Message}";
                StatusBarText = "Load failed!";
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Load failed: {ex.Message}");
                RefreshBannerState();
            }
        }

        public void Reset()
        {
            ConfigureViewModel.Config = new Config();
            ConfigureViewModel.RecordDefaults();
            ErrorMessage = "";
            StatusBarText = "Configuration reset!";
            EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Configuration reset to defaults");
            _appliedJson = JsonString();
            if (IsRunning) ApplyLiveConfig();
            RefreshBannerState();
        }

        /// <summary>Export (Save-As) the current config to the user-chosen path.
        /// The caller (the view) opens the Save-As dialog and passes the picked
        /// location; this writes the serialized config there — never to a hidden
        /// cwd-relative default the operator cannot locate (defect t_47353748).</summary>
        public void ExportTo(string path)
        {
            try
            {
                var options = new JsonSerializerOptions { WriteIndented = true };
                var json = JsonSerializer.Serialize(ConfigureViewModel.Config, options);
                File.WriteAllText(path, json);
                StatusBarText = "Configuration exported!";
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Configuration exported to {path}");
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Failed to export configuration: {ex.Message}";
                StatusBarText = "Export failed!";
            }
        }

        /// <summary>Import the config from the user-chosen path. The caller (the
        /// view) opens the Open dialog and passes the picked file; this loads and
        /// applies it. A missing/unreadable file or bad JSON surfaces an explicit
        /// status/error instead of silently no-oping on a hidden default path.</summary>
        public void ImportFrom(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    StatusBarText = "No import file found";
                    return;
                }
                var json = File.ReadAllText(path);
                var loaded = Config.FromPersistedJson(json, out bool migratedLegacy, out string? migrationWarning);
                ConfigureViewModel.Config = loaded;
                ConfigureViewModel.RecordLoadedFrom(path, Path.GetFileName(path));
                ErrorMessage = "";
                StatusBarText = migratedLegacy
                    ? "Configuration imported — legacy all-on MOZA config migrated to safe default (all MOZA toggles OFF)"
                    : "Configuration imported!";
                EmitLogLine(migratedLegacy
                    ? $"[{DateTime.Now:HH:mm:ss}] Configuration imported (migrated legacy single-source MOZA config: all toggles OFF)"
                    : $"[{DateTime.Now:HH:mm:ss}] Configuration imported from {path}");
                if (migrationWarning is not null)
                    EmitLogLine($"[{DateTime.Now:HH:mm:ss}] {migrationWarning}");
                _appliedJson = JsonString();
                if (IsRunning) ApplyLiveConfig();
                RefreshBannerState();
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Failed to import configuration: {ex.Message}";
                StatusBarText = "Import failed!";
                RefreshBannerState();
            }
        }

        /// <summary>
        /// Absolute append cursor into the harness EventLog stream: the index of
        /// the next record the Live Log will render. It is advanced to
        /// EventLog.AppendedCount (a monotonic high-water), never to the sliding
        /// window's retained Count — otherwise, once the backlog fills its window,
        /// Count stops growing and NO new events are ever drained (live-log
        /// freeze). If trimming/reset ever drops records we have not rendered,
        /// this falls behind the retained window and SyncLogFromHarness resyncs.
        /// </summary>
        private int _logOffset;

        /// <summary>
        /// Bound on the Live Log's display cache, kept consistent with the
        /// harness EventLog's sliding window so a long firehose run does not grow
        /// VM memory without limit (the durable file holds the full feed).
        /// </summary>
        private int _logDisplayCapacity;

        /// <summary>Drain the live engine snapshot into the Diagnostics tab.</summary>
        public void RefreshDiagnostics()
        {
            // t_03a1dd52: refresh the MOZA Cockpit readout on the SAME diagnostics
            // cadence that sets DeviceState (no new tight loop).
            DiagnosticsViewModel.MozaCockpitStatus = IsMozaCockpitRunning() ? "Running" : "Not running";
            // t_43f966d9: the weapons block is fed from the LIVE weapons runtime's own report; when
            // no runtime is running this is null and every weapons readout says not-reported.
            // W18 review round 1: the Diagnostics block's stop-all enablement follows the same
            // write-path availability rule as the MainViewModel passthrough — a stranded force
            // must be clearable with no weapons runtime at all.
            DiagnosticsViewModel.StopAllControlPathAvailable = _writeAdapter is not null;
            DiagnosticsViewModel.UpdateFrom(_harness.Snapshot(), LiveWeaponsRuntime?.Diagnostics());
            SyncLogFromHarness();
            RaiseDiagnosticsChanged();
        }

        private void SyncLogFromHarness()
        {
            var log = _harness.Log;
            var records = log.Records();
            int total = log.AppendedCount;
            if (total == _logOffset)
                return; // no new records since the last drain

            // The retained window covers absolute indices [total - records.Count, total).
            int retainedStart = total - records.Count;

            if (_logOffset < retainedStart)
            {
                // We fell behind the retained window — either the sliding window
                // trimmed records we had not yet rendered, or the EventLog was
                // reset. Rebase the display cache on whatever is still retained.
                _logLines.Clear();
                foreach (var rec in records)
                    if (!rec.IsDebug)   // t_6c6bb70a: hide verbose debug detail by default
                        _logLines.Add(new LogLineDisplay(FormatLogRecord(rec), rec.Kind));
                ReRenderLog();
            }
            else
            {
                // Common path: append only the records new since our cursor.
                int from = _logOffset - retainedStart;
                for (int i = from; i < records.Count; i++)
                {
                    var rec = records[i];
                    // t_6c6bb70a: the per-field/sample raw reads (debug level) are excluded
                    // from the Live Log by default — they remain in the harness Log and the
                    // durable bridge.log, but no longer flood the interactive view.
                    if (rec.IsDebug) continue;
                    EmitLogLine(FormatLogRecord(rec), rec.Kind);
                }
            }

            _logOffset = total;
            TrimLogDisplayCache();
        }

        /// <summary>
        /// Keep the Live Log display cache (and thus the rendered list) bounded to
        /// the same sliding-window size as the harness EventLog. Older lines are
        /// dropped oldest-first, the same policy EventLog applies; the durable
        /// file still captures everything.
        /// </summary>
        private void TrimLogDisplayCache()
        {
            if (_logDisplayCapacity == 0)
                _logDisplayCapacity = _harness.Log.Capacity;
            if (_logLines.Count <= _logDisplayCapacity)
                return;
            int excess = _logLines.Count - _logDisplayCapacity;
            _logLines.RemoveRange(0, excess);
            // The rendered list may be filter-sliced, so it cannot be trimmed by
            // index; rebuild it from the (now bounded) cache under the current filter.
            ReRenderLog();
        }

        /// <summary>Render one EventLog record with a scannable kind prefix:
        /// "evt:" for causes (the events you could bind), "\u2192" for fired signals,
        /// "\u2022" for lifecycle lines — matching the prefix legend in the UI.</summary>
        private static string FormatLogRecord(LogRecord rec)
        {
            switch (rec.Kind)
            {
                case "cause":
                    return $"[{DateTime.Now:HH:mm:ss}] evt: {rec.Source} — {rec.Detail}";
                case "signal":
                    return $"[{DateTime.Now:HH:mm:ss}] \u2192 {rec.Source} — {rec.Detail}";
                default:
                    return $"[{DateTime.Now:HH:mm:ss}] \u2022 {rec.Detail}";
            }
        }

        // t_9f673a05: internal is the headless render-test seam — the production refresh tick calls
        // this after every diagnostics update, so a render test drives the SAME notification path.
        internal void RaiseDiagnosticsChanged()
        {
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusDetails));
            OnPropertyChanged(nameof(DeviceState));
            OnPropertyChanged(nameof(MozaCockpitStatus));
            OnPropertyChanged(nameof(EngineState));
            OnPropertyChanged(nameof(EngineDiagnostics));
            OnPropertyChanged(nameof(LastUpdateTime));
            OnPropertyChanged(nameof(MemoryStatus));
            OnPropertyChanged(nameof(MemoryStateRung));
            OnPropertyChanged(nameof(MemorySource));
            OnPropertyChanged(nameof(MemorySignals));
            OnPropertyChanged(nameof(MemoryEnabled));
            OnPropertyChanged(nameof(MemoryDetail));
            OnPropertyChanged(nameof(EngineSignals));
            OnPropertyChanged(nameof(LatencyReadout));
            // t_e1df8409: locked-struct live readout change notification.
            OnPropertyChanged(nameof(HasLockedCandidates));
            OnPropertyChanged(nameof(LockedCandidateReadout));
            OnPropertyChanged(nameof(LockedGameState));
            // t_6c6bb70a: always-on live-values panel change notification.
            OnPropertyChanged(nameof(HasLiveValues));
            OnPropertyChanged(nameof(LiveValuesReadout));
            // t_1a72c0e9: the SHIP/SRV MODE indicator binds to the MAIN
            // view-model's get-only passthrough (the DiagnosticsView is hosted with
            // DataContext = MainViewModel), so a change to DiagnosticsViewModel's
            // VehicleModeReadout MUST be re-raised here or the binding never re-reads
            // and the indicator is frozen at its initial "SHIP" default even while the
            // reader is provably on the SRV chain (single-source value, orphaned binding).
            OnPropertyChanged(nameof(VehicleModeReadout));
            // W18 (t_4e2c3eaa): the stop-all control's enable state + the runtime's press record.
            OnPropertyChanged(nameof(StopAllForcesEnabled));
            OnPropertyChanged(nameof(StopAllReadoutText));
            // t_19d96e04: build-identity readouts (loaded once at ctor; re-raise so a
            // late-binding Diagnostics view picks up the resolved values after LoadStartup).
            OnPropertyChanged(nameof(HasBuildIdentity));
            OnPropertyChanged(nameof(BuildVersionReadout));
            OnPropertyChanged(nameof(BuildIdReadout));
            OnPropertyChanged(nameof(BuildDateReadout));
            OnPropertyChanged(nameof(MozaSdkVersionReadout));
            // t_9f673a05: the weapons block binds to MainViewModel's get-only forwards, so each of
            // them MUST be re-raised here or the panel stays frozen at whatever it read when the
            // view was first realized (the same orphaned-binding defect that froze the SHIP/SRV
            // indicator). Every forwarded weapons readout, nothing else.
            OnPropertyChanged(nameof(WeaponsRuntimeNote));
            OnPropertyChanged(nameof(TapStateText));
            OnPropertyChanged(nameof(TapStateBadge));
            OnPropertyChanged(nameof(TapStateDetail));
            OnPropertyChanged(nameof(TapStateAction));
            OnPropertyChanged(nameof(TapStateAgeText));
            OnPropertyChanged(nameof(TapStateHeartbeatText));
            OnPropertyChanged(nameof(TapStateEvidence));
            OnPropertyChanged(nameof(TapStateHealthy));
            OnPropertyChanged(nameof(TapStateWarning));
            OnPropertyChanged(nameof(TapStateError));
            OnPropertyChanged(nameof(TapStateUnknown));
            OnPropertyChanged(nameof(CueMapVersionText));
            OnPropertyChanged(nameof(GameBuildText));
            OnPropertyChanged(nameof(CueMapVerdictText));
            OnPropertyChanged(nameof(CueMapDetail));
            OnPropertyChanged(nameof(CueMapMismatch));
            OnPropertyChanged(nameof(CueMapIncomparable));
            OnPropertyChanged(nameof(JournalFitVerdictText));
            OnPropertyChanged(nameof(JournalFitDetail));
            OnPropertyChanged(nameof(JournalFitHealthy));
        }

        public void SaveDiagnostics()
        {
            try
            {
                var json = JsonSerializer.Serialize(new
                {
                    statusText = StatusText,
                    deviceState = DeviceState,
                    engineState = EngineState,
                    lastUpdateTime = LastUpdateTime,
                    engineDiagnostics = EngineDiagnostics,
                    memoryStatus = MemoryStatus,
                    memoryStateRung = MemoryStateRung,
                    memorySource = MemorySource,
                    memorySignals = MemorySignals
                }, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText("diagnostics.json", json);
                EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Diagnostics saved");
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Failed to save diagnostics: {ex.Message}";
            }
        }

        public enum ViewState
        {
            Configuring,
            Diagnosing
        }
    }
}