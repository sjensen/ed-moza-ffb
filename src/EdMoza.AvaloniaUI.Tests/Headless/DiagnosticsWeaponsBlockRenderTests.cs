// t_43f966d9: HEADLESS RENDER test for the Diagnostics weapons block — the twelve-install-state
// readout must actually be realized in the real DiagnosticsView, and a failing tap state must be
// visually distinguishable from a healthy one at render (different badge text AND different
// style classes on the realized TextBlock).

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.AvaloniaUI.Tests;

public class DiagnosticsWeaponsBlockRenderTests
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

    private static WeaponsDiagnosticsReport Report(string reportedState)
        => new WeaponsDiagnosticsReport(
            RuntimeReported: true,
            RuntimeNote: "weapons runtime running",
            Tap: TapStateReadout.Read(new TapStateFacts(ReportedState: reportedState, TapLogPresent: true)),
            CueMap: CueMapBuildCheck.Compare("4.4.1.0", "4.5.0.1"),
            Fit: JournalFitVerdict.NoLoadout("no Loadout event - cue map trusted as-is"));

    private static async Task<DiagnosticsView> MountAsync(WeaponsDiagnosticsReport? weapons)
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), weapons);
        var view = new DiagnosticsView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 900, Content = view };
        await HeadlessUiHarness.ShowAndSettleAsync(window);
        return view;
    }

    [AvaloniaFact]
    public async Task Weapons_Block_Is_Realized_With_All_Three_Readouts()
    {
        var view = await MountAsync(Report(TapStates.Running));

        Assert.NotNull(HeadlessUiHarness.FindByName<Border>(view, "WeaponsDiagnosticsPanel"));

        var state = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsTapStateText");
        Assert.NotNull(state);
        Assert.Contains("Running", state!.Text);

        var badge = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsTapStateBadge");
        Assert.NotNull(badge);

        var cueMap = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsCueMapVersionText");
        Assert.NotNull(cueMap);
        Assert.Contains("4.4.1.0", cueMap!.Text);

        var build = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsGameBuildText");
        Assert.NotNull(build);
        Assert.Contains("4.5.0.1", build!.Text);

        var fit = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsJournalFitText");
        Assert.NotNull(fit);
        Assert.Contains("no fit", fit!.Text, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task A_Failing_Tap_State_Renders_Visually_Distinct_From_A_Healthy_One()
    {
        var healthyView = await MountAsync(Report(TapStates.Running));
        var healthyBadge = HeadlessUiHarness.FindByName<TextBlock>(healthyView, "WeaponsTapStateBadge");
        Assert.NotNull(healthyBadge);
        Assert.True(healthyBadge!.Classes.Contains("ok"), "healthy tap state must render with the ok class");

        var badView = await MountAsync(Report(TapStates.AccessDenied));
        var badBadge = HeadlessUiHarness.FindByName<TextBlock>(badView, "WeaponsTapStateBadge");
        Assert.NotNull(badBadge);
        Assert.True(badBadge!.Classes.Contains("err"), "AccessDenied must render with the err class");
        Assert.DoesNotContain("ok", badBadge.Classes);
        Assert.NotEqual(healthyBadge.Text, badBadge.Text);

        var badState = HeadlessUiHarness.FindByName<TextBlock>(badView, "WeaponsTapStateText");
        Assert.NotNull(badState);
        Assert.Contains("AccessDenied", badState!.Text);

        // The distinct hazard copy/action must be on screen too, not just the tag.
        var action = HeadlessUiHarness.FindByName<TextBlock>(badView, "WeaponsTapStateAction");
        Assert.NotNull(action);
        Assert.Contains("administrator", action!.Text, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task The_Block_Renders_Not_Reported_Rather_Than_A_Default_When_Nothing_Is_Reported()
    {
        var view = await MountAsync(weapons: null);

        var state = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsTapStateText");
        Assert.NotNull(state);
        Assert.Contains("NotReported", state!.Text);

        var badge = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsTapStateBadge");
        Assert.NotNull(badge);
        Assert.True(badge!.Classes.Contains("unknown"), "an unreported state must render with the unknown class");

        var cueMap = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsCueMapVersionText");
        Assert.NotNull(cueMap);
        Assert.Contains("not reported", cueMap!.Text, StringComparison.OrdinalIgnoreCase);
    }
}
