// V4 LIVE-TEST surface tests (epic t_20e2567c): the SHARED rule set
// (NamedVoiceCommands — which voices exist, how long they run, why a voice
// cannot be fired) plus the VoiceTestFirer session against an injected
// FakeNativeMoza (zero hardware), so the CLI voice-test / voice-list / voice-save
// commands and the Configure UI's per-voice Test buttons share ONE tested contract.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Native;
using EdMoza.Sdk.Write;
using Xunit;

namespace EdMoza.Sdk.Tests;

public class NamedVoiceCommandsTests
{
    private static Voice FiniteVoice(params int[] durs)
        => new("Finite", VoiceLibrary.BlockAuto,
            new[] { new VoiceTrack(durs.Select(d => new VoiceStep("constant", 0.5, d)).ToList()) });

    private static Voice ContinuousVoice()
        => new("Cont", VoiceLibrary.BlockAuto,
            new[] { new VoiceTrack(new[] { new VoiceStep("sine", 0.5, 0) }) });

    // --------------------------------------------------------- guardrail sync

    // Design §6: MaxTracksPerVoice (8) is a guardrail mirrored in the shared
    // test-surface helper AND enforced by EffectEngine.PlayVoice. Pinning both to
    // the engine's REAL cap keeps the "kept in sync by a test" promise: if one
    // side drifts, this fails.
    [Fact]
    public void MaxTracksPerVoice_Matches_Engine_Cap_And_Gate()
    {
        int cap = NamedVoiceCommands.MaxTracksPerVoice;
        Assert.True(cap > 0, "cap must be a positive guardrail");

        // A voice one OVER the cap is refused by the shared rule AND by the engine.
        var over = new Voice("Over", VoiceLibrary.BlockAuto, Enumerable.Range(0, cap + 1)
            .Select(_ => new VoiceTrack(new[] { new VoiceStep("constant", 0.5, 100) })).ToArray());
        var seed = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase) { ["over"] = over };
        Assert.Contains("cap", NamedVoiceCommands.RefusalFor(seed, "over") ?? "");
        var engine = new EffectEngine();
        engine.SetVoices(seed);
        Assert.Null(engine.PlayVoice("over", "voice-test", "over", 0)); // engine gate too

        // A voice exactly AT the cap is NOT cap-refused and the engine plays it.
        var at = new Voice("At", VoiceLibrary.BlockAuto, Enumerable.Range(0, cap)
            .Select(_ => new VoiceTrack(new[] { new VoiceStep("constant", 0.5, 100) })).ToArray());
        var seed2 = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase) { ["at"] = at };
        Assert.Null(NamedVoiceCommands.RefusalFor(seed2, "at"));
        var engine2 = new EffectEngine();
        engine2.SetVoices(seed2);
        Assert.NotNull(engine2.PlayVoice("at", "voice-test", "at", 0));
    }

    // -------------------------------------------------------------- timing

    [Fact]
    public void VoiceTiming_Finite_Is_Longest_Track_Sum()
    {
        var voice = new Voice("F", VoiceLibrary.BlockAuto, new[]
        {
            new VoiceTrack(new[] { new VoiceStep("constant", .5, 100), new VoiceStep("constant", .5, 150) }),
            new VoiceTrack(new[] { new VoiceStep("sine", .5, 400) }),
        });
        var (totalMs, continuous) = NamedVoiceCommands.VoiceTiming(voice);
        Assert.Equal(400, totalMs); // longest track (400 > 100+150)
        Assert.False(continuous);
    }

    [Fact]
    public void VoiceTiming_Continuous_When_Last_Step_DurZero()
    {
        var (totalMs, continuous) = NamedVoiceCommands.VoiceTiming(ContinuousVoice());
        Assert.True(continuous);
        Assert.Equal(0, totalMs); // a fully-continuous voice has no finite timeline
    }

    [Fact]
    public void VoiceTiming_Finite_Track_Ending_In_Pause_Is_Not_Continuous()
    {
        // A track whose LAST step is a mag:0 PAUSE (dur>0) terminates — not held.
        var voice = new Voice("P", VoiceLibrary.BlockAuto,
            new[] { new VoiceTrack(new[] { new VoiceStep("sine", 0.5, 0), new VoiceStep("constant", 0, 200) }) });
        var (_, continuous) = NamedVoiceCommands.VoiceTiming(voice);
        Assert.False(continuous);
    }

    [Fact]
    public void VoiceTiming_Seed_HyperspaceSway_Is_Continuous()
    {
        var (_, continuous) = NamedVoiceCommands.VoiceTiming(VoiceLibrary.Seed()[VoiceLibrary.Ids.HyperspaceSway]);
        Assert.True(continuous);
    }

    // ------------------------------------------------------------- refusals

    [Fact]
    public void RefusalFor_Unknown_Id()
    {
        Assert.Contains("unknown voice", NamedVoiceCommands.RefusalFor(VoiceLibrary.Seed(), "nope") ?? "");
    }

    [Fact]
    public void RefusalFor_Empty_Id()
    {
        Assert.Equal("empty voice id", NamedVoiceCommands.RefusalFor(VoiceLibrary.Seed(), ""));
    }

    [Fact]
    public void RefusalFor_SweepSeam()
    {
        Assert.Contains("sweep seam", NamedVoiceCommands.RefusalFor(VoiceLibrary.Seed(), VoiceLibrary.Ids.FsdCharge) ?? "");
    }

    [Fact]
    public void RefusalFor_No_Tracks()
    {
        var voice = new Voice("Empty", VoiceLibrary.BlockAuto, Array.Empty<VoiceTrack>());
        var map = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase) { ["e"] = voice };
        Assert.Contains("no tracks", NamedVoiceCommands.RefusalFor(map, "e") ?? "");
    }

    [Fact]
    public void RefusalFor_No_Playable_Steps()
    {
        var voice = new Voice("NoSteps", VoiceLibrary.BlockAuto,
            new[] { new VoiceTrack(Array.Empty<VoiceStep>()) });
        var map = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase) { ["n"] = voice };
        Assert.Contains("no playable steps", NamedVoiceCommands.RefusalFor(map, "n") ?? "");
    }

    [Fact]
    public void RefusalFor_Seed_Voices_Are_Playable_Except_Seam()
    {
        foreach (var id in VoiceLibrary.Seed().Keys)
        {
            if (id == VoiceLibrary.Ids.FsdCharge) continue; // engine seam — refused
            Assert.Null(NamedVoiceCommands.RefusalFor(VoiceLibrary.Seed(), id));
        }
    }

    // ------------------------------------------------------------ voice-list

    [Fact]
    public void RenderVoiceList_Lists_Every_Seed_Voice_And_Marks_Continuous()
    {
        var lines = NamedVoiceCommands.RenderVoiceList(VoiceLibrary.Seed());
        Assert.Equal(VoiceLibrary.Seed().Count, lines.Count);
        var sway = lines.Single(l => l.StartsWith(VoiceLibrary.Ids.HyperspaceSway + " |", StringComparison.Ordinal));
        Assert.Contains("CONTINUOUS", sway);
        var scoop = lines.Single(l => l.StartsWith(VoiceLibrary.Ids.CargoScoopDown + " |", StringComparison.Ordinal));
        Assert.Contains("ms", scoop); // finite → total duration shown
    }

    [Fact]
    public void RenderVoiceList_Filters_By_Id_Or_Name()
    {
        var all = NamedVoiceCommands.RenderVoiceList(VoiceLibrary.Seed());
        Assert.True(all.Count > NamedVoiceCommands.RenderVoiceList(VoiceLibrary.Seed(), "cargo").Count);
        Assert.Contains(
            NamedVoiceCommands.RenderVoiceList(VoiceLibrary.Seed(), "cargo"),
            l => l.StartsWith(VoiceLibrary.Ids.CargoScoopDown + " |", StringComparison.Ordinal));
    }

    // ------------------------------------------------------ config merging

    [Fact]
    public void LoadVoices_Missing_Config_Returns_Seed_Only()
    {
        var voices = NamedVoiceCommands.LoadVoices("/nonexistent/definitely-missing.json");
        Assert.Equal(VoiceLibrary.Seed().Count, voices.Count);
    }

    [Fact]
    public void LoadVoices_Config_Overrides_Same_Id_And_Adds_New()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                { "voices": {
                    "cargo_scoop_down": { "name": "Operator Tuned", "block": "auto",
                                          "tracks": [ { "seq": [ { "type": "constant", "mag": 0.9, "dur_ms": 123 } ] } ] },
                    "my_custom": { "name": "Mine", "block": "auto",
                                   "tracks": [ { "seq": [ { "type": "sine", "mag": 0.4, "dur_ms": 200 } ] } ] }
                } }
                """);
            var voices = NamedVoiceCommands.LoadVoices(path);
            Assert.Equal(VoiceLibrary.Seed().Count + 1, voices.Count);
            Assert.Equal("Operator Tuned", voices["cargo_scoop_down"].Name);   // config wins
            Assert.Equal(123, voices["cargo_scoop_down"].Tracks[0].Seq[0].DurMs);
            Assert.True(voices.ContainsKey("my_custom"));                       // new id added
            Assert.True(voices.ContainsKey(VoiceLibrary.Ids.HyperspaceSway));   // untouched seed survives
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LoadVoices_Malformed_Config_Degrades_To_Seed()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{ this is not json ");
            var voices = NamedVoiceCommands.LoadVoices(path); // never throws
            Assert.Equal(VoiceLibrary.Seed().Count, voices.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LoadVoices_Malformed_Entry_Skips_Only_That_Entry()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                { "voices": {
                    "good_one": { "name": "Good", "block": "auto",
                                  "tracks": [ { "seq": [ { "type": "sine", "mag": 0.4, "dur_ms": 200 } ] } ] },
                    "bad_one": { "name": 12345 }
                } }
                """);
            var voices = NamedVoiceCommands.LoadVoices(path);
            Assert.True(voices.ContainsKey("good_one"));
            Assert.False(voices.ContainsKey("bad_one"));
        }
        finally { File.Delete(path); }
    }

    // ------------------------------------------------- CLI persistence (voice-save/voice-bind)

    // The CLI write path (voice-save + voice-bind) persists through the SAME
    // NamedVoiceCommands helpers, so the operator's "create a voice then bind it to
    // an action" loop is ONE tested surface. Every write is a NON-DESTRUCTIVE merge.

    [Fact]
    public void WriteVoiceToConfig_Creates_File_And_Voices_Section_When_Absent()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-test-{Guid.NewGuid():N}.json");
        try
        {
            var voice = new Voice("Mine", VoiceLibrary.BlockAuto,
                new[] { new VoiceTrack(new[] { new VoiceStep("sine", 0.4, 200) }) });
            Assert.True(NamedVoiceCommands.WriteVoiceToConfig(path, "my_voice", voice));

            var voices = NamedVoiceCommands.LoadVoices(path);
            Assert.True(voices.ContainsKey("my_voice"));
            Assert.Equal("Mine", voices["my_voice"].Name);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void WriteVoiceToConfig_Preserves_All_Other_Config_Fields()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {
                  "memoryForceConfig": { "masterGain": 0.85 },
                  "statusFlagTriggers": { "Gear": { "enabled": false } },
                  "voiceBindings": { "MaterialCollected": "cargo_scoop_down" }
                }
                """);
            var voice = new Voice("Mine", VoiceLibrary.BlockAuto,
                new[] { new VoiceTrack(new[] { new VoiceStep("sine", 0.4, 200) }) });
            Assert.True(NamedVoiceCommands.WriteVoiceToConfig(path, "my_voice", voice));

            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            // Unrelated config is untouched.
            Assert.Equal(0.85, root.GetProperty("memoryForceConfig").GetProperty("masterGain").GetDouble());
            // A pre-existing binding survives the voice write.
            Assert.Equal("cargo_scoop_down",
                root.GetProperty("voiceBindings").GetProperty("MaterialCollected").GetString());
            Assert.True(root.GetProperty("voices").TryGetProperty("my_voice", out _));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void WriteVoiceBindingToConfig_Creates_File_And_Bindings_Section()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-test-{Guid.NewGuid():N}.json");
        try
        {
            Assert.True(NamedVoiceCommands.WriteVoiceBindingToConfig(
                path, "MaterialCollected", VoiceLibrary.Ids.LandingGearDown));

            var bindings = NamedVoiceCommands.LoadVoiceBindings(path);
            Assert.Equal(VoiceLibrary.Ids.LandingGearDown, bindings["MaterialCollected"]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void WriteVoiceBindingToConfig_Merges_Into_Existing_Config_Preserving_Other_Fields()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                { "masterGain": 0.9, "voiceBindings": { "FSDJump": "hyperspace_sway" } }
                """);
            Assert.True(NamedVoiceCommands.WriteVoiceBindingToConfig(
                path, "MaterialCollected", VoiceLibrary.Ids.LandingGearDown));

            var bindings = NamedVoiceCommands.LoadVoiceBindings(path);
            // Existing binding kept, new one added case-insensitively (the key overwrites
            // regardless of case, OrdinalIgnoreCase map).
            Assert.Equal("hyperspace_sway", bindings["FSDJump"]);
            Assert.Equal(VoiceLibrary.Ids.LandingGearDown, bindings["MaterialCollected"]);
            // And an unrelated top-level field survives.
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(0.9, doc.RootElement.GetProperty("masterGain").GetDouble());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void WriteVoiceBindingToConfig_Unbind_Removes_Just_That_Key()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-test-{Guid.NewGuid():N}.json");
        try
        {
            NamedVoiceCommands.WriteVoiceBindingToConfig(path, "FSDJump", "hyperspace_sway");
            NamedVoiceCommands.WriteVoiceBindingToConfig(path, "MaterialCollected", VoiceLibrary.Ids.LandingGearDown);
            // Unbind only the FSDJump binding (blank voice id / explicit null removes the key).
            Assert.True(NamedVoiceCommands.WriteVoiceBindingToConfig(path, "FSDJump", null));

            var bindings = NamedVoiceCommands.LoadVoiceBindings(path);
            Assert.False(bindings.ContainsKey("FSDJump"));
            Assert.Equal(VoiceLibrary.Ids.LandingGearDown, bindings["MaterialCollected"]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LoadVoiceBindings_Missing_Or_Malformed_Config_Returns_Empty()
    {
        Assert.Empty(NamedVoiceCommands.LoadVoiceBindings("/nonexistent/definitely-missing.json"));

        string bad = Path.Combine(Path.GetTempPath(), $"voice-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(bad, "{ not valid json ");
            Assert.Empty(NamedVoiceCommands.LoadVoiceBindings(bad)); // never throws
        }
        finally { File.Delete(bad); }
    }

    [Fact]
    public void RenderVoiceBindings_Orders_By_Key_IgnoreCase()
    {
        var lines = NamedVoiceCommands.RenderVoiceBindings(new Dictionary<string, string>(
            System.StringComparer.OrdinalIgnoreCase)
        {
            ["fsdJump"] = "hyperspace_sway",
            ["Gear:ON"] = "cargo_scoop_down",
            ["materialcollected"] = VoiceLibrary.Ids.LandingGearDown,
        });
        Assert.Equal($"fsdJump = hyperspace_sway", lines[0]);
        Assert.Equal("Gear:ON = cargo_scoop_down", lines[1]);
        Assert.Equal($"materialcollected = {VoiceLibrary.Ids.LandingGearDown}", lines[2]);
    }
}

// ---------------------------------------------- VoiceTestFirer (zero hardware)

public class VoiceTestFirerTests
{
    private static FakeNativeMoza Rig()
    {
        var fake = new FakeNativeMoza();
        // Minimal command-name resolution + an AS (flight base) device to open.
        fake.Devices.Add(new MozaDevice(1, "AB6 Flight Base", 2, 0));
        fake.NameToId["MainCtrl_FfbControl"] = FfbCommandIds.Control;
        fake.NameToId["MainCtrl_FfbNewEffect"] = FfbCommandIds.NewEffect;
        fake.NameToId["MainCtrl_FfbConstant"] = FfbCommandIds.Constant;
        return fake;
    }

    [Fact]
    public void Fire_Finite_Voice_Plays_On_Base_And_Reports_Timing()
    {
        var fake = Rig();
        var firer = new VoiceTestFirer(fake);
        firer.Open();
        var result = firer.Fire(VoiceLibrary.Seed(), VoiceLibrary.Ids.CargoScoopDown);
        Assert.True(result.Played);
        Assert.Null(result.Refusal);
        Assert.False(result.Continuous);
        Assert.True(result.TotalMs > 0, "finite voice must report a real timeline");
        Assert.NotNull(result.Primary);
        Assert.True(fake.SendCalls.ContainsKey(FfbCommandIds.NewEffect), "voice must register a block (603)");
        Assert.True(fake.SendCalls.ContainsKey(FfbCommandIds.Constant) || fake.SendCalls.ContainsKey(FfbCommandIds.Periodic),
            "a non-empty timeline must send at least one effect build");
        firer.Dispose();
    }

    [Fact]
    public void Fire_Continuous_Voice_Marks_Continuous_And_Holds_Block()
    {
        var fake = Rig();
        var firer = new VoiceTestFirer(fake);
        firer.Open();
        var result = firer.Fire(VoiceLibrary.Seed(), VoiceLibrary.Ids.HyperspaceSway);
        Assert.True(result.Played);
        Assert.True(result.Continuous, "the 2-track sway is a held/continuous voice");
        Assert.Equal(0, result.TotalMs);
        Assert.True(fake.SendCalls.ContainsKey(FfbCommandIds.NewEffect), "continuous voice still registers its blocks");
        int controlsBefore = fake.SendCalls.TryGetValue(FfbCommandIds.Control, out int c0) ? c0 : 0;
        firer.Release();
        Assert.True(fake.SendCalls[FfbCommandIds.Control] > controlsBefore, "release must send a StopAll control op");
        firer.Dispose();
    }

    [Fact]
    public void Fire_Unknown_Voice_Returns_Refusal_Without_Touching_Hardware()
    {
        var fake = Rig();
        var firer = new VoiceTestFirer(fake);
        firer.Open();
        var result = firer.Fire(VoiceLibrary.Seed(), "does_not_exist");
        Assert.False(result.Played);
        Assert.Contains("unknown voice", result.Refusal ?? "");
        Assert.False(fake.SendCalls.ContainsKey(FfbCommandIds.NewEffect), "no hardware call for a refused voice");
        firer.Dispose();
    }

    [Fact]
    public void Fire_SweepSeam_Is_Refused_With_Reason()
    {
        var fake = Rig();
        var firer = new VoiceTestFirer(fake);
        firer.Open();
        var result = firer.Fire(VoiceLibrary.Seed(), VoiceLibrary.Ids.FsdCharge);
        Assert.False(result.Played);
        Assert.Contains("sweep seam", result.Refusal ?? "");
        firer.Dispose();
    }

    [Fact]
    public void Open_Throws_When_No_Base_Available()
    {
        var fake = Rig();
        fake.OpenResult = MozaErrno.DeviceNotFound; // no base attached
        var firer = new VoiceTestFirer(fake);
        Assert.Throws<IOException>(() => firer.Open());
        firer.Dispose(); // must be safe after a failed open
    }

    [Fact]
    public void Release_And_Dispose_Are_Safe_Repeatedly()
    {
        var fake = Rig();
        var firer = new VoiceTestFirer(fake);
        firer.Open();
        int controlsBefore = fake.SendCalls.TryGetValue(FfbCommandIds.Control, out int c0) ? c0 : 0;
        firer.Release();
        firer.Release(); // idempotent
        firer.Dispose();
        firer.Dispose(); // idempotent
        Assert.True(fake.SendCalls[FfbCommandIds.Control] >= controlsBefore + 2,
            "each release sends a StopAll control op");
    }

    [Fact]
    public void WaitAndRelease_Finite_Waits_Timeline_Plus_Margin_Then_Releases()
    {
        var fake = Rig();
        var firer = new VoiceTestFirer(fake);
        firer.Open();
        var result = firer.Fire(VoiceLibrary.Seed(), VoiceLibrary.Ids.CargoScoopDown);
        int controlsBefore = fake.SendCalls.TryGetValue(FfbCommandIds.Control, out int c0) ? c0 : 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        firer.WaitAndRelease(result);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds >= result.TotalMs - 30, "finite voice must run its full timeline");
        Assert.True(fake.SendCalls[FfbCommandIds.Control] > controlsBefore, "wait+release must StopAll after the timeline");
        firer.Dispose();
    }

    // ------------------------------------------------- V5 readable timeline

    [Fact]
    public void RenderTimeline_Sequence_Uses_Arrows_And_Pause()
    {
        // cargo_scoop_down shape: square 0.25/60 → pause 500 → triangle 0.08/2400 → square 0.18/40
        var voice = new Voice("Cargo Scoop Down", VoiceLibrary.BlockAuto,
            new[] { new VoiceTrack(new[]
            {
                new VoiceStep("square", 0.25, 60),
                new VoiceStep("constant", 0.0, 500),
                new VoiceStep("triangle", 0.08, 2400, PeriodMs: 30, DirY: 0),
                new VoiceStep("square", 0.18, 40),
            }) });

        var line = NamedVoiceCommands.RenderTimeline(voice);
        Assert.Contains("square 0.25/60ms", line);
        Assert.Contains("pause 500ms", line);
        Assert.Contains("triangle 0.08/2400ms", line);
        Assert.Contains("square 0.18/40ms", line);
        // sequence + pause are joined by arrows; track-list (count 1) has no separator
        Assert.Contains("60ms → pause", line);
        Assert.Contains("500ms → triangle", line);
        Assert.DoesNotContain(" ∥ ", line);
    }

    [Fact]
    public void RenderTimeline_Joins_Parallel_Tracks_With_Layer_Separator()
    {
        var voice = new Voice("Hyperspace Sway", VoiceLibrary.BlockAuto, new[]
        {
            new VoiceTrack(new[] { new VoiceStep("sine", 0.06, 0, PeriodMs: 400, DirX: 9000) }),
            new VoiceTrack(new[] { new VoiceStep("sine", 0.06, 0, PeriodMs: 200, DirY: 18000, Phase: 9000) }),
        });

        var line = NamedVoiceCommands.RenderTimeline(voice);
        Assert.Contains(" ∥ ", line);
        // continuous last step renders with an ellipsis so the operator sees it HOLDS
        Assert.Contains("…", line);
    }

    [Fact]
    public void RenderTimeline_NonDefault_Period_Axis_Dir_Are_Surfaced()
    {
        var voice = new Voice("Extra", VoiceLibrary.BlockAuto,
            new[] { new VoiceTrack(new[]
            {
                new VoiceStep("sine", 0.4, 300, PeriodMs: 50, Axis: "x", DirX: 9000, DirY: 18000),
            }) });

        var line = NamedVoiceCommands.RenderTimeline(voice);
        Assert.Contains("@50ms", line);      // non-default period
        Assert.Contains("/x", line);          // non-y axis
        Assert.Contains("d(9000,18000)", line); // directions surfaced
    }

    [Fact]
    public void RenderTimeline_No_Tracks_Or_Null_Is_Escaped()
    {
        Assert.Equal("(no tracks)", NamedVoiceCommands.RenderTimeline(null));
        Assert.Equal("(no tracks)", NamedVoiceCommands.RenderTimeline(
            new Voice("X", VoiceLibrary.BlockAuto, Array.Empty<VoiceTrack>())));
    }
}
