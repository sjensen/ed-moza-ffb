// t_43f966d9: the LIVE runtime's own Diagnostics report — the only source the Diagnostics tab's
// weapons block is allowed to read. Every field must come from what the runtime observed:
// the cue map it actually loaded, the fit it actually loaded (or the reason it has none), and
// the tap log it actually tails.

using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Weapons.Tests;

public class WeaponsRuntimeDiagnosticsTests
{
    private static WeaponsRuntimeOptions Options(string sandbox, string cueMapName = "cue-map.json")
        => new()
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, cueMapName),
            StartAtTail = false,
            ManualStep = true,
        };

    private static WeaponsRuntime StartRuntime(WeaponsRuntimeOptions options)
        => Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(options, TestRepo.NewEngine(), new RecordingSink(), _ => { }));

    [Fact]
    public void Report_Is_Sourced_From_The_Cue_Map_And_Fit_The_Runtime_Actually_Loaded()
    {
        var sandbox = TestRepo.Sandbox("diag-happy",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log",
            tapLines: new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        using var runtime = StartRuntime(Options(sandbox));
        var report = runtime.Diagnostics();

        Assert.True(report.RuntimeReported);

        // Cue map: the synthetic map's own tag, never a constant.
        Assert.Equal("test-1", report.CueMap.CueMapVersion);
        // No Fileheader in the fixture journal → the live game build is genuinely NOT reported.
        Assert.Null(report.CueMap.GameBuild);
        Assert.Equal(CueMapBuildVerdict.NotReported, report.CueMap.Verdict);

        // Fit: the runtime loaded the anaconda Loadout and the verdict says so.
        Assert.Equal(JournalFitVerdictKind.Ok, report.Fit.Kind);
        Assert.Equal("anaconda", report.Fit.Ship);
        Assert.Equal(3, report.Fit.Hardpoints);

        // Tap state: W4's state machine has not reported anything yet, so the state is NOT
        // reported — but the observed tap log age is (evidence, not a guessed state).
        Assert.Equal(TapStates.NotReported, report.Tap.Tag);
        Assert.False(report.Tap.IsReported);
        Assert.NotNull(report.Tap.TapAge);
        Assert.Contains("tap log", report.Tap.Evidence);
    }

    [Fact]
    public void Missing_Journal_Directory_Reports_No_Journal_Directory_Verdict()
    {
        var sandbox = TestRepo.Sandbox("diag-nojournal", tapName: "tap.log");
        using var runtime = StartRuntime(Options(sandbox));

        var report = runtime.Diagnostics();
        Assert.Equal(JournalFitVerdictKind.NoJournalDirectory, report.Fit.Kind);
        Assert.False(report.Fit.IsHealthy);
        Assert.Contains("journal", report.Fit.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Journal_Without_A_Loadout_Reports_No_Loadout_Verdict()
    {
        var sandbox = TestRepo.Sandbox("diag-noloadout", tapName: "tap.log");
        Directory.CreateDirectory(Path.Combine(sandbox, "journal"));
        File.WriteAllText(Path.Combine(sandbox, "journal", "Journal.2026-12-19T120000.01.log"),
            "{\"timestamp\":\"2026-12-19T12:00:00Z\",\"event\":\"FSDJump\"}\n");

        using var runtime = StartRuntime(Options(sandbox));
        Assert.Equal(JournalFitVerdictKind.NoLoadout, runtime.Diagnostics().Fit.Kind);
    }

    [Fact]
    public void Inert_Runtime_Reports_Not_Evaluated_Not_No_Fit()
    {
        var sandbox = TestRepo.Sandbox("diag-inert",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log");

        using var runtime = StartRuntime(Options(sandbox, cueMapName: "no-such-map.json"));
        Assert.True(runtime.Inert);

        var report = runtime.Diagnostics();
        Assert.False(report.RuntimeReported);
        Assert.Equal(JournalFitVerdictKind.NotReported, report.Fit.Kind);
        Assert.Contains("inert", report.Fit.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TapStates.NotReported, report.Tap.Tag);
    }

    [Fact]
    public void Live_Game_Build_Comes_From_The_Journal_Fileheader_And_Can_Match_The_Map()
    {
        const string cueMap = """
        {
          "game_version": "4.5.0.1",
          "source": "derived",
          "captured_at": "2026-12-19T00:00:00Z",
          "cues": [
            { "event_id": 101, "family": "pulse", "size": "medium", "voice": "weapon_pulse_medium", "kind": "post", "magnitude": 0.5, "evidence": "test" }
          ],
          "ignored": []
        }
        """;
        var sandbox = TestRepo.Sandbox("diag-build", cueMap: cueMap, tapName: "tap.log");
        var journalDir = Path.Combine(sandbox, "journal");
        Directory.CreateDirectory(journalDir);
        File.WriteAllText(Path.Combine(journalDir, "Journal.2026-12-19T120000.01.log"),
            "{\"timestamp\":\"2026-12-19T12:00:00Z\",\"event\":\"Fileheader\",\"gameversion\":\"4.5.0.1\",\"build\":\"r1\"}\n");

        using var runtime = StartRuntime(Options(sandbox));
        var report = runtime.Diagnostics();

        Assert.Equal("4.5.0.1", report.CueMap.GameBuild);
        Assert.Equal("4.5.0.1", report.CueMap.CueMapVersion);
        Assert.Equal(CueMapBuildVerdict.Match, report.CueMap.Verdict);
    }

    [Fact]
    public void Drifted_Game_Build_Is_Flagged_As_A_Mismatch()
    {
        const string cueMap = """
        {
          "game_version": "4.4.1.0",
          "source": "derived",
          "captured_at": "2026-12-19T00:00:00Z",
          "cues": [
            { "event_id": 101, "family": "pulse", "size": "medium", "voice": "weapon_pulse_medium", "kind": "post", "magnitude": 0.5, "evidence": "test" }
          ],
          "ignored": []
        }
        """;
        var sandbox = TestRepo.Sandbox("diag-drift", cueMap: cueMap, tapName: "tap.log");
        var journalDir = Path.Combine(sandbox, "journal");
        Directory.CreateDirectory(journalDir);
        File.WriteAllText(Path.Combine(journalDir, "Journal.2026-12-19T120000.01.log"),
            "{\"timestamp\":\"2026-12-19T12:00:00Z\",\"event\":\"Fileheader\",\"gameversion\":\"4.5.0.1\",\"build\":\"r1\"}\n");

        using var runtime = StartRuntime(Options(sandbox));
        Assert.True(runtime.Diagnostics().CueMap.IsMismatch);
    }

    [Fact]
    public void Report_Is_Stable_And_Never_Throws_After_Stop()
    {
        var sandbox = TestRepo.Sandbox("diag-stopped",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log");
        var runtime = StartRuntime(Options(sandbox));
        runtime.Stop();

        var report = runtime.Diagnostics();
        Assert.NotNull(report);
        Assert.NotNull(report.Tap);
    }
}
