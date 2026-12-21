// t_9f673a05 (rework of t_43f966d9): PRODUCTION-WIRING render test for the Diagnostics weapons block.
//
// The shipped app hosts the view as `new DiagnosticsView { DataContext = this }` (MainViewModel), NOT
// with a DiagnosticsViewModel — so a render test that sets `DataContext = new DiagnosticsViewModel()`
// proves a wiring the app never uses. This suite mounts the REAL MainWindow with a REAL MainViewModel,
// selects the Diagnostics tab (index 2), pushes a report through the view model the app actually owns
// (DiagnosticsViewModel.ApplyWeapons) and asserts the REALIZED text/classes on the realized controls.
//
// Regression this locks down (QA t_cd15fe72, CRITICAL 1): the block rendered blank in the shipped app
// because every new bound property existed only on DiagnosticsViewModel and MainViewModel forwarded
// none of them.

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.AvaloniaUI.Tests;

public class WeaponsBlockProductionWiringRenderTests
{
    private const int DiagnosticsTabIndex = 2;   // 0=Configure, 1=Voices & FFB, 2=Diagnostics, 3=Weapons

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
            Fit: JournalFitVerdict.NoLoadout("no Loadout event under the journal dir - cue map trusted as-is"));

    /// <summary>Mount the SHIPPED window (real MainWindow + real MainViewModel), select the
    /// Diagnostics tab so Avalonia realizes it, and hand back the window plus its view model.</summary>
    private static async Task<(MainWindow Window, MainViewModel Vm)> MountDiagnosticsTabAsync()
    {
        var vm = new MainViewModel(new HarnessHost());
        vm.DiagnosticsViewModel.UpdateFrom(Snap(), weapons: null);   // engine half, no weapons report
        var window = await HeadlessUiHarness.MountMainWindowAsync(vm);

        var tabs = HeadlessUiHarness.Descendants(window).OfType<TabControl>().First();
        tabs.SelectedIndex = DiagnosticsTabIndex;
        await HeadlessUiHarness.SettleAsync();
        return (window, vm);
    }

    private static TControl Find<TControl>(Control root, string name) where TControl : Control
    {
        var found = HeadlessUiHarness.FindByName<TControl>(root, name);
        Assert.NotNull(found);
        return found!;
    }

    [AvaloniaFact]
    public async Task The_Shipped_Window_Renders_A_Reported_Tap_Failure_Not_A_Blank_Block()
    {
        await HeadlessUiHarness.InIsolatedCwdAsync(async () =>
        {
            var (window, vm) = await MountDiagnosticsTabAsync();

            // The production DataContext is MainViewModel, and that is what the test mounts.
            Assert.IsType<MainViewModel>(window.DataContext);
            Assert.NotNull(HeadlessUiHarness.FindByName<Border>(window, "WeaponsDiagnosticsPanel"));

            // Push a failing report through the view model the app owns, then notify exactly as the
            // production refresh tick does.
            vm.DiagnosticsViewModel.ApplyWeapons(Report(TapStates.AccessDenied));
            vm.RaiseDiagnosticsChanged();
            await HeadlessUiHarness.SettleAsync();

            var state = Find<TextBlock>(window, "WeaponsTapStateText");
            Assert.False(string.IsNullOrWhiteSpace(state.Text), "the tap state tag must be realized, not blank");
            Assert.Contains("AccessDenied", state.Text!);

            var badge = Find<TextBlock>(window, "WeaponsTapStateBadge");
            Assert.False(string.IsNullOrWhiteSpace(badge.Text), "the badge must carry text, not render blank");
            Assert.Contains("err", badge.Classes);
            Assert.DoesNotContain("ok", badge.Classes);

            Assert.False(string.IsNullOrWhiteSpace(vm.WeaponsRuntimeNote));

            // The other two readouts must resolve through the SAME production DataContext.
            var cueMap = Find<TextBlock>(window, "WeaponsCueMapVersionText");
            Assert.Equal("4.4.1.0", cueMap.Text);
            var build = Find<TextBlock>(window, "WeaponsGameBuildText");
            Assert.Equal("4.5.0.1", build.Text);
            var cueVerdict = Find<TextBlock>(window, "WeaponsCueMapVerdictText");
            Assert.Contains("MISMATCH", cueVerdict.Text!);
            Assert.Contains("mismatch", cueVerdict.Classes);

            var fit = Find<TextBlock>(window, "WeaponsJournalFitText");
            Assert.False(string.IsNullOrWhiteSpace(fit.Text), "the fit verdict must be realized, not blank");
            Assert.Contains("no fit", fit.Text!, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("no Loadout", Find<TextBlock>(window, "WeaponsJournalFitDetail").Text!);
        });
    }

    [AvaloniaFact]
    public async Task The_Shipped_Window_Renders_An_Explicit_UNKNOWN_When_Nothing_Was_Reported()
    {
        await HeadlessUiHarness.InIsolatedCwdAsync(async () =>
        {
            var (window, _) = await MountDiagnosticsTabAsync();

            // No report reaches the block (fresh VM, no apply): the rendered values are the explicit
            // not-reported defaults — never an empty string, never a healthy-looking default.
            var state = Find<TextBlock>(window, "WeaponsTapStateText");
            Assert.Equal(TapStates.NotReported, state.Text);

            var badge = Find<TextBlock>(window, "WeaponsTapStateBadge");
            Assert.Equal("UNKNOWN", badge.Text);
            Assert.Contains("unknown", badge.Classes);
            Assert.DoesNotContain("err", badge.Classes);

            var cueMap = Find<TextBlock>(window, "WeaponsCueMapVersionText");
            Assert.Equal("not reported", cueMap.Text);

            var fit = Find<TextBlock>(window, "WeaponsJournalFitText");
            Assert.Equal("not reported", fit.Text);
        });
    }
}
