// t_f2113616 (epic t_20e2567c V3): the voiceBindings config map and its wiring into
// the engine. These UI-side tests cover the CONFIG + WIRING surface:
//   (a) the config map defaults empty (legacy flat behavior preserved) and JSON
//       round-trips,
//   (b) ConfigMapper.ToRuntime forwards BOTH the named voice library (id→Voice)
//       and the voiceBindings map to the runtime config, and
//   (c) HarnessHost.ApplyConfig pushes both into the engine (SetVoices +
//       SetVoiceBindings) — THE production-seeding fix: before V3 the engine's
//       library was ONLY seeded in tests (they call SetVoices directly), so a
//       binding would have resolved against an empty library on the rig.
// Engine-side resolution semantics are covered by VoiceEventBindingTests.cs.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Write;

namespace EdMoza.AvaloniaUI.Tests;

public class VoiceEventBindingUiTests
{
    // ---- (a) config model: default empty + JSON round-trip --------------------

    [Fact]
    public void Default_Config_Binds_Only_The_Docking_Outcome_Cues()
    {
        var config = new Config();

        Assert.NotNull(config.VoiceBindings);
        // The seed is intentionally minimal: the two docking outcomes answers. Everything
        // else stays on its legacy flat default until the operator binds a voice.
        Assert.Equal(2, config.VoiceBindings!.Count);
        Assert.True(config.VoiceBindings.ContainsKey("DockingGranted"));
        Assert.True(config.VoiceBindings.ContainsKey("DockingDenied"));
    }

    [Fact]
    public void VoiceBindings_Json_Roundtrips()
    {
        var config = new Config();
        config.VoiceBindings!["MaterialCollected"] = "cargo_collect";
        config.VoiceBindings!["Gear:ON"] = "landing_gear_down";

        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        Assert.Contains("\"voiceBindings\"", json);
        var back = JsonSerializer.Deserialize<Config>(json) ?? new Config();

        Assert.Equal("cargo_collect", back.VoiceBindings!["MaterialCollected"]);
        Assert.Equal("landing_gear_down", back.VoiceBindings!["Gear:ON"]);
    }

    // ---- (b) ConfigMapper passthrough ----------------------------------------

    [Fact]
    public void ToRuntime_Forwards_Voice_Library_And_VoiceBindings()
    {
        var config = new Config();
        config.VoiceBindings!["MaterialCollected"] = "cargo_collect";
        config.VoiceBindings!["FSDJump"] = "landing_gear_down";

        var runtime = ConfigMapper.ToRuntime(config);

        // The named voice library reaches the runtime config (id→Voice).
        Assert.NotNull(runtime.Voices);
        Assert.Contains(VoiceLibrary.Ids.CargoCollect, runtime.Voices!.Keys);
        // The voiceBindings map reaches the runtime config (event/flag → voice id).
        Assert.NotNull(runtime.VoiceBindings);
        Assert.Equal("cargo_collect", runtime.VoiceBindings!["MaterialCollected"]);
        Assert.Equal("landing_gear_down", runtime.VoiceBindings!["FSDJump"]);
    }

    [Fact]
    public void ToRuntime_With_Empty_Bindings_Passes_Null_No_Change()
    {
        var config = new Config();
        config.VoiceBindings!.Clear();   // explicitly "no bindings" (the seed has two)

        var runtime = ConfigMapper.ToRuntime(config);

        // Null = "no bindings" — legacy flat behavior preserved.
        Assert.Null(runtime.VoiceBindings);
        // The library is still forwarded (never dropped), so PlayVoice can resolve.
        Assert.NotNull(runtime.Voices);
    }

    // ---- (c) HarnessHost.ApplyConfig — the production-seeding fix -------------

    [Fact]
    public void ApplyConfig_Wires_Voices_And_Bindings_Into_The_Engine()
    {
        var config = new Config();
        // Bind MaterialCollected to a DIFFERENT voice than its flat recipe, so a
        // successful fire proves BOTH the library reached the engine (id resolves)
        // AND the binding map reached it (the voice replaces the flat effect).
        config.VoiceBindings!["MaterialCollected"] = VoiceLibrary.Ids.LandingGearDown;

        var runtime = ConfigMapper.ToRuntime(config);
        var host = new HarnessHost();
        var fired = new List<Signal>();
        host.Engine.Subscribe(fired.Add);

        host.ApplyConfig(runtime);
        host.Engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        var sends = fired.Where(s => s.Operation == "send").ToList();
        Assert.NotEmpty(sends);
        // Every send is the BOUND voice (name == voice id), never the flat event —
        // proving ApplyConfig called SetVoices (library present) AND SetVoiceBindings
        // (binding present). Pre-V3, SetVoices was never called, so the id would
        // resolve as unknown and DroppedNoEffect++ with zero sends.
        Assert.All(sends, s => Assert.Equal(VoiceLibrary.Ids.LandingGearDown, s.EffectName));
        Assert.Equal(0, host.Engine.DroppedNoEffect);
    }

    [Fact]
    public void ApplyConfig_With_Flag_Binding_Wires_Into_The_Engine()
    {
        var config = new Config();
        config.VoiceBindings!["CargoScoop:ON"] = VoiceLibrary.Ids.CargoScoopDown;

        var runtime = ConfigMapper.ToRuntime(config);
        var host = new HarnessHost();
        var fired = new List<Signal>();
        host.Engine.Subscribe(fired.Add);

        host.ApplyConfig(runtime);
        host.Engine.HandleFlagTransition("CargoScoop", on: true, observedAt: Now());

        var sends = fired.Where(s => s.Operation == "send").ToList();
        Assert.NotEmpty(sends);
        Assert.All(sends, s => Assert.Equal(VoiceLibrary.Ids.CargoScoopDown, s.EffectName));
        Assert.Contains(sends, s => s.SourceName == "CargoScoop:ON");
        Assert.Equal(0, host.Engine.DroppedNoEffect);
    }

    // ---- (d) CLI persistence → engine: the operator's end-to-end round trip ----
    //
    // The CLI commands voice-save and voice-bind persist through the SAME shared
    // NamedVoiceCommands helpers. This test writes a BRAND-NEW operator voice and a
    // binding into a real config file exactly as the CLI does (non-destructive
    // merge), then loads that file through Config.FromPersistedJson →
    // ConfigMapper.ToRuntime → HarnessHost.ApplyConfig and fires the journal event —
    // proving the whole "create a voice, bind it to an action, that event plays it"
    // loop works on the CLI's own persistence surface with no rebuild.

    [Fact]
    public void CliPersisted_Voice_And_Binding_Drive_The_Event_Plays_It()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-e2e-{Guid.NewGuid():N}.json");
        try
        {
            // 1) voice-save: create a brand-new voice the operator composed (two tracks).
            var operatorVoice = new Voice("My Kick", VoiceLibrary.BlockAuto, new[]
            {
                new VoiceTrack(new[] { new VoiceStep("square", 0.30, 60, DirY: 18000) }),
                new VoiceTrack(new[] { new VoiceStep("sine", 0.12, 150) }),
            });
            Assert.True(NamedVoiceCommands.WriteVoiceToConfig(path, "my_kick", operatorVoice));

            // 2) voice-bind: assign that voice to the event (replaces its flat effect).
            Assert.True(NamedVoiceCommands.WriteVoiceBindingToConfig(path, "MaterialCollected", "my_kick"));

            // 3) Load the config the CLI just wrote — the same file Config.FromPersistedJson reads.
            var json = File.ReadAllText(path);
            var config = Config.FromPersistedJson(json, out _);
            Assert.True(config.Voices!.ContainsKey("my_kick"), "CLI-persisted voice must load into Config.Voices");
            Assert.Equal("My Kick", config.Voices["my_kick"].Name);
            Assert.Equal("my_kick", config.VoiceBindings!["MaterialCollected"]);

            // 4) Wire through the production path (ConfigMapper → HarnessHost).
            var runtime = ConfigMapper.ToRuntime(config);
            var host = new HarnessHost();
            var fired = new List<Signal>();
            host.Engine.Subscribe(fired.Add);
            host.ApplyConfig(runtime);

            // 5) The bound event plays the COMPOSED voice (both tracks, distinct sends).
            host.Engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

            var sends = fired.Where(s => s.Operation == "send").ToList();
            Assert.NotEmpty(sends);
            // V2 parallel player names each track send "{voiceId}#{i}" on its own block.
            Assert.All(sends, s => Assert.StartsWith("my_kick", s.EffectName));
            Assert.Contains(sends, s => s.EffectName == "my_kick#0");
            Assert.Contains(sends, s => s.EffectName == "my_kick#1");
            Assert.DoesNotContain(sends, s => s.EffectName == "MaterialCollected");
            Assert.Equal(0, host.Engine.DroppedNoEffect);
        }
        finally { File.Delete(path); }
    }

    private static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;
}
