using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EdMoza.AvaloniaUI.ViewModels
{
    public enum EffectType
    {
        constant, ramp, square, sine, triangle, sawtoothUp, sawtoothDown,
        spring, damper, inertia, friction
    }

    public enum EffectAxis
    {
        x, y, both
    }

    /// <summary>Which Status.json flag transition edge a Status Flag trigger fires on.</summary>
    public enum FlagEdge
    {
        Set, Cleared, Both
    }

    /// <summary>SDD-8 effect envelope. JSON names match the SDD schema exactly.</summary>
    public record EffectEnvelope(
        [property: JsonPropertyName("attackLevel")] double attackLevel,
        [property: JsonPropertyName("fadeLevel")] double fadeLevel,
        [property: JsonPropertyName("attackMs")] int attackMs,
        [property: JsonPropertyName("fadeMs")] int fadeMs
    );

    /// <summary>
    /// UI/override-fix: the per-row VOICE-WIDE parameter override a VOICE-TYPE row
    /// (Type=voice / a named voice bound) carries. Every set (non-null) field is an
    /// override applied across the ENTIRE bound voice — all tracks AND all steps of
    /// that voice — not a single step. It is the engine contract: when the engine
    /// plays the bound voice for a voice-type row it applies these values voice-wide
    /// (scaling/overriding the voice's own step values). <c>null</c> fields mean
    /// "leave that voice parameter untouched". Serialized flat under the row's
    /// <c>voiceOverride</c> json key so a saved config keeps the whole-voice tuning.
    /// </summary>
    public sealed record VoiceParamOverride(
        [property: JsonPropertyName("mag")] double? Mag = null,
        [property: JsonPropertyName("durationMs")] int? DurationMs = null,
        [property: JsonPropertyName("axis")] string? Axis = null,
        [property: JsonPropertyName("dirX")] int? DirX = null,
        [property: JsonPropertyName("dirY")] int? DirY = null,
        [property: JsonPropertyName("attackLevel")] double? AttackLevel = null,
        [property: JsonPropertyName("fadeLevel")] double? FadeLevel = null,
        [property: JsonPropertyName("attackMs")] int? AttackMs = null,
        [property: JsonPropertyName("fadeMs")] int? FadeMs = null,
        [property: JsonPropertyName("frequencyHz")] double? FrequencyHz = null
    );

    /// <summary>SDD-8 effect definition. The Config.Effects collection serializes as an array.</summary>
    public record Effect(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("type")] EffectType Type,
        [property: JsonPropertyName("mag")] double Mag,
        [property: JsonPropertyName("durationMs")] int DurationMs,
        [property: JsonPropertyName("axis")] EffectAxis Axis,
        [property: JsonPropertyName("direction")] int[] Direction,
        [property: JsonPropertyName("envelope")] EffectEnvelope Envelope,
        // t_84d726f1: per-row FREQUENCY (Hz) — the "Test this effect now" harness's
        // tuning knob for periodic voices. 0 = no override (use the recipe/legacy
        // default period). Flows into the EffectSpec periodic period via
        // HarnessEffectBuilder -> SignalToCommand.FrequencyToPeriodMs. Also the
        // cargo-scoop hydraulic feel relies on a non-zero ramp recipe (below).
        [property: JsonPropertyName("frequencyHz")] double FrequencyHz = 0,
        // UI/override-fix: per-row VOICE-WIDE parameter override for a voice-type
        // row (Type=voice / a named voice bound). When non-null, each set field
        // applies as an override ACROSS THE WHOLE bound voice (all tracks and steps),
        // not a single step. THE ENGINE APPLIES THIS OVERRIDE VOICE-WIDE when it
        // plays the bound voice for this event; the flat Effect fields above remain
        // the non-voice fallback. Persisted so a saved voice-type row keeps its
        // whole-voice tuning.
        [property: JsonPropertyName("voiceOverride")] VoiceParamOverride? VoiceOverride = null
    );

    /// <summary>
    /// t_b3e5a391: one Status Flag trigger — the same voice options a journal
    /// action gets (type/mag/duration/axis/direction/envelope) PLUS the edge it
    /// fires on, for one enumerated Status.json flag. Keyed in
    /// <see cref="Config.StatusFlagTriggers"/> by the canonical flag name. Enabled
    /// defaults to OFF (the section is opt-in); a flag's edge defaults to Both.
    /// </summary>
    public sealed record StatusFlagTrigger(
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("edge")] FlagEdge Edge,
        [property: JsonPropertyName("type")] EffectType Type,
        [property: JsonPropertyName("mag")] double Mag,
        [property: JsonPropertyName("durationMs")] int DurationMs,
        [property: JsonPropertyName("axis")] EffectAxis Axis,
        [property: JsonPropertyName("direction")] int[] Direction,
        [property: JsonPropertyName("envelope")] EffectEnvelope Envelope,
        // t_84d726f1: per-flag FREQUENCY knob, mirroring Effect.FrequencyHz (above).
        [property: JsonPropertyName("frequencyHz")] double FrequencyHz = 0,
        // UI/override-fix: per-row VOICE-WIDE parameter override for a voice-type
        // flag row (a named voice bound / Type=voice). When the row is voice-bound,
        // each set field here applies across the WHOLE bound voice (all tracks and
        // steps). THE ENGINE APPLIES THIS OVERRIDE VOICE-WIDE when it plays the
        // bound voice for this flag transition. Persisted with the row.
        [property: JsonPropertyName("voiceOverride")] VoiceParamOverride? VoiceOverride = null
    );

    /// <summary>SDD-8 engine settings.</summary>
    public record EngineConfig(
        [property: JsonPropertyName("continuousUpdateIntervalMs")] int ContinuousUpdateIntervalMs,
        [property: JsonPropertyName("burstCoalesceMs")] int BurstCoalesceMs,
        [property: JsonPropertyName("maxContinuousMs")] int MaxContinuousMs,
        [property: JsonPropertyName("indexStart")] int IndexStart,
        [property: JsonPropertyName("indexEnd")] int IndexEnd
    );

    /// <summary>SDD-8 device settings.</summary>
    public record DeviceConfig(
        [property: JsonPropertyName("preferredName")] string PreferredName,
        [property: JsonPropertyName("autoReconnectMs")] int[] AutoReconnectMs,
        [property: JsonPropertyName("ffbEnableParam")] string FfbEnableParam
    );

    /// <summary>SDD-8 logging settings.</summary>
    public record LoggingConfig(
        [property: JsonPropertyName("file")] string File,
        [property: JsonPropertyName("level")] string Level,
        [property: JsonPropertyName("maxBytes")] int MaxBytes,
        [property: JsonPropertyName("backupCount")] int BackupCount,
        // t_97efa630: per-command adapter-trace success gate. TRUE writes every
        // "-> OK" send line to adapter-trace.log (an AUDIT session); FALSE (the
        // quiet default) keeps the file down to only "-> FAIL" lines. Default-false
        // preserves the quiet-log directive — a fresh config, and any existing
        // config that lacks the key, keep the quiet default. adapter-trace.log has
        // NO rotation, so enabling this grows the file fast.
        [property: JsonPropertyName("traceAdapterSuccesses")] bool TraceAdapterSuccesses = false
    );

    /// <summary>Process-memory motion telemetry (PRD §2). Enabled by DEFAULT
    /// (production): the memory surface is version-tagged — game updates are a data re-import
    /// (bump GameVersion + re-point Source at a newer community offset table),
    /// never a code change. SampleHz caps the per-tick read rate. SurvivorBases is
    /// the memscan narrowing feed --bases (a comma-separated hex base list): when the
    /// operator has narrowed the survivors in a prior pass, pasting that set here makes
    /// the live tracker track ONLY those bases instead of re-walking memory
    /// (t_eb9164be) — the production route into the locked-struct live readout.</summary>
    public record MemoryTelemetryConfig(
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("processName")] string ProcessName,
        [property: JsonPropertyName("sampleHz")] int SampleHz,
        [property: JsonPropertyName("gameVersion")] string GameVersion,
        [property: JsonPropertyName("source")] string Source,
        [property: JsonPropertyName("survivorBases")] string SurvivorBases,
        // t_6bd03ec5 / W13-DEV (operator mandate): "whenever started check the ED
        // ver and look for a matching offset" — autoUpdateOffsets defaults TRUE and
        // offsetsSource defaults to the pinned Wagnard upstream. When the live
        // version has no local matching table and autoUpdate is on, the harness
        // fetches one (bounded, verified before adoption); when false, a mismatch
        // only logs. Both defaulted so legacy JSON keeps loading unchanged.
        [property: JsonPropertyName("autoUpdateOffsets")] bool AutoUpdateOffsets = true,
        [property: JsonPropertyName("offsetsSource")] string OffsetsSource =
            EdMoza.Harness.LiveConnect.WagnardOffsetsFetcher.PinnedSourceUrl
    );

    /// <summary>
    /// M3-MEM-WIRE: the SEPARATE, isolated force surface for memory-driven
    /// haptics (PRD §4b #2) — its own channel mapping, stick axis, thresholds,
    /// envelopes, low-pass and scaling, distinct from the discrete event effects.
    /// Defaults are designated PROTO-2 placeholders to calibrate against capture.
    /// REBRANDED as the "Thrust Vectors" section (2026-10-16, operator): the 360
    /// surge+sway thrust voice's per-axis enable switches + curve knobs now live
    /// here and are wired into the harness MotionTranslationConfig (EnableThrustX/Y
    /// silence the X/sway or Y/surge axis on the wire; Exponent is the root-curve
    /// alpha; GMax is the G ceiling that reads as full force — boost ~4 G; SurgeGain /
    /// SwayGain are the per-axis lightening gains (surge 1.0, sway 0.6).
    /// Serialized under the "thrustVectors" json key.
    /// </summary>
    public record MemoryForceConfig(
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("channel")] string Channel,
        [property: JsonPropertyName("axis")] string Axis,
        [property: JsonPropertyName("threshold")] double Threshold,
        [property: JsonPropertyName("scale")] double Scale,
        [property: JsonPropertyName("maxForce")] double MaxForce,
        [property: JsonPropertyName("damping")] double Damping,
        [property: JsonPropertyName("attackMs")] int AttackMs,
        [property: JsonPropertyName("decayMs")] int DecayMs,
        [property: JsonPropertyName("enableThrustX")] bool EnableThrustX = true,
        [property: JsonPropertyName("enableThrustY")] bool EnableThrustY = true,
        [property: JsonPropertyName("exponent")] double Exponent = 0.5,
        [property: JsonPropertyName("gMax")] double GMax = 4.0,
        [property: JsonPropertyName("surgeGain")] double SurgeGain = 1.0,
        [property: JsonPropertyName("swayGain")] double SwayGain = 0.6,
        // v3.4 (2026-10-17) / v3.4.2 (2026-10-17, operator): the GUI "SRV Surge Scale"
        // knob — an SRV-ONLY dampening scale applied to the surge->Y gain when the
        // harness sees a VehicleMode.Srv sample. v3.4 shipped 1.0 (current feel / no
        // change); v3.4.2 makes the COMPILED default 0.6 so out of the box an SRV
        // dampens the Y/surge axis (a fresh/lifted config with no srvSurgeScale key now
        // falls back to 0.6). Still strictly SRV-only: X/sway stays at SwayGain,
        // Ship/supercruise untouched, and fully tuneable live via the GUI knob (or the
        // CLI --srv-thrust secondary writer to this same config; GUI config wins on load).
        [property: JsonPropertyName("srvSurgeScale")] double SrvSurgeScale = 0.6,
        // v3.4.1 (2026-10-17, operator) / v3.4.2 (2026-10-17, operator): the GUI "SRV Sway
        // Scale (X)" knob — the lateral counterpart to SRV Surge Scale. An SRV-ONLY
        // dampening scale applied to the sway->X gain when the harness sees a
        // VehicleMode.Srv sample. v3.4.1 shipped 1.0 (current feel / no change); v3.4.2
        // makes the COMPILED default 0.6 so out of the box an SRV dampens the X/sway
        // axis too (a fresh/lifted config with no srvSwayScale key now falls back to 0.6).
        // Strictly SRV-only: each SRV scale damps its OWN axis (surge->Y, sway->X)
        // independently; Ship/supercruise untouched on both. Authoritative single source
        // — the GUI knob is the value the engine runs (the CLI --srv-sway is a secondary
        // writer to this same config; when both exist the GUI config wins on load).
        [property: JsonPropertyName("srvSwayScale")] double SrvSwayScale = 0.6,
        // v3.6 (2026-10-17, operator): the GUI "FSD Thrust Scale" knob — the FSD/supercruise
        // thrust-vector GAIN ('I also want the thrust vector GAIN for FSD exposed in the UI.
        // I believe we reduced it.'). Mirrors EffectTuning.SupercruiseThrustScale (0.6, the
        // same value a cold/fresh config produces) and maps into the harness thrust config
        // (shown == run == tuned). Applies ONLY in the in-system Supercruise regime to the
        // surge->Y pull; Hyperspace FSDJump and NormalSpace stay FULL, and it does NOT touch
        // SurgeGain / SwayGain / the SRV scales or any other voice.
        [property: JsonPropertyName("fsdThrustScale")] double FsdThrustScale = 0.6);

    /// <summary>One canonical MOZA-native ED FFB event (from MOZA Cockpit).
    /// <see cref="OverlappingOurEffects"/> lists the ids of OUR catalog entries
    /// that cover the same in-game moment. MOZA fires these natively, so by
    /// default our engine SKIPS the overlapping recipes (complementary coverage,
    /// no double FFB); enabling a toggle TAKES that event OVER from MOZA so OUR
    /// engine fires it instead.</summary>
    public sealed record MozaEventInfo(
        string DisplayName,
        string JsonKey,
        IReadOnlyList<string> OverlappingOurEffects);

    /// <summary>Read-only reference of MOZA's 8 predefined ED FFB events, kept in
    /// code (t_c2893dab). The MOZA events are ENABLE toggles only — MOZA has no
    /// per-event strength sliders — so we mirror that: no invented knobs.</summary>
    public static class MozaEvents
    {
        public static readonly IReadOnlyList<MozaEventInfo> All = new[]
        {
            new MozaEventInfo("FSD Startup", "fsdStartup", new[] { "StartJump", "FsdCharging", "FSDJump" }),
            new MozaEventInfo("Hyperspace Jump", "hyperspaceJump", new[] { "FSDJump", "StartJump" }),
            new MozaEventInfo("FSD Shutdown", "fsdShutdown", new[] { "SupercruiseExit", "FsdCooldown" }),
            new MozaEventInfo("Orbital Cruise", "orbitalCruise", new[] { "Supercruise" }),
            new MozaEventInfo("Ship Landing Gear Motion", "landingGear", new[] { "Gear" }),
            new MozaEventInfo("Overheat Warning", "overheatWarning", new[] { "Overheating" }),
            new MozaEventInfo("System Shutdown", "systemShutdown", new[] { "Died", "CockpitBreached" }),
            new MozaEventInfo("Weapon Hardpoint Deployment", "weaponHardpoint", new[] { "Hardpoints" }),
        };

        /// <summary>The full set of OUR catalog effect ids that overlap MOZA's
        /// events. This is the DEFAULT suppressed set — MOZA fires all 8 natively,
        /// so our engine skips every overlapping recipe unless the operator takes
        /// one over.</summary>
        public static IReadOnlySet<string> OverlappingOurEffectIds()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ev in All)
                foreach (var id in ev.OverlappingOurEffects)
                    set.Add(id);
            return set;
        }
    }

    /// <summary>MOZA-native ED event enable toggles (t_c2893dab; per-event opt-in
    /// t_85278799). Enable-only — MOZA has no per-event strength sliders, so neither
    /// do we. NOTE: ALL EIGHT ARE OFF BY DEFAULT. MOZA fires all 8 natively, so
    /// with every toggle off our engine SKIPS the overlapping recipes (complementary
    /// coverage — each in-game moment is covered by exactly one side). Enabling a
    /// toggle TAKES that event OVER from MOZA: our engine now fires it, and the
    /// operator disables it in MOZA Cockpit. The events must ALSO be enabled in MOZA
    /// Cockpit to take effect (Cockpit config is handled on the MOZA side, not by
    /// us).</summary>
    public class MozaEventConfig
    {
        /// <summary>MOZA-native ED event enable toggles (t_c2893dab; per-event opt-in
        /// t_85278799). Enable-only — MOZA has no per-event strength sliders, so neither
        /// do we. NOTE: ALL EIGHT ARE ON BY DEFAULT (t_ac868897). MOZA fires all 8
        /// natively, so with every toggle on our engine TAKES those events over from MOZA
        /// and fires them itself; the events must ALSO be enabled in MOZA Cockpit to take
        /// effect (Cockpit config is handled on the MOZA side, not by us).</summary>
        [JsonPropertyName("fsdStartup")] public bool FsdStartup { get; set; } = true;
        [JsonPropertyName("hyperspaceJump")] public bool HyperspaceJump { get; set; } = true;
        [JsonPropertyName("fsdShutdown")] public bool FsdShutdown { get; set; } = true;
        [JsonPropertyName("orbitalCruise")] public bool OrbitalCruise { get; set; } = true;
        [JsonPropertyName("landingGear")] public bool LandingGear { get; set; } = true;
        [JsonPropertyName("overheatWarning")] public bool OverheatWarning { get; set; } = true;
        [JsonPropertyName("systemShutdown")] public bool SystemShutdown { get; set; } = true;
        [JsonPropertyName("weaponHardpoint")] public bool WeaponHardpoint { get; set; } = true;

        /// <summary>Whether the given canonical MOZA event is enabled in this config.
        /// <see cref="MozaEvents.All"/> carries the json-key ↔ toggle correspondence
        /// used here; unknown keys default to OFF.</summary>
        public bool IsEnabled(MozaEventInfo info)
            => info?.JsonKey switch
            {
                "fsdStartup" => FsdStartup,
                "hyperspaceJump" => HyperspaceJump,
                "fsdShutdown" => FsdShutdown,
                "orbitalCruise" => OrbitalCruise,
                "landingGear" => LandingGear,
                "overheatWarning" => OverheatWarning,
                "systemShutdown" => SystemShutdown,
                "weaponHardpoint" => WeaponHardpoint,
                _ => false,
            };

        /// <summary>The set of OUR catalog effect ids the engine must SKIP at the
        /// fire point (t_85278799 + complementary-model scope change). This is the
        /// FULL overlap catalog MINUS the events the operator has TAKEN OVER
        /// (enabled). Default (all toggles off) = suppress every overlapping
        /// our-recipe, because MOZA fires all 8 natively; enabling a toggle removes
        /// that event's overlaps so OUR engine fires them instead. Fed to the engine
        /// so those causes never double-fire.</summary>
        public IReadOnlySet<string> SuppressedOverlappingOurEffectIds()
        {
            var suppressed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ev in MozaEvents.All)
                foreach (var id in ev.OverlappingOurEffects)
                    suppressed.Add(id);
            foreach (var ev in MozaEvents.All)
                if (IsEnabled(ev))
                    foreach (var id in ev.OverlappingOurEffects)
                        suppressed.Remove(id);
            return suppressed;
        }

        /// <summary>True when every one of MOZA's 8 event toggles is enabled.</summary>
        public bool AllEnabled()
        {
            foreach (var ev in MozaEvents.All)
                if (!IsEnabled(ev)) return false;
            return true;
        }

        /// <summary>Set every one of MOZA's 8 event toggles to the given state.</summary>
        public void SetAll(bool value)
        {
            FsdStartup = value;
            HyperspaceJump = value;
            FsdShutdown = value;
            OrbitalCruise = value;
            LandingGear = value;
            OverheatWarning = value;
            SystemShutdown = value;
            WeaponHardpoint = value;
        }
    }

    /// <summary>
    /// W7 (t_e313bf76): the LIVE WEAPON-HAPTICS section — the config gate that turns the
    /// validated offline weapon pipeline (tap log -> WeaponEngine -> SessionGuard ->
    /// VoicePlan -> HapticScheduler -> IHapticSink) into a live bridge feature. ON by
    /// default (operator directive 2027-01-01: weapons are part of the product, not an
    /// opt-in experiment); a missing tap log is survivable — the runtime logs once and
    /// waits for the file, so a machine without the tap DLL behaves like the old build. Blank override paths
    /// fall back to the repo's resolution conventions (tap log: %LOCALAPPDATA%\EDMozaTap\
    /// tap.log; journal dir: Saved Games\Frontier Developments\Elite Dangerous, with the
    /// EDMOZA_TAP_LOG / EDMOZA_JOURNAL_DIR environment overrides); <c>cueMap</c> defaults
    /// to the same shipped map the offline CLI gates on.
    /// </summary>
    public sealed record WeaponsConfig(
        [property: JsonPropertyName("enabled")] bool Enabled = true,
        [property: JsonPropertyName("tapLog")] string TapLog = "",
        [property: JsonPropertyName("journalDir")] string JournalDir = "",
        [property: JsonPropertyName("cueMap")] string CueMap = "data/cue-map-20261219.json",
        [property: JsonPropertyName("voicesFile")] string VoicesFile = "data/weapons-voices.json");

    /// <summary>SDD-8 top-level bridge configuration.</summary>
    public record Config
    {
        /// <summary>
        /// t_ed5f8a7b: the versioned CONFIG SCHEMA. Stamped when saved; read + upgraded
        /// on load by <see cref="ConfigSchemaMigrator"/> (run inside
        /// <see cref="FromPersistedJson"/>), so a config preserved by the auto-update
        /// install is carried forward safely across version changes. A config written by
        /// a build newer than this one loads as fresh defaults + a warning (never crash).
        /// </summary>
        [JsonPropertyName("configSchemaVersion")]
        public int ConfigSchemaVersion { get; set; } = ConfigSchemaMigrator.CurrentSchemaVersion;

        /// <summary>
        /// t_sot_20261016: the configured feel-recipe version. Persisted alongside the
        /// config; a config saved by an OLDER binary (recipeVersion &lt; current) is
        /// reconciled on load to the authoritative tuned feel voices
        /// (<see cref="ReconcileTunedFeelVoices"/>), so shown == run == tuned. New
        /// configs and fresh defaults are stamped with the current version.
        /// </summary>
        [JsonPropertyName("recipeVersion")]
        public int RecipeVersion { get; set; } = EdMoza.Harness.Engine.EffectTuning.RecipeVersion;

        [JsonPropertyName("telemetryDir")]
        public string TelemetryDir { get; set; } = "%USERPROFILE%\\Saved Games\\Frontier Developments\\Elite Dangerous";

        [JsonPropertyName("masterGain")]
        public double MasterGain { get; set; } = 1.0;

        [JsonPropertyName("engine")]
        public EngineConfig Engine { get; set; } = new EngineConfig(20, 50, 0, 1, 80);

        [JsonPropertyName("device")]
        public DeviceConfig Device { get; set; } = new DeviceConfig("", new[] { 1000, 5000 }, "Main_CtrlFfbEnable");

        [JsonPropertyName("logging")]
        // Default durable-file level is QUIET (t_9428733f, t_dd5ca805 — operator
        // directive 2026-10-28: "the log is saving WAY too much stuff right now.
        // Perhaps default to a higher log level"): "warn" keeps ONLY warnings +
        // errors and the always-durable causes/signals by default; the lifecycle/
        // attach lines and the per-sample "translation thrust" telemetry (Level="info")
        // are OFF unless the operator raises the Level in the Configure UI (Level
        // combo, TwoWay-bound) or the config file — deep telemetry on demand.
        public LoggingConfig Logging { get; set; } = new LoggingConfig("%LOCALAPPDATA%\\EDMozaBridge\\bridge.log", "warn", 1048576, 3);

        [JsonPropertyName("memoryTelemetry")]
        public MemoryTelemetryConfig MemoryTelemetry { get; set; } = new MemoryTelemetryConfig(true,
            "EliteDangerous64", 30, "", "wagnard-xml", "");

        [JsonPropertyName("thrustVectors")]
        public MemoryForceConfig MemoryForces { get; set; } = new MemoryForceConfig(true,
            "Surge", "both", 0.15, 0.35, 0.65, 0.6, 120, 350);

        /// <summary>MOZA-native ED event enable toggles (t_c2893dab / t_85278799).
        /// MOZA fires all 8 natively, so with every toggle off (the default) our
        /// engine SKIPS the overlapping recipes; enabling a toggle TAKES that event
        /// OVER from MOZA so our engine fires it instead. The events must also be
        /// enabled in MOZA Cockpit to take effect.</summary>
        [JsonPropertyName("mozaEvents")]
        public MozaEventConfig MozaEvents { get; set; } = new MozaEventConfig();

        /// <summary>
        /// W7 (t_e313bf76): the live weapon-haptics runtime gate. OFF (the default) =
        /// the bridge is byte-for-byte the same as today; ON starts the WeaponsRuntime
        /// from the tap log and journal dir (blank = repo resolution conventions) and
        /// stops/re-registers on ship changes.
        /// </summary>
        [JsonPropertyName("weapons")]
        public WeaponsConfig Weapons { get; set; } = new WeaponsConfig();

        [JsonPropertyName("effects")]
        public ObservableCollection<Effect> Effects { get; set; } = DefaultEffects();

        /// <summary>
        /// epic t_20e2567c — the NAMED VOICE library, serialized under the "voices:"
        /// json section (single source of truth for a composed voice = tracks of timed
        /// primitives). Every fresh Config is seeded with one-for-one snapshots of all
        /// existing source-built tuned voices (<see cref="EdMoza.Harness.Engine.VoiceLibrary.Seed"/>),
        /// so the Configure UI shows exactly what the engine fires. NON-DESTRUCTIVE:
        /// this section only ADDS to the config — the existing flat "effects:" defaults
        /// + recorded-defaults overlay are untouched. The deserializer is tolerant /
        /// forward-compatible: unknown fields are ignored and a persisted config missing
        /// "voices:" keeps the seeded library (it is never zeroed on load).
        /// </summary>
        [JsonPropertyName("voices")]
        public Dictionary<string, EdMoza.Harness.Models.Voice> Voices { get; set; } = VoiceLibrary_Seed();

        // t_c2cc76f5 Bug1(b): a persisted config from the OLD single-source XOR "ours"
        // model (ffbSource:"ours" + ALL 8 mozaEvents toggles true) must NOT silently
        // produce a double-fire under the new complementary model. In the old model,
        // all-true + ffbSource:"ours" meant "our engine handles all 8, MOZA off". Under
        // the complementary model a toggle=ENABLED means "TAKE OVER from MOZA" — our
        // engine fires that overlap while MOZA ALSO fires it natively → conflict/runaway
        // (the Hardpoints shake). So an all-true legacy shape migrates to the complementary
        // default (all toggles OFF): MOZA native handles its 8, our engine skips them.
        // Detection is keyed on the legacy ffbSource:"ours" marker so a genuine
        // complementary "take over everything" config (no such marker) is NOT clobbered.
        public static Config FromPersistedJson(string json, out bool migratedLegacy)
            => FromPersistedJson(json, out migratedLegacy, out _);

        public static Config FromPersistedJson(string json, out bool migratedLegacy, out string? migrationWarning)
        {
            migrationWarning = null;

            // t_ed5f8a7b schema gate: a config written by a NEWER build than we support
            // cannot be safely interpreted — load FRESH DEFAULTS and WARN (never crash,
            // never guess at a schema we do not know).
            if (!ConfigSchemaMigrator.IsSupported(json))
            {
                migrationWarning = $"config schema v{ConfigSchemaMigrator.ReadVersion(json)} is newer than this build supports (v{ConfigSchemaMigrator.CurrentSchemaVersion}) — loaded defaults";
                migratedLegacy = false;
                var refused = new Config();
                refused.ConfigSchemaVersion = ConfigSchemaMigrator.CurrentSchemaVersion;
                return refused;
            }

            // Run the VERSIONED upgrade chain on the raw JSON BEFORE deserializing so
            // every loader (start, Import, LoadProfile, ConfigureView import, CLI read)
            // shares one migration path. Legacy markers (ffbSource, memoryForces,
            // recipeVersion) survive it, so the logic migrations below see the same JSON.
            var jsonToLoad = ConfigSchemaMigrator.Upgrade(json, out int fromVersion, out bool schemaMigrated);
            if (schemaMigrated)
            {
                migrationWarning = fromVersion switch
                {
                    0 => "config updated from a legacy (unversioned) schema",
                    _ => $"config updated from schema v{fromVersion}"
                };
            }

            // Deserialization may throw for a genuinely CORRUPT (not merely versioned-old) file —
            // that is surfaced by the loader (Import/Load catch it and show an error banner),
            // which is the established correct behaviour for a lost/corrupt config. The
            // "load with defaults + warn, never crash" guarantee (t_ed5f8a7b) applies to
            // UNKNOWN/OLDER-THAN-SUPPORTED SCHEMAS, handled above by the schema gate.
            var cfg = JsonSerializer.Deserialize<Config>(jsonToLoad) ?? new Config();
            // Original XOR-model migration (t_c2cc76f5): an all-on + ffbSource:"ours"
            // legacy config migrates to the complementary default (all toggles OFF).
            migratedLegacy = cfg.MozaEvents.AllEnabled() && HasLegacySingleSourceMarker(jsonToLoad);
            if (migratedLegacy) cfg.MozaEvents.SetAll(false);   // complementary default: MOZA native wins
            // t_thrustperaxis (2026-10-16): also apply the silent memoryForces →
            // thrustVectors key migration (a renamed-section load must not drop the
            // operator's throttle settings). Independent of the MOZA migration above.
            MigrateLegacyKeys(jsonToLoad, cfg);
            // t_sot_20261016: reconcile the tuned feel voices to the authoritative
            // recipe values so shown == run == tuned even when a stale/older persisted
            // config (no recipeVersion marker, or an older one) carried pre-retune
            // values (0.40/0.35) that would otherwise override the tuned buzz.
            ReconcileTunedFeelVoices(jsonToLoad, cfg);
            // t_84d726f1 / ffb-save: fold recorded overlays (ffb-save / GUI
            // Record-as-default) into the SHOWN rows so the Configure screen displays
            // the same authoritative default the engine runs.
            ApplyRecordedDefaults(cfg);
            // t_overheat_damage: a DEPLOYED config written before the HeatDamage row
            // existed has NO HeatDamage effect in its "effects:" list — but the engine
            // EffectMap registers a HeatDamage recipe nonetheless, so leaving the row out
            // would hide an active combat effect from the Configured Actions list. Re-
            // register it (idempotently: never duplicates an existing row or clobbers the
            // operator's enable/tuning if they already have one).
            EnsureHeatDamageRegistered(cfg);
            return cfg;
        }

        /// <summary>
        /// t_sot_20261016: SINGLE SOURCE OF TRUTH for the tuned feel voices. A persisted
        /// config whose <c>recipeVersion</c> is missing (an older-binary config) or older
        /// than <see cref="EdMoza.Harness.Engine.EffectTuning.RecipeVersion"/> is reconciled:
        /// the FSD charge / FSD cooldown (and other tuned feel) effect rows are rewritten to
        /// the authoritative <see cref="EdMoza.Harness.Engine.EffectTuning"/> values — the
        /// values the engine actually executes — and the config is stamped with the current
        /// version. So a stale config.json can never silently run old feel values; what the
        /// UI shows is exactly what the engine fires. A config already at (or newer than) the
        /// current version is left untouched — it is the operator's deliberate, current tuning.
        /// </summary>
        private static void ReconcileTunedFeelVoices(string json, Config cfg)
        {
            int persistedVersion = EffectTuning_UnversionedMarker(json);
            if (persistedVersion >= EdMoza.Harness.Engine.EffectTuning.RecipeVersion)
                return;   // already current (or newer) — deliberate tuning preserved

            // Journal/flag effect rows that carry a tuned feel voice, keyed by the
            // canonical catalog id → authoritative (type, mag, axis). Type/Axis map to
            // the SDD-8 enums here (sine/both/x) because these ARE the recruited enums.
            void RewriteEffect(string id, EffectType type, double mag, EffectAxis axis)
            {
                for (int i = 0; i < cfg.Effects.Count; i++)
                {
                    var e = cfg.Effects[i];
                    if (!string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                    cfg.Effects[i] = new Effect(e.Id, e.Enabled, type, mag, e.DurationMs, axis,
                        e.Direction, e.Envelope);
                }
            }

            // FSD charge buzz (t_fsdbuzz): subtle, high-frequency, both axes.
            RewriteEffect("StartJump", EffectType.sine, EdMoza.Harness.Engine.EffectTuning.FsdChargeMagnitude, EffectAxis.both);
            RewriteEffect("FSDCharge", EffectType.sine, EdMoza.Harness.Engine.EffectTuning.FsdChargeMagnitude, EffectAxis.both);
            RewriteEffect("FsdCharging", EffectType.sine, EdMoza.Harness.Engine.EffectTuning.FsdChargeMagnitude, EffectAxis.both);
            // FSD cooldown buzz (t_fsdcooldown): light, x-axis (decel sweep is engine-side).
            RewriteEffect("FsdCooldown", EffectType.sine, EdMoza.Harness.Engine.EffectTuning.FsdCooldownMagnitude, EffectAxis.x);
            // Space-turbulence sway (t_hyperspace): subtle slow sway, both axes.
            RewriteEffect("SpaceTurbulence", EffectType.sine, EdMoza.Harness.Engine.EffectTuning.SpaceTurbulenceMagnitude, EffectAxis.both);

            // Status-flag triggers carry a per-flag voice too; keep their FSD entries
            // consistent with the tuned recipe for the same shown == run guarantee.
            if (cfg.StatusFlagTriggers is not null)
            {
                foreach (var (flag, t) in new List<KeyValuePair<string, StatusFlagTrigger>>(cfg.StatusFlagTriggers))
                {
                    if (string.Equals(flag, "FsdCooldown", StringComparison.OrdinalIgnoreCase))
                        cfg.StatusFlagTriggers[flag] = t with { Type = EffectType.sine, Mag = EdMoza.Harness.Engine.EffectTuning.FsdCooldownMagnitude, Axis = EffectAxis.x };
                    else if (string.Equals(flag, "FsdCharging", StringComparison.OrdinalIgnoreCase))
                        cfg.StatusFlagTriggers[flag] = t with { Type = EffectType.sine, Mag = EdMoza.Harness.Engine.EffectTuning.FsdChargeMagnitude, Axis = EffectAxis.both };
                }
            }

            cfg.RecipeVersion = EdMoza.Harness.Engine.EffectTuning.RecipeVersion;
        }

        /// <summary>
        /// t_84d726f1 / ffb-save: fold every recorded default (the EffectTuning
        /// overlay written by `ffb-save --voice <id>` / GUI Record-as-default) into
        /// the matching Configured-Actions rows so the UI SHOWS the same authoritative
        /// default the engine RUNS (shown == run). A recorded id that has no config
        /// row is skipped (the engine's EffectMap/recipe fallback still honors it).
        /// </summary>
        private static void ApplyRecordedDefaults(Config cfg)
        {
            foreach (var (id, voice) in EdMoza.Harness.Engine.EffectTuning.Overlay.Snapshot())
            {
                for (int i = 0; i < cfg.Effects.Count; i++)
                {
                    var e = cfg.Effects[i];
                    if (!string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                    cfg.Effects[i] = new Effect(e.Id, e.Enabled, TypeFromName(voice.Type),
                        voice.Mag, voice.DurationMs, AxisFromName(voice.Axis),
                        e.Direction, e.Envelope, e.FrequencyHz);
                }
            }
        }

        /// <summary>
        /// t_overheat_damage (2026-10-16): REGISTER the HeatDamage combat effect into
        /// the Configured-Actions catalog so it is visible/editable/reassignable in the
        /// UI like every other combat event. The engine's EffectMap already fires a
        /// HeatDamage recipe, so a deployed config written before this row still RAN it —
        /// but the row was missing from the Configure screen's EVENTS list. Idempotent:
        /// if a HeatDamage row is already present (enable/tuning of the operator's), it
        /// is left untouched; this never duplicates or rewrites it. Used by
        /// <see cref="FromPersistedJson"/> so an old deployed config gains the row on load.
        /// </summary>
        public static void EnsureHeatDamageRegistered(Config cfg)
        {
            if (cfg?.Effects is null) return;
            foreach (var e in cfg.Effects)
                if (!string.IsNullOrWhiteSpace(e.Id)
                    && string.Equals(e.Id, "HeatDamage", StringComparison.OrdinalIgnoreCase))
                    return;                                             // already registered — preserve operator tuning
            cfg.Effects.Add(new Effect(
                "HeatDamage", true, EffectType.square,
                EdMoza.Harness.Engine.EffectTuning.OverheatBuzzMagnitude,   // 0.10
                EdMoza.Harness.Engine.EffectTuning.OverheatDamageBuzzMs,    // 100ms
                EffectAxis.both,
                new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));
        }

        /// <summary>
        /// t_84d726f1 / ffb-save: fold recorded defaults into a FRESH default catalog
        /// (a brand-new Config with no persisted file) so the Configure screen STILL
        /// shows == runs a recorded voice on the very first launch. EffectMap/engine
        /// recipe fallbacks already honor the overlay; this keeps the UI's catalog in
        /// lock-step.
        /// </summary>
        public static void ApplyRecordedToFreshCatalog(
            System.Collections.ObjectModel.ObservableCollection<Effect> catalog)
        {
            foreach (var (id, voice) in EdMoza.Harness.Engine.EffectTuning.Overlay.Snapshot())
            {
                for (int i = 0; i < catalog.Count; i++)
                {
                    var e = catalog[i];
                    if (!string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                    catalog[i] = new Effect(e.Id, e.Enabled, TypeFromName(voice.Type),
                        voice.Mag, voice.DurationMs, AxisFromName(voice.Axis),
                        e.Direction, e.Envelope, e.FrequencyHz);
                }
            }
        }

        private static EffectType TypeFromName(string n) => (n ?? "").Trim() switch
        {
            "constant" => EffectType.constant,
            "ramp" => EffectType.ramp,
            "square" => EffectType.square,
            "sine" => EffectType.sine,
            "triangle" => EffectType.triangle,
            "sawtooth_up" or "sawtoothUp" => EffectType.sawtoothUp,
            "sawtooth_down" or "sawtoothDown" => EffectType.sawtoothDown,
            "spring" => EffectType.spring,
            "damper" => EffectType.damper,
            "inertia" => EffectType.inertia,
            _ => EffectType.friction,
        };

        private static EffectAxis AxisFromName(string n) => (n ?? "").Trim().ToLowerInvariant() switch
        {
            "x" => EffectAxis.x,
            "y" => EffectAxis.y,
            _ => EffectAxis.both,
        };

        /// <summary>
        /// The feel-recipe version a persisted config claims, or 0 when the marker is
        /// absent (an older-binary config that predates recipe versioning). Any config
        /// without/with-older version is stale and gets reconciled on load.
        /// </summary>
        private static int EffectTuning_UnversionedMarker(string json)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("recipeVersion", out var rv)
                    && rv.TryGetInt32(out int v))
                    return v;
            }
            catch { /* treat a malformed doc as unversioned (reconcile) */ }
            return 0;
        }

        /// <summary>
        /// t_thrustperaxis (2026-10-16): the "Thrust Vectors" section was renamed from
        /// the old "Memory Force" (json key memoryForces → thrustVectors). A config
        /// persisted before the rename still carries memoryForces; without a migration
        /// the throttle settings would silently reset to defaults on load. Copy the
        /// legacy memoryForces payload into thrustVectors when the new key is absent.
        /// </summary>
        private static bool MigrateLegacyKeys(string json, Config cfg)
        {
            bool migrated = false;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root = doc.RootElement;
                // New-style wins; only apply the legacy copy when the new key is missing.
                if (root.TryGetProperty("memoryForces", out var old)
                    && !root.TryGetProperty("thrustVectors", out _))
                {
                    string legacy = old.GetRawText();
                    if (!string.IsNullOrWhiteSpace(legacy))
                    {
                        var legacyCfg = JsonSerializer.Deserialize<MemoryForceConfig>(legacy);
                        if (legacyCfg is not null)
                        {
                            cfg.MemoryForces = legacyCfg;
                            migrated = true;
                        }
                    }
                }
            }
            catch { /* a malformed legacy block must not break the load */ }
            return migrated;
        }

        private static bool HasLegacySingleSourceMarker(string json)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty("ffbSource", out var fb)
                    && string.Equals(fb.GetString(), "ours", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// t_b3e5a391: the "Status Flag triggers" section — one row per enumerated
        /// Status.json flag, keyed by canonical flag name. Each row is an
        /// opt-in per-flag voice: when <see cref="StatusFlagTrigger.Enabled"/> is
        /// ON and the flag transitions on its configured
        /// <see cref="StatusFlagTrigger.Edge"/>, the engine fires that voice and
        /// preempts the generic flag row (so the shipped "Configured Actions" rows
        /// for Gear, Overheating, … stay unchanged). EVERY enumerated flag is
        /// seeded with a harmless default (Enabled=false, Edge=Both); the VM exposes
        /// the same set so the UI can bind every flag.
        /// </summary>
        [JsonPropertyName("statusFlagTriggers")]
        public Dictionary<string, StatusFlagTrigger> StatusFlagTriggers { get; set; }
            = DefaultStatusFlagTriggers();

        /// <summary>
        /// epic t_20e2567c V3 — the VOICE BINDINGS map: an event-or-flag-transition key
        /// → a named voice id. Keys are journal event names ("MaterialCollected",
        /// "FSDJump", "StartJump", ...) or status-flag transitions in "{flag}:{ON|OFF}"
        /// form ("Gear:ON", "CargoScoop:OFF", "Hardpoints:ON", ...). Binding a voice
        /// REPLACES that event's flat (and multi-voice) effect. Resolution precedence:
        /// voice binding → per-effect override → flat EffectSpec default.
        /// Suppression/overlap (MOZA takeover gates, SRV-vs-ship) apply identically.
        /// Empty by default — legacy flat behavior is preserved until a voice is bound.
        /// EXCEPTION (operator request 2027-01-01): the two docking-request OUTCOMES ship
        /// bound to their dedicated cue voices, so a fresh config answers a docking
        /// request with the single "confirmed" buzz and a refusal with the double buzz.
        /// A persisted config keeps whatever the operator set (this is only the seed).
        /// </summary>
        [JsonPropertyName("voiceBindings")]
        public Dictionary<string, string> VoiceBindings { get; set; }
            = DefaultVoiceBindings();

        /// <summary>The seeded bindings: an event id → a named voice from the library.</summary>
        public static Dictionary<string, string> DefaultVoiceBindings() =>
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["DockingGranted"] = EdMoza.Harness.Engine.VoiceLibrary.Ids.DockingConfirmed,
                ["DockingDenied"] = EdMoza.Harness.Engine.VoiceLibrary.Ids.DockingRejected,
            };

        /// <summary>Seed one row per enumerated Status.json flag (all disabled).</summary>
        public static Dictionary<string, StatusFlagTrigger> DefaultStatusFlagTriggers()
        {
            var map = new Dictionary<string, StatusFlagTrigger>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, name) in EdMoza.Harness.Engine.FlagBits.Registry)
                map[name] = DefaultFlagTrigger();
            foreach (var (_, name) in EdMoza.Harness.Engine.FlagBits.Registry2)
                map[name] = DefaultFlagTrigger();
            return map;
        }

        private static StatusFlagTrigger DefaultFlagTrigger()
            => new(false, FlagEdge.Both, EffectType.sine, 0.30, 300, EffectAxis.both,
                new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0));

        /// <summary>
        /// The default "Configured Actions" catalog (SDD §5). These are the
        /// actions/effects the bridge is configured for — one row per logical
        /// action, covering both journal events (FSDJump, HullDamage, …) and
        /// status-flag conditions (Gear, Overheating, …). The Configure tab
        /// renders EVERY entry in this collection; seeding the full set (rather
        /// than a single HullDamage placeholder) is what makes the list show all
        /// configured actions instead of "the one example". Magnitudes are
        /// normalized [0,1]; DurationMs 0 marks a continuous/loop action.
        /// </summary>
        public static ObservableCollection<Effect> DefaultEffects()
        {
            var catalog = new ObservableCollection<Effect>();
            var wrap = new EffectEnvelope(0.0, 0.0, 0, 0);

            // --- Journal events (SDD §5.2) ---
            // t_90bac8f4: StartJump/FSDCharge are the MOZA StartJump charge buzz
            // (continuous periodic sine; duration 0 = continuous). An FSDCharge row
            // is the explicit tuning knob for the charge voice (the engine recipe
            // reads it for magnitude/type/axis). FSDJump is the one-shot ramp kick.
            // t_sot_20261016: the FEEL values seeded here ARE the authoritative tuned
            // ones (EffectTuning) — the config is the single source the UI shows AND
            // the engine executes, so a fresh default already carries the tuned buzz.
            Add(catalog, "StartJump", true, EffectType.sine, EdMoza.Harness.Engine.EffectTuning.FsdChargeMagnitude, 0, EffectAxis.both, wrap);
            Add(catalog, "FSDCharge", true, EffectType.sine, EdMoza.Harness.Engine.EffectTuning.FsdChargeMagnitude, 0, EffectAxis.both, wrap);
            Add(catalog, "FSDJump", true, EffectType.ramp, EdMoza.Harness.Engine.EffectTuning.FsdEntryKickMagnitude, EdMoza.Harness.Engine.EffectTuning.FsdEntryKickDurationMs, EffectAxis.y, wrap);
            // t_90bac8f4: hyperspace-tunnel turbulence sway (SINE_SPACE_TURBULENCE_SHAKE,
            // 2026-10-15 hyperspace test) — engaged on StartJump(Hyperspace), released
            // at FSDJump. A subtle continuous periodic sine; this row is the tuning
            // knob for the turbulence recipe (the engine reads it for magnitude/type/axis).
            Add(catalog, "SpaceTurbulence", true, EffectType.sine, EdMoza.Harness.Engine.EffectTuning.SpaceTurbulenceMagnitude, 0, EffectAxis.both, wrap);
            // t_fsdentryexit + operator FINAL v3.1 (2026-10-17): FSD ENTRY/EXIT is the
            // FORWARD/BACKWARD SURGE RAMP on Y. ENTRY (SupercruiseEntry) = RAMP
            // 0->0.65/Y/dir(0,18000)=REAR/800ms; EXIT (SupercruiseExit) = RAMP
            // 0->0.65/Y/dir(0,0)=FRONT/800ms (opposite).
            Add(catalog, "SupercruiseEntry", true, EffectType.ramp, EdMoza.Harness.Engine.EffectTuning.FsdEntryKickMagnitude, EdMoza.Harness.Engine.EffectTuning.FsdEntryKickDurationMs, EffectAxis.y, wrap);
            Add(catalog, "SupercruiseExit", true, EffectType.ramp, EdMoza.Harness.Engine.EffectTuning.FsdExitKickMagnitude, EdMoza.Harness.Engine.EffectTuning.FsdExitKickDurationMs, EffectAxis.y, wrap);
            Add(catalog, "HullDamage", true, EffectType.square, EdMoza.Harness.Engine.EffectTuning.HullDamageMagnitude, EdMoza.Harness.Engine.EffectTuning.HullDamageDurationMs, EffectAxis.y,
                new EffectEnvelope(0.4, 0.2, 30, 60));
            // t_overheat_damage (2026-10-16): the HeatDamage journal event — an URGENT
            // over-heat pulse (square 0.10 / 100ms / both, the engine's EffectMap
            // recipe). Seeded here so a fresh config ALWAYS carries it in the
            // Configured Actions EVENTS list (Combat / Damage subcategory), where it is
            // visible/editable/reassignable like every other combat event. The engine's
            // recipe is untouched — this row is the config-surface presence only.
            Add(catalog, "HeatDamage", true, EffectType.square, EdMoza.Harness.Engine.EffectTuning.OverheatBuzzMagnitude, EdMoza.Harness.Engine.EffectTuning.OverheatDamageBuzzMs, EffectAxis.both, wrap);
            Add(catalog, "UnderAttack", true, EffectType.square, EdMoza.Harness.Engine.EffectTuning.UnderAttackMagnitude, EdMoza.Harness.Engine.EffectTuning.UnderAttackDurationMs, EffectAxis.y, wrap);
            Add(catalog, "Interdicted", true, EffectType.sine, 0.50, 400, EffectAxis.x, wrap);
            Add(catalog, "Interdiction", true, EffectType.sine, 0.50, 400, EffectAxis.x, wrap);
            Add(catalog, "EscapeInterdiction", true, EffectType.sine, 0.55, 500, EffectAxis.x, wrap);
            Add(catalog, "Died", true, EffectType.damper, 0.90, 1200, EffectAxis.both, wrap);
            Add(catalog, "CockpitBreached", true, EffectType.damper, 0.85, 1000, EffectAxis.both, wrap);
            Add(catalog, "LaunchSRV", true, EffectType.constant, 0.35, 200, EffectAxis.y, wrap);
            Add(catalog, "DockSRV", true, EffectType.constant, 0.35, 200, EffectAxis.y, wrap);
            // v3.4.3 (operator-tuned 2026-10-17, FINAL LOCKED): MaterialCollected — every cargo canister /
            // material scoop pickup — fires the cargo-COLLECT 4-phase gesture. Seeded from
            // the authoritative EffectTuning phase-1 values so a FRESH config carries the
            // section (shown == run == tuned); the engine's EffectMap fallback plays the
            // full timeline regardless. Enabled by default (t_henopause: a missing section
            // must not leave it off). The row is a journal event (not a status flag) and
            // fires for ANY vehicle scooping (ship or SRV).
            Add(catalog, "MaterialCollected", true, EffectType.square,
                EdMoza.Harness.Engine.EffectTuning.MaterialCollectedPhase1Magnitude,
                EdMoza.Harness.Engine.EffectTuning.MaterialCollectedPhase1DurationMs,
                EffectAxis.y, wrap);
            // t_launch_eject: ONLY LaunchDrone is a REAL ED journal event (heat sinks
            // and probes emit no journal signal — v3 correction). LaunchDrone drives
            // the launch-eject square thump (any limpet).
            Add(catalog, "LaunchDrone", true, EffectType.square, EdMoza.Harness.Engine.EffectTuning.LaunchEjectMagnitude, EdMoza.Harness.Engine.EffectTuning.LaunchEjectDurationMs, EffectAxis.y, wrap);
            Add(catalog, "LaunchFighter", true, EffectType.triangle, EdMoza.Harness.Engine.EffectTuning.FighterLaunchPhase1Magnitude, EdMoza.Harness.Engine.EffectTuning.FighterLaunchPhase1DurationMs, EffectAxis.y, wrap);
            Add(catalog, "DockFighter", true, EffectType.square, EdMoza.Harness.Engine.EffectTuning.FighterRetrievePhase1Magnitude, EdMoza.Harness.Engine.EffectTuning.FighterRetrievePhase1DurationMs, EffectAxis.y, wrap);
            Add(catalog, "DockingRequested", true, EffectType.constant, 0.20, 150, EffectAxis.x, wrap);
            Add(catalog, "DockingGranted", true, EffectType.sine, 0.40, 250, EffectAxis.x, wrap);
            Add(catalog, "DockingDenied", true, EffectType.square, 0.45, 300, EffectAxis.y, wrap);
            Add(catalog, "DockingCancelled", true, EffectType.constant, 0.25, 150, EffectAxis.x, wrap);
            Add(catalog, "DockingTimeout", true, EffectType.constant, 0.30, 200, EffectAxis.x, wrap);
            Add(catalog, "FuelScoop", true, EffectType.constant, 0.25, 150, EffectAxis.y, wrap);
            Add(catalog, "ApproachSettlement", true, EffectType.ramp, 0.30, 500, EffectAxis.x, wrap);
            Add(catalog, "ApproachBody", true, EffectType.ramp, 0.30, 500, EffectAxis.x, wrap);
            Add(catalog, "Touchdown", true, EffectType.constant, 0.50, 180, EffectAxis.y, wrap);
            Add(catalog, "Liftoff", true, EffectType.ramp, 0.30, 300, EffectAxis.y, wrap);
            Add(catalog, "Docked", true, EffectType.square, 0.35, 200, EffectAxis.y, wrap);
            Add(catalog, "Undocked", true, EffectType.square, 0.30, 250, EffectAxis.y, wrap);
            // t_25373a37 MOZA-mirror: System Shutdown — wired to "SystemsShutdown"
            // (the real in-game power-down, e.g. Thargoid shutdown field), not the
            // "Shutdown" teardown marker which SessionBoundarySuppressor absorbs.
            Add(catalog, "SystemsShutdown", true, EffectType.constant, 0.40, 400, EffectAxis.both, wrap);

            // --- Status-flag conditions (SDD §5.1) ---
            // t_90bac8f4: gear = ~2s SLIGHT vibration ending at the gear-limit stop
            // (landing-gear limit stop, corrected 2026-10-15), on BOTH deploy and retract — the
            // journal LandingGearDown event is NOT mapped (Status is the reliable
            // trigger per the journal-lag WATCH).
            Add(catalog, "Gear", true, EffectType.sine, 0.18, 2000, EffectAxis.y, wrap);
            // t_shieldseam (operator 2026-10-16, 'good'): Shields-up = FAST→SLOW decel sine
            // chirp (0.06, X, ~500ms) — seeded at the authoritative tuned values so the
            // runtime override agrees with the engine's Shields decel seam.
            Add(catalog, "Shields", true, EffectType.sine, EdMoza.Harness.Engine.EffectTuning.ShieldsMagnitude, 500, EffectAxis.x, wrap);
            Add(catalog, "Supercruise", true, EffectType.sine, EdMoza.Harness.Engine.EffectTuning.SupercruiseMagnitude, 0, EffectAxis.both, wrap);
            // t_90bac8f4: hardpoints = deploy/retract ONLY (fired-verify 2026-10-15:
            // firing weapons produces NO force). Feel = ~1.5s vibration (periodic
            // sine) then a soft thunk, on BOTH deploy and retract — no recoil voice.
            Add(catalog, "Hardpoints", true, EffectType.sine, 0.35, 1500, EffectAxis.x, wrap);
            Add(catalog, "CargoScoop", true, EffectType.square, EdMoza.Harness.Engine.EffectTuning.CargoScoopPhase1Magnitude, EdMoza.Harness.Engine.EffectTuning.CargoScoopPhase1DurationMs, EffectAxis.y, wrap);
            Add(catalog, "Scooping", true, EffectType.sine, 0.15, 0, EffectAxis.both, wrap);
            Add(catalog, "MassLocked", true, EffectType.inertia, EdMoza.Harness.Engine.EffectTuning.MassLockedInertiaMagnitude, 0, EffectAxis.both, wrap);
            // t_90bac8f4: FsdCharging is the Status-flag half of the charge voice —
            // same continuous periodic sine as StartJump/FSDCharge, released on OFF.
            // t_sot_20261016: seeded at the authoritative tuned value.
            Add(catalog, "FsdCharging", true, EffectType.sine, EdMoza.Harness.Engine.EffectTuning.FsdChargeMagnitude, 0, EffectAxis.both, wrap);
            Add(catalog, "FsdCooldown", true, EffectType.sine, EdMoza.Harness.Engine.EffectTuning.FsdCooldownMagnitude, 0, EffectAxis.x, wrap);
            Add(catalog, "LowFuel", true, EffectType.square, 0.50, 200, EffectAxis.y, wrap);
            Add(catalog, "Overheating", true, EffectType.square, EdMoza.Harness.Engine.EffectTuning.OverheatBuzzMagnitude, EdMoza.Harness.Engine.EffectTuning.OverheatWarningBuzzMs, EffectAxis.both, wrap);

            // t_84d726f1 / ffb-save: a recorded default (overlay) wins over the
            // compiled seed so the fresh catalog shows == runs the recorded voice.
            ApplyRecordedToFreshCatalog(catalog);
            return catalog;
        }

        private static void Add(ObservableCollection<Effect> catalog, string id, bool enabled,
            EffectType type, double mag, int durationMs, EffectAxis axis, EffectEnvelope envelope)
        {
            catalog.Add(new Effect(id, enabled, type, mag, durationMs, axis, new[] { 0, 0 }, envelope));
        }

        /// <summary>
        /// epic t_20e2567c — the VoiceLibrary seed snapshot, materialized as the
        /// property initializer for <see cref="Voices"/> so BOTH a fresh <c>new Config()</c>
        /// and a persisted JSON load (when the "voices:" key is absent) carry the
        /// full seeded library. Every entry is a one-for-one snapshot of an existing
        /// source-built tuned voice (see <see cref="EdMoza.Harness.Engine.VoiceLibrary.Seed"/>).
        /// Persisted with the config as the single source of truth for composed voices.
        /// </summary>
        private static Dictionary<string, EdMoza.Harness.Models.Voice> VoiceLibrary_Seed()
            => new(EdMoza.Harness.Engine.VoiceLibrary.Seed(),
                StringComparer.OrdinalIgnoreCase);
    }
}
