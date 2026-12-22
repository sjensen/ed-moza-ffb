using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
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
        private int _unmappedDistinct;
        private int _unmappedEvicted;
        private IReadOnlyList<RefusalRow> _refusalRows = Array.Empty<RefusalRow>();
        private IReadOnlyList<RefusalCountRow> _refusalCounts = EmptyCounts();
        private int _rateCapped;
        private int _suppressed;
        private int _confirmed;
        private int _started;
        private int _stopped;
        private IReadOnlyList<HardpointRow> _hardpoints = Array.Empty<HardpointRow>();
        private IReadOnlyList<VoiceSettingRow> _voiceSettings = Array.Empty<VoiceSettingRow>();
        private string _hardpointsKey = "";
        private string _voiceSettingsKey = "";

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

        private string _auditionStatus = "";

        // ---- Voice audition ----
        /// <summary>
        /// The outcome of the LAST audition press, verbatim from the runtime: "played &lt;voice&gt; ..."
        /// or "refused: &lt;exact reason&gt;". Bound under the audition buttons so a press that does not
        /// play is never silent.
        /// </summary>
        public string AuditionStatus
        {
            get => _auditionStatus;
            private set { if (_auditionStatus != value) { _auditionStatus = value; OnPropertyChanged(); } }
        }

        public IReadOnlyList<string> Families
        {
            get => _families;
            private set { _families = value; OnPropertyChanged(); }
        }

        // ---- Hard points (fitted loadout, read from the live fit every tick) ----
        /// <summary>One row per fitted hardpoint; empty when no fit is known.</summary>
        public IReadOnlyList<HardpointRow> Hardpoints
        {
            get => _hardpoints;
            private set
            {
                if (ReferenceEquals(_hardpoints, value)) return;
                _hardpoints = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasHardpoints));
                OnPropertyChanged(nameof(HasNoHardpoints));
            }
        }

        public bool HasHardpoints => _hardpoints.Count > 0;

        /// <summary>True when the empty-state line should show (no fit / no weapons in the fit).</summary>
        public bool HasNoHardpoints => _hardpoints.Count == 0;

        /// <summary>The hardpoints section's empty state (also its caption when nothing is fitted).</summary>
        public string HardpointsEmptyText => "no loadout detected";

        // ---- Per-weapon settings (family x size of the live voice profile table) ----
        /// <summary>One editable row per family x size entry in the live voice profile table.</summary>
        public IReadOnlyList<VoiceSettingRow> VoiceSettings
        {
            get => _voiceSettings;
            private set
            {
                if (ReferenceEquals(_voiceSettings, value)) return;
                _voiceSettings = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasVoiceSettings));
                OnPropertyChanged(nameof(HasNoVoiceSettings));
            }
        }

        public bool HasVoiceSettings => _voiceSettings.Count > 0;

        public bool HasNoVoiceSettings => _voiceSettings.Count == 0;

        /// <summary>The settings table's empty state when the live table has no entries.</summary>
        public string VoiceSettingsEmptyText =>
            "the live voice table has no family x size rows (all voices are compiled defaults)";

        /// <summary>
        /// One-line help under the settings header. It says out loud that a Level belongs to the
        /// family x size KEY, so two hardpoints of the same family+size share it - the table is not
        /// a per-hardpoint override, and the panel must not read as one.
        /// </summary>
        public string VoiceSettingsHelp =>
            "Level is keyed by family x size: two hardpoints of the same family and size share one " +
            "level. A level edit applies hot and is saved to the voice table file.";

        // ---- Live counters ----
        public int ShotsSeen { get => _shotsSeen; private set { if (_shotsSeen != value) { _shotsSeen = value; OnPropertyChanged(); } } }
        public int CommandsEmitted { get => _commandsEmitted; private set { if (_commandsEmitted != value) { _commandsEmitted = value; OnPropertyChanged(); } } }
        public int Auditions { get => _auditions; private set { if (_auditions != value) { _auditions = value; OnPropertyChanged(); } } }
        public int DuplicatesCollapsed { get => _duplicates; private set { if (_duplicates != value) { _duplicates = value; OnPropertyChanged(); } } }
        public int Unmapped { get => _unmapped; private set { if (_unmapped != value) { _unmapped = value; OnPropertyChanged(); } } }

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
                OnPropertyChanged(nameof(UnmappedReportSummary));
            }
        }

        public bool HasUnmappedReport => _unmappedReport.Count > 0;

        /// <summary>
        /// Distinct unmapped ids the runtime has recorded this session (retained rows + evicted).
        /// </summary>
        public int UnmappedDistinct
        {
            get => _unmappedDistinct;
            private set
            {
                if (_unmappedDistinct == value) return;
                _unmappedDistinct = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(UnmappedReportSummary));
            }
        }

        /// <summary>
        /// Rows the report's cap has dropped. Non-zero means the visible rows are NOT the complete
        /// set and the header says so — an id never disappears without the operator being told.
        /// </summary>
        public int UnmappedEvicted
        {
            get => _unmappedEvicted;
            private set
            {
                if (_unmappedEvicted == value) return;
                _unmappedEvicted = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(UnmappedReportSummary));
            }
        }

        /// <summary>
        /// The report's own self-describing header: how many rows are shown out of how many distinct
        /// ids the session recorded, whether the report was truncated, and which row above carries
        /// the occurrence total. It deliberately does NOT print a second total — the counters grid's
        /// "Unmapped" row stays the one aggregate the operator reads.
        /// </summary>
        public string UnmappedReportSummary
        {
            get
            {
                if (_unmappedReport.Count == 0) return "";
                var shown = $"showing the last {_unmappedReport.Count} of {_unmappedDistinct} distinct unmapped ids";
                var truncated = _unmappedEvicted > 0
                    ? $" ({_unmappedEvicted} older id{(_unmappedEvicted == 1 ? "" : "s")} evicted — this report is truncated)"
                    : "";
                return $"Unmapped events — {shown}{truncated}. One row per distinct id, oldest first-seen " +
                       "first; repeats fold into that row's xN. The 'Unmapped' counter above is the total " +
                       "occurrences, including repeats and evicted ids.";
            }
        }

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
        public void Audition(string family) => RunAudition(family, "");

        /// <summary>
        /// Trigger ONE family x size row's voice through the real force path (the settings table's
        /// Test button). Same deterministic, observable outcome as <see cref="Audition"/>.
        /// </summary>
        public void TestVoice(string family, string size) => RunAudition(family, size);

        /// <summary>
        /// Every audition press goes through here: the outcome is ALWAYS written to
        /// <see cref="AuditionStatus"/> and the log, so a press that plays nothing says exactly why
        /// instead of looking dead. The runtime's TryAudition owns the reasons (stopped pipeline,
        /// no cue map, no cue for the family, no measured envelope).
        /// </summary>
        private void RunAudition(string family, string size)
        {
            var label = string.IsNullOrWhiteSpace(size) ? family : $"{family}/{size}";
            var rt = _runtime();
            if (rt is null)
            {
                var why = _engineRunning()
                    ? "the weapons runtime is not available (engine running, weapons DLL missing)"
                    : "the engine is not running - press Start first";
                AuditionStatus = $"refused: {why}";
                _log($"weapons: audition {label} refused - {why}");
                return;
            }

            var snap = rt.SnapshotStatus();
            if (!snap.Active)
            {
                var why = string.IsNullOrWhiteSpace(snap.OffReason)
                    ? "the weapons pipeline is OFF"
                    : snap.OffReason;
                AuditionStatus = $"refused: {why}";
                _log($"weapons: audition {label} refused - {why}");
                Refresh();
                return;
            }

            var outcome = rt.TryAudition(family, size);
            AuditionStatus = outcome.Message;
            _log($"weapons: audition {label}: {outcome.Message}");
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
                UnmappedDistinct = 0;
                UnmappedEvicted = 0;
                RefusalRows = Array.Empty<RefusalRow>();
                RefusalCounts = EmptyCounts();
                SetHardpoints(null);
                SetVoiceSettings(null);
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
            UnmappedDistinct = snap.UnmappedDistinctIds;
            UnmappedEvicted = snap.UnmappedEvicted;
            RefusalRows = snap.Refusals.Select(FormatRefusalRow).ToArray();
            RefusalCounts = BuildCountRows(snap.RefusalCounts);

            SetHardpoints(runtime.Fit);
            SetVoiceSettings(runtime);

            SetCounters(snap.ShotsSeen, snap.CommandsEmitted, snap.Auditions,
                snap.DuplicatesCollapsed, snap.Unmapped, snap.RateCapped, snap.Suppressed,
                snap.Confirmed, snap.Started, snap.Stopped);
        }

        private void SetHardpoints(JournalFit? fit)
        {
            var weapons = fit?.Weapons ?? Array.Empty<JournalFit.Weapon>();
            var key = $"{fit?.Ship}|{fit?.ShipName}|" +
                      string.Join(";", weapons.Select(w => $"{w.Slot},{w.Item},{w.Family},{w.Size}"));
            if (key == _hardpointsKey) return;
            _hardpointsKey = key;
            Hardpoints = weapons
                .Select(w => new HardpointRow(w.Slot, w.Item, w.Family, w.Size))
                .ToArray();
        }

        private void SetVoiceSettings(WeaponsRuntime? rt)
        {
            var entries = rt?.Table?.Entries ?? Array.Empty<VoiceProfile>();
            // The table is keyed family x size; a malformed file with a repeated key must still
            // yield ONE row per key (last wins, exactly like the table's own resolver).
            var distinct = entries
                .GroupBy(p => (p.Family, p.Size))
                .Select(g => g.Last())
                .ToArray();
            var key = BuildSettingsKey(rt, distinct);
            if (key == _voiceSettingsKey) return;
            _voiceSettingsKey = key;

            VoiceSettings = rt is null || distinct.Length == 0
                ? Array.Empty<VoiceSettingRow>()
                : distinct
                    .Select(p => new VoiceSettingRow(
                        p.Family, p.Size, rt.VoiceIdFor(p.Family, p.Size), p.Gain, ApplyLevel))
                    .ToArray();
        }

        /// <summary>The row callback seam: an edit applies through <see cref="SetLevel"/>.</summary>
        private void ApplyLevel(string family, string size, double gain) => SetLevel(family, size, gain);

        private static string BuildSettingsKey(WeaponsRuntime? rt, IEnumerable<VoiceProfile> entries)
            => rt is null
                ? ""
                : string.Join(";", entries.Select(p =>
                    $"{p.Family}|{p.Size}|{p.Gain:R}|{rt.VoiceIdFor(p.Family, p.Size) ?? ""}"));

        /// <summary>
        /// Apply one Level edit: rebuild the table with the new gain, apply it LIVE through
        /// <see cref="WeaponsRuntime.ApplyVoices"/> (no restart), then write the table back to
        /// <see cref="WeaponsRuntime.TablePath"/> with the table's own serializer so it survives a
        /// restart. The write happens even if the live apply is refused (pipeline stopped) — the
        /// operator's number is still kept for the next start, and the log says which half failed.
        /// </summary>
        public bool SetLevel(string family, string size, double gain)
        {
            var rt = _runtime();
            if (rt is null)
            {
                _log($"weapons: level {family}/{size} not saved - the weapons runtime is not available");
                return false;
            }

            var table = rt.Table;
            if (table is null)
            {
                _log($"weapons: level {family}/{size} not saved - the voice table is not loaded");
                return false;
            }

            var clamped = Math.Round(Math.Clamp(gain, 0.0, 1.0), 3);
            var entries = table.Entries.ToList();
            var idx = entries.FindIndex(p => p.Family == family && p.Size == size);
            if (idx < 0)
            {
                _log($"weapons: level {family}/{size} not saved - no such family x size row");
                return false;
            }
            if (Math.Abs(entries[idx].Gain - clamped) < 1e-9) return true;

            entries[idx] = entries[idx] with { Gain = clamped };
            var next = VoiceProfileTable.FromProfiles(entries);

            // Advance the settings cache key BEFORE the apply, so the next refresh tick sees the
            // table it already rendered and does not rebuild every row under the operator's edit.
            _voiceSettingsKey = BuildSettingsKey(rt, entries
                .GroupBy(p => (p.Family, p.Size)).Select(g => g.Last()));

            var applied = rt.ApplyVoices(next) is not null;
            var saved = PersistVoices(rt.TablePath, next);

            _log($"weapons: level {family}/{size} = {clamped:0.000} " +
                 $"({(applied ? "applied hot" : "live apply refused")}, {(saved ? "saved" : "NOT saved")})");
            return applied && saved;
        }

        /// <summary>Write the whole table through the table's own operator-facing serializer.</summary>
        private bool PersistVoices(string path, VoiceProfileTable table)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                _log("weapons: voices table path is blank - level kept in memory only");
                return false;
            }
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, table.ToConfigJson());
                File.Move(tmp, path, overwrite: true);   // atomic swap: no half-written table
                return true;
            }
            catch (Exception e)
            {
                _log($"weapons: voices table write failed ({e.Message}) - level kept in memory only");
                return false;
            }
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