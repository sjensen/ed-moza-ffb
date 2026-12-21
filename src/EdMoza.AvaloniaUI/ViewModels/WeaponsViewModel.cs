using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using EdMoza.Weapons;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// One row of the unmapped-event report, already formatted for display: a summary line
    /// (id, family, first/last seen, occurrence count) plus the raw tap line that produced
    /// the first sighting. Built ONLY from what the runtime's own snapshot reported — no
    /// state can appear here that the runtime did not produce.
    /// </summary>
    public sealed record UnmappedReportRow(string Summary, string RawTapLine);

    /// <summary>
    /// One row of the W18 attribution-refusal view (t_db9ab802): the columns the diagnostics
    /// reasons list shows. Formatted only from the runtime's RefusalEntry — never a guess.
    /// </summary>
    public sealed record RefusalRow(
        string EventId, string Family, string Code, string Distance, string Timestamp, string LocalVerified);

    /// <summary>One reason-code count row. Every enum value gets a row, even at zero.</summary>
    public sealed record RefusalCountRow(string Code, int Count);

    /// <summary>
    /// W15 (t_e07ce1c5): the Weapons panel. Reads EVERY displayed value from the LIVE
    /// <see cref="WeaponsRuntime"/> (via <see cref="SnapshotStatus"/>) and the shared Config —
    /// never from hardcoded guesses. The panel is read-only w.r.t. the engine: audition ships
    /// the family's voice through the runtime's real scheduler/sink (same force path as a shot),
    /// and the master-gain / weapons-enable controls are applied hot through the same
    /// <c>ApplyLiveConfig</c> path the rest of the bridge uses.
    /// </summary>
    public sealed class WeaponsViewModel : INotifyPropertyChanged
    {
        private readonly Func<WeaponsRuntime?> _runtime;
        private readonly Func<Config> _config;
        private readonly Func<bool> _engineRunning;
        private readonly Action<string> _log;

        private bool _active;
        private bool _auditionEnabled;
        private bool _off;
        private bool _waitingForEngine;
        private string _offReason = "";
        private string _cueMapText = "";
        private string _fitText = "";
        private string _tapLogText = "";
        private string _tapAgeText = "";
        private string _engineStateText = "";
        private IReadOnlyList<string> _families = Array.Empty<string>();
        private int _shotsSeen;
        private int _commandsEmitted;
        private int _auditions;
        private int _duplicates;
        private int _unmapped;
        private IReadOnlyList<UnmappedReportRow> _unmappedReport = Array.Empty<UnmappedReportRow>();
        private IReadOnlyList<RefusalRow> _refusalRows = Array.Empty<RefusalRow>();
        private IReadOnlyList<RefusalCountRow> _refusalCounts = EmptyCounts();
        private int _rateCapped;
        private int _suppressed;
        private int _confirmed;
        private int _started;
        private int _stopped;

        public WeaponsViewModel(
            Func<WeaponsRuntime?> runtime,
            Func<Config> config,
            Func<bool> engineRunning,
            Action<string> log)
        {
            _runtime = runtime;
            _config = config;
            _engineRunning = engineRunning;
            _log = log;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        // ---- Status block ----
        public string EngineStateText { get => _engineStateText; private set { if (_engineStateText != value) { _engineStateText = value; OnPropertyChanged(); } } }
        public bool IsActive { get => _active; private set { if (_active != value) { _active = value; OnPropertyChanged(); } } }
        public bool AuditionEnabled { get => _auditionEnabled; private set { if (_auditionEnabled != value) { _auditionEnabled = value; OnPropertyChanged(); } } }
        public bool IsOff { get => _off; private set { if (_off != value) { _off = value; OnPropertyChanged(); } } }
        public bool IsWaitingForEngine { get => _waitingForEngine; private set { if (_waitingForEngine != value) { _waitingForEngine = value; OnPropertyChanged(); } } }
        public string OffReason { get => _offReason; private set { if (_offReason != value) { _offReason = value; OnPropertyChanged(); } } }
        public string CueMapText { get => _cueMapText; private set { if (_cueMapText != value) { _cueMapText = value; OnPropertyChanged(); } } }
        public string FitText { get => _fitText; private set { if (_fitText != value) { _fitText = value; OnPropertyChanged(); } } }
        public string TapLogText { get => _tapLogText; private set { if (_tapLogText != value) { _tapLogText = value; OnPropertyChanged(); } } }
        public string TapAgeText { get => _tapAgeText; private set { if (_tapAgeText != value) { _tapAgeText = value; OnPropertyChanged(); } } }

        // ---- Voice audition ----
        public IReadOnlyList<string> Families
        {
            get => _families;
            private set { _families = value; OnPropertyChanged(); }
        }

        // ---- Live counters ----
        public int ShotsSeen { get => _shotsSeen; private set { if (_shotsSeen != value) { _shotsSeen = value; OnPropertyChanged(); } } }
        public int CommandsEmitted { get => _commandsEmitted; private set { if (_commandsEmitted != value) { _commandsEmitted = value; OnPropertyChanged(); } } }
        public int Auditions { get => _auditions; private set { if (_auditions != value) { _auditions = value; OnPropertyChanged(); } } }
        public int DuplicatesCollapsed { get => _duplicates; private set { if (_duplicates != value) { _duplicates = value; OnPropertyChanged(); } } }
        public int Unmapped { get => _unmapped; private set { if (_unmapped != value) { _unmapped = value; OnPropertyChanged(); } } }

        // ---- t_164a891b defect 4: mount-binding failure reasons (W17 counters) ----
        // These existed only as log/CLI lines; the panel now renders them so an operator can see WHY
        // a shot fell back to the cue's captured size instead of the journal hardpoint.
        private int _bindingUnmapped;
        private int _bindingNoFit;
        private int _bindingNotPaired;
        private int _bindingExhausted;
        private int _sizeMismatch;

        /// <summary>Fired shots no hardpoint could be bound (cue size used, counted).</summary>
        public int BindingUnmapped { get => _bindingUnmapped; private set { if (_bindingUnmapped != value) { _bindingUnmapped = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasBindingFailures)); } } }

        /// <summary>Of those: no journal fit was available at all.</summary>
        public int BindingNoFit { get => _bindingNoFit; private set { if (_bindingNoFit != value) { _bindingNoFit = value; OnPropertyChanged(); } } }

        /// <summary>Of those: the fit defines hardpoints but none for the fired family.</summary>
        public int BindingNotPaired { get => _bindingNotPaired; private set { if (_bindingNotPaired != value) { _bindingNotPaired = value; OnPropertyChanged(); } } }

        /// <summary>Of those: a hardpoint existed but every slot was already bound.</summary>
        public int BindingExhausted { get => _bindingExhausted; private set { if (_bindingExhausted != value) { _bindingExhausted = value; OnPropertyChanged(); } } }

        /// <summary>
        /// Shots bound to a hardpoint of a DIFFERENT size than the cue named (t_164a891b defect 3).
        /// Not part of <see cref="BindingUnmapped"/>: the shot did play, on the cue's own voice.
        /// </summary>
        public int SizeMismatch { get => _sizeMismatch; private set { if (_sizeMismatch != value) { _sizeMismatch = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasBindingFailures)); } } }

        public bool HasBindingFailures => _bindingUnmapped > 0 || _sizeMismatch > 0;

        /// <summary>One operator-facing line: what the binder could not resolve, and why.</summary>
        public string BindingText => _bindingUnmapped == 0 && _sizeMismatch == 0
            ? "mount binding: every shot bound to a journal hardpoint"
            : $"mount binding: {_bindingUnmapped} unbound ({_bindingNoFit} no fit, {_bindingNotPaired} not paired, " +
              $"{_bindingExhausted} exhausted) - cue size used  |  size mismatch: {_sizeMismatch}";

        /// <summary>
        /// The unmapped-event report rows (one per distinct unmapped id) or empty. Only the live
        /// runtime's <see cref="WeaponsRuntime.StatusSnapshot"/> feeds this — the panel can never
        /// show an unmapped event the runtime did not report.
        /// </summary>
        public IReadOnlyList<UnmappedReportRow> UnmappedReport
        {
            get => _unmappedReport;
            private set
            {
                if (ReferenceEquals(_unmappedReport, value)) return;
                _unmappedReport = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasUnmappedReport));
            }
        }

        public bool HasUnmappedReport => _unmappedReport.Count > 0;

        /// <summary>
        /// W18 (t_db9ab802): the last N refused events (id, family, reason code, distance,
        /// event timestamp, LocalVerified flag), or empty. Only the live runtime snapshot's
        /// Refusals feed this — the diagnostics view can never show a refusal the runtime did
        /// not report.
        /// </summary>
        public IReadOnlyList<RefusalRow> RefusalRows
        {
            get => _refusalRows;
            private set
            {
                if (ReferenceEquals(_refusalRows, value)) return;
                _refusalRows = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasRefusals));
                OnPropertyChanged(nameof(RefusalSummaryText));
            }
        }

        /// <summary>
        /// Counts by reason code, aggregated from the same live buffer. Every RefusalCode enum
        /// value has a row (zero when it has not occurred) so a new reason cannot silently
        /// disappear from the view.
        /// </summary>
        public IReadOnlyList<RefusalCountRow> RefusalCounts
        {
            get => _refusalCounts;
            private set { if (ReferenceEquals(_refusalCounts, value)) return; _refusalCounts = value; OnPropertyChanged(); }
        }

        public bool HasRefusals => _refusalRows.Count > 0;

        public string RefusalSummaryText => _refusalRows.Count == 0
            ? "no refusals recorded"
            : $"{_refusalRows.Count} of last {RefusalLog.Capacity} refused events";
        public int RateCapped { get => _rateCapped; private set { if (_rateCapped != value) { _rateCapped = value; OnPropertyChanged(); } } }
        public int Suppressed { get => _suppressed; private set { if (_suppressed != value) { _suppressed = value; OnPropertyChanged(); } } }
        public int Confirmed { get => _confirmed; private set { if (_confirmed != value) { _confirmed = value; OnPropertyChanged(); } } }
        public int Started { get => _started; private set { if (_started != value) { _started = value; OnPropertyChanged(); } } }
        public int Stopped { get => _stopped; private set { if (_stopped != value) { _stopped = value; OnPropertyChanged(); } } }

        // ---- Controls (hot-applied through the config path the bridge already uses) ----
        // The enable toggle and master-gain edit the SHARED config object; the bridge's own
        // 500 ms PollConfigChanges tick (MainWindow.RefreshTick) then applies the change live
        // when the engine is running — the exact same config path every other edit uses, with
        // no forced apply (and no crash) while the engine is stopped.
        public bool WeaponsEnabled
        {
            get => _config().Weapons.Enabled;
            set
            {
                if (_config().Weapons.Enabled == value) return;
                _config().Weapons = _config().Weapons with { Enabled = value };
                OnPropertyChanged();
            }
        }

        public double MasterGain
        {
            get => _config().MasterGain;
            set
            {
                var clamped = Math.Clamp(value, 0, 10);
                if (Math.Abs(_config().MasterGain - clamped) < 1e-9) return;
                _config().MasterGain = clamped;
                OnPropertyChanged();
            }
        }

        /// <summary>Trigger one family's voice through the real force path.</summary>
        public void Audition(string family)
        {
            var rt = _runtime();
            if (rt is null) { _log("weapons: audition skipped - runtime not running"); return; }
            rt.Audition(family);
            Refresh();   // reflect the click's effect on the counters immediately
        }

        /// <summary>Zero the live counters.</summary>
        public void ResetCounters()
        {
            _runtime()?.ResetCounters();
            Refresh();
        }

        /// <summary>Empty the attribution-refusal reason buffer; engine state is untouched.</summary>
        public void ClearRefusals()
        {
            _runtime()?.ClearRefusals();
            Refresh();
        }

        /// <summary>
        /// Re-read every displayed value from the live runtime + config. Called once per
        /// UI refresh tick. Never throws: a not-yet-running engine reads as "waiting for engine",
        /// an inert runtime as OFF with its reason.
        /// </summary>
        public void Refresh()
        {
            try
            {
                RefreshCore();
            }
            catch (Exception e)
            {
                _log($"weapons: panel refresh failed ({e.Message})");
            }
        }

        private void RefreshCore()
        {
            var runtime = _runtime();
            var config = _config();
            var engineRunning = _engineRunning();

            // Families are static for the lifecycle of a runtime; refresh them each tick so a
            // freshly started runtime fills the button set even if the panel opened first.
            Families = runtime?.Families ?? Array.Empty<string>();

            if (runtime is null)
            {
                if (!engineRunning)
                {
                    IsWaitingForEngine = true;
                    IsActive = false;
                    IsOff = false;
                    EngineStateText = "waiting for engine";
                    OffReason = "the runtime engine has not been loaded yet";
                }
                else
                {
                    IsWaitingForEngine = false;
                    IsActive = false;
                    IsOff = true;
                    EngineStateText = "OFF";
                    OffReason = config.Weapons.Enabled
                        ? "weapons runtime not available (weapons DLL missing)"
                        : "disabled in config (weapons.enabled = false)";
                }
                AuditionEnabled = false;   // no runtime to route an audition through
                CueMapText = config.Weapons.CueMap;
                FitText = "no loadout detected";
                TapLogText = config.Weapons.TapLog;
                TapAgeText = "";
                UnmappedReport = Array.Empty<UnmappedReportRow>();
                SetBindingReasons(0, 0, 0, 0, 0);
                RefusalRows = Array.Empty<RefusalRow>();
                RefusalCounts = EmptyCounts();
                SetCounters(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
                return;
            }

            var snap = runtime.SnapshotStatus();
            IsWaitingForEngine = false;
            IsActive = snap.Active;
            AuditionEnabled = snap.Active;
            IsOff = !snap.Active;
            EngineStateText = snap.Active ? "ACTIVE" : "OFF";
            OffReason = snap.OffReason ?? "";

            CueMapText = snap.Active
                ? $"{snap.CueMapPath} - {snap.VoiceCount} voices"
                : snap.CueMapPath;
            FitText = string.IsNullOrWhiteSpace(snap.FitSummary)
                ? "no loadout detected"
                : snap.FitSummary;
            TapLogText = snap.TapLog;
            TapAgeText = FormatTapAge(snap.LastEventUtc);
            UnmappedReport = snap.UnmappedEvents.Select(FormatUnmappedRow).ToArray();
            RefusalRows = snap.Refusals.Select(FormatRefusalRow).ToArray();
            RefusalCounts = BuildCountRows(snap.RefusalCounts);

            SetCounters(snap.ShotsSeen, snap.CommandsEmitted, snap.Auditions,
                snap.DuplicatesCollapsed, snap.Unmapped, snap.RateCapped, snap.Suppressed,
                snap.Confirmed, snap.Started, snap.Stopped);
            SetBindingReasons(snap.SizeUnmapped, snap.NoFitUnmapped, snap.NotPairedUnmapped,
                snap.ExhaustedUnmapped, snap.SizeMismatch);
        }

        private void SetBindingReasons(int unmapped, int noFit, int notPaired, int exhausted, int mismatch)
        {
            BindingUnmapped = unmapped;
            BindingNoFit = noFit;
            BindingNotPaired = notPaired;
            BindingExhausted = exhausted;
            SizeMismatch = mismatch;
            OnPropertyChanged(nameof(BindingText));
        }

        private static RefusalRow FormatRefusalRow(RefusalEntry e) => new(
            EventId: e.EventId.ToString(),
            Family: string.IsNullOrWhiteSpace(e.Family) ? "(unknown)" : e.Family,
            Code: RefusalCodes.Code(e.Code),
            Distance: e.DistanceM < 0 ? "no sample" : $"{e.DistanceM:0.0} m",
            Timestamp: $"{e.TickMs} ms",
            LocalVerified: e.LocalVerified ? "yes" : "no");

        private static IReadOnlyList<RefusalCountRow> BuildCountRows(
            IReadOnlyDictionary<RefusalCode, int> counts)
            => Enum.GetValues<RefusalCode>()
                .Select(c => new RefusalCountRow(RefusalCodes.Code(c), counts.GetValueOrDefault(c)))
                .ToArray();

        private static IReadOnlyList<RefusalCountRow> EmptyCounts() => BuildCountRows(
            new Dictionary<RefusalCode, int>());

        private static UnmappedReportRow FormatUnmappedRow(UnmappedReportEntry e)
        {
            var family = string.IsNullOrWhiteSpace(e.Family) ? "(unknown)" : e.Family;
            var summary = $"id={e.Id}  family={family}  first={e.FirstSeenUtc:HH:mm:ss.fff} UTC  " +
                          $"last={e.LastSeenUtc:HH:mm:ss.fff} UTC  x{e.Occurrences}";
            return new UnmappedReportRow(summary, e.RawTapLine);
        }

        private static string FormatTapAge(DateTime? lastUtc)
        {
            if (lastUtc is null) return "no events yet";
            var age = DateTime.UtcNow - lastUtc.Value;
            var text = age.TotalSeconds < 60
                ? $"{Math.Max(0, (int)age.TotalSeconds)}s"
                : $"{age.TotalMinutes:0}m";
            return $"last event {text} ago";
        }

        private void SetCounters(int shots, int commands, int auditions, int dups, int unmapped,
            int capped, int suppressed, int confirmed, int started, int stopped)
        {
            ShotsSeen = shots;
            CommandsEmitted = commands;
            Auditions = auditions;
            DuplicatesCollapsed = dups;
            Unmapped = unmapped;
            RateCapped = capped;
            Suppressed = suppressed;
            Confirmed = confirmed;
            Started = started;
            Stopped = stopped;
        }
    }
}