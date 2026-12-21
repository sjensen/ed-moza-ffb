using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// W16 (t_037b47fe): the literal voice profile path. The operator's gain is the force on the
/// stick verbatim (0.35 plays as 0.35, never rounded to a band); the resolved table drives both
/// the fired command gain (re-sent on every shot, so hot reload changes the NEXT shot with no
/// restart) and the physical voice the sink plays. Hot reload keeps the previous table running
/// when an edited save is invalid.
/// </summary>
public class VoiceProfilesHotReloadTests
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    // ---- physical voice (catalog) --------------------------------------------------------------

    [Fact]
    public void BuildLiteral_HonoursNonBandGain035_Verbatim()
    {
        var table = From("""{ "voices": [ { "family":"cannon","size":"huge","gain":0.35,"shape":"constant","durationMs":95,"dirY":18000,"tail":null } ] }""");
        var voice = WeaponVoiceCatalog.BuildLiteral("weapon_cannon_huge", table);
        Assert.NotNull(voice);
        Assert.Single(voice.Tracks);
        var step = voice.Tracks[0].Seq[0];
        // Not 0.25, not 0.50: the literal 0.35 reaches the physical voice.
        Assert.Equal(0.35, step.Mag);
        Assert.Equal("constant", step.Type);
        Assert.Equal(95, step.DurMs);
        Assert.Equal(18000, step.DirY);          // cannon pushes BACK
        Assert.Single(voice.Tracks[0].Seq);      // no tail staged
    }

    [Fact]
    public void BuildLiteral_CompiledDefault_WhenNoEntry_IsFamiliesRecipe()
    {
        var voice = WeaponVoiceCatalog.BuildLiteral("weapon_cannon_huge",
            VoiceProfileTable.FromProfiles(Array.Empty<VoiceProfile>()));
        Assert.NotNull(voice);
        var step = voice.Tracks[0].Seq[0];
        Assert.Equal(0.60, step.Mag);            // Families cannon 0.60 x huge 1.00
        Assert.Equal("constant", step.Type);
        Assert.Equal(95, step.DurMs);
        Assert.Equal(18000, step.DirY);
    }

    [Fact]
    public void BuildLiteral_PlasmaTailStaysNull_SingleConstantStep()
    {
        var voice = WeaponVoiceCatalog.BuildLiteral("weapon_plasma_large", ShippedDefault());
        Assert.NotNull(voice);
        Assert.Single(voice.Tracks[0].Seq);   // no bolt-in-flight sine tail
        var step = voice.Tracks[0].Seq[0];
        Assert.Equal("constant", step.Type);
        Assert.Equal(0.25, step.Mag);
        Assert.Equal(350, step.DurMs);
    }

    [Fact]
    public void BuildLiteral_StagedRailCharge_StillClimbs()
    {
        var table = From("""{ "voices": [ { "family":"rail_charge","size":"medium","gain":0.5,"shape":"ramp","durationMs":950,"dirY":18000,"tail":null } ] }""");
        Assert.Equal(0.25, WeaponVoiceCatalog.BuildLiteral("weapon_rail_charge_1", table)!.Tracks[0].Seq[0].Mag);
        Assert.Equal(0.38, WeaponVoiceCatalog.BuildLiteral("weapon_rail_charge_2", table)!.Tracks[0].Seq[0].Mag);
        Assert.Equal(0.50, WeaponVoiceCatalog.BuildLiteral("weapon_rail_charge_3", table)!.Tracks[0].Seq[0].Mag);
    }

    [Fact]
    public void BuildLiteral_UnknownFamily_RefusesToGuess_IsNull()
    {
        var table = From("""{ "voices": [] }""");
        Assert.Null(WeaponVoiceCatalog.BuildLiteral("weapon_photon_huge", table));
    }

    [Fact]
    public void InstallLiteral_RegistersPlainAndBanded_VoicePlays()
    {
        var engine = TestRepo.NewEngine();
        var table = From("""{ "voices": [ { "family":"cannon","size":"huge","gain":0.35,"shape":"constant","durationMs":95,"dirY":18000,"tail":null } ] }""");

        var merged = WeaponVoiceCatalog.InstallLiteral(engine, new[] { "weapon_cannon_huge" }, table);

        Assert.True(merged.ContainsKey("weapon_cannon_huge"));           // literal, gain 0.35
        Assert.True(merged.ContainsKey("weapon_cannon_huge_g2"));        // banded compat still present
        Assert.NotNull(engine.PlayVoice("weapon_cannon_huge", "weapon", "weapon_cannon_huge", 0.0));
        Assert.NotNull(engine.PlayVoice("weapon_cannon_huge_g2", "weapon", "weapon_cannon_huge", 0.0));
    }

    // ---- sink (MozaHapticSink) ----------------------------------------------------------------

    [Fact]
    public void Sink_InstalledLiteral_PlaysOnce_NotRounded()
    {
        var engine = TestRepo.NewEngine();
        var table = From("""{ "voices": [ { "family":"cannon","size":"huge","gain":0.35,"shape":"constant","durationMs":95,"dirY":18000,"tail":null } ] }""");
        WeaponVoiceCatalog.InstallLiteral(engine, new[] { "weapon_cannon_huge" }, table);

        var sink = new MozaHapticSink(engine);
        sink.Play(new HapticCommand(0, "weapon_cannon_huge", 0.35, 15, 120, "impulse", 0, "test"));

        Assert.Equal(1, sink.Played);   // the 0.35 literal voice, played once
        Assert.Equal(0, sink.Refused);
    }

    [Fact]
    public void Sink_NoLiteral_FallsBackToBanded_CountsOnce()
    {
        var engine = TestRepo.NewEngine();
        WeaponVoiceCatalog.Install(engine, new[] { "weapon_cannon_huge" });

        var sink = new MozaHapticSink(engine);
        sink.Play(new HapticCommand(0, "weapon_cannon_huge", 0.35, 15, 120, "impulse", 0, "test"));

        Assert.Equal(1, sink.Played);
        Assert.Equal(0, sink.Refused);
    }

    [Fact]
    public void Sink_UnknownId_RefusedOnce()
    {
        var engine = TestRepo.NewEngine();
        WeaponVoiceCatalog.Install(engine, new[] { "weapon_cannon_huge" });
        var sink = new MozaHapticSink(engine);
        sink.Play(new HapticCommand(0, "weapon_photon_huge", 0.9, 15, 120, "impulse", 0, "test"));
        Assert.Equal(1, sink.Refused);
        Assert.Equal(0, sink.Played);
    }

    // ---- shipped default reproduces the approved build ------------------------------------------

    [Fact]
    public void ShippedDefault_ReproducesPinnedApprovedFeel()
    {
        var table = ShippedDefault();
        Assert.True(table.IsValid);

        var cannon = table.Resolve("cannon", "huge");
        Assert.NotNull(cannon);
        Assert.Equal(0.50, cannon.Gain);
        Assert.Equal("constant", cannon.Shape);
        Assert.Equal(95, cannon.DurationMs);
        Assert.Equal(18000, cannon.DirY);

        var plasma = table.Resolve("plasma", "large");
        Assert.NotNull(plasma);
        Assert.Equal(0.25, plasma.Gain);
        Assert.Equal("constant", plasma.Shape);
        Assert.Equal(350, plasma.DurationMs);
        Assert.Equal(18000, plasma.DirY);
        Assert.Null(plasma.Tail);   // plasma's bolt-in-flight sine must not come back
    }

    // ---- runtime hot reload ----------------------------------------------------------------------

    private const string CannonMap = """
        {
          "game_version": "test-w16",
          "source": "derived",
          "captured_at": "2026-12-19T00:00:00Z",
          "cues": [
            { "event_id": 101, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge",
              "kind": "post", "magnitude": 0.55, "evidence": "test-fixture" }
          ],
          "ignored": []
        }
        """;

    private static void WriteCannonTable(string path, double gain)
        => File.WriteAllText(path,
            $"{{ \"voices\": [ {{ \"family\":\"cannon\",\"size\":\"huge\",\"gain\":{gain},\"shape\":\"constant\",\"durationMs\":95,\"dirY\":18000,\"tail\":null }} ] }}",
            Encoding.UTF8);

    private string _tapLog = "";   // stashed by StartCannon so a test can append a live tap line

    private WeaponsRuntime StartCannon(EffectEngine engine, RecordingSink sink, List<string> log)
    {
        var sandbox = TestRepo.Sandbox(name: "w16-hot", cueMap: CannonMap);
        var tablePath = Path.Combine(sandbox, "voices.json");
        WriteCannonTable(tablePath, 0.50);

        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "no-journal"),
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            TablePath = tablePath,
            StartAtTail = false,
            ManualStep = true,
        };
        TestRepo.WriteTapLog(options.TapLogPath, new[] { TestRepo.TapLine(1, 1000, 101, 1), TestRepo.TapLine(2, 1100, 101, 1) });
        _tapLog = options.TapLogPath;
        return Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(options, engine, sink, log.Add));
    }

    private void AppendTap(string line)
    {
        var bytes = Encoding.UTF8.GetBytes("\n" + line + "\n");
        using var s = new FileStream(_tapLog, FileMode.Append);
        s.Write(bytes, 0, bytes.Length);
    }

    [Fact]
    public void HotReload_EditGainChangesNextShot_SinkShows035_NoRestart()
    {
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = StartCannon(engine, sink, log);

        runtime.Step();                                   // both cannon taps fire at gain 0.50
        runtime.FlushPending();                           // end of stream: emit shots still inside the collapse window
        Assert.All(sink.Entries.Where(e => e.Action == "play"), p => Assert.Equal(0.50, p.Gain));

        // Operator edits the one entry to a deliberately NON-BAND value (0.35) and saves.
        WriteCannonTable(runtime.TablePath, 0.35);
        // The live seam: Step() watches the table file's signature and re-reads it on change.
        runtime.Step();
        Assert.NotNull(runtime.Table);
        Assert.Equal(0.35, runtime.Table!.Resolve("cannon", "huge")!.Gain);
        Assert.Contains(log, l => l.Contains("voices hot-reloaded", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("cannon/huge gain 0.500->0.350", StringComparison.Ordinal));

        var priorPlays = sink.Entries.Count(e => e.Action == "play");

        // Same runtime instance (no restart) + a fresh shot -> the next felt force is 0.35.
        AppendTap(TestRepo.TapLine(3, 1200, 101, 1));
        runtime.Step();
        runtime.FlushPending();           // this shot is the end of the stream
        var last = sink.Entries.Where(e => e.Action == "play").Last();
        Assert.Equal(priorPlays + 1, sink.Entries.Count(e => e.Action == "play"));
        Assert.Equal(0.35, last.Gain);   // 0.35 reached the sink, not 0.25 or 0.50
    }

    [Fact]
    public void HotReload_InvalidTable_KeepsPreviousTableRunning_AndLogsReason()
    {
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = StartCannon(engine, sink, log);

        runtime.Step();
        Assert.Equal(0.50, runtime.Table!.Resolve("cannon", "huge")!.Gain);

        // A bad save: gain > 1.00 must be rejected and the running table kept.
        File.WriteAllText(runtime.TablePath,
            "{ \"voices\": [ { \"family\":\"cannon\",\"size\":\"huge\",\"gain\":1.2,\"shape\":\"constant\",\"durationMs\":95,\"dirY\":18000,\"tail\":null } ] }",
            Encoding.UTF8);

        Assert.Null(runtime.ReloadVoices());                        // rejected
        Assert.Equal(0.50, runtime.Table!.Resolve("cannon", "huge")!.Gain);   // old still running
        Assert.Contains(log, l => l.Contains("voices change rejected", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("outside 0..1", StringComparison.Ordinal));

        // A following valid save still applies (the rejection wasn't fatal).
        WriteCannonTable(runtime.TablePath, 0.35);
        Assert.NotNull(runtime.ReloadVoices());
        Assert.Equal(0.35, runtime.Table!.Resolve("cannon", "huge")!.Gain);
    }

    // ---- helpers --------------------------------------------------------------------------------

    private static VoiceProfileTable From(string json)
    {
        var table = VoiceProfileTable.FromConfig(json, Json);
        Assert.True(table.IsValid, "table should parse valid: " + table.Error);
        return table;
    }

    private static VoiceProfileTable ShippedDefault()
        => VoiceProfileTable.FromConfig(
            File.ReadAllText(Path.Combine(TestRepo.RepoRoot(), "data", "weapons-voices.json")), Json);
}