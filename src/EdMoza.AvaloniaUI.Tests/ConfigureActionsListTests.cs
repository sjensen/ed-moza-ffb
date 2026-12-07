// Configure-actions list: the Configure tab must render EVERY configured
// action/effect in Config.Effects under a "Configured Actions" header — not a
// single HullDamage example. These tests lock in the data layer that the
// ItemsControl binds: the default Config carries the full SDD §5 action set,
// JSON round-trips every entry, and a saved-then-loaded config keeps them all.

using EdMoza.AvaloniaUI.ViewModels;
using System.IO;
using System.Text.Json;

namespace EdMoza.AvaloniaUI.Tests;

public class ConfigureActionsListTests
{
    [Fact]
    public void Default_Config_Lists_Every_Configured_Action_Not_Just_HullDamage()
    {
        var config = new Config();

        // The default MUST be the full SDD action catalog, not the single
        // HullDamage placeholder — otherwise the list shows "the one example".
        Assert.True(config.Effects.Count >= 10,
            $"default effect catalog is too small: {config.Effects.Count}");

        var ids = config.Effects.Select(e => e.Id).ToList();
        Assert.Contains("HullDamage", ids);
        // A representative spread of discrete + continuous actions across
        // journals and status flags (see SDD §5 / EffectMap).
        Assert.True(ids.Contains("FSDJump"), "FSDJump missing — journal actions must be in the default catalog");
        Assert.True(ids.Contains("Overheating"), "Overheating missing — flag actions must be in the default catalog");
        Assert.True(ids.Contains("UnderAttack"), "UnderAttack missing");
        Assert.True(ids.Contains("Gear"), "Gear missing — status-flag action must be present");
        // t_25373a37 MOZA-mirror: System Shutdown must be configurable in the UI.
        // Wired to the SystemsShutdown journal event (in-game power-down, survives
        // the session-boundary suppressor) — NOT the Shutdown teardown marker.
        Assert.True(ids.Contains("SystemsShutdown"),
            "SystemsShutdown missing — SystemShutdown recipe must be in the default catalog");
        // The other 3 MOZA-mirror causes are already configurable rows.
        Assert.Contains("ApproachBody", ids);   // OrbitalCruise cause
        Assert.Contains("Docked", ids);         // ShipLanding cause
        Assert.Contains("FsdCooldown", ids);    // FsdShutdown cause (status flag)

        // Every default row is a valid, enabled Effect with a sane magnitude.
        Assert.True(config.Effects.All(e => e.Enabled && e.Mag >= 0.0 && e.Mag <= 1.0),
            "every default action must be enabled with magnitude in [0,1]");
    }

    [Fact]
    public void Effects_Json_Roundtrip_Preserves_Every_Entry()
    {
        var config = new Config();
        config.Effects.Clear();
        config.Effects.Add(new Effect("FSDJump", true, EffectType.sine, 0.55, 400, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
        config.Effects.Add(new Effect("Overheating", true, EffectType.sine, 0.45, 0, EffectAxis.both,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));
        config.Effects.Add(new Effect("Gear", false, EffectType.square, 0.35, 120, EffectAxis.y,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));

        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        var back = JsonSerializer.Deserialize<Config>(json) ?? new Config();

        Assert.Equal(3, back.Effects.Count);
        Assert.Equal("FSDJump", back.Effects[0].Id);
        Assert.Equal("Overheating", back.Effects[1].Id);
        Assert.Equal("Gear", back.Effects[2].Id);
        Assert.False(back.Effects[2].Enabled);
    }

    [Fact]
    public void Every_Default_Action_Has_All_Parameter_Fields_Populated()
    {
        var config = new Config();

        // The full SDD §5 catalog is 40 actions (29 journal + 11 status flags),
        // plus the LaunchDrone tuned-voice launch-eject default = 41.
        // (t_90bac8f4 added the FSDCharge + SpaceTurbulence journal rows — the
        // charge-voice and hyperspace-turbulence tuning knobs. v3 correction:
        // HeatSinkLaunched/ProbeLaunched REMOVED — not real ED journal events;
        // only LaunchDrone fires the launch-eject thump. v3.4.3 added the
        // MaterialCollected journal row — the cargo-collect 3s gesture = 42.
        // t_overheat_damage added the HeatDamage journal row = 43;
        // t_25373a37 added the SystemsShutdown MOZA-mirror row = 44.)
        Assert.Equal(44, config.Effects.Count);

        // The single-line grid binds all of these fields on every row. The data
        // backing it must expose a value for each parameter the grid renders —
        // type, magnitude, duration, axis, both direction components, and the
        // envelope levels/timings — so every row "fills in all the parameters".
        foreach (var e in config.Effects)
        {
            Assert.True(e.Mag >= 0.0 && e.Mag <= 1.0,
                $"{e.Id}: magnitude must be in [0,1]");
            Assert.True(e.DurationMs >= 0,
                $"{e.Id}: duration must be populated (>=0; 0 = continuous/loop)");
            // Direction always exposes both components (0,0 = no directional bias).
            Assert.True(e.Direction.Length == 2,
                $"{e.Id}: direction must expose both X and Y components");
            Assert.NotNull(e.Envelope);
            var env = e.Envelope;
            // HullDamage is the discrete action the catalog seeds with explicit
            // envelope levels/timings — assert those survive to the bound data.
            if (e.Id == "HullDamage")
            {
                Assert.Equal(0.4, env.attackLevel);
                Assert.Equal(0.2, env.fadeLevel);
                Assert.Equal(30, env.attackMs);
                Assert.Equal(60, env.fadeMs);
            }
        }
    }

    [Fact]
    public void Save_Then_Load_Roundtrips_All_Configured_Effects()
    {
        // Save into an isolated config.json — the ViewModel defaults to the shared
        // "config.json" in the test working directory, which LiveConfigStateTests
        // writes/deletes concurrently (a race we must not depend on). Keep our
        // config under a unique temp dir, still named config.json, and clean it up.
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-savert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var vm = new ConfigureViewModel();
            var config = new Config
            {
                TelemetryDir = "%USERPROFILE%\\Saved Games\\ED",
                MasterGain = 0.75,
            };
            config.Effects.Clear();
            config.Effects.Add(new Effect("FSDJump", true, EffectType.sine, 0.55, 400, EffectAxis.x,
                new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
            config.Effects.Add(new Effect("HullDamage", true, EffectType.sine, 0.5, 300, EffectAxis.both,
                new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
            config.Effects.Add(new Effect("Gear", false, EffectType.square, 0.35, 120, EffectAxis.y,
                new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));
            vm.Config = config;

            var target = Path.Combine(dir, "config.json");
            Assert.True(vm.Save(target), "save should validate and persist the multi-effect config");

            // Reload from the persisted file into a fresh view model — as the user
            // hitting "Load Configuration" (or the app auto-loading) would.
            var json = File.ReadAllText(target);
            var loaded = JsonSerializer.Deserialize<Config>(json) ?? new Config();

            Assert.True(loaded.Effects.Count == 3,
                "all configured effects must survive a save/load round-trip");
            var ids = loaded.Effects.Select(e => e.Id).ToList();
            Assert.Contains("FSDJump", ids);
            Assert.Contains("HullDamage", ids);
            Assert.Contains("Gear", ids);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}