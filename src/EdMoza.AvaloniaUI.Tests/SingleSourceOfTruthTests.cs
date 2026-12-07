// t_sot_20261016: SINGLE SOURCE OF TRUTH for the tuned feel voices (FSD charge
// buzz ~0.13, FSD cooldown ~0.09). A persisted config.json / profile must never
// silently run stale pre-retune values (0.40 / 0.35 / 0.30) over the tuned buzz.
// Contract tested here:
//   - Given a STALE/older config (recipeVersion missing or older) carrying old FSD
//     values, loading it reconciles the FSD charge/cooldown (and other tuned feel)
//     rows to the authoritative EffectTuning values — so what the UI SHOWS equals
//     what the engine RUNS equals the tuned buzz. Loading is via the same
//     FromPersistedJson seam the app Load/Import/LoadProfile all use.
//   - A config already at the current recipe version is untouched (deliberate
//     tuning preserved) — its FSD rows are NOT clobbered.
//   - The value the engine executes after reconcile matches the tuned recipe
//     exactly (shown == run == tuned).
//   - Save/Load named-preset round-trip preserves values (preset feature).

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.AvaloniaUI.Tests;

public class SingleSourceOfTruthTests
{
    // ---- stale/old config reconciliation --------------------------------

    [Fact]
    public void Stale_Config_Old_FSD_Values_Reconcile_To_Tuned_On_Load()
    {
        // The exact stale shape the operator shipped (2026-10-16 curve/startfix): no
        // recipeVersion marker + old FSD feel values (charge 0.4, cooldown 0.35,
        // status-flag FsdCooldown 0.3) baked into the effects catalog.
        var json = StaleConfigJson();
        var cfg = Config.FromPersistedJson(json, out _);

        // SHOWN side: the config rows now carry the tuned buzz values.
        Assert.Equal(EffectTuning.FsdChargeMagnitude, Row(cfg, "StartJump")!.Mag);
        Assert.Equal(EffectTuning.FsdChargeMagnitude, Row(cfg, "FSDCharge")!.Mag);
        Assert.Equal(EffectTuning.FsdChargeMagnitude, Row(cfg, "FsdCharging")!.Mag);
        Assert.Equal(EffectTuning.FsdCooldownMagnitude, Row(cfg, "FsdCooldown")!.Mag);
        Assert.Equal(EffectTuning.SpaceTurbulenceMagnitude, Row(cfg, "SpaceTurbulence")!.Mag);
        Assert.Equal(EffectType.sine, Row(cfg, "FSDCharge")!.Type);
        Assert.Equal(EffectType.sine, Row(cfg, "FsdCooldown")!.Type);

        // The config is stamped as current so a re-save is a clean baseline.
        Assert.Equal(EffectTuning.RecipeVersion, cfg.RecipeVersion);
    }

    [Fact]
    public void Stale_StatusFlagTrigger_FsdCooldown_Reconciles_To_Tuned()
    {
        var cfg = Config.FromPersistedJson(StaleConfigJson(), out _);
        Assert.NotNull(cfg.StatusFlagTriggers);
        Assert.Equal(EffectTuning.FsdCooldownMagnitude,
            cfg.StatusFlagTriggers!["FsdCooldown"].Mag);
        Assert.Equal(EffectAxis.x, cfg.StatusFlagTriggers!["FsdCooldown"].Axis);
        Assert.Equal(EffectTuning.FsdChargeMagnitude,
            cfg.StatusFlagTriggers!["FsdCharging"].Mag);
    }

    [Fact]
    public void Stale_Config_Executes_Tuned_Charge_And_Cooldown_On_The_Wire()
    {
        // The whole point: a stale on-disk config must NOT override the tuned buzz —
        // load it through the same seam, map it to the runtime, and drive the engine.
        var cfg = Config.FromPersistedJson(StaleConfigJson(), out _);
        // This is an ON-THE-WIRE test: our engine must actually FIRE the FSD
        // charge/cooldown family, so the operator has TAKEN those events OVER from
        // MOZA in the complementary model (default all-off = MOZA owns the 8
        // natively and our engine skips the overlaps). Enabling the toggles is the
        // precise condition under which our values should reach the wire.
        cfg.MozaEvents.FsdStartup = true;
        cfg.MozaEvents.FsdShutdown = true;
        var runtime = ConfigMapper.ToRuntime(cfg);
        var engine = new EffectEngine();
        engine.SetEffectOverrides(runtime.Effects);
        engine.SetSuppressedEffects(runtime.SuppressedEffects);
        engine.SetStatusFlagTriggers(runtime.StatusFlagTriggers);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        // FSD charge: StartJump engages the charge buzz recipe.
        engine.HandleJournalEvent("StartJump", observedAt: 0.0);
        var charge = signals.First(s => s.Operation == "send" && s.EffectName == "__fsd_charge");
        Assert.Equal(EffectTuning.FsdChargeMagnitude, charge.Magnitude);
        signals.Clear();

        // FSD cooldown: the flag engages the cooldown decel buzz.
        engine.HandleFlagTransition("FsdCooldown", on: true, observedAt: 0.0);
        var cooldown = signals.First(s => s.Operation == "send" && s.EffectName == "FsdCooldown");
        Assert.Equal(EffectTuning.FsdCooldownMagnitude, cooldown.Magnitude);
    }

    [Fact]
    public void Current_Version_Config_Preserves_Deliberate_Tuning()
    {
        // A config already stamped at the current recipe version is the operator's
        // deliberate, current tuning — reconciliation must NOT clobber it. Here the
        // user deliberately raised FSD charge to 0.25 on a current-version config;
        // loading it must keep that deliberate value (config is the single source).
        var cfg = new Config { RecipeVersion = EffectTuning.RecipeVersion };
        cfg.Effects.Clear();
        cfg.Effects.Add(new Effect("FSDCharge", true, EffectType.sine, 0.25, 0, EffectAxis.both,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));
        cfg.Effects.Add(new Effect("FsdCooldown", true, EffectType.sine, 0.09, 0, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));

        var json = System.Text.Json.JsonSerializer.Serialize(cfg, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        var loaded = Config.FromPersistedJson(json, out _);

        Assert.Equal(EffectTuning.RecipeVersion, loaded.RecipeVersion); // version unchanged
        Assert.Equal(0.25, Row(loaded, "FSDCharge")!.Mag);              // deliberate value preserved
    }

    [Fact]
    public void Fresh_Default_Catalog_Is_Already_Tuned()
    {
        // The shipped default catalog seeds the authoritative FEEL values — a fresh
        // config (first run, no config.json) shows AND runs the tuned buzz out of the box.
        var defaults = Config.DefaultEffects();
        Assert.Equal(EffectTuning.FsdChargeMagnitude, ById(defaults, "StartJump").Mag);
        Assert.Equal(EffectTuning.FsdChargeMagnitude, ById(defaults, "FSDCharge").Mag);
        Assert.Equal(EffectTuning.FsdChargeMagnitude, ById(defaults, "FsdCharging").Mag);
        Assert.Equal(EffectTuning.FsdCooldownMagnitude, ById(defaults, "FsdCooldown").Mag);
        Assert.Equal(EffectTuning.SpaceTurbulenceMagnitude, ById(defaults, "SpaceTurbulence").Mag);
    }

    // ---- v3.4 SRV surge scale (t_srv_surge): config is the authoritative single source ----

    [Fact]
    public void SrvSurgeScale_Defaults_To_0_6_When_Missing_From_Config()
    {
        // v3.4.2: a fresh / old-era config without thrustVectors.srvSurgeScale must
        // fall back to 0.6 (dampened SRV Y/surge out of the box) — no longer 1.0.
        var cfg = Config.FromPersistedJson("""{ "thrustVectors": { "surgeGain": 1.0, "swayGain": 0.6 } }""", out _);
        Assert.NotNull(cfg.MemoryForces);
        Assert.Equal(0.6, cfg.MemoryForces.SrvSurgeScale, 3);
        Assert.Equal(1.0, cfg.MemoryForces.SurgeGain, 3);   // existing defaults preserved
        Assert.Equal(0.6, cfg.MemoryForces.SwayGain, 3);
    }

    [Fact]
    public void BothSrvScaleDefaults_Are_0_6_On_Cold_Start()
    {
        // v3.4.2 operator directive: on cold start (config-absent), BOTH the SRV surge
        // scale (Y/surge) and the SRV sway scale (X/sway) resolve to 0.6 — an SRV
        // dampens both axes out of the box. Shown == run == tuned: the fresh default
        // is exactly the value the harness runs in SRV mode.
        var cfg = Config.FromPersistedJson("""{ "thrustVectors": { "surgeGain": 1.0, "swayGain": 0.6 } }""", out _);
        Assert.NotNull(cfg.MemoryForces);
        Assert.Equal(0.6, cfg.MemoryForces.SrvSurgeScale, 3);
        Assert.Equal(0.6, cfg.MemoryForces.SrvSwayScale, 3);

        // And the harness-side compiled defaults resolve the same (single source of
        // truth: the MotionTranslationConfig the engine reads defaults both SRV scales
        // to 0.6 when nothing is configured).
        var harness = EdMoza.Harness.Engine.MotionTranslationConfig.Thrust();
        Assert.Equal(0.6, harness.SrvSurgeScale, 3);
        Assert.Equal(0.6, harness.SrvSwayScale, 3);
    }

    [Fact]
    public void SrvSurgeScale_Persisted_Value_RoundTrips_And_Wires_To_Engine()
    {
        // Round-trip: a config carrying srvSurgeScale 0.25 must survive Save/Load and
        // flow into the harness runtime the engine runs (shown == run == tuned).
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-srv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var vm = new ConfigureViewModel(dir);
            vm.Config = new Config();
            vm.Config.MemoryForces = vm.Config.MemoryForces with { SrvSurgeScale = 0.25 };
            Assert.True(vm.Save(Path.Combine(dir, "config.json")));

            var onDisk = System.IO.File.ReadAllText(Path.Combine(dir, "config.json"));
            var loaded = Config.FromPersistedJson(onDisk, out _);
            Assert.Equal(0.25, loaded.MemoryForces.SrvSurgeScale, 3);

            var runtime = ConfigMapper.ToRuntime(loaded);
            Assert.NotNull(runtime.Memory);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void SrvSurgeScale_Maps_Into_Harness_Thrust_Config()
    {
        // The GUI knob is the engine's authoritative source: ConfigMapper must put
        // thrustVectors.srvSurgeScale into the MotionTranslationConfig the bridge reads,
        // so shown == run == tuned. Clamped to [0,2] like the per-axis gains.
        var cfg = Config.FromPersistedJson(
            """{ "thrustVectors": { "surgeGain": 1.0, "swayGain": 0.6, "srvSurgeScale": 9.0 } }""", out _);
        var runtime = ConfigMapper.ToRuntime(cfg);
        // The harness translation config the GUI built carries the clamped scale <= 2.0.
        Assert.NotNull(runtime.Memory);
        Assert.NotNull(runtime.Memory!.Translation);
        Assert.True(runtime.Memory!.Translation!.SrvSurgeScale <= 2.0, "GUI scale must be clamped to [0,2]");
    }

    // ---- v3.4.1 SRV sway scale (t_srv_sway): config is the authoritative single source ----

    [Fact]
    public void SrvSwayScale_Defaults_To_0_6_When_Missing_From_Config()
    {
        // v3.4.2: a fresh / v3.4-era config without thrustVectors.srvSwayScale must
        // fall back to 0.6 (dampened SRV X/sway out of the box) — no longer 1.0.
        var cfg = Config.FromPersistedJson("""{ "thrustVectors": { "surgeGain": 1.0, "swayGain": 0.6 } }""", out _);
        Assert.NotNull(cfg.MemoryForces);
        Assert.Equal(0.6, cfg.MemoryForces.SrvSwayScale, 3);
        Assert.Equal(0.6, cfg.MemoryForces.SrvSurgeScale, 3);   // existing default preserved
        Assert.Equal(1.0, cfg.MemoryForces.SurgeGain, 3);
        Assert.Equal(0.6, cfg.MemoryForces.SwayGain, 3);
    }

    [Fact]
    public void SrvSwayScale_Persisted_Value_RoundTrips_And_Wires_To_Engine()
    {
        // Round-trip: a config carrying srvSwayScale 0.4 must survive Save/Load and
        // flow into the harness runtime the engine runs (shown == run == tuned).
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-srvsway-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var vm = new ConfigureViewModel(dir);
            vm.Config = new Config();
            vm.Config.MemoryForces = vm.Config.MemoryForces with { SrvSwayScale = 0.4 };
            Assert.True(vm.Save(Path.Combine(dir, "config.json")));

            var onDisk = System.IO.File.ReadAllText(Path.Combine(dir, "config.json"));
            var loaded = Config.FromPersistedJson(onDisk, out _);
            Assert.Equal(0.4, loaded.MemoryForces.SrvSwayScale, 3);

            var runtime = ConfigMapper.ToRuntime(loaded);
            Assert.NotNull(runtime.Memory);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void SrvSwayScale_Maps_Into_Harness_Thrust_Config()
    {
        // The GUI knob is the engine's authoritative source: ConfigMapper must put
        // thrustVectors.srvSwayScale into the MotionTranslationConfig the bridge reads,
        // so shown == run == tuned. Clamped to [0,2] like the per-axis gains.
        var cfg = Config.FromPersistedJson(
            """{ "thrustVectors": { "surgeGain": 1.0, "swayGain": 0.6, "srvSwayScale": 9.0 } }""", out _);
        var runtime = ConfigMapper.ToRuntime(cfg);
        // The harness translation config the GUI built carries the clamped scale <= 2.0.
        Assert.NotNull(runtime.Memory);
        Assert.NotNull(runtime.Memory!.Translation);
        Assert.True(runtime.Memory!.Translation!.SrvSwayScale <= 2.0, "GUI scale must be clamped to [0,2]");
    }

    // ---- v3.6 FSD/supercruise thrust scale (operator: 'expose the thrust-vector GAIN for FSD in the UI') ----

    [Fact]
    public void FsdThrustScale_Defaults_To_0_6_When_Missing_From_Config()
    {
        // A fresh / old-era config without thrustVectors.fsdThrustScale must fall back to
        // 0.6 — exactly the authoritative EffectTuning.SupercruiseThrustScale (the value
        // the engine already runs). Shown == run == tuned: cold start and harness default
        // agree.
        var cfg = Config.FromPersistedJson("""{ "thrustVectors": { "surgeGain": 1.0, "swayGain": 0.6 } }""", out _);
        Assert.NotNull(cfg.MemoryForces);
        Assert.Equal(0.6, cfg.MemoryForces.FsdThrustScale, 3);
        // Existing defaults preserved (FSD scale must never shift surge/sway/SRV values).
        Assert.Equal(1.0, cfg.MemoryForces.SurgeGain, 3);
        Assert.Equal(0.6, cfg.MemoryForces.SwayGain, 3);
        Assert.Equal(0.6, cfg.MemoryForces.SrvSurgeScale, 3);
        Assert.Equal(0.6, cfg.MemoryForces.SrvSwayScale, 3);

        // The harness-side compiled default resolves the same 0.6 (single source of truth).
        var harness = EdMoza.Harness.Engine.MotionTranslationConfig.Thrust();
        Assert.Equal(0.6, harness.FsdThrustScale, 3);
        Assert.Equal(EffectTuning.SupercruiseThrustScale, harness.FsdThrustScale, 3);
    }

    [Fact]
    public void FsdThrustScale_Persisted_Value_RoundTrips_And_Maps_Into_Harness_Config()
    {
        // Round-trip: a config carrying fsdThrustScale 0.45 must survive Save/Load and flow
        // into the MotionTranslationConfig the bridge reads (shown == run == tuned).
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-fsdscale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var vm = new ConfigureViewModel(dir);
            vm.Config = new Config();
            vm.Config.MemoryForces = vm.Config.MemoryForces with { FsdThrustScale = 0.45 };
            Assert.True(vm.Save(Path.Combine(dir, "config.json")));

            var onDisk = System.IO.File.ReadAllText(Path.Combine(dir, "config.json"));
            Assert.Contains("fsdThrustScale", onDisk);
            var loaded = Config.FromPersistedJson(onDisk, out _);
            Assert.Equal(0.45, loaded.MemoryForces.FsdThrustScale, 3);

            var runtime = ConfigMapper.ToRuntime(loaded);
            Assert.NotNull(runtime.Memory);
            Assert.NotNull(runtime.Memory!.Translation);
            Assert.Equal(0.45, runtime.Memory!.Translation!.FsdThrustScale, 3);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void FsdThrustScale_Is_Clamped_To_0_2_In_Harness_Config()
    {
        // The GUI knob is the engine's authoritative source and must be clamped to [0,2]
        // exactly like the per-axis/SRV scales, so a bad/bogus value cannot overshoot.
        var cfg = Config.FromPersistedJson(
            """{ "thrustVectors": { "surgeGain": 1.0, "swayGain": 0.6, "fsdThrustScale": 9.0 } }""", out _);
        var runtime = ConfigMapper.ToRuntime(cfg);
        Assert.NotNull(runtime.Memory);
        Assert.NotNull(runtime.Memory!.Translation);
        Assert.True(runtime.Memory!.Translation!.FsdThrustScale <= 2.0, "FSD Thrust Scale must be clamped to [0,2]");

        var low = Config.FromPersistedJson(
            """{ "thrustVectors": { "fsdThrustScale": -5.0 } }""", out _);
        var runtimeLow = ConfigMapper.ToRuntime(low);
        Assert.True(runtimeLow.Memory!.Translation!.FsdThrustScale >= 0.0, "FSD Thrust Scale must be clamped to [0,2]");
    }

    [Fact]
    public void FsdThrustScale_Couples_Only_To_Fsd_Supercruise_Not_Other_Voices()
    {
        // Setting FSD Thrust Scale must move ONLY the FSD/supercruise thrust scale — the
        // surge/sway/SRV path values (and every one-shot voice) stay untouched.
        var cfg = Config.FromPersistedJson(
            """{ "thrustVectors": { "surgeGain": 1.0, "swayGain": 0.6, "fsdThrustScale": 1.25 } }""", out _);
        var runtime = ConfigMapper.ToRuntime(cfg);
        var t = runtime.Memory!.Translation!;
        Assert.Equal(1.25, t.FsdThrustScale, 3);
        // Sibling scales untouched.
        Assert.Equal(1.0, t.SurgeGain, 3);
        Assert.Equal(0.6, t.SwayGain, 3);
        Assert.Equal(0.6, t.SrvSurgeScale, 3);
        Assert.Equal(0.6, t.SrvSwayScale, 3);
    }

    // ---- preset save/load round-trip ------------------------------------

    [Fact]
    public void SaveLoad_Preset_RoundTrips_Values_And_Shows_What_It_Runs()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-sot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var vm = new ConfigureViewModel(dir);
            // A tuned-config baseline (the kind a fresh save captures). The FSD
            // charge/cooldown rows are verified ON THE WIRE below, which requires the
            // operator to have TAKEN the FSD events OVER from MOZA (complementary
            // model default = all-off, MOZA owns the overlaps). Enable the toggles so
            // our engine legitimately fires them (startup covers __fsd_charge).
            vm.Config = new Config();
            vm.Config.MozaEvents.FsdStartup = true;
            vm.Config.Effects.Clear();
            vm.Config.Effects.Add(new Effect("FSDCharge", true, EffectType.sine,
                EffectTuning.FsdChargeMagnitude, 0, EffectAxis.both, new[] { 0, 0 },
                new EffectEnvelope(0.0, 0.0, 0, 0)));
            vm.Config.Effects.Add(new Effect("FsdCooldown", true, EffectType.sine,
                EffectTuning.FsdCooldownMagnitude, 0, EffectAxis.x, new[] { 0, 0 },
                new EffectEnvelope(0.0, 0.0, 0, 0)));
            vm.RefreshProfiles();

            Assert.True(vm.SaveProfile("tuned"));
            var loader = new ConfigureViewModel(dir);
            loader.RefreshProfiles();
            Assert.True(loader.LoadProfile("tuned"));

            // Shown == the tuned values we saved; running them stays tuned.
            Assert.Equal(EffectTuning.FsdChargeMagnitude, Row(loader.Config, "FSDCharge")!.Mag);
            Assert.Equal(EffectTuning.FsdCooldownMagnitude, Row(loader.Config, "FsdCooldown")!.Mag);

            var runtime = ConfigMapper.ToRuntime(loader.Config);
            var engine = new EffectEngine();
            engine.SetEffectOverrides(runtime.Effects);
            engine.SetSuppressedEffects(runtime.SuppressedEffects);
            engine.SetStatusFlagTriggers(runtime.StatusFlagTriggers);
            var signals = new List<Signal>();
            engine.Subscribe(signals.Add);
            engine.HandleJournalEvent("StartJump", observedAt: 0.0);
            Assert.Equal(EffectTuning.FsdChargeMagnitude,
                signals.First(s => s.Operation == "send" && s.EffectName == "__fsd_charge").Magnitude);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ---- helpers --------------------------------------------------------

    private static Effect? Row(Config cfg, string id)
    {
        foreach (var e in cfg.Effects)
            if (string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) return e;
        return null;
    }

    private static Effect ById(System.Collections.ObjectModel.ObservableCollection<Effect> list, string id)
    {
        foreach (var e in list)
            if (string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) return e;
        throw new KeyNotFoundException(id);
    }

    private static string StaleConfigJson() => """
        {
          "masterGain": 1.0,
          "effects": [
            { "id": "StartJump", "enabled": true, "type": 3, "mag": 0.4, "durationMs": 0, "axis": 2, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } },
            { "id": "FSDCharge", "enabled": true, "type": 3, "mag": 0.4, "durationMs": 0, "axis": 2, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } },
            { "id": "FSDJump", "enabled": true, "type": 1, "mag": 0.55, "durationMs": 400, "axis": 0, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } },
            { "id": "FsdCharging", "enabled": true, "type": 3, "mag": 0.4, "durationMs": 0, "axis": 2, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } },
            { "id": "FsdCooldown", "enabled": true, "type": 3, "mag": 0.35, "durationMs": 0, "axis": 0, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } },
            { "id": "SpaceTurbulence", "enabled": true, "type": 3, "mag": 0.12, "durationMs": 0, "axis": 2, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } },
            { "id": "HullDamage", "enabled": true, "type": 3, "mag": 0.5, "durationMs": 300, "axis": 2, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } }
          ],
          "statusFlagTriggers": {
            "FsdCooldown": { "enabled": false, "edge": 2, "type": 3, "mag": 0.3, "durationMs": 300, "axis": 2, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } },
            "FsdCharging": { "enabled": false, "edge": 2, "type": 3, "mag": 0.3, "durationMs": 300, "axis": 2, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } }
          }
        }
        """;
}