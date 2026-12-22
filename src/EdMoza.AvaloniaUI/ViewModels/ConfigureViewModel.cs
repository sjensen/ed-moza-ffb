using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Data.Converters;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// View model for the Configure tab. Owns the SDD-8 <see cref="Config"/> and
    /// enforces SDD T3 validation before any save reaches the disk.
    /// </summary>
    public class ConfigureViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        // ---- Weapons (shared with the Voices & FFB + Configure tabs) --------------
        // The removed Weapons tab's VM. MainViewModel wires this once at construction; the
        // Configure tab's enable toggle binds to Weapons.WeaponsEnabled and the Voices & FFB tab
        // hosts the hardpoint + family x size settings control with this VM as its DataContext.
        // Null in tests that build ConfigureViewModel alone; every binding is null-safe.
        private WeaponsViewModel? _weapons;
        public WeaponsViewModel? Weapons
        {
            get => _weapons;
            set
            {
                if (ReferenceEquals(_weapons, value)) return;
                _weapons = value;
                OnPropertyChanged();
            }
        }

        // ---- Live-apply / persist state tracking ----------------------------
        // The UI distinguishes "applied (live)" from "persisted (saved)":
        //   * EDITS flow straight into the shared Config (the live state) and are
        //     NOT persisted — Save is the only thing that writes to disk.
        //   * IsDirty compares the current in-memory Config against the last
        //     persisted baseline so the user always sees unsaved-vs-saved.
        //   * The loaded-config name feeds the always-visible banner.
        private string _persistedJson;                       // last persisted baseline
        private bool _loadedFromFile = false;
        private string _loadedConfigName = "Defaults";

        public ConfigureViewModel(string? profilesDir = null)
        {
            // Build the editable effect rows and record a pristine in-memory
            // baseline, so a never-touched config is clean (not "dirty") on
            // first render rather than on every field write.
            _profiles = new ProfileStore(profilesDir);
            RebuildTypeChoices();          // needs Config.Voices (already seeded)
            SyncEffectItems();
            SyncStatusFlagTriggerItems();
            SyncVoiceItems();
            _persistedJson = JsonString(Config);
        }

        // ---- t_84d726f1: on-demand "Test this effect now" firing ------------
        // Raised when the operator presses a row's Test button, carrying the EXACT
        // voice (as an EffectSpec) to fire on the base immediately. MainViewModel
        // subscribes and drives MozaSdkAdapter; a headless/test host that never
        // subscribes simply gets a harmless no-op (the null-safe invoke below).
        public event Action<EdMoza.Harness.Models.EffectSpec>? TestEffectRequested;

        public void RequestTest(EdMoza.Harness.Models.EffectSpec spec)
            => TestEffectRequested?.Invoke(spec);

        /// <summary>
        /// Build the one-shot <see cref="EdMoza.Harness.Models.EffectSpec"/> a flat
        /// (non-voice) Configured-Actions / Status-Flag-Trigger row fires on Test — a
        /// single flat spec carrying the row's CURRENT type/mag/duration/axis/frequency
        /// and direction. The frequency (Hz) knob resolves to the periodic period via
        /// the shared <see cref="WaveformPeriod"/> conversion so a Test FEELS the same
        /// periodic voice the engine would fire. Shared by both row view-models.
        /// </summary>
        internal static EdMoza.Harness.Models.EffectSpec BuildTestSpec(
            string id, string type, double mag, int durMs, string axis, double freqHz, int[]? direction)
        {
            var period = EdMoza.Harness.Models.WaveformPeriod.FrequencyToPeriodMs(freqHz);
            var dx = direction is { Length: > 0 } ? direction[0] : 0;
            var dy = direction is { Length: > 1 } ? direction[1] : 0;
            return new EdMoza.Harness.Models.EffectSpec(
                id, type, mag, durMs, axis,
                Continuous: durMs <= 0, PeriodMs: (int)period, DirectionX: dx, DirectionY: dy);
        }

        // ---- t_e03753ef V4: on-demand "Test this WHOLE named voice" ----------
        // Raised when the operator presses a voice's ▶ Test button or the global
        // Test-pane button, carrying the voice ID. MainViewModel subscribes and
        // fires the composed voice on the rig (VoiceTestFirer — the same cadence
        // player + MasterGain the live engine uses), no ED needed. A host that
        // never subscribes gets a harmless no-op.
        public event Action<string>? VoiceTestRequested;

        public void RequestVoiceTest(string voiceId)
            => VoiceTestRequested?.Invoke(voiceId);

        // ---- t_f697b212: status-bar messages --------------------------------
        // ConfigureViewModel has no direct status-bar sink (the status bar lives on
        // MainViewModel); surfacing an operator-facing message here reuses the SAME
        // event-seam pattern as TestEffectRequested/VoiceTestRequested — MainViewModel
        // subscribes and writes it to StatusBarText. A headless/test host that never
        // subscribes gets a harmless no-op, so the delete/remove logic stays VM-owned.
        public event Action<string>? StatusMessageRequested;

        public void RequestStatusMessage(string message)
            => StatusMessageRequested?.Invoke(message);

        // ---- Multi-config "profiles" (t_40ff8d10) ---------------------------
        private readonly ProfileStore _profiles;

        /// <summary>Backing store for the named-profile feature.</summary>
        public ProfileStore Profiles => _profiles;

        /// <summary>Sorted names of the saved profiles, for the profile dropdown.</summary>
        public ObservableCollection<string> ProfileNames { get; } = new();

        private string _activeProfileName = "";
        /// <summary>Name of the profile currently in use, or "" when none (defaults/config).</summary>
        public string ActiveProfileName
        {
            get => _activeProfileName;
            private set { _activeProfileName = value; OnPropertyChanged(); }
        }

        private string _selectedProfileName = "";
        /// <summary>Profile selected in the Configure-view dropdown (the Save/Load/Delete target).</summary>
        public string SelectedProfileName
        {
            get => _selectedProfileName;
            set { _selectedProfileName = value ?? ""; OnPropertyChanged(); }
        }

        /// <summary>Re-scan the profiles directory into <see cref="ProfileNames"/>.</summary>
        public void RefreshProfiles()
        {
            ProfileNames.Clear();
            foreach (var name in _profiles.ListProfileNames())
                ProfileNames.Add(name);
            OnPropertyChanged(nameof(ProfileNames));
        }

        /// <summary>Save the current in-memory config as a named profile. The saved
        /// profile becomes the ACTIVE one (persisted marker) and the current config is
        /// a clean persisted baseline. Refuses invalid configs or unsafe names.</summary>
        public bool SaveProfile(string name)
        {
            if (!ProfileStore.IsValidName(name, out var nameError))
            {
                ErrorMessage = nameError;
                IsErrorVisible = true;
                return false;
            }
            if (!Validate(Config, out var validationError))
            {
                ErrorMessage = validationError;
                IsErrorVisible = true;
                return false;
            }
            try
            {
                var options = new JsonSerializerOptions { WriteIndented = true };
                var json = JsonSerializer.Serialize(Config, options);
                _profiles.Save(name, json);
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Failed to save profile: {ex.Message}";
                IsErrorVisible = true;
                return false;
            }
            _profiles.SetActiveProfile(name);
            ActiveProfileName = name;
            ErrorMessage = "";
            IsErrorVisible = false;
            RefreshProfiles();
            MarkPersisted();   // profile save == a full persisted baseline
            return true;
        }

        /// <summary>Load a named profile's full config into the editor (live state).
        /// Returns false and populates <see cref="ErrorMessage"/> when the profile is
        /// missing or the file cannot be parsed. The loaded profile becomes ACTIVE.</summary>
        public bool LoadProfile(string name)
        {
            if (!ProfileStore.IsValidName(name, out var nameError) || !_profiles.Exists(name))
            {
                ErrorMessage = $"Profile not found: {name}";
                IsErrorVisible = true;
                return false;
            }
            var json = _profiles.Load(name);
            if (json is null)
            {
                ErrorMessage = $"Profile not found: {name}";
                IsErrorVisible = true;
                return false;
            }
            try
            {
                var loaded = Config.FromPersistedJson(json, out _);
                Config = loaded;
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Failed to load profile: {ex.Message}";
                IsErrorVisible = true;
                return false;
            }
            _profiles.SetActiveProfile(name);
            ActiveProfileName = name;
            ErrorMessage = "";
            IsErrorVisible = false;
            // Name the banner + treat the profile as the persisted baseline (clean).
            RecordLoadedFrom(_profiles.PathFor(name), name);
            RefreshProfiles();
            return true;
        }

        /// <summary>Delete a named profile. Clears the active marker if the deleted
        /// profile was the active one. Returns false when it does not exist.</summary>
        public bool DeleteProfile(string name)
        {
            if (!ProfileStore.IsValidName(name, out _) || !_profiles.Exists(name))
            {
                ErrorMessage = $"Profile not found: {name}";
                IsErrorVisible = true;
                return false;
            }
            if (!_profiles.Delete(name))
            {
                ErrorMessage = $"Failed to delete profile: {name}";
                IsErrorVisible = true;
                return false;
            }
            if (string.Equals(ActiveProfileName, name, StringComparison.OrdinalIgnoreCase))
            {
                ActiveProfileName = "";
                _profiles.ClearActiveProfile();
            }
            ErrorMessage = "";
            IsErrorVisible = false;
            RefreshProfiles();
            return true;
        }

        /// <summary>Canonical JSON text of a config — the stable comparison key
        /// for dirty tracking (any field edit changes the output).</summary>
        public static string JsonString(Config config)
        {
            try
            {
                var options = new JsonSerializerOptions { WriteIndented = false };
                return JsonSerializer.Serialize(config, options);
            }
            catch
            {
                return "";
            }
        }

        private string JsonString() => JsonString(Config);

        /// <summary>True when the current in-memory config differs from the last
        /// persisted baseline — i.e. there are unsaved changes.</summary>
        public bool IsDirty
        {
            get
            {
                var current = JsonString();
                return current != "" && current != _persistedJson;
            }
        }

        /// <summary>Inverse of <see cref="IsDirty"/> (the save-state is clean).</summary>
        public bool IsClean => !IsDirty;

        /// <summary>True once a config has been loaded from a file (Load/AutoLoad/Import).</summary>
        public bool HasLoadedFromFile => _loadedFromFile;

        /// <summary>What the loaded-config banner reports as active — the file
        /// name when one was loaded, "Defaults" otherwise.</summary>
        public string LoadedConfigName => _loadedConfigName;

        /// <summary>Record that the current in-memory config is exactly what is on
        /// disk (a successful Save) — clears the dirty flag.</summary>
        public void MarkPersisted()
        {
            _persistedJson = JsonString();
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(IsClean));
        }

        /// <summary>Record a config loaded from a file (Load / import / app-start
        /// auto-load) as the new persisted baseline and name the banner.</summary>
        public void RecordLoadedFrom(string path, string displayName)
        {
            _loadedFromFile = true;
            _loadedConfigName = string.IsNullOrWhiteSpace(displayName) ? path : displayName;
            MarkPersisted();
        }

        /// <summary>Drop the file badge back to built-in defaults (fresh start / Reset).</summary>
        public void RecordDefaults()
        {
            _loadedFromFile = false;
            _loadedConfigName = "Defaults";
            MarkPersisted();
        }

        private Config _config = new Config();
        public Config Config
        {
            get => _config;
            set
            {
                if (_config != value)
                {
                    _config = value;
                    SyncEffectItems();
                    SyncStatusFlagTriggerItems();
                    SyncVoiceItems();
                    RebuildOpenEditor();
                    OnPropertyChanged();
                    // t_85278799: the MOZA event toggles bind to derived properties on
                    // this VM, so a whole Config swap (Load/Import/app-start auto-load)
                    // must re-advertise them or the UI would keep showing the previous
                    // toggle state.
                    RefreshMozaBindings();
                }
            }
        }

        // ---- MOZA native ED event toggles (t_c2893dab / per-event opt-in t_85278799) ----
        // Backed by VM properties (not direct Config.MozaEvents.* bindings) so flipping
        // a toggle refreshes the Configured-Actions suppression rows immediately — the
        // dimming must agree with what the engine will actually suppress/fire. Each
        // getter/setter is the two-way surface the UI CheckBox binds to; the setter also
        // persists into the same Config.MozaEvents surface the engine maps from.

        public bool MozaFsdStartup
        { get => Config.MozaEvents.FsdStartup; set { if (Config.MozaEvents.FsdStartup == value) return; Config.MozaEvents.FsdStartup = value; OnPropertyChanged(); RefreshSuppression(); } }

        public bool MozaHyperspaceJump
        { get => Config.MozaEvents.HyperspaceJump; set { if (Config.MozaEvents.HyperspaceJump == value) return; Config.MozaEvents.HyperspaceJump = value; OnPropertyChanged(); RefreshSuppression(); } }

        public bool MozaFsdShutdown
        { get => Config.MozaEvents.FsdShutdown; set { if (Config.MozaEvents.FsdShutdown == value) return; Config.MozaEvents.FsdShutdown = value; OnPropertyChanged(); RefreshSuppression(); } }

        public bool MozaOrbitalCruise
        { get => Config.MozaEvents.OrbitalCruise; set { if (Config.MozaEvents.OrbitalCruise == value) return; Config.MozaEvents.OrbitalCruise = value; OnPropertyChanged(); RefreshSuppression(); } }

        public bool MozaLandingGear
        { get => Config.MozaEvents.LandingGear; set { if (Config.MozaEvents.LandingGear == value) return; Config.MozaEvents.LandingGear = value; OnPropertyChanged(); RefreshSuppression(); } }

        public bool MozaOverheatWarning
        { get => Config.MozaEvents.OverheatWarning; set { if (Config.MozaEvents.OverheatWarning == value) return; Config.MozaEvents.OverheatWarning = value; OnPropertyChanged(); RefreshSuppression(); } }

        public bool MozaSystemShutdown
        { get => Config.MozaEvents.SystemShutdown; set { if (Config.MozaEvents.SystemShutdown == value) return; Config.MozaEvents.SystemShutdown = value; OnPropertyChanged(); RefreshSuppression(); } }

        public bool MozaWeaponHardpoint
        { get => Config.MozaEvents.WeaponHardpoint; set { if (Config.MozaEvents.WeaponHardpoint == value) return; Config.MozaEvents.WeaponHardpoint = value; OnPropertyChanged(); RefreshSuppression(); } }

        /// <summary>Re-advertise every derived MOZA binding after a whole Config swap, so the
        /// radio pair AND the eight toggle CheckBoxes reflect the loaded config.</summary>
        private void RefreshMozaBindings()
        {
            OnPropertyChanged(nameof(MozaFsdStartup));
            OnPropertyChanged(nameof(MozaHyperspaceJump));
            OnPropertyChanged(nameof(MozaFsdShutdown));
            OnPropertyChanged(nameof(MozaOrbitalCruise));
            OnPropertyChanged(nameof(MozaLandingGear));
            OnPropertyChanged(nameof(MozaOverheatWarning));
            OnPropertyChanged(nameof(MozaSystemShutdown));
            OnPropertyChanged(nameof(MozaWeaponHardpoint));
        }

        /// <summary>Whether an effect id is suppressed at runtime (t_85278799): MOZA fires
        /// all 8 ED events natively, so by default our engine SKIPS every overlapping
        /// recipe; enabling a MOZA toggle TAKES that event OVER from MOZA, removing its
        /// overlaps from the suppressed set so OUR engine fires them instead. Mirrors
        /// the ConfigMapper suppression set exactly, so the Configured Actions table
        /// always agrees with what the engine will actually fire.</summary>
        public bool IsEffectSuppressed(string id)
            => Config.MozaEvents.SuppressedOverlappingOurEffectIds().Contains(id);

        /// <summary>Re-evaluate the suppressed state of every Configured Actions row
        /// after a MOZA toggle changes (or a row is added/removed).</summary>
        private void RefreshSuppression()
        {
            foreach (var item in EffectItems)
                item.RefreshSuppression();
        }

        /// <summary>
        /// Editable wrappers over <see cref="Config.Effects"/>. The Effects ItemsControl binds
        /// to this collection; each row writes back into the SDD-8 <see cref="Effect"/> record.
        /// </summary>
        public ObservableCollection<EffectItemViewModel> EffectItems { get; } = new();

        private void SyncEffectItems()
        {
            EffectItems.Clear();
            var index = 0;
            foreach (var effect in _config.Effects)
            {
                EffectItems.Add(new EffectItemViewModel(this, effect, index));
                index++;
            }
            RefreshSuppression();
            ReorderEffectsByEnabled();
        }

        /// <summary>Stable order: enabled rows above disabled rows, preserving the
        /// existing relative order within each group (UI pass). Called after any
        /// collection population AND after an Enabled toggle so the invariant holds
        /// live — the operator toggling a checkbox re-buckets the row immediately.</summary>
        public void ReorderEffectsByEnabled()
        {
            var ordered = EffectItems.OrderBy(it => it.IsActive ? 0 : 1).ToList();
            for (var target = 0; target < ordered.Count; target++)
            {
                var desired = ordered[target];
                if (!ReferenceEquals(EffectItems[target], desired))
                    EffectItems.Move(EffectItems.IndexOf(desired), target);
            }
            // The flat list is the source of truth; re-derive the grouped EVENTS
            // presentation from it so enabled-above-disabled (globally sorted) is
            // preserved WITHIN every subcategory too.
            RebuildEffectGroups();
        }

        private void RefreshEffectIndices()
        {
            for (var i = 0; i < EffectItems.Count; i++)
                EffectItems[i].Index = i;
        }

        // ---- Status Flag triggers (t_b3e5a391) --------------------------------
        /// <summary>
        /// Editable wrappers over <see cref="Config.StatusFlagTriggers"/> — one row
        /// per enumerated Status.json flag (Flags + Flags2). Each row writes back into
        /// the SDD config dictionary keyed by the canonical flag name. The section is
        /// opt-in: a flag is only forwarded to the engine when its Enabled is ON.
        /// </summary>
        public ObservableCollection<StatusFlagTriggerItemViewModel> StatusFlagTriggerItems { get; } = new();

        private void SyncStatusFlagTriggerItems()
        {
            // Defensive: an old config file written before t_b3e5a391 has no
            // statusFlagTriggers section and deserializes the dictionary to null
            // (should not happen — the property self-seeds — but never NRE the UI).
            if (_config.StatusFlagTriggers is null)
                _config.StatusFlagTriggers = Config.DefaultStatusFlagTriggers();
            StatusFlagTriggerItems.Clear();
            foreach (var (flag, trigger) in _config.StatusFlagTriggers)
                StatusFlagTriggerItems.Add(new StatusFlagTriggerItemViewModel(this, flag, trigger));
            ReorderStatusFlagTriggersByEnabled();
        }

        /// <summary>Stable order: enabled flag rows above disabled ones, preserving
        /// relative order within each group (UI pass). Re-applied after any populating
        /// sync and after an Enabled toggle so the invariant holds live.</summary>
        public void ReorderStatusFlagTriggersByEnabled()
        {
            var ordered = StatusFlagTriggerItems.OrderBy(it => it.IsActive ? 0 : 1).ToList();
            for (var target = 0; target < ordered.Count; target++)
            {
                var desired = ordered[target];
                if (!ReferenceEquals(StatusFlagTriggerItems[target], desired))
                    StatusFlagTriggerItems.Move(StatusFlagTriggerItems.IndexOf(desired), target);
            }
            // Re-derive the grouped STATUS FLAGS presentation from the flat list
            // (see <see cref="RebuildEffectGroups"/> for the same rationale).
            RebuildFlagGroups();
        }

        // ---- 4-Layer categorization (Configure UI — pure presentation) -------
        // The Configure tab's "Configured Actions" area is grouped into four layers:
        // PRIMITIVES (read-only SDK palette), VOICES, STATUS FLAGS (7 subcategories)
        // and EVENTS (5 subcategories). The ENGINE does not change — this grouping is
        // display-only. The EVENTS layer groups the Configured Actions rows
        // (<see cref="EffectItems"/>) and the STATUS FLAGS layer groups
        // (<see cref="StatusFlagTriggerItems"/>). Each <paramref name="...CategoryMap"/>
        // is item-id → subcategory label; an id not in the map defaults to
        // <see cref="OtherCategory"/> so nothing is ever lost.
        public const string OtherCategory = "Other";

        /// <summary>Display order of the EVENTS subcategories (last = Other).</summary>
        public static readonly IReadOnlyList<string> EffectCategoryOrder = new[]
        {
            "FSD / Jump / Supercruise",
            "Docking / Landing",
            "Combat / Damage",
            "SRV / Vehicle",
            "Craft / Equipment",
            OtherCategory,
        };

        /// <summary>Display order of the STATUS FLAGS subcategories (last = Other).</summary>
        public static readonly IReadOnlyList<string> FlagCategoryOrder = new[]
        {
            "Ship Systems",
            "Flight State",
            "Heat / Fuel / Condition",
            "Shields / Combat",
            "SRV / Vehicle",
            "Craft / Role",
            "On-Foot",
            OtherCategory,
        };

        /// <summary>EVENTS item-id → subcategory (journal events). Case-insensitive keys.</summary>
        private static readonly IReadOnlyDictionary<string, string> EffectCategoryMap =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // FSD / Jump / Supercruise
                ["StartJump"] = "FSD / Jump / Supercruise",
                ["FSDCharge"] = "FSD / Jump / Supercruise",
                ["FSDJump"] = "FSD / Jump / Supercruise",
                ["SpaceTurbulence"] = "FSD / Jump / Supercruise",
                ["SupercruiseEntry"] = "FSD / Jump / Supercruise",
                ["SupercruiseExit"] = "FSD / Jump / Supercruise",
                // Docking / Landing
                ["DockingRequested"] = "Docking / Landing",
                ["DockingGranted"] = "Docking / Landing",
                ["DockingDenied"] = "Docking / Landing",
                ["DockingCancelled"] = "Docking / Landing",
                ["DockingTimeout"] = "Docking / Landing",
                ["Touchdown"] = "Docking / Landing",
                ["Liftoff"] = "Docking / Landing",
                ["Docked"] = "Docking / Landing",
                ["Undocked"] = "Docking / Landing",
                ["ApproachSettlement"] = "Docking / Landing",
                ["ApproachBody"] = "Docking / Landing",
                ["FuelScoop"] = "Docking / Landing",
                // Combat / Damage
                ["HullDamage"] = "Combat / Damage",
                ["HeatDamage"] = "Combat / Damage",
                ["UnderAttack"] = "Combat / Damage",
                ["Interdicted"] = "Combat / Damage",
                ["Interdiction"] = "Combat / Damage",
                ["EscapeInterdiction"] = "Combat / Damage",
                ["Died"] = "Combat / Damage",
                ["CockpitBreached"] = "Combat / Damage",
                // SRV / Vehicle
                ["LaunchSRV"] = "SRV / Vehicle",
                ["DockSRV"] = "SRV / Vehicle",
                // Craft / Equipment
                ["LaunchFighter"] = "Craft / Equipment",
                ["DockFighter"] = "Craft / Equipment",
                ["LaunchDrone"] = "Craft / Equipment",
                ["MaterialCollected"] = "Craft / Equipment",
            };

        /// <summary>STATUS FLAGS flag-id → subcategory. Case-insensitive keys.</summary>
        private static readonly IReadOnlyDictionary<string, string> FlagCategoryMap =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // Ship Systems
                ["Gear"] = "Ship Systems",
                ["Hardpoints"] = "Ship Systems",
                ["CargoScoop"] = "Ship Systems",
                ["FsdCharging"] = "Ship Systems",
                ["FsdCooldown"] = "Ship Systems",
                ["SilentRunning"] = "Ship Systems",
                ["NightVision"] = "Ship Systems",
                ["Lights"] = "Ship Systems",
                ["Scooping"] = "Ship Systems",
                // Flight State
                ["Supercruise"] = "Flight State",
                ["GlideMode"] = "Flight State",
                ["FlightAssistOff"] = "Flight State",
                ["MassLocked"] = "Flight State",
                ["HasLatLong"] = "Flight State",
                ["BeingInterdicted"] = "Flight State",
                ["IsInDanger"] = "Flight State",
                ["fsdJump"] = "Flight State",
                ["FsdHyperdriveCharging"] = "Flight State",
                ["AltitudeFromAverageRadius"] = "Flight State",
                // Heat / Fuel / Condition
                ["Overheating"] = "Heat / Fuel / Condition",
                ["HeatDamage"] = "Heat / Fuel / Condition",
                ["LowFuel"] = "Heat / Fuel / Condition",
                ["Cold"] = "Heat / Fuel / Condition",
                ["Hot"] = "Heat / Fuel / Condition",
                ["VeryCold"] = "Heat / Fuel / Condition",
                ["VeryHot"] = "Heat / Fuel / Condition",
                ["LowOxygen"] = "Heat / Fuel / Condition",
                ["LowHealth"] = "Heat / Fuel / Condition",
                ["BreathableAtmosphere"] = "Heat / Fuel / Condition",
                // Shields / Combat
                ["Shields"] = "Shields / Combat",
                // SRV / Vehicle
                ["SrvHandbrake"] = "SRV / Vehicle",
                ["SrvUsingTurretView"] = "SRV / Vehicle",
                ["SrvTurretRetracted"] = "SRV / Vehicle",
                ["SrvDriveAssist"] = "SRV / Vehicle",
                ["srvHighBeam"] = "SRV / Vehicle",
                ["InSRV"] = "SRV / Vehicle",
                // Craft / Role
                ["InMainShip"] = "Craft / Role",
                ["InFighter"] = "Craft / Role",
                ["InWing"] = "Craft / Role",
                ["InMulticrew"] = "Craft / Role",
                ["InTaxi"] = "Craft / Role",
                ["Docked"] = "Craft / Role",
                ["Landed"] = "Craft / Role",
                // On-Foot
                ["OnFoot"] = "On-Foot",
                ["OnFootInStation"] = "On-Foot",
                ["OnFootOnPlanet"] = "On-Foot",
                ["OnFootInHangar"] = "On-Foot",
                ["OnFootSocialSpace"] = "On-Foot",
                ["OnFootExterior"] = "On-Foot",
                ["AimDownSight"] = "On-Foot",
            };

        /// <summary>Category label for an id, or <see cref="OtherCategory"/> when unmapped.</summary>
        private static string CategoryOf(string id, IReadOnlyDictionary<string, string> map)
        {
            if (id is not null && map.TryGetValue(id, out var cat))
                return cat;
            return OtherCategory;
        }

        /// <summary>EVENTS (Configured Actions) rows grouped by subcategory, in
        /// <see cref="EffectCategoryOrder"/> order with Other last. Built from the
        /// flat <see cref="EffectItems"/> (already enabled-above-disabled), so each
        /// subcategory inherits the enabled-first ordering. Purely presentational.</summary>
        public ObservableCollection<EffectCategoryGroup> EffectGroups { get; } = new();

        /// <summary>STATUS FLAGS rows grouped by subcategory, in
        /// <see cref="FlagCategoryOrder"/> order with Other last. Purely presentational.</summary>
        public ObservableCollection<StatusFlagCategoryGroup> FlagGroups { get; } = new();

        /// <summary>Rebuild <see cref="EffectGroups"/> from the flat EffectItems list,
        /// dropping empty subcategories (items the config does not contain are not shown).</summary>
        private void RebuildEffectGroups()
        {
            EffectGroups.Clear();
            foreach (var cat in EffectCategoryOrder)
            {
                var list = EffectItems
                    .Where(it => CategoryOf(it.Id, EffectCategoryMap) == cat)
                    .ToList();
                if (list.Count == 0) continue;
                var group = new EffectCategoryGroup(cat);
                foreach (var it in list) group.Items.Add(it);
                EffectGroups.Add(group);
            }
        }

        /// <summary>Rebuild <see cref="FlagGroups"/> from the flat StatusFlagTriggerItems list,
        /// dropping empty subcategories.</summary>
        private void RebuildFlagGroups()
        {
            FlagGroups.Clear();
            foreach (var cat in FlagCategoryOrder)
            {
                var list = StatusFlagTriggerItems
                    .Where(it => CategoryOf(it.Flag, FlagCategoryMap) == cat)
                    .ToList();
                if (list.Count == 0) continue;
                var group = new StatusFlagCategoryGroup(cat);
                foreach (var it in list) group.Items.Add(it);
                FlagGroups.Add(group);
            }
        }

        // ---- Named voices — live test (t_e03753ef V4) -----------------------
        /// <summary>
        /// Read-only rows for the per-voice ▶ Test surface: one per named voice in
        /// <see cref="Config.Voices"/> (the seed library + any operator edits). Each
        /// row shows the display name, id, composition and the timing a test runs.
        /// </summary>
        public ObservableCollection<VoiceItemViewModel> VoiceItems { get; } = new();

        private void SyncVoiceItems()
        {
            // Defensive: an old config file written before V0 has no "voices:"
            // section — the property self-seeds, but never NRE the UI.
            if (_config.Voices is null)
                _config.Voices = new Dictionary<string, EdMoza.Harness.Models.Voice>(
                    EdMoza.Harness.Engine.VoiceLibrary.Seed(),
                    StringComparer.OrdinalIgnoreCase);
            VoiceItems.Clear();
            foreach (var (id, voice) in _config.Voices.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                VoiceItems.Add(new VoiceItemViewModel(this, id, voice));
            VoiceOptions.Clear();
            VoiceOptions.Add(NoVoice); // "(none)" = no assignment, first in every dropdown
            foreach (var (id, _) in _config.Voices.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                VoiceOptions.Add(id);
            // The Type pulldown's voice section mirrors the same live voice library.
            RebuildTypeChoices();
        }

        // ---- V5 editor (t_a6c644c1) --------------------------------
        /// <summary>The sentinel value for "no voice assigned" in the event/flag
        /// assignment dropdowns — a real option in <see cref="VoiceOptions"/> that
        /// maps to NO config binding (removing the key) when selected.</summary>
        public const string NoVoice = "(none)";

        // ---- Type pulldown voices (fix 3) -----------------------------------
        /// <summary>Prefix of a Type-option entry that selects a named voice rather
        /// than an SDK primitive, e.g. "voice: gear_down". Choosing such an entry in a
        /// row's Type column binds that voice to the event/flag (via the existing
        /// BoundVoice infrastructure) so the row plays the whole voice.</summary>
        public const string VoiceTypePrefix = "voice:";

        /// <summary>The voice id a <c>voice:</c> Type entry selects, or "" for an
        /// unparseable/plain-voice token (no specific binding).</summary>
        public static string VoiceIdFromTypeToken(string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return "";
            var t = token!.Trim();
            if (!t.StartsWith(VoiceTypePrefix, StringComparison.OrdinalIgnoreCase)) return "";
            var id = t.Substring(VoiceTypePrefix.Length).Trim();
            return id;
        }

        /// <summary>
        /// What a row's Type pulldown may select: the SDK primitive type tokens
        /// (constant/ramp/square/…) PLUS a "voice: &lt;id&gt;" option for every named
        /// voice in the config, so a journal-event or status-flag row can have its
        /// Type set to play a whole named voice. This COMPLEMENTS the separate per-row
        /// Voice ComboBox column (BoundVoice) — both bind the voice; the Type option is
        /// a second, discoverable way to do it (and reflecting a bound voice as
        /// <c>voice: &lt;id&gt;</c> in Type). Built from <see cref="Config.Voices"/>.
        /// </summary>
        public ObservableCollection<string> TypeChoices { get; } = new();

        /// <summary>Rebuild <see cref="TypeChoices"/> = SDK primitives first, then a
        /// <c>voice: &lt;id&gt;</c> entry per defined voice. Called on construction and
        /// after every voice sync so the pulldown matches the live library.</summary>
        private void RebuildTypeChoices()
        {
            TypeChoices.Clear();
            foreach (var t in System.Enum.GetNames(typeof(EffectType)))
                TypeChoices.Add(t);
            if (_config.Voices is null) return;
            foreach (var id in _config.Voices.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                TypeChoices.Add(VoiceTypePrefix + " " + id.Key);
        }

        // ---- Enabled-state reconciliation (fix 2) ---------------------------
        // The Configure screen's "active" determination reflects REAL usage, not just
        // the persisted opt-in Enabled flag: a journal/flag row that is firing via a
        // dedicated engine voice seam, or has a named voice bound, or overlaps an
        // ENABLED (taken-over) MOZA ED event, is treated as ACTIVE — shown in the
        // active (non-greyed) group. This is display/reconciliation ONLY; the
        // persisted config Enabled value is untouched.

        /// <summary>Status flags that the engine fires via a DEDICATED voice seam
        /// regardless of the opt-in statusFlagTriggers.Enabled toggle (the operator's
        /// live seams). Used by the reconciliation so these rows are never shown as
        /// "all off" when they are in fact firing live.</summary>
        public static readonly IReadOnlySet<string> DedicatedVoiceSeamFlags = new HashSet<string>(
            new[]
            {
                "Gear", "Hardpoints", "CargoScoop", "FsdCharging", "FsdCooldown",
                "Overheating", "Supercruise", "GlideMode", "Scooping", "MassLocked", "Shields",
            },
            StringComparer.OrdinalIgnoreCase);

        /// <summary>True when an ENABLED (taken-over) MOZA ED event covers the given
        /// effect/flag id — i.e. our engine fires that overlap itself (its MOZA toggle
        /// is ON), so the row is genuinely active. Mirrors the same overlap set the
        /// suppression uses; a taken-over row is never suppressed AND is active.</summary>
        public bool IsMozaTakeoverActiveFor(string idOrFlag)
        {
            if (string.IsNullOrWhiteSpace(idOrFlag)) return false;
            foreach (var ev in MozaEvents.All)
            {
                var overlaps = false;
                foreach (var o in ev.OverlappingOurEffects)
                {
                    if (string.Equals(o, idOrFlag, StringComparison.OrdinalIgnoreCase))
                    {
                        overlaps = true;
                        break;
                    }
                }
                if (overlaps && Config.MozaEvents.IsEnabled(ev))
                    return true;
            }
            return false;
        }

        /// <summary>The voice id currently open in the editor ("" = none).</summary>
        private string _editorVoiceId = "";

        /// <summary>The voice id currently open in the editor ("" = editor closed).</summary>
        public string EditorVoiceId
        {
            get => _editorVoiceId;
            private set
            {
                if (_editorVoiceId == value) return;
                _editorVoiceId = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VoiceEditor));
                OnPropertyChanged(nameof(IsVoiceEditorOpen));
            }
        }

        /// <summary>True while a voice is open in the editor panel.</summary>
        public bool IsVoiceEditorOpen => !string.IsNullOrEmpty(_editorVoiceId);

        /// <summary>The live editor for the currently-open voice (null when closed).</summary>
        public VoiceEditorViewModel? VoiceEditor { get; private set; }

        /// <summary>All voice ids, for the event/flag assignment dropdowns (both choice lists —
        /// assignable voices share one list; a blank row = NoVoice = no assignment).
        /// Built by <see cref="SyncVoiceItems"/> from the config voices section.
        /// </summary>
        public ObservableCollection<string> VoiceOptions { get; } = new();

        /// <summary>
        /// Snapshot of the voice as it was the moment the editor opened (or a new voice
        /// was created). The editor WRITES THROUGH to Config.Voices live on every edit,
        /// so "Cancel" must restore this pristine copy to Config.Voices to discard the
        /// unsaved edits. Record data is immutable (the editor rebuilds NEW Voice/step
        /// instances via BuildVoice — it never mutates a record in place), so holding the
        /// reference is safe: it cannot drift with subsequent edits.
        /// </summary>
        private EdMoza.Harness.Models.Voice? _editorBaselineVoice;

        /// <summary>Open a voice's editor. No-op for an unknown id (row already deleted).</summary>
        public void OpenVoice(string id)
        {
            EdMoza.Harness.Models.Voice? voice = null;
            if (!string.IsNullOrWhiteSpace(id) && _config.Voices.TryGetValue(id, out voice))
            {
                _editorBaselineVoice = voice;   // for Cancel's discard semantics
                VoiceEditor = new VoiceEditorViewModel(this, id, voice!);
                EditorVoiceId = id;
            }
        }

        /// <summary>Close the voice editor (returns to the browse list).</summary>
        public void CloseVoiceEditor()
        {
            VoiceEditor = null;
            _editorBaselineVoice = null;
            EditorVoiceId = "";
        }

        // ---- Add-new-voice + explicit Test / Cancel / Save editor actions ----
        // The operator builds a NEW voice step-by-step (empty chain, no default
        // steps), tests it on the rig, saves it to Config.Voices + disk, or cancels
        // to discard unsaved edits (restoring the open-time snapshot). Because the
        // engine reads Config.Voices live (config-no-rebuild), saving the config
        // makes the new voice both durable AND live-assignable immediately.

        /// <summary>
        /// Create a brand-new BLANK voice (empty chain — zero tracks/steps — so the
        /// operator builds it step-by-step from scratch), register it in
        /// <see cref="Config.Voices"/>, surface it in the voices list AND the
        /// event/flag assignment dropdowns, and open it in the editor ready to build.
        /// </summary>
        public void AddNewVoice()
        {
            var id = NextVoiceId();
            _config.Voices[id] = new EdMoza.Harness.Models.Voice(
                id, "auto", Array.Empty<EdMoza.Harness.Models.VoiceTrack>());
            SyncVoiceItems();          // rebuild list rows + VoiceOptions + TypeChoices
            OpenVoice(id);             // open the empty chain in the editor right away
        }

        /// <summary>Pick a fresh, non-colliding voice id of the form <c>voice_&lt;n&gt;</c>.</summary>
        private string NextVoiceId()
        {
            var existing = new HashSet<string>(_config.Voices.Keys, StringComparer.OrdinalIgnoreCase);
            int n = 1;
            while (existing.Contains("voice_" + n)) n++;
            return "voice_" + n;
        }

        /// <summary>
        /// t_f697b212 — delete a named voice (user-created or seeded) and clean EVERY
        /// reference to it. Removing the voice from Config.Voices is safe while the
        /// engine runs (a playing voice keeps playing until release — the same rule as
        /// the Test buttons), so this NEVER gates on or touches engine state. It also
        /// drops every Config.VoiceBindings entry that pointed at the voice (event ids
        /// and "{flag}:{ON|OFF}" transition keys), which resets the affected event and
        /// status-flag rows back to their flat primitive, then rebuilds the voice list,
        /// the assignment dropdowns and the Type pulldown. Config re-load/de-seed never
        /// re-adds a removed voice (the voices section only self-seeds when absent).
        /// </summary>
        public void DeleteVoice(VoiceItemViewModel voice)
        {
            if (voice is null || string.IsNullOrWhiteSpace(voice.Id)) return;
            var id = voice.Id;

            // Deleting the voice currently open in the editor: close it FIRST so a
            // stale editor never keeps editing a removed voice (its Save/Cancel would
            // otherwise fight the delete). The operator already confirmed the action.
            if (IsVoiceEditorOpen && string.Equals(_editorVoiceId, id, StringComparison.OrdinalIgnoreCase))
                CloseVoiceEditor();

            if (!_config.Voices.Remove(id)) return;   // unknown/already-removed → nothing to delete

            // Snapshot every binding that pointed at this voice BEFORE removing, so the
            // affected event and status-flag rows can be refreshed after the map is clean.
            var boundKeys = new List<string>();
            foreach (var (key, value) in _config.VoiceBindings)
            {
                if (!string.IsNullOrWhiteSpace(value)
                    && string.Equals(value, id, StringComparison.OrdinalIgnoreCase))
                    boundKeys.Add(key);
            }
            foreach (var key in boundKeys) _config.VoiceBindings.Remove(key);

            // Affected EVENT rows: any Configured-Action whose id was a bound key.
            foreach (var item in EffectItems.Where(it =>
                     boundKeys.Contains(it.Id, StringComparer.OrdinalIgnoreCase)))
                item.RefreshVoiceState();

            // Affected STATUS-FLAG rows: any flag whose transition binding key(s) were bound.
            foreach (var item in StatusFlagTriggerItems.Where(it => it.UsesAnyBindingKey(boundKeys)))
                item.RefreshVoiceState();

            // Rebuild the voice list + assignment dropdowns + Type pulldown (drops the
            // deleted id everywhere; the affected rows fall back to their flat primitive
            // because their bindings are gone).
            SyncVoiceItems();

            RequestStatusMessage($"Deleted voice '{voice.Name}' (\"{id}\") — removed it from every event/flag assignment.");
        }

        /// <summary>The editor's Test action: fire the voice as it currently sits in the
        /// editor on the rig. Edits already write through to Config.Voices[id], so firing
        /// by id tests the CURRENT edited state (no rebuild, no snapshot staleness).</summary>
        public void RequestVoiceEditorTest()
        {
            if (IsVoiceEditorOpen) RequestVoiceTest(_editorVoiceId);
        }

        /// <summary>
        /// The editor's Cancel action: close the editor DISCARDING unsaved edits —
        /// restore the open-time snapshot into Config.Voices and refresh the list row,
        /// so nothing typed in the editor persists.
        /// </summary>
        public void CancelVoiceEditor()
        {
            if (!IsVoiceEditorOpen) return;
            if (_editorBaselineVoice is not null && !string.IsNullOrEmpty(_editorVoiceId)
                && _config.Voices.ContainsKey(_editorVoiceId))
                _config.Voices[_editorVoiceId] = _editorBaselineVoice;
            RefreshVoiceRow(_editorVoiceId);
            CloseVoiceEditor();
        }

        /// <summary>
        /// The editor's Save action: commit the current editor state (write-through to
        /// Config.Voices already), persist the whole config to disk so it survives reload,
        /// then close the editor. The running engine picks the saved voice up live because
        /// Config.Voices is its source of truth (config-no-rebuild).
        /// </summary>
        /// <param name="path">Optional explicit path (tests). Null/empty → the default
        /// config path, exactly like the Configure screen's Save Configuration button.</param>
        public bool SaveVoiceEditor(string? path = null)
        {
            if (!IsVoiceEditorOpen) return false;
            VoiceEditor?.Persist();          // ensure the editor state is committed to Config.Voices
            var ok = Save(string.IsNullOrWhiteSpace(path) ? "config.json" : path);
            CloseVoiceEditor();
            return ok;
        }

        /// <summary>
        /// After a whole-Config swap (Load/Import/app-start auto-load), rebuild an
        /// open editor from the NEW config so it shows what the config now holds
        /// (config-no-rebuild: shown == run). A swap where the voice vanished simply
        /// leaves the editor on its last state; the list is authoritative.
        /// </summary>
        private void RebuildOpenEditor()
        {
            if (!IsVoiceEditorOpen || VoiceEditor is null) return;
            if (_config.Voices.TryGetValue(_editorVoiceId, out var voice))
                VoiceEditor.RebuildFrom(voice);
        }

        /// <summary>
        /// Refresh a list row after the operator edits its voice in the editor (the
        /// row's timing/composition summary must show the EDITED voice, config-no-rebuild).
        /// </summary>
        public void RefreshVoiceRow(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            EdMoza.Harness.Models.Voice? voice = null;
            if (!_config.Voices.TryGetValue(id, out voice)) return;
            var row = VoiceItems.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                VoiceItems.Add(new VoiceItemViewModel(this, id, voice!));
                return;
            }
            row.Refresh(voice!);
        }

        /// <summary>Appends a fully-specified SDD-8 effect (and its editable row) to the
        /// configuration. The dialog path passes the operator-named/parameterized effect
        /// here; the name is what lets it match an observed diagnostics signal.</summary>
        public void AddEffect(Effect effect)
        {
            if (effect is null) throw new ArgumentNullException(nameof(effect));
            _config.Effects.Add(effect);
            EffectItems.Add(new EffectItemViewModel(this, effect, EffectItems.Count));
            RebuildEffectGroups();
        }

        /// <summary>Appends a default effect (backwards-compatible no-argument form;
        /// the UI's primary path is the Add-Effect dialog, which supplies a named effect
        /// via the <see cref="AddEffect(Effect)"/> overload).</summary>
        public void AddEffect()
        {
            AddEffect(new Effect(
                "NewEffect",
                true,
                EffectType.sine,
                0.50,
                300,
                EffectAxis.both,
                new[] { 0, 0 },
                new EffectEnvelope(0.4, 0.2, 30, 60)
            ));
        }

        /// <summary>Removes an SDD-8 effect (and its editable row) from the configuration.</summary>
        public void RemoveEffect(Effect effect)
        {
            _config.Effects.Remove(effect);
            for (var i = EffectItems.Count - 1; i >= 0; i--)
            {
                if (EffectItems[i].Effect == effect)
                {
                    EffectItems.RemoveAt(i);
                    break;
                }
            }
            // t_f697b212 — the row is gone, so drop EVERY reference the deleted event id
            // owned: its voice binding (Config.VoiceBindings[eventId]) and any status-flag
            // transition binding under the id ("{eventId}:ON"/"{eventId}:OFF", which
            // shares the catalog id namespace — e.g. HeatDamage is both an event and a
            // flag). Fresh RemoveEffect calls removed the flat Effect but left these stale,
            // so the engine could keep resolving a voice for an event that no longer exists.
            if (!string.IsNullOrWhiteSpace(effect.Id))
            {
                _config.VoiceBindings.Remove(effect.Id);
                _config.VoiceBindings.Remove(effect.Id + ":ON");
                _config.VoiceBindings.Remove(effect.Id + ":OFF");
                // Refresh any status-flag row whose transition binding was cleaned out so
                // it falls back to its flat effect display immediately.
                var cleaned = new[] { effect.Id + ":ON", effect.Id + ":OFF" };
                foreach (var item in StatusFlagTriggerItems.Where(it => it.UsesAnyBindingKey(cleaned)))
                    item.RefreshVoiceState();
            }
            RefreshEffectIndices();
            RebuildEffectGroups();
        }

        // ---- Device auto-reconnect (two-way editing of the int[] entries) ----
        public int DeviceAutoReconnect0
        {
            get => Config.Device.AutoReconnectMs.Length > 0 ? Config.Device.AutoReconnectMs[0] : 0;
            set { if (Config.Device.AutoReconnectMs.Length > 0) Config.Device.AutoReconnectMs[0] = value; }
        }

        public int DeviceAutoReconnect1
        {
            get => Config.Device.AutoReconnectMs.Length > 1 ? Config.Device.AutoReconnectMs[1] : 0;
            set { if (Config.Device.AutoReconnectMs.Length > 1) Config.Device.AutoReconnectMs[1] = value; }
        }

        private string _errorMessage = "";
        public string ErrorMessage
        {
            get => _errorMessage;
            set { _errorMessage = value; OnPropertyChanged(); }
        }

        private bool _isErrorVisible = false;
        public bool IsErrorVisible
        {
            get => _isErrorVisible;
            set { _isErrorVisible = value; OnPropertyChanged(); }
        }

        private string _telemetryDirError = "";
        public string TelemetryDirError
        {
            get => _telemetryDirError;
            set { _telemetryDirError = value; OnPropertyChanged(); }
        }

        private string _logFileError = "";
        public string LogFileError
        {
            get => _logFileError;
            set { _logFileError = value; OnPropertyChanged(); }
        }

        // ---- SDD T3 validation rules -------------------------------------
        private const double MinMag = 0.0;
        private const double MaxMag = 1.0;
        private const int MaxDurationMs = 65535;

        private bool ValidateTelemetryDir(string path, out string error)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "Telemetry directory is required";
                return false;
            }

            // Environment-variable placeholders are valid; they expand at runtime.
            if (path.Contains("%USERPROFILE%") || path.Contains("%LOCALAPPDATA%"))
            {
                error = "";
                return true;
            }

            if (!Directory.Exists(path))
            {
                error = $"Telemetry directory does not exist: {path}";
                return false;
            }

            error = "";
            return true;
        }

        /// <summary>
        /// Validates the Logging File value (a full log-file PATH, not a directory)
        /// before it is persisted and before the engine starts. The FileLogSink is
        /// deliberately crash-proof — it never throws on a bad path — so without this
        /// save-time guard a wrong value fails SILENTLY (the #1 mistake is pointing
        /// the field at a bare DIRECTORY and getting no file and no error). Here we
        /// mirror the sink's own runtime steps — expand %VAR%, create the parent on
        /// demand, append-open probe — and surface a clear error if any step cannot
        /// succeed, so the mistake is caught before the engine runs instead of
        /// silently not writing.
        /// </summary>
        private bool ValidateLogFile(string path, out string error)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "Log file path is required";
                return false;
            }

            var resolved = Environment.ExpandEnvironmentVariables(path.Trim());

            // #1 mistake: a bare DIRECTORY (the sink would no-op against it).
            if (Directory.Exists(resolved))
            {
                error = $"Log file path is a directory, not a log file: {resolved}";
                return false;
            }

            try
            {
                var dir = ParentOf(resolved);
                if (dir is not null && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                // Shared-write append probe: the harness's own FileLogSink appends to
                // this file on background threads (recovery timer / ErrorHandler), so
                // a probe that opened with the File.AppendText default (FileShare.Read)
                // would DENY that concurrent writer and fail as "being used by another
                // process" on Windows — a false negative that is really a timing race,
                // not an unwritable path. A shared-write probe verifies the path is
                // writable while coexisting with the live sink.
                using var probe = new StreamWriter(new FileStream(
                    resolved, FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete));
                probe.Write("");
                probe.Flush();
            }
            catch (Exception ex)
            {
                error = $"Log file path cannot be written: {resolved} ({ex.Message})";
                return false;
            }

            error = "";
            return true;
        }

        /// <summary>Pure-string parent of a path (handles / and \ separators) — mirrors
        /// the FileLogSink's own helper so validation checks exactly what the sink does.</summary>
        private static string? ParentOf(string path)
        {
            if (path is null || path.Length == 0) return null;
            int i = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            if (i <= 0) return null;             // no separator -> relative, cwd owns it
            var dir = path.Substring(0, i);
            return dir.Length == 0 ? null : dir;
        }

        private string ValidateMasterGain(double value)
        {
            if (value < 0) return "Master gain cannot be negative";
            if (value > 10) return "Master gain cannot exceed 10.0";
            return "";
        }

        private string ValidateMemoryTelemetry(MemoryTelemetryConfig m)
        {
            if (!m.Enabled) return "";
            if (string.IsNullOrWhiteSpace(m.ProcessName))
                return "Process name is required when memory telemetry is enabled";
            if (m.SampleHz < 1) return "Memory sample Hz must be at least 1";
            if (m.SampleHz > 200) return "Memory sample Hz must not exceed 200";
            if (string.IsNullOrWhiteSpace(m.Source))
                return "An offset source is required when memory telemetry is enabled";
            // Survivor bases (memscan narrowing feed, t_eb9164be) are optional, but if the
            // field is non-empty it must parse — a malformed token is silently dropped by
            // ConfigMapper, so surface it here instead of surprising the operator at run time.
            if (!string.IsNullOrWhiteSpace(m.SurvivorBases))
            {
                var raw = m.SurvivorBases.Trim();
                int parsed = 0, total = 0;
                foreach (var tok in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    total++;
                    if (long.TryParse(tok.Trim(), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out _)) parsed++;
                }
                if (total > 0 && parsed != total)
                    return $"Survivor bases: {total - parsed} of {total} token(s) are not valid hex and will be ignored";
            }
            return "";
        }

        private bool ValidateEffect(Effect effect, out string? error)
        {
            error = null;
            if (!Enum.IsDefined(typeof(EffectType), effect.Type))
            {
                error = $"Effect '{effect.Id}': Invalid type '{effect.Type}'";
                return false;
            }
            if (effect.Mag < MinMag || effect.Mag > MaxMag)
            {
                error = $"Effect '{effect.Id}': Mag must be between {MinMag} and {MaxMag}";
                return false;
            }
            if (effect.DurationMs < 0 || effect.DurationMs > MaxDurationMs)
            {
                error = $"Effect '{effect.Id}': DurationMs must be between 0 and {MaxDurationMs}";
                return false;
            }
            if (!Enum.IsDefined(typeof(EffectAxis), effect.Axis))
            {
                error = $"Effect '{effect.Id}': Invalid axis '{effect.Axis}'";
                return false;
            }
            return true;
        }

        /// <summary>Runs the full SDD T3 validation against a configuration.</summary>
        public bool Validate(Config config, out string error)
        {
            error = "";

            // Populate per-field error text so the red indicators under each input
            // reflect the actual validation result (previously dead bindings).
            var telemetryOk = ValidateTelemetryDir(config.TelemetryDir, out var telemetryError);
            TelemetryDirError = telemetryError;
            LogFileError = "";

            if (!telemetryOk)
            {
                error = telemetryError;
                return false;
            }

            // Logging file must be a writable FILE path before save/start — the
            // FileLogSink never throws, so a bad value would otherwise fail silently.
            var logFileOk = ValidateLogFile(config.Logging.File, out var logFileError);
            LogFileError = logFileError;
            if (!logFileOk)
            {
                error = logFileError;
                return false;
            }

            var masterGainError = ValidateMasterGain(config.MasterGain);
            if (!string.IsNullOrEmpty(masterGainError))
            {
                error = masterGainError;
                return false;
            }

            var memoryError = ValidateMemoryTelemetry(config.MemoryTelemetry);
            if (!string.IsNullOrEmpty(memoryError))
            {
                error = memoryError;
                return false;
            }

            var effectsEnabled = 0;
            foreach (var effect in config.Effects)
            {
                if (effect.Enabled)
                    effectsEnabled++;

                if (!ValidateEffect(effect, out var effError))
                {
                    error = effError!;
                    return false;
                }
            }

            if (effectsEnabled == 0)
            {
                error = "At least one effect must be enabled";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Validates the current configuration and, only when it passes, writes it to disk.
        /// The validation gate lives on this save path so invalid configs never persist.
        /// A successful save records the persisted baseline, clearing the dirty indicator.
        /// </summary>
        public bool Save(string path = "config.json")
        {
            // t_efd0c8a1: route the default save path through the user-writable home
            // resolver (a no-op when the CWD is writable — the dev/test default is
            // unchanged — but redirects the read-only Program Files install default).
            path = ConfigPaths.ResolveConfigFile(path);

            // Validate first; refuse to write an invalid configuration.
            if (!Validate(Config, out var validationError))
            {
                ErrorMessage = validationError;
                IsErrorVisible = true;
                return false;
            }

            ErrorMessage = "";
            IsErrorVisible = false;

            try
            {
                var options = new JsonSerializerOptions { WriteIndented = true };
                var json = JsonSerializer.Serialize(Config, options);
                File.WriteAllText(path, json);
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Failed to save config: {ex.Message}";
                IsErrorVisible = true;
                return false;
            }

            MarkPersisted();
            return true;
        }
    }

    /// <summary>
    /// One EVENTS subcategory of the 4-layer Configure layout: a header label plus
    /// the Configured-Actions rows that fall in it. Presentational only — the rows
    /// are the same <see cref="EffectItemViewModel"/> instances the flat
    /// <see cref="ConfigureViewModel.EffectItems"/> holds (two-way bindings intact).
    /// </summary>
    public class EffectCategoryGroup
    {
        private readonly string _name;
        public EffectCategoryGroup(string name) => _name = name;
        /// <summary>The subcategory header label shown above the group's rows.</summary>
        public string Name => _name;
        /// <summary>The Configured-Actions rows in this subcategory (enabled-first).</summary>
        public ObservableCollection<EffectItemViewModel> Items { get; } = new();
    }

    /// <summary>
    /// One STATUS FLAGS subcategory of the 4-layer Configure layout: a header label
    /// plus the flag-trigger rows that fall in it. Presentational only — the rows are
    /// the same <see cref="StatusFlagTriggerItemViewModel"/> instances the flat
    /// <see cref="ConfigureViewModel.StatusFlagTriggerItems"/> holds.
    /// </summary>
    public class StatusFlagCategoryGroup
    {
        private readonly string _name;
        public StatusFlagCategoryGroup(string name) => _name = name;
        /// <summary>The subcategory header label shown above the group's rows.</summary>
        public string Name => _name;
        /// <summary>The flag rows in this subcategory (enabled-first).</summary>
        public ObservableCollection<StatusFlagTriggerItemViewModel> Items { get; } = new();
    }

    /// <summary>
    /// Editable two-way binding facade over an immutable SDD-8 <see cref="Effect"/> record.
    /// Each setter pushes a new Effect (with the edited field) back into the owning
    /// ConfigureViewModel's Config.Effects at the same index, so the in-memory config
    /// always reflects what the operator sees in the table.
    /// </summary>
    public class EffectItemViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private readonly ConfigureViewModel _owner;
        private Effect _effect;
        private int _index;

        public EffectItemViewModel(ConfigureViewModel owner, Effect effect, int index)
        {
            _owner = owner;
            _effect = effect;
            _index = index;
        }

        public Effect Effect => _effect;
        public int Index { get => _index; set { _index = value; } }

        /// <summary>
        /// Per-row Test (operator priority): fire THIS row's currently configured
        /// voice on the rig — the exact sound the operator feels when the event
        /// fires. A VOICE-BOUND row fires the whole bound named voice; a flat row
        /// fires the row's current flat effect (one-shot, via the existing
        /// <see cref="TestEffectRequested"/> seam → EffectTestFirer). Both reuse the
        /// same voice-test write path the per-voice Test button uses.
        /// </summary>
        public void RequestTest()
        {
            if (VoiceIsBound) { _owner.RequestVoiceTest(BoundVoice); return; }
            var e = _effect;
            _owner.RequestTest(EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.BuildTestSpec(
                e.Id, e.Type.ToString(), e.Mag, e.DurationMs, e.Axis.ToString(),
                e.FrequencyHz, e.Direction));
        }

        /// <summary>Replaces the underlying Effect (writes back to Config.Effects) and refreshes bindings.</summary>
        private void Replace(Effect updated)
        {
            _effect = updated;
            if (_index >= 0 && _index < _owner.Config.Effects.Count)
                _owner.Config.Effects[_index] = updated;
            OnPropertyChanged();
        }

        /// <summary>Rebuild the underlying Effect with a new voice-wide override value
        /// (fix 4). Used by the parameter setters of a VOICE-TYPE row so an edit lands
        /// on <see cref="VoiceParamOverride"/> (applied across the whole voice) instead
        /// of the flat single-step Effect field.</summary>
        private Effect VoiceScaled(Func<VoiceParamOverride, VoiceParamOverride> edit)
            => _effect with { VoiceOverride = edit(_effect.VoiceOverride ?? new VoiceParamOverride()) };

        /// <summary>Re-announce the reconciliation surface that a voice/type/param edit
        /// can affect (grouping, grey-out, and the override tip).</summary>
        private void RefreshReconciliation()
        {
            OnPropertyChanged(nameof(BoundVoice));
            OnPropertyChanged(nameof(IsVoiceType));
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsActiveChecked));
            OnPropertyChanged(nameof(RowOpacity));
            OnPropertyChanged(nameof(ParameterOverrideTip));
            OnPropertyChanged();   // Force binding refresh for OnPropertyChanged-orphaned props
        }

        private EffectEnvelope Envelope() => _effect.Envelope;

        // ---- t_c2893dab / t_85278799: MOZA-overlap suppression -------------------
        // MOZA Cockpit fires all eight predefined ED events natively, so by DEFAULT
        // (all toggles OFF) our engine suppresses every overlapping recipe at runtime
        // (ConfigMapper + the engine fire-point gate) to avoid double FFB. The
        // Configured Actions table reflects it: overlapping rows are marked suppressed
        // and greyed out. Enabling a MOZA toggle TAKES that event OVER from MOZA — it
        // removes only that event's overlaps from the suppressed set, so our engine
        // fires them instead. This is a display decision only — the row's Enabled flag
        // is untouched, so disabling the toggle again restores suppression.

        /// <summary>True when this row is suppressed because a MOZA ED event covers this
        /// effect by default (the overlapping toggle is NOT taken over).</summary>
        public bool IsSuppressed => _owner.IsEffectSuppressed(_effect.Id);

        /// <summary>
        /// True when this row is ACTUALLY active (fix 2): it is enabled in config, or a
        /// named voice is bound to it, or an ENABLED (taken-over) MOZA ED event covers its
        /// id — i.e. it genuinely fires on the rig. Display/reconciliation only: the
        /// persisted <see cref="Enabled"/> value is untouched. Drives the row grouping
        /// (active above inactive) and the row grey-out.
        /// </summary>
        public bool IsActive
        {
            get
            {
                if (_effect.Enabled) return true;
                if (VoiceIsBound) return true;
                return _owner.IsMozaTakeoverActiveFor(_effect.Id);
            }
        }

        /// <summary>True when a named voice is bound to this event (a real voice id,
        /// not NoVoice). Makes the row a voice-type row: Type shows "voice: &lt;id&gt;",
        /// and its parameter cells become a whole-voice override (fix 3/4).</summary>
        public bool VoiceIsBound
        {
            get => _owner.Config.VoiceBindings.TryGetValue(Id, out var v)
                && !string.IsNullOrWhiteSpace(v);
        }

        /// <summary>True when this row is a voice-type row — parameters edit as a
        /// VOICE-WIDE override across the whole bound voice (fix 4).</summary>
        public bool IsVoiceType => VoiceIsBound;

        /// <summary>Row opacity for the Configured Actions table: dimmed (0.5)
        /// when suppressed OR when the row is NOT actually active (the operator
        /// grey-out — inactive rows read at a glance), full otherwise.</summary>
        public double RowOpacity => (IsSuppressed || !IsActive) ? 0.5 : 1.0;

        /// <summary>Tooltip for voice-type rows' parameter cells (fix 4): explains an
        /// edit applies as a VOICE-WIDE override (all tracks &amp; steps), not one step.
        /// Null for normal (non-voice) rows so no stale tip shows.</summary>
        public string? ParameterOverrideTip => IsVoiceType
            ? "Voice parameter override: this edit applies ACROSS THE WHOLE named voice (all tracks &amp; steps), not a single step. The engine applies it voice-wide."
            : null;

        /// <summary>Re-evaluate suppression/reconciliation after a MOZA toggle changes.</summary>
        public void RefreshSuppression()
        {
            OnPropertyChanged(nameof(IsSuppressed));
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsActiveChecked));
            OnPropertyChanged(nameof(RowOpacity));
            OnPropertyChanged(nameof(IsVoiceType));
            OnPropertyChanged(nameof(ParameterOverrideTip));
        }

        /// <summary>Re-announce the row after an EXTERNAL change to Config.VoiceBindings
        /// (t_f697b212: a voice was deleted). The row's voice-mode/Type/BoundVoice bindings
        /// read the shared map live, so they must be re-raised for the UI to fall back to
        /// the flat primitive the moment its voice binding is gone.</summary>
        public void RefreshVoiceState() => RefreshReconciliation();

        // Editable label (the "logical effect id / config override key"). The operator
        // can re-name an effect to match a diagnostics signal (e.g. SrvTurret:On);
        // a blank rename is rejected so an effect never loses its identity, and a rename
        // to an id ALREADY used by another row is rejected too (two rows must never map
        // to the same Action/journal event — uniqueness is not just a dialog rule).
        public string Id
        {
            get => _effect.Id;
            set
            {
                var trimmed = value?.Trim() ?? "";
                if (trimmed.Length == 0) return;
                foreach (var other in _owner.Config.Effects)
                {
                    if (!ReferenceEquals(other, _effect)
                        && string.Equals(other.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                        return; // duplicate Action/event id — keep the current name
                }
                Replace(new Effect(trimmed, _effect.Enabled, _effect.Type, _effect.Mag, _effect.DurationMs, _effect.Axis, _effect.Direction, _effect.Envelope));
            }
        }

        public bool Enabled
        {
            get => _effect.Enabled;
            set
            {
                Replace(new Effect(_effect.Id, value, _effect.Type, _effect.Mag, _effect.DurationMs, _effect.Axis, _effect.Direction, _effect.Envelope, _effect.FrequencyHz, _effect.VoiceOverride));
                // Re-evaluate the row grey-out and re-bucket active-above-inactive live.
                OnPropertyChanged(nameof(RowOpacity));
                OnPropertyChanged(nameof(IsActive));
                _owner.ReorderEffectsByEnabled();
            }
        }

        /// <summary>
        /// The checkbox binding (t_square): reconciled so CHECKED == ACTIVE == white.
        /// The getter returns the reconciled <see cref="IsActive"/> — an active row
        /// (Enabled in config, a bound voice, an enabled MOZA take-over, or a dedicated
        /// voice-seam flag) always shows CHECKED, matching its full-opacity appearance.
        /// The setter WRITES THROUGH to the persisted <see cref="Enabled"/> (checking an
        /// inactive row sets Enabled true; unchecking an active row sets Enabled false
        /// and re-buckets it to the greyed group). This is display-only reconciliation:
        /// a dedicated voice-seam flag still fires regardless of the toggle — unchecking
        /// such a row leaves Enabled false but the row stays active (and checked).
        /// </summary>
        public bool IsActiveChecked
        {
            get => IsActive;
            set
            {
                Enabled = value;   // persists + reorders + refreshes RowOpacity
                OnPropertyChanged(nameof(IsActiveChecked));
            }
        }

        // ---- V5 event-assignment (t_a6c644c1) ----------------------------------
        /// <summary>The named voice bound to this event via Config.VoiceBindings
        /// ("" = none). Two-way: the Configured-Actions dropdown lets the operator
        /// drive which named voice the engine plays for THIS journal event. Because
        /// the binding lives in Config.VoiceBindings and the engine already resolves
        /// voice-by-event from the config (V3 closed the production gap), a change
        /// here applies with NO rebuild.</summary>
        public string BoundVoice
        {
            get => VoiceIsBound
                ? _owner.Config.VoiceBindings[Id]
                : EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.NoVoice;
            set
            {
                var key = Id;
                if (string.IsNullOrWhiteSpace(value)
                    || string.Equals(value, EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.NoVoice, StringComparison.Ordinal))
                    _owner.Config.VoiceBindings.Remove(key);
                else
                    _owner.Config.VoiceBindings[key] = value;
                // Voice assignment changes active-ness AND the voice-type override mode.
                RefreshReconciliation();
            }
        }

        /// <summary>Voice ids offered in this row's assignment dropdown.</summary>
        public System.Collections.Generic.IReadOnlyList<string> VoiceChoices => _owner.VoiceOptions;

        /// <summary>The option list for this row's Type pulldown (fix 3): the SDK
        /// primitive type tokens plus a "voice: &lt;id&gt;" entry per defined voice.</summary>
        public System.Collections.Generic.IReadOnlyList<string> TypeChoices => _owner.TypeChoices;

        /// <summary>
        /// The row's Type token. When a named voice is bound the Type reads/selects a
        /// <c>voice: &lt;id&gt;</c> entry (fix 3) so the row's Type can also drive the
        /// voice binding; otherwise it is the flat SDK primitive type. Selecting a
        /// <c>voice:</c> entry binds that voice via <see cref="BoundVoice"/> (the two
        /// columns complement each other); selecting a primitive clears any binding so
        /// the row is explicitly a flat-effect row again.
        /// </summary>
        public string TypeName
        {
            get
            {
                if (VoiceIsBound)
                    return EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.VoiceTypePrefix + " " + BoundVoice;
                return _effect.Type.ToString();
            }
            set
            {
                var voiceId = EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.VoiceIdFromTypeToken(value);
                if (!string.IsNullOrEmpty(voiceId))
                {
                    // Type=voice: bind that voice. The flat primitive Type is left
                    // unchanged as the non-voice fallback (this row is now voice-mode).
                    if (!VoiceIsBound || !string.Equals(BoundVoice, voiceId, StringComparison.OrdinalIgnoreCase))
                    {
                        _owner.Config.VoiceBindings[Id] = voiceId;
                        RefreshReconciliation();
                    }
                    return;
                }
                if (string.IsNullOrEmpty(value)) return;
                // A flat primitive type: write it and clear any voice binding (an
                // explicit primitive means "not a voice row any more").
                var wasVoice = VoiceIsBound;
                if (wasVoice) _owner.Config.VoiceBindings.Remove(Id);
                Replace(new Effect(_effect.Id, _effect.Enabled, TypeFromName(value), _effect.Mag, _effect.DurationMs, _effect.Axis, _effect.Direction, _effect.Envelope, _effect.FrequencyHz, _effect.VoiceOverride));
                if (wasVoice) RefreshReconciliation();
            }
        }

        public double Mag
        {
            get => IsVoiceType && _effect.VoiceOverride?.Mag is { } m ? m : _effect.Mag;
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { Mag = value }) : _effect with { Mag = value }); }
        }

        public int DurationMs
        {
            get => IsVoiceType && _effect.VoiceOverride?.DurationMs is { } d ? d : _effect.DurationMs;
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { DurationMs = value }) : _effect with { DurationMs = value }); }
        }

        // t_84d726f1: per-row FREQUENCY (Hz) — the "Test this effect now" harness's
        // tuning knob for periodic voices. 0 = no override (use the recipe/legacy
        // default period). Flows into the fired EffectSpec's PeriodMs.
        public double FrequencyHz
        {
            get => IsVoiceType && _effect.VoiceOverride?.FrequencyHz is { } fhz ? fhz : _effect.FrequencyHz;
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { FrequencyHz = value }) : _effect with { FrequencyHz = value }); }
        }

        public string AxisName
        {
            get
            {
                if (IsVoiceType && _effect.VoiceOverride?.Axis is { } ax) return ax;
                return _effect.Axis.ToString();
            }
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { Axis = value }) : _effect with { Axis = AxisFromName(value) }); }
        }

        public int DirectionX
        {
            get
            {
                if (IsVoiceType && _effect.VoiceOverride?.DirX is { } dx) return dx;
                return _effect.Direction.Length > 0 ? _effect.Direction[0] : 0;
            }
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { DirX = value }) : _effect with { Direction = new[] { value, DirectionY } }); }
        }

        public int DirectionY
        {
            get
            {
                if (IsVoiceType && _effect.VoiceOverride?.DirY is { } dy) return dy;
                return _effect.Direction.Length > 1 ? _effect.Direction[1] : 0;
            }
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { DirY = value }) : _effect with { Direction = new[] { DirectionX, value } }); }
        }

        // Envelope sub-fields (read/write through the SDD-8 EffectEnvelope record; components are lowercase).
        public double AttackLevel
        {
            get
            {
                if (IsVoiceType && _effect.VoiceOverride?.AttackLevel is { } al) return al;
                return Envelope().attackLevel;
            }
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { AttackLevel = value }) : _effect with { Envelope = new EffectEnvelope(value, Envelope().fadeLevel, Envelope().attackMs, Envelope().fadeMs) }); }
        }

        public double FadeLevel
        {
            get
            {
                if (IsVoiceType && _effect.VoiceOverride?.FadeLevel is { } fl) return fl;
                return Envelope().fadeLevel;
            }
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { FadeLevel = value }) : _effect with { Envelope = new EffectEnvelope(Envelope().attackLevel, value, Envelope().attackMs, Envelope().fadeMs) }); }
        }

        public int AttackMs
        {
            get
            {
                if (IsVoiceType && _effect.VoiceOverride?.AttackMs is { } am) return am;
                return Envelope().attackMs;
            }
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { AttackMs = value }) : _effect with { Envelope = new EffectEnvelope(Envelope().attackLevel, Envelope().fadeLevel, value, Envelope().fadeMs) }); }
        }

        public int FadeMs
        {
            get
            {
                if (IsVoiceType && _effect.VoiceOverride?.FadeMs is { } fms) return fms;
                return Envelope().fadeMs;
            }
            set { Replace(IsVoiceType ? VoiceScaled(o => o with { FadeMs = value }) : _effect with { Envelope = new EffectEnvelope(Envelope().attackLevel, Envelope().fadeLevel, Envelope().attackMs, value) }); }
        }

        // ---- string <-> enum mapping helpers (this C# variant has no enum.valueOf) ----
        private static EffectType TypeFromName(string name) => EffectParsers.TypeFromName(name);

        private static EffectAxis AxisFromName(string name) => EffectParsers.AxisFromName(name);
    }

    /// <summary>
    /// t_b3e5a391: one editable row of the "Status Flag triggers" section — the same
    /// voice options an effect action gets, PLUS the edge it fires on, bound to one
    /// canonical Status.json flag. Field setters write a fresh
    /// <see cref="StatusFlagTrigger"/> back into <c>Config.StatusFlagTriggers[Flag]</c>
    /// (the dictionary is the SDD surface the ConfigMapper folds into the engine).
    /// </summary>
    public class StatusFlagTriggerItemViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private readonly ConfigureViewModel _owner;
        private readonly string _flag;
        private StatusFlagTrigger _trigger;

        public StatusFlagTriggerItemViewModel(ConfigureViewModel owner, string flag, StatusFlagTrigger trigger)
        {
            _owner = owner;
            _flag = flag;
            _trigger = trigger;
        }

        /// <summary>Canonical Status.json flag name (Flags or Flags2); not editable.</summary>
        public string Flag => _flag;

        /// <summary>Writes a fresh trigger back into the config dictionary and refreshes bindings.</summary>
        private void Replace(StatusFlagTrigger updated)
        {
            _trigger = updated;
            if (_owner.Config.StatusFlagTriggers is null)
                _owner.Config.StatusFlagTriggers = Config.DefaultStatusFlagTriggers();
            _owner.Config.StatusFlagTriggers[_flag] = updated;
            OnPropertyChanged();
        }

        private StatusFlagTrigger Current()
            => _owner.Config.StatusFlagTriggers is not null
                && _owner.Config.StatusFlagTriggers.TryGetValue(_flag, out var c)
                ? c
                : _trigger;

        public StatusFlagTrigger Trigger => Current();

        /// <summary>
        /// Per-row Test (operator priority): fire THIS flag-trigger row's current
        /// configured voice on the rig — exactly what the operator feels when the flag
        /// transition fires. A VOICE-BOUND row fires the whole bound named voice; a flat
        /// row fires the row's current flat effect one-shot (via the existing
        /// <see cref="ConfigureViewModel.TestEffectRequested"/> seam → EffectTestFirer).
        /// Both reuse the same voice-test write path the per-voice Test button uses.
        /// </summary>
        public void RequestTest()
        {
            if (VoiceIsBound) { _owner.RequestVoiceTest(BoundVoice); return; }
            var c = Current();
            _owner.RequestTest(EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.BuildTestSpec(
                _flag, c.Type.ToString(), c.Mag, c.DurationMs, c.Axis.ToString(),
                c.FrequencyHz, c.Direction));
        }

        /// <summary>Rebuild the trigger with a new voice-wide override value (fix 4): a
        /// VOICE-TYPE flag row edits parameters into <see cref="VoiceParamOverride"/>
        /// (applied across the whole bound voice) rather than the flat single-step
        /// StatusFlagTrigger fields.</summary>
        private StatusFlagTrigger VoiceScaled(Func<VoiceParamOverride, VoiceParamOverride> edit)
            => Current() with { VoiceOverride = edit(Current().VoiceOverride ?? new VoiceParamOverride()) };

        /// <summary>Re-announce the reconciliation surface that a voice/type/edge/param
        /// edit can affect (grouping, grey-out, and the override tip).</summary>
        private void RefreshReconciliation()
        {
            OnPropertyChanged(nameof(BoundVoice));
            OnPropertyChanged(nameof(IsVoiceType));
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsActiveChecked));
            OnPropertyChanged(nameof(RowOpacity));
            OnPropertyChanged(nameof(ParameterOverrideTip));
            OnPropertyChanged();   // Force binding refresh for OnPropertyChanged-orphaned props
        }

        /// <summary>
        /// True when this flag row is ACTUALLY active (fix 2): enabled in config, or a
        /// named voice is bound to its transition, or it is a dedicated engine voice-seam
        /// flag, or an ENABLED (taken-over) MOZA ED event covers it. Display/reconciliation
        /// only: the persisted <see cref="Enabled"/> value is untouched. Drives the row
        /// grouping (active above inactive) and the row grey-out.
        /// </summary>
        public bool IsActive
        {
            get
            {
                if (Current().Enabled) return true;
                if (VoiceIsBound) return true;
                if (EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.DedicatedVoiceSeamFlags.Contains(_flag)) return true;
                return _owner.IsMozaTakeoverActiveFor(_flag);
            }
        }

        /// <summary>True when a named voice is bound to this flag's transition(s). Makes
        /// the row a voice-type row: Type shows "voice: &lt;id&gt;" and its parameter
        /// cells become a whole-voice override (fix 3/4).</summary>
        public bool VoiceIsBound => BoundVoice != EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.NoVoice;

        /// <summary>True when this row is a voice-type row — parameters edit as a
        /// VOICE-WIDE override across the whole bound voice (fix 4).</summary>
        public bool IsVoiceType => VoiceIsBound;

        /// <summary>Row opacity for the Status Flag Triggers table: dimmed (0.5) when
        /// the flag is NOT actually active (<see cref="IsActive"/>) — inactive rows grey
        /// out at a glance — full otherwise.</summary>
        public double RowOpacity => IsActive ? 1.0 : 0.5;

        /// <summary>Tooltip for voice-type rows' parameter cells (fix 4): explains an
        /// edit applies as a VOICE-WIDE override (all tracks &amp; steps). Null for
        /// normal (non-voice) rows so no stale tip shows.</summary>
        public string? ParameterOverrideTip => IsVoiceType
            ? "Voice parameter override: this edit applies ACROSS THE WHOLE named voice (all tracks &amp; steps), not a single step. The engine applies it voice-wide."
            : null;

        public bool Enabled
        {
            get => Current().Enabled;
            set
            {
                Replace(Current() with { Enabled = value });
                // Re-evaluate the row grey-out and re-bucket active-above-inactive live.
                OnPropertyChanged(nameof(RowOpacity));
                OnPropertyChanged(nameof(IsActive));
                _owner.ReorderStatusFlagTriggersByEnabled();
            }
        }

        /// <summary>
        /// The checkbox binding (t_square): reconciled so CHECKED == ACTIVE == white.
        /// The getter returns the reconciled <see cref="IsActive"/> — an active flag row
        /// (Enabled in config, a bound voice, a dedicated voice-seam flag, or an enabled
        /// MOZA take-over) always shows CHECKED, matching its full-opacity appearance.
        /// The setter WRITES THROUGH to the persisted <see cref="Enabled"/> (checking an
        /// inactive row sets Enabled true; unchecking an active row sets Enabled false
        /// and re-buckets it to the greyed group). Display-only: a dedicated voice-seam
        /// flag still fires regardless of the toggle — unchecking leaves Enabled false
        /// but the row stays active (and checked).
        /// </summary>
        public bool IsActiveChecked
        {
            get => IsActive;
            set
            {
                Enabled = value;   // persists + reorders + refreshes RowOpacity
                OnPropertyChanged(nameof(IsActiveChecked));
            }
        }

        public string Edge
        {
            get => Current().Edge.ToString();
            set
            {
                if (Enum.TryParse<FlagEdge>(value, true, out var parsed))
                {
                    Replace(Current() with { Edge = parsed });
                    RefreshReconciliation();   // edge changes the binding keys → voice/active
                }
            }
        }

        // ---- V5 flag-assignment (t_a6c644c1) -----------------------------------
        /// <summary>The transition binding key(s) this row owns, per V3's
        /// "{flag}:{ON|OFF}" format: a Set edge owns {flag}:ON, a Cleared edge owns
        /// {flag}:OFF, and a Both edge owns both. The dropdown assignment writes the
        /// same voice to every owned key (and removes them together for "").</summary>
        private System.Collections.Generic.IReadOnlyList<string> BindingKeys()
        {
            var e = Current().Edge;
            if (e == FlagEdge.Set) return new[] { $"{_flag}:ON" };
            if (e == FlagEdge.Cleared) return new[] { $"{_flag}:OFF" };
            return new[] { $"{_flag}:ON", $"{_flag}:OFF" };
        }

        /// <summary>True when this row's transition binding key(s) overlap any of the
        /// given keys (t_f697b212: after a voice delete, the set of binding keys that
        /// referenced the deleted voice). Lets the owner refresh exactly the flag rows
        /// whose binding was cleaned out.</summary>
        public bool UsesAnyBindingKey(IEnumerable<string> keys)
        {
            var mine = BindingKeys();
            foreach (var k in keys)
                foreach (var m in mine)
                    if (string.Equals(k, m, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Re-announce the row after an EXTERNAL change to Config.VoiceBindings
        /// (t_f697b212: a voice was deleted). The row's voice-mode/Type/BoundVoice bindings
        /// read the shared map live, so they must be re-raised for the UI to fall back to
        /// the flat primitive the moment its voice binding is gone.</summary>
        public void RefreshVoiceState() => RefreshReconciliation();

        /// <summary>The named voice bound to this flag's transition(s) ("", NoVoice = none).
        /// Writes Config.VoiceBindings (V3's binding map) so the engine resolves the flag
        /// transition to the voice with NO rebuild.</summary>
        public string BoundVoice
        {
            get
            {
                var keys = BindingKeys();
                string? found = null;
                foreach (var key in keys)
                {
                    if (!_owner.Config.VoiceBindings.TryGetValue(key, out var v)
                        || string.IsNullOrWhiteSpace(v))
                        return EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.NoVoice;
                    if (found is null) found = v;
                    else if (!string.Equals(found, v, StringComparison.Ordinal)) return EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.NoVoice;
                }
                return found ?? EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.NoVoice;
            }
            set
            {
                var keys = BindingKeys();
                if (string.IsNullOrWhiteSpace(value)
                    || string.Equals(value, EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.NoVoice, StringComparison.Ordinal))
                    foreach (var key in keys) _owner.Config.VoiceBindings.Remove(key);
                else
                    foreach (var key in keys) _owner.Config.VoiceBindings[key] = value;
                // Voice assignment changes active-ness AND the voice-type override mode.
                RefreshReconciliation();
            }
        }

        /// <summary>Voice ids offered in this row's assignment dropdown.</summary>
        public System.Collections.Generic.IReadOnlyList<string> VoiceChoices => _owner.VoiceOptions;

        /// <summary>The option list for this row's Type pulldown (fix 3): the SDK
        /// primitive type tokens plus a "voice: &lt;id&gt;" entry per defined voice.</summary>
        public System.Collections.Generic.IReadOnlyList<string> TypeChoices => _owner.TypeChoices;

        /// <summary>
        /// The row's Type token. When a named voice is bound the Type reads/selects a
        /// <c>voice: &lt;id&gt;</c> entry (fix 3) so the Type can also drive the voice
        /// binding; otherwise it is the flat primitive type. Selecting a <c>voice:</c>
        /// entry binds that voice via <see cref="BoundVoice"/>; selecting a primitive
        /// clears any binding so the row is explicitly a flat-effect row again.
        /// </summary>
        public string TypeName
        {
            get
            {
                if (VoiceIsBound)
                    return EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.VoiceTypePrefix + " " + BoundVoice;
                return Current().Type.ToString();
            }
            set
            {
                var voiceId = EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.VoiceIdFromTypeToken(value);
                if (!string.IsNullOrEmpty(voiceId))
                {
                    if (!VoiceIsBound || !string.Equals(BoundVoice, voiceId, StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var key in BindingKeys()) _owner.Config.VoiceBindings[key] = voiceId;
                        RefreshReconciliation();
                    }
                    return;
                }
                if (string.IsNullOrEmpty(value)) return;
                var wasVoice = VoiceIsBound;
                if (wasVoice)
                {
                    foreach (var key in BindingKeys()) _owner.Config.VoiceBindings.Remove(key);
                }
                Replace(Current() with { Type = EffectParsers.TypeFromName(value) });
                if (wasVoice) RefreshReconciliation();
            }
        }

        public double Mag
        {
            get => IsVoiceType && Current().VoiceOverride?.Mag is { } m ? m : Current().Mag;
            set => Replace(IsVoiceType ? VoiceScaled(o => o with { Mag = value }) : Current() with { Mag = value });
        }

        public int DurationMs
        {
            get => IsVoiceType && Current().VoiceOverride?.DurationMs is { } d ? d : Current().DurationMs;
            set => Replace(IsVoiceType ? VoiceScaled(o => o with { DurationMs = value }) : Current() with { DurationMs = value });
        }

        public string AxisName
        {
            get
            {
                if (IsVoiceType && Current().VoiceOverride?.Axis is { } ax) return ax;
                return Current().Axis.ToString();
            }
            set => Replace(IsVoiceType ? VoiceScaled(o => o with { Axis = value }) : Current() with { Axis = EffectParsers.AxisFromName(value) });
        }

        public int DirectionX
        {
            get
            {
                if (IsVoiceType && Current().VoiceOverride?.DirX is { } dx) return dx;
                var d = Current().Direction; return d.Length > 0 ? d[0] : 0;
            }
            set => Replace(IsVoiceType ? VoiceScaled(o => o with { DirX = value }) : Current() with { Direction = new[] { value, DirectionY } });
        }

        public int DirectionY
        {
            get
            {
                if (IsVoiceType && Current().VoiceOverride?.DirY is { } dy) return dy;
                var d = Current().Direction; return d.Length > 1 ? d[1] : 0;
            }
            set => Replace(IsVoiceType ? VoiceScaled(o => o with { DirY = value }) : Current() with { Direction = new[] { DirectionX, value } });
        }

        // Envelope sub-fields (lowercase component names, mirroring the Effect row).
        private EffectEnvelope Env() => Current().Envelope;

        public double AttackLevel
        {
            get
            {
                if (IsVoiceType && Current().VoiceOverride?.AttackLevel is { } al) return al;
                return Env().attackLevel;
            }
            set => Replace(IsVoiceType ? VoiceScaled(o => o with { AttackLevel = value }) : Current() with { Envelope = new EffectEnvelope(value, Env().fadeLevel, Env().attackMs, Env().fadeMs) });
        }

        public double FadeLevel
        {
            get
            {
                if (IsVoiceType && Current().VoiceOverride?.FadeLevel is { } fl) return fl;
                return Env().fadeLevel;
            }
            set => Replace(IsVoiceType ? VoiceScaled(o => o with { FadeLevel = value }) : Current() with { Envelope = new EffectEnvelope(Env().attackLevel, value, Env().attackMs, Env().fadeMs) });
        }

        public int AttackMs
        {
            get
            {
                if (IsVoiceType && Current().VoiceOverride?.AttackMs is { } am) return am;
                return Env().attackMs;
            }
            set => Replace(IsVoiceType ? VoiceScaled(o => o with { AttackMs = value }) : Current() with { Envelope = new EffectEnvelope(Env().attackLevel, Env().fadeLevel, value, Env().fadeMs) });
        }

        public int FadeMs
        {
            get
            {
                if (IsVoiceType && Current().VoiceOverride?.FadeMs is { } fms) return fms;
                return Env().fadeMs;
            }
            set => Replace(IsVoiceType ? VoiceScaled(o => o with { FadeMs = value }) : Current() with { Envelope = new EffectEnvelope(Env().attackLevel, Env().fadeLevel, Env().attackMs, value) });
        }
    }

    /// <summary>
    /// One read-only row in the Named Voices → Live Test section (t_e03753ef V4):
    /// the voice's display name + id, a readable composition summary, the timing a
    /// test will run, and a ▶ Test action that raises
    /// <see cref="ConfigureViewModel.VoiceTestRequested"/> for MainViewModel to fire
    /// on the rig. The composition/timing reuse the Sdk's shared test-surface rules
    /// (<see cref="EdMoza.Sdk.Write.NamedVoiceCommands"/>) so the UI shows exactly
    /// what the CLI voice-test would do.
    /// </summary>
    public class VoiceItemViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private readonly ConfigureViewModel _owner;
        private EdMoza.Harness.Models.Voice _voice;
        private string _timing;
        private string _composition;

        public VoiceItemViewModel(ConfigureViewModel owner, string id, EdMoza.Harness.Models.Voice voice)
        {
            _owner = owner;
            _voice = voice;
            Id = id;
            _timing = "";
            _composition = "";
            Refresh(voice);
        }

        /// <summary>Canonical voice id (the config "voices:" key).</summary>
        public string Id { get; }

        /// <summary>Display name (e.g. "Cargo Scoop Down").</summary>
        public string Name => _voice.Name;

        /// <summary>How long a test of this voice runs / holds.</summary>
        public string Timing => _timing;

        /// <summary>Readable composition: "2 track(s) · 4 steps · x+y".</summary>
        public string Composition => _composition;

        public void RequestTest() => _owner.RequestVoiceTest(Id);

        /// <summary>
        /// Recompute the row from a possibly-EDITED voice (V5 config-no-rebuild: after
        /// an edit the row's name/timing/composition reflect what the config now holds).
        /// </summary>
        public void Refresh(EdMoza.Harness.Models.Voice voice)
        {
            _voice = voice;
            var (totalMs, continuous) = EdMoza.Sdk.Write.NamedVoiceCommands.VoiceTiming(voice);
            _timing = continuous ? "continuous — holds until stopped" : $"{totalMs}ms";
            _composition = Describe(voice);
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Timing));
            OnPropertyChanged(nameof(Composition));
        }

        private static string Describe(EdMoza.Harness.Models.Voice voice)
        {
            if (voice.Tracks is null || voice.Tracks.Count == 0) return "no tracks";
            int steps = 0;
            var axes = new List<string>();
            foreach (var track in voice.Tracks)
            {
                if (track.Seq is null) continue;
                steps += track.Seq.Count;
                foreach (var s in track.Seq)
                {
                    var a = string.IsNullOrWhiteSpace(s.Axis) ? "y" : s.Axis.Trim().ToLowerInvariant();
                    if (!axes.Contains(a)) axes.Add(a);
                }
            }
            return $"{voice.Tracks.Count} track(s) · {steps} step(s)" + (axes.Count > 0 ? $" · {string.Join("+", axes)}" : "");
        }
    }

    public class DiagnosticsViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private string _statusText = "Diagnostics unavailable";
        public string StatusText { get => _statusText; set { _statusText = value; OnPropertyChanged(); } }

        private string _statusDetails = "Waiting for data...";
        public string StatusDetails { get => _statusDetails; set { _statusDetails = value; OnPropertyChanged(); } }

        private string _deviceState = "Disconnected";
        public string DeviceState { get => _deviceState; set { _deviceState = value; OnPropertyChanged(); } }

        // t_03a1dd52: MOZA Cockpit DeviceService presence, refreshed on the SAME
        // diagnostics cadence as DeviceState (set from MainViewModel.RefreshDiagnostics).
        // Conservative default: assume NOT running until a real probe confirms it.
        private string _mozaCockpitStatus = "Not running";
        public string MozaCockpitStatus { get => _mozaCockpitStatus; set { _mozaCockpitStatus = value; OnPropertyChanged(); } }

        private string _engineState = "Disabled";
        public string EngineState { get => _engineState; set { _engineState = value; OnPropertyChanged(); } }

        private string _engineDiagnostics = "No engine data available";
        public string EngineDiagnostics { get => _engineDiagnostics; set { _engineDiagnostics = value; OnPropertyChanged(); } }

        private string _lastUpdateTime = "Never";
        public string LastUpdateTime { get => _lastUpdateTime; set { _lastUpdateTime = value; OnPropertyChanged(); } }

        private string _memoryStatus = "Memory: off (not requested)";
        public string MemoryStatus { get => _memoryStatus; set { _memoryStatus = value; OnPropertyChanged(); } }

        // --- M3-MEM break-out: the memory path gets its OWN readout area in the
        // Diagnostics tab. These structured fields carry the canonical state rung
        // (off / stale / no-process / no-overlap / on-live / on-replay), the
        // source (live vs replay), the signals count, and a human detail line —
        // identical data to MemoryStatus, just surfaced separately from System
        // Status so the memory telemetry path has a dedicated readout region.

        private string _memoryStateRung = "off";
        public string MemoryStateRung { get => _memoryStateRung; set { _memoryStateRung = value; OnPropertyChanged(); } }

        private string _memorySource = "none";
        public string MemorySource { get => _memorySource; set { _memorySource = value; OnPropertyChanged(); } }

        private int _memorySignals = 0;
        public int MemorySignals { get => _memorySignals; set { _memorySignals = value; OnPropertyChanged(); } }

        private bool _memoryEnabled = false;
        public bool MemoryEnabled { get => _memoryEnabled; set { _memoryEnabled = value; OnPropertyChanged(); } }

        private string _memoryDetail = "memory telemetry not requested";
        public string MemoryDetail { get => _memoryDetail; set { _memoryDetail = value; OnPropertyChanged(); } }

        // --- t_e1df8409: LOCKED-STRUCT live readout. When a specific mem address has been
        // set (the tracker narrowed to a winner) the Diagnostics pane surfaces the LIVE
        // per-tick candidate table — each survivor's Speed/Pitch/Roll/Yaw — alongside the
        // journal game-state, gated on HasLockedCandidates (the address being set). ---
        private bool _hasLockedCandidates = false;
        public bool HasLockedCandidates { get => _hasLockedCandidates; set { _hasLockedCandidates = value; OnPropertyChanged(); } }

        private string _lockedCandidateReadout = "";
        public string LockedCandidateReadout { get => _lockedCandidateReadout; set { _lockedCandidateReadout = value; OnPropertyChanged(); } }

        private string _lockedGameState = "";
        public string LockedGameState { get => _lockedGameState; set { _lockedGameState = value; OnPropertyChanged(); } }

        // --- t_6c6bb70a: ALWAYS-ON "Live Values" panel. The constant-monitor memory
        // bridge retains the last RAW sample; this surfaces the CURRENT values the
        // engine reads (Yaw/Pitch/Roll, Surge/Sway/Heave, Speed) in Diagnostics,
        // regardless of the attach rung. HasLiveValues gates the pane on a real sample
        // (else the placeholder readout shows). Reset returns both to idle.
        private bool _hasLiveValues = false;
        public bool HasLiveValues { get => _hasLiveValues; set { _hasLiveValues = value; OnPropertyChanged(); } }

        private string _liveValuesReadout = "no live sample yet";
        public string LiveValuesReadout { get => _liveValuesReadout; set { _liveValuesReadout = value; OnPropertyChanged(); } }

        // --- t_5122906f: VEHICLE MODE indicator. Which vehicle the live reader is
        // bound to (SHIP vs SRV), surfaced immediately after the Live Values panel.
        // Single source of truth: this is read from MemorySample.Mode, which the
        // memory source sets from MemoryMotionSource._mode == VehicleModeTracker.Current
        // (the same VehicleMode that drives chain selection). There is NO separate copy,
        // so the indicator can never disagree with the reader. Ship is the honest
        // default (the tracker starts at Ship and only explicit journal evidence flips
        // it to SRV); it flips to SRV the moment the journal mode is SRV. The docked-null
        // gate (t_f8ea1ddd) keeps the sample's Mode intact while nulling output, so the
        // indicator still reports the correct bound vehicle even when AtRest.
        private string _vehicleMode = "SHIP";
        public string VehicleModeReadout { get => _vehicleMode; set { _vehicleMode = value; OnPropertyChanged(); } }

        // --- t_43f966d9: DIAGNOSTICS WEAPONS BLOCK. Three readouts, all sourced from the LIVE
        // weapons runtime (WeaponsRuntime.Diagnostics()) and never from a default:
        //   * tap state  — the twelve W4 install states; Bypassed / AccessDenied /
        //                  ProtocolMismatch must LOOK different from a healthy tap (badge text +
        //                  severity class + its own copy and operator action);
        //   * cue map version vs live game build, side by side, with an explicit mismatch flag;
        //   * the journal fit verdict the runtime already reached (never recomputed here).
        // A value the runtime did not report renders as "NotReported"/"not reported" — the block
        // has no healthy default.

        private string _weaponsRuntimeNote = "weapons runtime not started - no weapons values reported";
        public string WeaponsRuntimeNote { get => _weaponsRuntimeNote; set { _weaponsRuntimeNote = value; OnPropertyChanged(); } }

        private string _tapStateText = TapStates.NotReported;
        public string TapStateText { get => _tapStateText; set { _tapStateText = value; OnPropertyChanged(); } }

        private string _tapStateBadge = "UNKNOWN";
        public string TapStateBadge { get => _tapStateBadge; set { _tapStateBadge = value; OnPropertyChanged(); } }

        private string _tapStateDetail = "The runtime has not reported a tap install state.";
        public string TapStateDetail { get => _tapStateDetail; set { _tapStateDetail = value; OnPropertyChanged(); } }

        private string _tapStateAction = "None.";
        public string TapStateAction { get => _tapStateAction; set { _tapStateAction = value; OnPropertyChanged(); } }

        private string _tapStateAgeText = "not observed";
        public string TapStateAgeText { get => _tapStateAgeText; set { _tapStateAgeText = value; OnPropertyChanged(); } }

        private string _tapStateHeartbeatText = "not reported";
        public string TapStateHeartbeatText { get => _tapStateHeartbeatText; set { _tapStateHeartbeatText = value; OnPropertyChanged(); } }

        private string _tapStateEvidence = "";
        public string TapStateEvidence { get => _tapStateEvidence; set { _tapStateEvidence = value; OnPropertyChanged(); } }

        private bool _tapStateHealthy;
        public bool TapStateHealthy { get => _tapStateHealthy; set { _tapStateHealthy = value; OnPropertyChanged(); } }

        private bool _tapStateWarning;
        public bool TapStateWarning { get => _tapStateWarning; set { _tapStateWarning = value; OnPropertyChanged(); } }

        private bool _tapStateError;
        public bool TapStateError { get => _tapStateError; set { _tapStateError = value; OnPropertyChanged(); } }

        private bool _tapStateUnknown = true;
        public bool TapStateUnknown { get => _tapStateUnknown; set { _tapStateUnknown = value; OnPropertyChanged(); } }

        private string _cueMapVersionText = "not reported";
        public string CueMapVersionText { get => _cueMapVersionText; set { _cueMapVersionText = value; OnPropertyChanged(); } }

        private string _gameBuildText = "not reported";
        public string GameBuildText { get => _gameBuildText; set { _gameBuildText = value; OnPropertyChanged(); } }

        private string _cueMapVerdictText = "not reported";
        public string CueMapVerdictText { get => _cueMapVerdictText; set { _cueMapVerdictText = value; OnPropertyChanged(); } }

        private string _cueMapDetail = "";
        public string CueMapDetail { get => _cueMapDetail; set { _cueMapDetail = value; OnPropertyChanged(); } }

        private bool _cueMapMismatch;
        public bool CueMapMismatch { get => _cueMapMismatch; set { _cueMapMismatch = value; OnPropertyChanged(); } }

        private bool _cueMapIncomparable;
        public bool CueMapIncomparable { get => _cueMapIncomparable; set { _cueMapIncomparable = value; OnPropertyChanged(); } }

        private string _journalFitVerdictText = "not reported";
        public string JournalFitVerdictText { get => _journalFitVerdictText; set { _journalFitVerdictText = value; OnPropertyChanged(); } }

        private string _journalFitDetail = "";
        public string JournalFitDetail { get => _journalFitDetail; set { _journalFitDetail = value; OnPropertyChanged(); } }

        private bool _journalFitHealthy;
        public bool JournalFitHealthy { get => _journalFitHealthy; set { _journalFitHealthy = value; OnPropertyChanged(); } }

        // --- W18 (t_4e2c3eaa): STOP ALL FORCES (R2 §R2.5). The runtime reports what its own
        // panic control did (never pressed / voices released / whether FfbControl(StopAll)
        // actually reached the base). Nothing here is assumed: before any press the readout says
        // so, and without a running weapons runtime the control is disabled and the text says
        // "not reported".
        private string _stopAllReadoutText = "not reported (no weapons runtime)";
        public string StopAllReadoutText { get => _stopAllReadoutText; set { _stopAllReadoutText = value; OnPropertyChanged(); } }

        private bool _stopAllForcesEnabled;
        public bool StopAllForcesEnabled { get => _stopAllForcesEnabled; set { _stopAllForcesEnabled = value; OnPropertyChanged(); } }

        /// <summary>
        /// W18 review round 1: whether the host has a LIVE FFB write path to send
        /// FfbControl(StopAll) on. Enablement follows THIS, not the weapons runtime — the panic
        /// control must work with no weapons runtime at all (a force stranded by an earlier session
        /// is exactly what it clears). Honesty about an unreachable base is carried by the
        /// runtime's own "sent / NOT sent" record, never by silently disabling the control.
        /// </summary>
        private bool _stopAllControlPathAvailable;
        public bool StopAllControlPathAvailable
        {
            get => _stopAllControlPathAvailable;
            set
            {
                if (_stopAllControlPathAvailable == value) return;
                _stopAllControlPathAvailable = value;
                OnPropertyChanged();
                StopAllForcesEnabled = value;
            }
        }

        /// <summary>
        /// Render the weapons block from the runtime's own report. A null report (no runtime) is
        /// itself reported as "not started" with every value explicitly not-reported — the panel
        /// never invents a healthy default.
        /// </summary>
        public void ApplyWeapons(WeaponsDiagnosticsReport? report)
        {
            report ??= WeaponsDiagnosticsReport.NotStarted(
                "weapons runtime not started - no weapons values reported");

            WeaponsRuntimeNote = report.RuntimeNote;

            var tap = report.Tap ?? TapStateReadout.Read(null);
            TapStateText = tap.Tag;
            TapStateDetail = tap.Description;
            TapStateAction = tap.Action;
            TapStateAgeText = tap.TapAgeText;
            TapStateHeartbeatText = tap.HeartbeatText;
            TapStateEvidence = tap.Evidence;
            TapStateBadge = tap.Severity switch
            {
                DiagnosticsSeverity.Ok => "OK",
                DiagnosticsSeverity.Warn => "WARN",
                DiagnosticsSeverity.Error => "ERROR",
                _ => "UNKNOWN",
            };
            TapStateHealthy = tap.IsReported && tap.Severity == DiagnosticsSeverity.Ok;
            TapStateWarning = tap.Severity == DiagnosticsSeverity.Warn;
            TapStateError = tap.Severity == DiagnosticsSeverity.Error;
            TapStateUnknown = tap.Severity == DiagnosticsSeverity.Unknown;

            var cue = report.CueMap
                      ?? CueMapBuildCheck.NotReported("cue map version not reported by the runtime");
            CueMapVersionText = cue.CueMapVersionText;
            GameBuildText = cue.GameBuildText;
            CueMapVerdictText = cue.VerdictText;
            CueMapDetail = cue.Detail;
            CueMapMismatch = cue.IsMismatch;
            CueMapIncomparable = cue.Verdict == CueMapBuildVerdict.Incomparable;

            var fit = report.Fit ?? JournalFitVerdict.NotReported("fit verdict not reported by the runtime");
            JournalFitVerdictText = fit.VerdictText;
            JournalFitDetail = fit.Detail;
            JournalFitHealthy = fit.IsHealthy;

            // W18 review round 1: the stop-all control is usable whenever the host has a live
            // FFB write path (the panic control must work with no weapons runtime). The readout
            // stays the runtime's own record — absent a runtime it says so, it never guesses.
            StopAllForcesEnabled = _stopAllControlPathAvailable;
            StopAllReadoutText = report.StopAll is { } stopAll
                ? stopAll.Text
                : "not reported (no weapons runtime)";
        }

        // --- t_19d96e04: BUILD IDENTITY. Surfaces the running build's identity in the
        // Diagnostics window so the operator/support can tell which deployed build is live
        // at a glance (multiple concurrent deploy dirs make this unknowable otherwise).
        // Loaded from the SHIPPED package (BuildIdentityLoader reads BUILD.txt +
        // MOZA_SDK.dll relative to the exe dir) — never a hardcoded constant — so the
        // readout reflects exactly what shipped, not source. Static per run; set once at
        // construction, never cleared by Reset (the build identity does not change when the
        // engine stops).
        private BuildIdentity _buildIdentity = BuildIdentity.Unknown;
        public BuildIdentity BuildIdentity => _buildIdentity;

        /// <summary>Whether any build provenance was found in the shipped package.</summary>
        public bool HasBuildIdentity { get; private set; }

        /// <summary>Release version readout (e.g. 3.6), or "unknown".</summary>
        public string BuildVersionReadout => _buildIdentity.VersionReadout;

        /// <summary>Human "branch @ commit" build id.</summary>
        public string BuildIdReadout => _buildIdentity.BuildId;

        /// <summary>Build date/time from BUILD.txt.</summary>
        public string BuildDateReadout => _buildIdentity.BuiltAt.Length > 0 ? _buildIdentity.BuiltAt : "unknown";

        /// <summary>App-local MOZA_SDK.dll file version, or "unknown" when not present.</summary>
        public string MozaSdkVersionReadout => _buildIdentity.MozaSdkVersion.Length > 0 ? _buildIdentity.MozaSdkVersion : "unknown";

        /// <summary>
        /// Load the running build's identity from a base directory (the GUI exe's
        /// deploy dir in production). Never throws — a missing/malformed BUILD.txt just
        /// leaves the panel in the "unknown" state.
        /// </summary>
        public void LoadBuildIdentity(string baseDir)
        {
            _buildIdentity = BuildIdentityLoader.FromDirectory(baseDir);
            HasBuildIdentity = BuildIdentity.Found;
            OnPropertyChanged(nameof(BuildIdentity));
            OnPropertyChanged(nameof(HasBuildIdentity));
            OnPropertyChanged(nameof(BuildVersionReadout));
            OnPropertyChanged(nameof(BuildIdReadout));
            OnPropertyChanged(nameof(BuildDateReadout));
            OnPropertyChanged(nameof(MozaSdkVersionReadout));
        }

        // --- UX pass (t_26013d57): headline live data surfaced in its own prominent
        // slot. The engine's fired-signal total and the live latency figure are the two
        // numbers a pilot glances at first; expose them as first-class fields (fed from
        // the harness snapshot in UpdateFrom, cleared in Reset) so the Diagnostics view
        // can render them large and fixed instead of burying them in a wrapped blob.
        private int _engineSignals = 0;
        public int EngineSignals { get => _engineSignals; set { _engineSignals = value; OnPropertyChanged(); } }

        private string _latencyReadout = "no samples yet";
        public string LatencyReadout { get => _latencyReadout; set { _latencyReadout = value; OnPropertyChanged(); } }

        // --- t_clockcomp: clock-drift readout. Shows the measured journal-Zulu-vs-local
        // drift and its trust status so an operator/support sees at a glance whether a
        // Windows-clock drift could be skewing latency numbers (the clock-rebellion fix).
        private string _clockOffsetReadout = "not measured";
        public string ClockOffsetReadout { get => _clockOffsetReadout; set { _clockOffsetReadout = value; OnPropertyChanged(); } }

        /// <summary>
        /// M3-UI-WIRING: drain REAL live engine state out of a harness snapshot —
        /// cause/signal totals, dropped-without-effect, latency (target ≤50ms /
        /// desired ≤100ms), and the telemetry binding. No more hardcoded stubs.
        /// t_43f966d9: the weapons block rides the same call; pass the runtime's report (or null
        /// when no runtime is running, which renders every weapons readout as not-reported).
        /// </summary>
        public void UpdateFrom(EdMoza.Harness.Host.HarnessSnapshot snap,
                               WeaponsDiagnosticsReport? weapons = null)
        {
            if (snap.Running)
            {
                StatusText = "Engine running";
                StatusDetails = $"mode: {snap.Mode}" +
                    (snap.TelemetryDir is not null ? $" · telemetry: {snap.TelemetryDir}" : "");
                DeviceState = snap.Mode == "live" ? "Zero-HW telemetry (no stick)" : "Zero-HW replay (no stick)";
            }
            else
            {
                StatusText = "Engine stopped";
                StatusDetails = snap.Mode == "replay" ? "Last run: zero-HW replay (no stick)" : "";
                DeviceState = "Stopped";
            }
            ApplyMemory(snap.Memory);

            EngineState = snap.Running ? "Active" : "Stopped";

            var lat = snap.Latency;
            var budgetStatus = (lat.Max is null) ? "no samples yet"
                : lat.Max <= EdMoza.Harness.Diagnostics.LatencyTracker.TargetMs ? "within target (≤50ms)"
                : lat.Max <= EdMoza.Harness.Diagnostics.LatencyTracker.DesiredMs ? "within desired (≤100ms)"
                : "over budget (>100ms)";

            // UX pass: headline live data as first-class fields (fired-signal total +
            // live latency readout) for the prominent top strip on the Diagnostics tab.
            EngineSignals = snap.TotalSignals;
            LatencyReadout = (lat.Count == 0)
                ? "no latency samples yet"
                : $"{snap.LiveLatencyMs:F1} ms live · p50 {(lat.P50 ?? 0):F1} · p95 {(lat.P95 ?? 0):F1} · max {(lat.Max ?? 0):F1} · n={lat.Count}";

            // t_clockcomp: surface the measured journal-Zulu-vs-local drift (and its
            // trust status) so a Windows-clock drift is visible, not silent.
            ClockOffsetReadout = snap.ClockOffsetStatus is "Unobserved" or ""
                ? "not measured (engine clock == journal Zulu assumed)"
                : $"{(snap.ClockOffsetStatus == "Ok" ? "clock accurate" : snap.ClockOffsetStatus)}: {snap.ClockOffsetSeconds:F2}s (journal Zulu - local)";

            EngineDiagnostics =
                $"Total causes: {snap.TotalCauses}  ·  Signals: {snap.TotalSignals}  ·  Dropped (no effect): {snap.DroppedNoEffect}\n" +
                $"Latency: live {snap.LiveLatencyMs:F1}ms  ·  p50 {(lat.P50 ?? 0):F1}ms  ·  p95 {(lat.P95 ?? 0):F1}ms  ·  max {(lat.Max ?? 0):F1}ms  ·  n={lat.Count}\n" +
                $"Clock offset: {ClockOffsetReadout}\n" +
                $"Budget: {budgetStatus} — target ≤{EdMoza.Harness.Diagnostics.LatencyTracker.TargetMs:F0}ms / desired ≤{EdMoza.Harness.Diagnostics.LatencyTracker.DesiredMs:F0}ms";

            LastUpdateTime = DateTime.Now.ToString("HH:mm:ss");

            // t_43f966d9: the weapons block is rendered from the runtime's own report (null when no
            // runtime is running → every readout says not-reported).
            ApplyWeapons(weapons);
        }

        public void Reset()
        {
            StatusText = "Diagnostics unavailable";
            StatusDetails = "Start the engine to drain live state.";
            DeviceState = "Disconnected";
            MozaCockpitStatus = "Not running";
            EngineState = "Disabled";
            EngineDiagnostics = "No engine data available";
            MemoryStatus = "Memory: off (not requested)";
            MemoryStateRung = "off";
            MemorySource = "none";
            MemorySignals = 0;
            MemoryEnabled = false;
            MemoryDetail = "memory telemetry not requested";
            LastUpdateTime = "Never";
            EngineSignals = 0;
            LatencyReadout = "no samples yet";
            // t_clockcomp: clear the clock-drift readout on reset.
            ClockOffsetReadout = "not measured";
            // t_e1df8409: clear the locked-struct live readout on reset.
            HasLockedCandidates = false;
            LockedCandidateReadout = "";
            LockedGameState = "";
            // t_6c6bb70a: clear the always-on live-values readout on reset.
            HasLiveValues = false;
            LiveValuesReadout = "no live sample yet";
            // t_5122906f: the mode indicator returns to the Ship default on reset.
            VehicleModeReadout = "SHIP";
            // t_43f966d9: the weapons block returns to explicitly-not-reported on reset.
            ApplyWeapons(null);
        }

        /// <summary>Human-readable memory-path status split into per-rung fields so
        /// the Diagnostics tab can give the memory telemetry its OWN readout area —
        /// state rung (off / stale / no-process / no-overlap / on-live / on-replay),
        /// source (live vs replay), and signals count — instead of burying it inside
        /// System Status. The underlying MemoryStatus data is unchanged.</summary>
        private void ApplyMemory(EdMoza.Harness.Host.MemoryStatus? m)
        {
            if (m is null)
            {
                MemoryEnabled = false;
                MemoryStateRung = "off";
                MemorySource = "none";
                MemorySignals = 0;
                MemoryDetail = "not requested";
                MemoryStatus = "Memory: not requested";
                ApplyLocked(null);
                return;
            }

            MemoryEnabled = m.Enabled;
            MemoryStateRung = RungFor(m);
            MemorySource = m.Source;
            MemorySignals = m.Signals;
            MemoryDetail = DescribeMemoryDetail(m);
            MemoryStatus = $"Memory: {MemoryDetail}  ·  signals={m.Signals}";
            ApplyLocked(m);
        }

        /// <summary>t_e1df8409: route the LOCKED-STRUCT live readout out of the memory status
        /// into its own Diagnostics fields. The pane is gated on a specific mem address being
        /// set (HasLockedCandidates); the live per-tick candidate table and the journal
        /// game-state ride alongside it.</summary>
        private void ApplyLocked(EdMoza.Harness.Host.MemoryStatus? m)
        {
            HasLockedCandidates = m is not null && m.HasLockedCandidates;
            LockedCandidateReadout = (m is not null && m.CandidateReadout is not null)
                ? m.CandidateReadout : "";
            LockedGameState = (m is not null && m.GameState is not null)
                ? m.GameState : "";
            ApplyLiveValues(m);
        }

        /// <summary>t_6c6bb70a: build the always-on "Live Values" panel from the retained
        /// RAW memory sample. HasLiveValues gates real values on a current sample; the
        /// placeholder ("no live sample yet") shows otherwise — red from an idle/stopped
        /// harness and after the memory path is torn down.</summary>
        private void ApplyLiveValues(EdMoza.Harness.Host.MemoryStatus? m)
        {
            var s = m is not null ? m.LiveSample : null;
            HasLiveValues = s is not null;
            // t_5122906f: the vehicle-mode indicator rides the SAME sample (single
            // source of truth = the VehicleMode that drives chain selection). When no
            // sample exists yet, keep the honest Ship default. Nulled() samples (the
            // AtRest docked-null gate) preserve Mode, so SRV is still reported while
            // the output is nulled to 0.
            VehicleModeReadout = s is null
                ? "SHIP"
                : (s.Mode == EdMoza.Memory.Models.VehicleMode.Srv ? "SRV" : "SHIP");
            LiveValuesReadout = s is null
                ? "no live sample yet"
                : $"{LiveValuesLine(s)}";
        }

        /// <summary>Compact CURRENT-value readout: the rotation axes the pilot steers by on
        /// line one and the accelerations/speed on line two. Invariant formatting so the
        /// values stay stable across polls (no float jitter between panel refreshes).</summary>
        private static string LiveValuesLine(EdMoza.Memory.Models.MemorySample s)
            => $"Yaw: {s.Yaw:F1}   Pitch: {s.Pitch:F1}   Roll: {s.Roll:F1}\n" +
               $"Surge: {s.Surge:F3}   Sway: {s.Sway:F3}   Heave: {s.Heave:F3}   Speed: {s.Speed:F1}";

        /// <summary>Canonical state rung for the memory path. When attached, the rung
        /// disambiguates the source (live process vs zero-HW replay fixture) so the
        /// readout says "on-live" or "on-replay" rather than a bare "on".</summary>
        private static string RungFor(EdMoza.Harness.Host.MemoryStatus m)
        {
            if (m.State == "on")
                return m.Source == "replay" ? "on-replay" : "on-live";
            return string.IsNullOrEmpty(m.State) ? "off" : m.State;
        }

        /// <summary>One-line explanation of which telemetry rung the memory path is on.</summary>
        private static string DescribeMemoryDetail(EdMoza.Harness.Host.MemoryStatus m)
        {
            if (m.State == "on") {
                if (m.Source == "replay")
                    return "attached (replay fixture)";
                // The live process PID is surfaced separately (t_e64dfc4b): it may
                // be informative, but it must never be confused with the signals count.
                var pid = m.AttachedPid is int p ? $"  (attached pid={p})" : "";
                return $"attached — sampling live G/motion{pid}";
            } else if (m.State == "stale") {
                return "pointer set may not match this game build";
            } else if (m.State == "no-process") {
                return "ED process not attached — is the game running as the configured process name?";
            } else if (m.State == "no-overlap") {
                return "configured channel is not a known motion surface";
            } else if (m.State == "no-signal") {
                return "attached but no signal (below threshold / idle)";
            } else if (m.State == "off") {
                return "memory telemetry disabled";
            } else {
                return $"state '{m.State}'";
            }
        }
    }

    public class NotEmptyVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            return !string.IsNullOrEmpty(value?.ToString());
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
