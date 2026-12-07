// M3-UI-WIRING: the AvaloniaUI shell must drive the harness from the config the
// editor edits, and the diagnostics must drain REAL engine state. These tests
// exercise the ConfigMapper + MainViewModel seam without launching the GUI.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;

namespace EdMoza.AvaloniaUI.Tests;

public class ConfigMapperTests
{
    private static Config SampleConfig(bool withEnabled = true)
    {
        var c = new Config
        {
            TelemetryDir = "%USERPROFILE%\\Saved Games\\ED",
            MasterGain = 0.75,
        };
        c.Effects.Clear();
        c.Effects.Add(new Effect("FSDJump", withEnabled, EffectType.sine, 0.55, 400, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
        c.Effects.Add(new Effect("Hypercut", true, EffectType.sawtoothUp, 0.5, 0, EffectAxis.both,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
        return c;
    }

    [Fact]
    public void Runtime_Config_Keeps_Editor_Telemetry_Dir_And_Gain()
    {
        var rt = ConfigMapper.ToRuntime(SampleConfig());
        Assert.Equal("%USERPROFILE%\\Saved Games\\ED", rt.TelemetryDir);
        Assert.Equal(0.75, rt.MasterGain);
    }

    [Fact]
    public void Disabled_Effects_Are_Not_Forwarded()
    {
        var rt = ConfigMapper.ToRuntime(SampleConfig(withEnabled: false));
        Assert.Single(rt.Effects);             // only "Hypercut" survives
        Assert.Equal("Hypercut", rt.Effects[0].Name);
    }

    [Fact]
    public void Ui_Effect_Type_Is_Normalized_To_Engine_Form()
    {
        var rt = ConfigMapper.ToRuntime(SampleConfig());
        var hypercut = rt.Effects.Single(e => e.Name == "Hypercut");
        Assert.Equal("sawtooth_up", hypercut.EffectType);
        Assert.True(hypercut.Continuous);      // zero duration → continuous
    }

    // ---- t_e1df8409 (Review CRITICAL 1): survivor-bases production feed ---------

    [Fact]
    public void SurvivorBases_Field_Flows_Through_Production_Config_To_Runtime()
    {
        var c = SampleConfig();
        c.MemoryTelemetry = new MemoryTelemetryConfig(true, "EliteDangerous64", 30, "", "wagnard-xml",
            "1000002000,1000020588");

        var mem = ConfigMapper.ToRuntime(c).Memory;

        Assert.NotNull(mem);
        Assert.True(mem!.Enabled);
        Assert.Equal(new long[] { 0x1000002000L, 0x1000020588L }, mem.SurvivorBases);
    }

    [Fact]
    public void SurvivorBases_Empty_By_Default_Means_Full_Rescan()
    {
        var c = SampleConfig();
        c.MemoryTelemetry = new MemoryTelemetryConfig(true, "EliteDangerous64", 30, "", "wagnard-xml", "");

        var mem = ConfigMapper.ToRuntime(c).Memory;

        Assert.NotNull(mem);
        Assert.Empty(mem!.SurvivorBases ?? System.Array.Empty<long>());
    }

    [Fact]
    public void SurvivorBases_Malformed_Tokens_Are_Dropped()
    {
        var raw = "1000002000,bogus,XYZ,1000020588";
        var parsed = ConfigMapper.ParseSurvivorBases(raw);
        Assert.Equal(new long[] { 0x1000002000L, 0x1000020588L }, parsed);
    }

    [Fact]
    public void SurvivorBases_Null_Or_Blank_Parses_To_Empty()
    {
        Assert.Empty(ConfigMapper.ParseSurvivorBases(null));
        Assert.Empty(ConfigMapper.ParseSurvivorBases("   "));
        Assert.Empty(ConfigMapper.ParseSurvivorBases(""));
    }

    // ---- t_boostcurve (2026-10-16): GMax + per-axis gains wire to runtime ----

    [Fact]
    public void ThrustVectors_GMax_And_PerAxis_Gains_Map_To_Runtime()
    {
        // The "Thrust Vectors" knobs (GMax force ceiling, surge/sway lightening gains) must
        // reach the harness runtime thrust config and be honored on the wire.
        var config = SampleConfig();
        config.MemoryTelemetry = new MemoryTelemetryConfig(true, "EliteDangerous64", 30, "", "wagnard-xml", "");
        config.MemoryForces = new MemoryForceConfig(true, "Surge", "both", 0.15, 0.35, 0.65, 0.6, 120, 350,
            EnableThrustX: true, EnableThrustY: true, Exponent: 0.5, GMax: 4.0,
            SurgeGain: 1.0, SwayGain: 0.6);

        var thrust = ConfigMapper.ToRuntime(config).Memory!.Translation!;
        Assert.Equal(4.0, thrust.GMax, 3);
        Assert.Equal(1.0, thrust.SurgeGain, 3);
        Assert.Equal(0.6, thrust.SwayGain, 3);
    }

    // ---- t_thrustperaxis (2026-10-16): Thrust Vectors section → runtime wiring ----

    [Fact]
    public void ThrustVectors_Section_Maps_Exponent_And_PerAxis_Enables_To_Runtime()
    {
        // The "Thrust Vectors" section (json thrustVectors) drives the 360 thrust voice's
        // curve exponent + independent per-axis enable switches all the way into the
        // harness runtime config — the same values the operator edits must reach the
        // write path.
        var config = SampleConfig();
        config.MemoryTelemetry = new MemoryTelemetryConfig(true, "EliteDangerous64", 30, "", "wagnard-xml", "");
        config.MemoryForces = new MemoryForceConfig(true, "Surge", "both", 0.15, 0.35, 0.65, 0.6, 120, 350,
            EnableThrustX: true, EnableThrustY: false, Exponent: 1.8);

        var mem = ConfigMapper.ToRuntime(config).Memory;

        Assert.NotNull(mem);
        Assert.NotNull(mem!.Translation);
        var thrust = mem.Translation!;
        Assert.True(thrust.EnableThrustX);
        Assert.False(thrust.EnableThrustY);
        // The exponent lands on the Thrust voice that ConditionAxis honors on the wire.
        var voice = thrust.Voices.Single(v =>
            string.Equals(v.Channel, "Thrust", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1.8, voice.Exponent, 3);
    }

    [Fact]
    public void Legacy_MemoryForces_Json_Key_Migrates_To_ThrustVectors_On_Load()
    {
        // A config persisted under the old "memoryForces" key (pre-rename) must still
        // load its throttle settings (not silently reset to defaults).
        var json = """ 
            { "telemetryDir": "x", "memoryForces": { "enabled": true, "exponent": 2.2, "enableThrustX": false, "enableThrustY": true } }
            """;
        var loaded = Config.FromPersistedJson(json, out _);
        Assert.True(loaded.MemoryForces.Enabled);
        Assert.Equal(2.2, loaded.MemoryForces.Exponent, 3);
        Assert.False(loaded.MemoryForces.EnableThrustX);
        Assert.True(loaded.MemoryForces.EnableThrustY);
    }

    [Fact]
    public void New_ThrustVectors_Json_Key_Loads_Directly()
    {
        var json = """ 
            { "telemetryDir": "x", "thrustVectors": { "enabled": true, "exponent": 2.5, "enableThrustX": false, "enableThrustY": false } }
            """;
        var loaded = Config.FromPersistedJson(json, out _);
        Assert.True(loaded.MemoryForces.Enabled);
        Assert.Equal(2.5, loaded.MemoryForces.Exponent, 3);
        Assert.False(loaded.MemoryForces.EnableThrustX);
        Assert.False(loaded.MemoryForces.EnableThrustY);
    }

    // ---- t_c2cc76f5 Bug2: a config WITHOUT a glideSway section arms default glide-sway ----

    [Fact]
    public void Config_With_No_GlideSway_Section_Arms_Default_GlideSway_Runtime()
    {
        // The operator's config has NO glideSway section at all. The glide-sway channel
        // must NOT be OFF because of that: a missing section means "use the default"
        // (Enabled: true, 0.30 amplitude, 0.5 Hz, Y axis, 400/800ms attack/decay), so the
        // MemoryRuntimeConfig handed to HarnessHost/MemoryBridge carries an ARMED,
        // non-null GlideSwayConfig. (Null would silently kill the channel.)
        var config = SampleConfig();
        config.MemoryTelemetry = new MemoryTelemetryConfig(true, "EliteDangerous64", 30, "", "wagnard-xml", "");

        var mem = ConfigMapper.ToRuntime(config).Memory;

        Assert.NotNull(mem);
        Assert.NotNull(mem!.GlideSway);               // armed, not null → channel ON
        Assert.True(mem.GlideSway!.Enabled);
        Assert.Equal(0.30, mem.GlideSway.Amplitude);
        Assert.Equal(0.5, mem.GlideSway.FrequencyHz);
        Assert.Equal("y", mem.GlideSway.Axis);
        Assert.Equal(400, mem.GlideSway.AttackMs);
        Assert.Equal(800, mem.GlideSway.DecayMs);
    }

    [Fact]
    public void Config_Dropdown_Sections_Default_When_Section_Absent_Still_Arm_Glide()
    {
        // Load path, end-to-end: deserialize a JSON config that contains NO glideSway
        // section (like the operator's) and confirm the runtime memory config it produces
        // still arms glide-sway (missing section != channel OFF).
        var json = """
            {
              "telemetryDir": "%USERPROFILE%\\Saved Games\\Frontier Developments\\Elite Dangerous",
              "statusPollHz": 5,
              "masterGain": 1.0,
              "memoryTelemetry": { "enabled": true, "processName": "EliteDangerous64", "sampleHz": 30, "gameVersion": "", "source": "wagnard-xml", "survivorBases": "" },
              "thrustVectors": { "enabled": true, "channel": "Surge", "axis": "both", "threshold": 0.15, "scale": 0.35, "maxForce": 0.65, "damping": 0.6, "attackMs": 120, "decayMs": 350, "enableThrustX": true, "enableThrustY": true, "exponent": 1.0 },
              "mozaEvents": { }
            }
            """;
        var loaded = Config.FromPersistedJson(json, out _);

        var mem = ConfigMapper.ToRuntime(loaded).Memory;

        Assert.NotNull(mem);
        Assert.NotNull(mem!.GlideSway);
        Assert.True(mem.GlideSway!.Enabled);
    }

    // ---- t_e1df8409: ConfigureView validation surfaces malformed survivor bases ----

    [Fact]
    public void Configure_Validation_Rejects_Malformed_SurvivorBases()
    {
        var config = new Config
        {
            TelemetryDir = "%USERPROFILE%\\Saved Games\\ED",
            MemoryTelemetry = new MemoryTelemetryConfig(true, "EliteDangerous64", 30, "", "wagnard-xml",
                "1000002000,nothex")
        };
        var vm = new ConfigureViewModel();

        bool ok = vm.Validate(config, out var err);

        Assert.False(ok);
        Assert.Contains("not valid hex", err);
    }

    [Fact]
    public void Configure_Validation_Accepts_WellFormed_SurvivorBases()
    {
        var config = new Config
        {
            TelemetryDir = "%USERPROFILE%\\Saved Games\\ED",
            MemoryTelemetry = new MemoryTelemetryConfig(true, "EliteDangerous64", 30, "", "wagnard-xml",
                "1000002000,1000020588")
        };
        var vm = new ConfigureViewModel();

        bool ok = vm.Validate(config, out var err);

        Assert.True(ok);
        Assert.Equal("", err);
    }
}

public class MainViewModelWiringTests
{
    [Fact]
    public void Start_With_No_TelemetryDir_Fails_And_Reports_Error()
    {
        var host = new HarnessHost();
        var vm = new MainViewModel(host);
        vm.Config.TelemetryDir = "";

        bool ok = vm.Start();

        Assert.False(ok);
        Assert.False(vm.IsRunning);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
    }

    [Fact]
    public void Start_With_TempDir_Starts_Engine_In_Process()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-wire-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var host = new HarnessHost();
            var vm = new MainViewModel(host);
            vm.Config.TelemetryDir = dir;
            // Isolated config path: Start() defaults to the shared cwd "config.json",
            // which sibling tests write concurrently (a race we must not depend on).
            bool ok = vm.Start(Path.Combine(dir, "config.json"));

            Assert.True(ok);
            Assert.True(vm.IsRunning);
            Assert.False(string.IsNullOrWhiteSpace(vm.EngineMode));
            vm.Stop();
            Assert.False(vm.IsRunning);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Diagnostics_Reflect_Live_Engine_After_Feed()
    {
        var host = new HarnessHost();
        var vm = new MainViewModel(host);
        vm.Config.TelemetryDir = Path.GetTempPath();

        // Drain zero-HW causes directly into the engine the shell owns.
        host.FeedFlag("Overheating", on: true, observedAt: 0.0);
        host.FeedFlag("Overheating", on: false, observedAt: 0.5);

        vm.RefreshDiagnostics();

        Assert.Contains("Total causes: 2", vm.EngineDiagnostics);
        Assert.Contains("Dropped (no effect): 0", vm.EngineDiagnostics);
        Assert.Contains("Latency:", vm.EngineDiagnostics);
        Assert.Equal("Engine stopped", vm.StatusText);   // not started via Start()
    }

    [Fact]
    public void ApplyLiveConfig_Pushes_Editor_Into_Running_Engine()
    {
        var host = new HarnessHost();
        var vm = new MainViewModel(host);
        vm.Config.TelemetryDir = Path.GetTempPath();
        // Isolated config path: Start() defaults to the shared cwd "config.json",
        // which sibling tests write concurrently (a race we must not depend on).
        var cfgDir = Path.Combine(Path.GetTempPath(), "edmoza-applycfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(Path.Combine(cfgDir, "config.json")));

            // Edit the editor: change UnderAttack to a square pulse, then apply live.
            // (UnderAttack is non-overlapping, so the MOZA suppression model leaves it
            // fireable — this test is about the live push, not suppression.)
            vm.Config.MasterGain = 0.5;
            vm.Config.Effects.Clear();
            vm.Config.Effects.Add(new Effect("UnderAttack", true, EffectType.square, 0.9, 200, EffectAxis.x,
                new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));

            vm.ApplyLiveConfig();

            var sig = host.FeedJournal("UnderAttack", observedAt: 0.0);
            Assert.NotNull(sig);
            Assert.Equal("square", sig!.EffectType);
            Assert.Equal(0.45, sig.Magnitude, precision: 3);   // 0.9 * masterGain 0.5
            vm.Stop();
        }
        finally
        {
            try { Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Config_Validation_Blocks_Zero_Enabled_Effects()
    {
        var vm = new MainViewModel(new HarnessHost());
        vm.Config.Effects.Clear();
        Assert.False(vm.Start());
        Assert.Contains("effect must be enabled", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Default_Composition_Root_Wires_Live_Memory_Provider()
    {
        // The shipped app must attach a REAL process-memory provider (reads /proc
        // on Unix / WinAPI on Windows) — not the NoMemoryView test seam — so a
        // running game with the memory kill-switch on yields real FFB motion.
        var vm = new MainViewModel();
        Assert.NotNull(vm.Harness);
        Assert.True(vm.Harness.MemoryProvider is ProcessMemoryViewProvider,
            "composition root must wire the real process-memory provider, not NoMemoryView");
    }
}
