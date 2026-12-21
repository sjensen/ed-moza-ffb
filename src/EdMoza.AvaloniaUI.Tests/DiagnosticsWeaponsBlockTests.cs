// t_43f966d9: the Diagnostics WEAPONS block at the view-model seam.
//
// DiagnosticsViewModel.UpdateFrom(HarnessSnapshot, weapons) is the single seam. These tests pin:
// every readout renders, the failing tap states are visually distinct from a healthy one, and NONE
// of them can show a state the runtime did not report.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.AvaloniaUI.Tests;

public class DiagnosticsWeaponsBlockTests
{
    private static HarnessSnapshot Snap()
        => new HarnessSnapshot(
            Running: true,
            Mode: "live",
            TelemetryDir: null,
            TotalCauses: 0,
            TotalSignals: 0,
            DroppedNoEffect: 0,
            Latency: new LatencySummary(0, null, null, null, null, null),
            LiveLatencyMs: 0.0,
            Log: new List<LogRecord>());

    private static WeaponsDiagnosticsReport Report(
        string? reportedState,
        string? cueMapVersion = "4.5.0.1",
        string? gameBuild = "4.5.0.1",
        JournalFitVerdict? fit = null,
        DateTime? tapWriteUtc = null)
        => new WeaponsDiagnosticsReport(
            RuntimeReported: true,
            RuntimeNote: "weapons runtime running",
            Tap: TapStateReadout.Read(new TapStateFacts(
                ReportedState: reportedState, TapLogPresent: true, TapLogLastWriteUtc: tapWriteUtc)),
            CueMap: CueMapBuildCheck.Compare(cueMapVersion, gameBuild),
            Fit: fit ?? JournalFitVerdict.NotReported("no fit evaluated"));

    // ---- the block renders all three readouts ---------------------------------------------

    [Fact]
    public void Tap_CueMap_And_Fit_All_Render()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), Report(TapStates.Running));

        Assert.Equal("Running", vm.TapStateText);
        Assert.True(vm.TapStateHealthy);
        Assert.Equal("4.5.0.1", vm.CueMapVersionText);
        Assert.Equal("4.5.0.1", vm.GameBuildText);
        Assert.Contains("match", vm.CueMapVerdictText, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.CueMapMismatch);
        Assert.Contains("not reported", vm.JournalFitVerdictText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_Readout_Has_A_Label_Wired_Into_The_View_Model()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), Report(TapStates.Running));

        Assert.False(string.IsNullOrWhiteSpace(vm.WeaponsRuntimeNote));
        Assert.False(string.IsNullOrWhiteSpace(vm.TapStateText));
        Assert.False(string.IsNullOrWhiteSpace(vm.TapStateBadge));
        Assert.False(string.IsNullOrWhiteSpace(vm.TapStateDetail));
        Assert.False(string.IsNullOrWhiteSpace(vm.TapStateAction));
        Assert.False(string.IsNullOrWhiteSpace(vm.TapStateAgeText));
        Assert.False(string.IsNullOrWhiteSpace(vm.TapStateHeartbeatText));
        Assert.False(string.IsNullOrWhiteSpace(vm.CueMapVersionText));
        Assert.False(string.IsNullOrWhiteSpace(vm.GameBuildText));
        Assert.False(string.IsNullOrWhiteSpace(vm.CueMapVerdictText));
        Assert.False(string.IsNullOrWhiteSpace(vm.JournalFitVerdictText));
        Assert.False(string.IsNullOrWhiteSpace(vm.JournalFitDetail));
    }

    // ---- distinctness of the failing tap states -------------------------------------------

    [Theory]
    [InlineData(TapStates.Bypassed)]
    [InlineData(TapStates.AccessDenied)]
    [InlineData(TapStates.ProtocolMismatch)]
    public void Bypassed_AccessDenied_And_ProtocolMismatch_Are_Distinct_From_A_Healthy_Tap(string tag)
    {
        var healthy = new DiagnosticsViewModel();
        healthy.UpdateFrom(Snap(), Report(TapStates.Running));

        var bad = new DiagnosticsViewModel();
        bad.UpdateFrom(Snap(), Report(tag));

        Assert.Equal(tag, bad.TapStateText);
        Assert.False(bad.TapStateHealthy);
        Assert.True(bad.TapStateError);
        Assert.False(bad.TapStateUnknown);

        // Visually distinct: a different badge, severity classes, detail and action.
        Assert.NotEqual(healthy.TapStateBadge, bad.TapStateBadge);
        Assert.NotEqual(healthy.TapStateDetail, bad.TapStateDetail);
        Assert.NotEqual(healthy.TapStateAction, bad.TapStateAction);
        Assert.True(healthy.TapStateHealthy && !healthy.TapStateError);
    }

    [Fact]
    public void An_Unreported_Tap_State_Renders_As_Unknown_Not_As_A_Healthy_Default()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), Report(reportedState: null, tapWriteUtc: DateTime.UtcNow));

        Assert.Equal(TapStates.NotReported, vm.TapStateText);
        Assert.True(vm.TapStateUnknown);
        Assert.False(vm.TapStateHealthy);
        Assert.False(vm.TapStateError);
        Assert.Contains("not reported", vm.TapStateDetail, StringComparison.OrdinalIgnoreCase);
        // the observed tap age is still shown
        Assert.Contains("s ago", vm.TapStateAgeText);
        Assert.Equal("not reported", vm.TapStateHeartbeatText);
    }

    // ---- cue map vs game build -------------------------------------------------------------

    [Fact]
    public void A_Cue_Map_Mismatch_Is_Flagged()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), Report(TapStates.Running, cueMapVersion: "4.4.1.0", gameBuild: "4.5.0.1"));

        Assert.True(vm.CueMapMismatch);
        Assert.Contains("mismatch", vm.CueMapVerdictText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_Unreported_Game_Build_Is_Shown_As_Not_Reported()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), Report(TapStates.Running, gameBuild: null));

        Assert.Equal("not reported", vm.GameBuildText);
        Assert.False(vm.CueMapMismatch);
        Assert.Contains("not reported", vm.CueMapVerdictText, StringComparison.OrdinalIgnoreCase);
    }

    // ---- fit verdict -----------------------------------------------------------------------

    [Fact]
    public void The_Fit_Verdict_Is_Surfaced_Not_Recomputed()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), Report(TapStates.Running,
            fit: JournalFitVerdict.NoLoadout("no Loadout event under '/j' - cue map trusted as-is")));

        Assert.Contains("no fit", vm.JournalFitVerdictText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cue map trusted as-is", vm.JournalFitDetail);
        Assert.False(vm.JournalFitHealthy);
    }

    // ---- the report itself can be absent ---------------------------------------------------

    [Fact]
    public void Without_A_Weapons_Report_Every_Readout_Says_Not_Reported()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), weapons: null);

        Assert.Equal(TapStates.NotReported, vm.TapStateText);
        Assert.True(vm.TapStateUnknown);
        Assert.Equal("not reported", vm.CueMapVersionText);
        Assert.Equal("not reported", vm.GameBuildText);
        Assert.Contains("not reported", vm.JournalFitVerdictText, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.CueMapMismatch);
        Assert.False(vm.TapStateHealthy);
    }

    [Fact]
    public void Reset_Returns_The_Block_To_Not_Reported()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), Report(TapStates.AccessDenied));
        Assert.Equal(TapStates.AccessDenied, vm.TapStateText);

        vm.Reset();

        Assert.Equal(TapStates.NotReported, vm.TapStateText);
        Assert.Equal("not reported", vm.CueMapVersionText);
        Assert.True(vm.TapStateUnknown);
    }
}
