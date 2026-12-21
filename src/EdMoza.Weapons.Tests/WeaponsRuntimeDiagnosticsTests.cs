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

        // Tap state: read from the LIVE ring header. This fixture has a tap log but NO tap.bin, so
        // the honest state is "not installed here" — reported (not guessed), with the observed tap
        // log age still shown as evidence.
        Assert.Equal(TapStates.NotInstalled, report.Tap.Tag);
        Assert.True(report.Tap.IsReported);
        Assert.NotNull(report.Tap.TapAge);
        Assert.Contains("tap log", report.Tap.Evidence);
    }

    // ---- t_9f673a05: the tap state is READ FROM THE LIVE RING (tap.bin), not inferred ------------
    // QA t_cd15fe72 (CRITICAL 2) failed the previous card because the state was hardcoded null and
    // only the tap log's mtime was consulted: NotInstalled / InstalledNotLoaded / Running were
    // unreachable and "installed but not loaded" was indistinguishable from "running".

    [Fact]
    public void Tap_State_Is_NotInstalled_When_No_Ring_File_Exists()
    {
        var sandbox = TestRepo.Sandbox("diag-tap-absent", tapName: "tap.log");
        using var runtime = StartRuntime(Options(sandbox));

        var tap = runtime.Diagnostics().Tap;

        Assert.Equal(TapStates.NotInstalled, tap.Tag);
        Assert.True(tap.IsReported);
        Assert.Contains("tap.bin", tap.Evidence);
        Assert.Contains("absent", tap.Evidence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Tap_State_Is_InstalledNotLoaded_When_The_Ring_Has_Never_Had_A_Heartbeat()
    {
        var sandbox = TestRepo.Sandbox("diag-tap-nobeat", tapName: "tap.log");
        TestRepo.WriteTapRing(Path.Combine(sandbox, "tap.bin"), heartbeatUtc: null);
        using var runtime = StartRuntime(Options(sandbox));

        var tap = runtime.Diagnostics().Tap;

        Assert.Equal(TapStates.InstalledNotLoaded, tap.Tag);
        Assert.True(tap.IsReported);
        Assert.Null(tap.HeartbeatAge);                     // no heartbeat was ever published
        Assert.Equal("not reported", tap.HeartbeatText);
        Assert.Contains("never", tap.Evidence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Tap_State_Is_Running_When_The_Ring_Heartbeat_Is_Fresh()
    {
        var sandbox = TestRepo.Sandbox("diag-tap-running", tapName: "tap.log");
        TestRepo.WriteTapRing(Path.Combine(sandbox, "tap.bin"), heartbeatUtc: DateTime.UtcNow);
        using var runtime = StartRuntime(Options(sandbox));

        var tap = runtime.Diagnostics().Tap;

        Assert.Equal(TapStates.Running, tap.Tag);
        Assert.True(tap.IsReported);
        Assert.True(tap.IsHealthy);
        Assert.Equal(DiagnosticsSeverity.Ok, tap.Severity);
        Assert.NotNull(tap.HeartbeatAge);
        Assert.True(tap.HeartbeatAge!.Value < TimeSpan.FromSeconds(2),
            $"a fresh heartbeat must read under 2 s, got {tap.HeartbeatAge}");
    }

    [Fact]
    public void Tap_State_Is_Stale_When_The_Heartbeat_Is_Older_Than_Two_Seconds()
    {
        var sandbox = TestRepo.Sandbox("diag-tap-stale", tapName: "tap.log");
        TestRepo.WriteTapRing(Path.Combine(sandbox, "tap.bin"), heartbeatUtc: DateTime.UtcNow.AddSeconds(-30));
        using var runtime = StartRuntime(Options(sandbox));

        var tap = runtime.Diagnostics().Tap;

        Assert.Equal(TapStates.Stale, tap.Tag);
        Assert.True(tap.IsReported);
        Assert.False(tap.IsHealthy);
        Assert.Equal(DiagnosticsSeverity.Warn, tap.Severity);
        Assert.True(tap.HeartbeatAge!.Value >= TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Tap_State_Is_ProtocolMismatch_For_A_Ring_Written_By_Another_Build()
    {
        var sandbox = TestRepo.Sandbox("diag-tap-version", tapName: "tap.log");
        TestRepo.WriteTapRing(Path.Combine(sandbox, "tap.bin"), heartbeatUtc: DateTime.UtcNow,
            version: TestRepo.TapRingVersion + 1);
        using var runtime = StartRuntime(Options(sandbox));

        var tap = runtime.Diagnostics().Tap;

        Assert.Equal(TapStates.ProtocolMismatch, tap.Tag);
        Assert.True(tap.IsReported);
        Assert.False(tap.IsHealthy);
        Assert.Contains("version", tap.Evidence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Tap_State_Is_ProtocolMismatch_When_The_Ring_Magic_Is_Foreign()
    {
        var sandbox = TestRepo.Sandbox("diag-tap-magic", tapName: "tap.log");
        TestRepo.WriteTapRing(Path.Combine(sandbox, "tap.bin"), heartbeatUtc: DateTime.UtcNow,
            magic: 0xDEADBEEFu);
        using var runtime = StartRuntime(Options(sandbox));

        Assert.Equal(TapStates.ProtocolMismatch, runtime.Diagnostics().Tap.Tag);
    }

    [Fact]
    public void A_Short_Ring_Header_Stays_NotReported_With_The_Reason_In_The_Evidence()
    {
        var sandbox = TestRepo.Sandbox("diag-tap-short", tapName: "tap.log");
        TestRepo.WriteTapRing(Path.Combine(sandbox, "tap.bin"), heartbeatUtc: DateTime.UtcNow,
            truncateTo: 32);
        using var runtime = StartRuntime(Options(sandbox));

        var tap = runtime.Diagnostics().Tap;

        // Never guessed into a state: an unreadable header is not-reported, and the reason is shown.
        Assert.Equal(TapStates.NotReported, tap.Tag);
        Assert.False(tap.IsReported);
        Assert.Contains("short", tap.Evidence, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("32", tap.Evidence);
    }

    [Fact]
    public void A_Garbage_Ring_Heartbeat_Is_Reported_Not_Thrown()
    {
        var sandbox = TestRepo.Sandbox("diag-tap-garbage", tapName: "tap.log");
        var ring = Path.Combine(sandbox, "tap.bin");
        TestRepo.WriteTapRing(ring, heartbeatUtc: DateTime.UtcNow);
        var buf = File.ReadAllBytes(ring);
        BitConverter.GetBytes(ulong.MaxValue).CopyTo(buf, TapRingProbe.HeartbeatOffset);
        File.WriteAllBytes(ring, buf);
        using var runtime = StartRuntime(Options(sandbox));

        var tap = runtime.Diagnostics().Tap;   // must not throw

        Assert.Equal(TapStates.NotReported, tap.Tag);
        Assert.False(tap.IsReported);
        Assert.Contains("not a valid timestamp", tap.Evidence);
    }

    [Fact]
    public void An_Empty_Ring_File_Reads_As_Installed_Not_Loaded()
    {
        var sandbox = TestRepo.Sandbox("diag-tap-empty", tapName: "tap.log");
        File.WriteAllBytes(Path.Combine(sandbox, "tap.bin"), Array.Empty<byte>());
        using var runtime = StartRuntime(Options(sandbox));

        var tap = runtime.Diagnostics().Tap;

        // The tap opened its ring file (installed) but never published a header (never loaded).
        Assert.Equal(TapStates.InstalledNotLoaded, tap.Tag);
        Assert.True(tap.IsReported);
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
        // t_9f673a05: the tap state is read from the ring, not from the cue map — no ring here.
        Assert.Equal(TapStates.NotInstalled, report.Tap.Tag);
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
