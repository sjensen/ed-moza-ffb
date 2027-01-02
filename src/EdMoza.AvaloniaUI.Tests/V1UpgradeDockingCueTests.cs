// REWORK t_a3a2cfb0 (judge gate t_f690863a = FAIL): the v1→v2 upgrade binds the two
// docking outcome events to `docking_confirmed` / `docking_rejected`, but a REAL
// v1.1.0 persisted config already carries its own "voices:" object (the seed of that
// build — no docking pair), and deserialization REPLACES Config.Voices' initializer
// with that persisted dict. So the upgraded config shipped a binding that pointed at
// nothing: PlayVoice refuses an unknown id (DroppedNoEffect++), the bound branch
// returns before the flat recipe, and the docking answer was SILENT on every upgraded
// install — worse than v1.1.0, which at least pulsed.
//
// Contract locked here:
//   1. after the upgrade, both bound voice ids EXIST in that same config (no dangling
//      binding) and they are the real seed voices, not placeholders;
//   2. an operator-edited voice of the same id is never overwritten (additive only);
//   3. the whole thing survives the PRODUCTION seam — Config.FromPersistedJson →
//      ConfigMapper.ToRuntime → HarnessHost.ApplyConfig (SetVoices clears the
//      library) — and actually emits the cue on the wire;
//   4. Upgrade() never throws on an unparseable `configSchemaVersion` and leaves that
//      value untouched (base-build parity: cc2ef2d returned such JSON unchanged);
//   5. the GUI and the harness CLI read the SAME `weapons:` section and must agree on
//      its default (the harness record's doc claims it "mirrors ... exactly").

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class V1UpgradeDockingCueTests
{
    // ---- fixture: a v1.1.0-shaped persisted config --------------------------------
    //
    // The v1.1.0 build persisted the WHOLE seed library under "voices:", which at that
    // time did not include the docking pair. Rebuild exactly that: the current seed
    // minus the two docking ids, serialized the way the old build wrote it.

    private static string V110SeedVoicesJson()
    {
        var seed = VoiceLibrary.Seed()
            .Where(kv => kv.Key != VoiceLibrary.Ids.DockingConfirmed
                      && kv.Key != VoiceLibrary.Ids.DockingRejected)
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        // Guard the fixture itself: if the seed ever shrinks to nothing this test stops
        // being about the real upgrade path.
        Assert.NotEmpty(seed);
        Assert.DoesNotContain(VoiceLibrary.Ids.DockingConfirmed, seed.Keys);
        Assert.DoesNotContain(VoiceLibrary.Ids.DockingRejected, seed.Keys);
        return JsonSerializer.Serialize(seed);
    }

    private static string V110ConfigJson(string? voicesJson = null, string voiceBindingsJson = "{}")
        => $@"{{
  ""configSchemaVersion"": 1,
  ""recipeVersion"": {EdMoza.Harness.Engine.EffectTuning.RecipeVersion},
  ""masterGain"": 1,
  ""weapons"": {{ ""enabled"": false }},
  ""voices"": {voicesJson ?? V110SeedVoicesJson()},
  ""voiceBindings"": {voiceBindingsJson}
}}";

    private static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;

    // ---- 1. the upgrade must carry the voices it binds ---------------------------

    [Fact]
    public void V1_Upgrade_Seeds_The_Docking_Voices_It_Binds()
    {
        var cfg = Config.FromPersistedJson(V110ConfigJson(), out _, out _);

        Assert.Equal(VoiceLibrary.Ids.DockingConfirmed, cfg.VoiceBindings["DockingGranted"]);
        Assert.Equal(VoiceLibrary.Ids.DockingRejected, cfg.VoiceBindings["DockingDenied"]);

        // The binding must resolve inside THIS config (the dangling-binding defect).
        Assert.True(cfg.Voices.ContainsKey(cfg.VoiceBindings["DockingGranted"]),
            "DockingGranted is bound to a voice id the upgraded config does not contain");
        Assert.True(cfg.Voices.ContainsKey(cfg.VoiceBindings["DockingDenied"]),
            "DockingDenied is bound to a voice id the upgraded config does not contain");

        // ...and it is the real seed voice (1 buzz vs buzz/pause/buzz), not a stub.
        Assert.Single(cfg.Voices[VoiceLibrary.Ids.DockingConfirmed].Tracks[0].Seq);
        var rejected = cfg.Voices[VoiceLibrary.Ids.DockingRejected].Tracks[0].Seq;
        Assert.Equal(3, rejected.Count);
        Assert.Equal(0.0, rejected[1].Mag, 6);      // the pause between the two buzzes

        // Everything the operator already had is still there.
        Assert.Equal(VoiceLibrary.Seed().Count, cfg.Voices.Count);
    }

    [Fact]
    public void V1_Upgrade_Never_Overwrites_An_Operator_Edited_Docking_Voice()
    {
        // The operator already owns a `docking_confirmed` (renamed/re-tuned). The
        // upgrade is ADDITIVE: their entry wins, untouched.
        const string operatorVoice = @"{
  ""name"": ""My Own Confirmation"",
  ""block"": ""auto"",
  ""tracks"": [ { ""seq"": [ { ""type"": ""sine"", ""mag"": 0.04, ""dur_ms"": 90, ""period_ms"": 45, ""axis"": ""y"" } ] } ]
}";
        var voices = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(V110SeedVoicesJson())!;
        voices[VoiceLibrary.Ids.DockingConfirmed] = JsonDocument.Parse(operatorVoice).RootElement.Clone();
        var voicesJson = JsonSerializer.Serialize(voices);

        var cfg = Config.FromPersistedJson(V110ConfigJson(voicesJson), out _, out _);

        Assert.Equal("My Own Confirmation", cfg.Voices[VoiceLibrary.Ids.DockingConfirmed].Name);
        Assert.Equal(0.04, cfg.Voices[VoiceLibrary.Ids.DockingConfirmed].Tracks[0].Seq[0].Mag, 6);
        // The one the operator did NOT have is still seeded.
        Assert.Contains(VoiceLibrary.Ids.DockingRejected, cfg.Voices.Keys);
    }

    // ---- 2. end-to-end through the production seam ------------------------------
    //
    // This is the exact path the judge used to reproduce the silence:
    // ConfigMapper.ToRuntime → HarnessHost.ApplyConfig (SetVoices CLEARS the engine's
    // library, so only ids present in the config survive) → journal event.

    [Fact]
    public void Upgraded_V1_Config_Plays_The_Confirmed_Buzz_Through_The_Production_Seam()
    {
        var cfg = Config.FromPersistedJson(V110ConfigJson(), out _, out _);
        var runtime = ConfigMapper.ToRuntime(cfg);

        Assert.NotNull(runtime.Voices);
        Assert.Contains(VoiceLibrary.Ids.DockingConfirmed, runtime.Voices!.Keys);

        var host = new HarnessHost();
        var fired = new List<Signal>();
        host.Engine.Subscribe(fired.Add);
        host.ApplyConfig(runtime);
        host.Engine.HandleJournalEvent("DockingGranted", observedAt: Now());

        var sends = fired.Where(s => s.Operation == "send").ToList();
        var send = Assert.Single(sends);                     // exactly one buzz, on the wire
        Assert.Equal(VoiceLibrary.Ids.DockingConfirmed, send.EffectName);
        Assert.Equal(0, host.Engine.DroppedNoEffect);        // no dangling id, no silent drop
        Assert.DoesNotContain(sends, s => s.EffectName == "DockingGranted");  // flat recipe replaced
    }

    [Fact]
    public void Upgraded_V1_Config_Plays_The_Double_Buzz_Through_The_Production_Seam()
    {
        var cfg = Config.FromPersistedJson(V110ConfigJson(), out _, out _);
        var host = new HarnessHost();
        var fired = new List<Signal>();
        host.Engine.Subscribe(fired.Add);
        host.ApplyConfig(ConfigMapper.ToRuntime(cfg));

        host.Engine.HandleJournalEvent("DockingDenied", observedAt: Now());

        // Phase 0 fires synchronously; the pause + second buzz land on the cadence timer.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline &&
               Sends(fired).Count(s => s.EffectName == VoiceLibrary.Ids.DockingRejected && s.Magnitude > 0) < 2)
            Thread.Sleep(25);

        var buzzes = Sends(fired)
            .Where(s => s.EffectName == VoiceLibrary.Ids.DockingRejected && s.Magnitude > 0)
            .ToList();
        Assert.Equal(2, buzzes.Count);
        Assert.Equal(0, host.Engine.DroppedNoEffect);
    }

    private static List<Signal> Sends(List<Signal> fired)
    {
        lock (fired) return fired.Where(s => s.Operation == "send").ToList();
    }

    // ---- 3. Upgrade() must never throw on an unparseable version ----------------

    [Theory]
    [InlineData(@"{ ""configSchemaVersion"": ""1"", ""masterGain"": 0.7 }")]
    [InlineData(@"{ ""configSchemaVersion"": null, ""masterGain"": 0.7 }")]
    [InlineData(@"{ ""configSchemaVersion"": 1.5, ""masterGain"": 0.7 }")]
    public void Upgrade_Never_Throws_And_Leaves_An_Unparseable_Version_Untouched(string json)
    {
        // The loader (app start, Import, LoadProfile, CLI) calls Upgrade() unguarded, so
        // it must honour its "Never throws" contract on a hand-edited version field.
        var upgraded = ConfigSchemaMigrator.Upgrade(json, out _, out _);

        using var before = JsonDocument.Parse(json);
        using var after = JsonDocument.Parse(upgraded);
        Assert.Equal(before.RootElement.GetProperty("configSchemaVersion").GetRawText(),
                     after.RootElement.GetProperty("configSchemaVersion").GetRawText());
        Assert.Equal(0.7, after.RootElement.GetProperty("masterGain").GetDouble());  // unrelated keys intact
    }

    // ---- 4. GUI and CLI must agree on the shared `weapons:` section's default ----

    [Fact]
    public void Weapons_Enabled_Default_Agrees_Between_The_Gui_And_The_Harness_View()
    {
        bool gui = new Config().Weapons.Enabled;
        bool cli = new EdMoza.Harness.Weapons.WeaponsConfig().Enabled;

        Assert.True(gui, "operator directive 2027-01-01: weapon haptics ship ON");
        Assert.Equal(gui, cli);          // one config.json, one meaning
    }

    // ---- 5. the REAL artifact the defect was reported on ------------------------
    //
    // fixtures/config/v110-persisted-config.json is a config.json written by the v1.1.0
    // build itself (schema 1, its full 12-entry "voices:" object, EMPTY voiceBindings) —
    // the exact input the judge reproduced the silent docking cue with. Kept as a fixture
    // so the reconstruction above cannot silently drift away from reality.

    [Fact]
    public void The_Real_V110_Persisted_Config_Still_Shows_The_Defect_Shape_And_Upgrades()
    {
        string path = Path.Combine(RepoRoot(), "fixtures", "config", "v110-persisted-config.json");
        Assert.True(File.Exists(path), $"missing fixture: {path}");
        var json = File.ReadAllText(path);

        // Fixture guard: this must stay a v1 config whose persisted voices LACK the pair
        // we bind — otherwise the test stops being about the reported defect.
        Assert.Equal(1, ConfigSchemaMigrator.ReadVersion(json));
        using (var doc = JsonDocument.Parse(json))
        {
            var voices = doc.RootElement.GetProperty("voices");
            var ids = voices.EnumerateObject().Select(p => p.Name).ToList();
            Assert.NotEmpty(ids);
            Assert.DoesNotContain(VoiceLibrary.Ids.DockingConfirmed, ids);
            Assert.DoesNotContain(VoiceLibrary.Ids.DockingRejected, ids);
            Assert.Empty(doc.RootElement.GetProperty("voiceBindings").EnumerateObject());
        }

        var cfg = Config.FromPersistedJson(json, out _, out var warn);
        Assert.NotNull(warn);                                    // it WAS upgraded
        Assert.Equal(ConfigSchemaMigrator.CurrentSchemaVersion, cfg.ConfigSchemaVersion);
        Assert.True(cfg.Voices.ContainsKey(cfg.VoiceBindings["DockingGranted"]));
        Assert.True(cfg.Voices.ContainsKey(cfg.VoiceBindings["DockingDenied"]));

        // ...and it plays on the wire through the production seam.
        var host = new HarnessHost();
        var fired = new List<Signal>();
        host.Engine.Subscribe(fired.Add);
        host.ApplyConfig(ConfigMapper.ToRuntime(cfg));
        host.Engine.HandleJournalEvent("DockingGranted", observedAt: Now());

        var send = Assert.Single(fired.Where(s => s.Operation == "send"));
        Assert.Equal(VoiceLibrary.Ids.DockingConfirmed, send.EffectName);
        Assert.Equal(0, host.Engine.DroppedNoEffect);
    }

    /// <summary>The checkout root, found by walking up from the test bin directory.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "fixtures")))
                return dir.FullName;
        }
        throw new InvalidOperationException($"repo root not found above {AppContext.BaseDirectory}");
    }
}
