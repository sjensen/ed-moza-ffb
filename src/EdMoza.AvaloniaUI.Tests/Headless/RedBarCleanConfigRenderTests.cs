// HEADLESS RENDER-AND-ASSERT — RED BAR on a clean config (card t_e374cd37 → fix t_3d0d36a7).
//
// The VM-contract suite could not see this bug: HasError is a bool with correct INPC, so
// a contract test passes while the RENDERED window still shows a red accent strip and/or
// a red error banner on a CLEAN config. Only mounting the real MainWindow and asserting
// the actual element tree can catch it. This is that render assertion:
//
//   On a clean config (no error message), NO element whose Background/BorderBrush is red
//   reports IsVisible == true, and no banner text node ("!") is visible.
//
// This is the runtime-verify gate for fix card t_3d0d36a7. It is intentionally strict.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;

namespace EdMoza.AvaloniaUI.Tests;

public class RedBarCleanConfigRenderTests
{
    [AvaloniaFact]
    public async Task CleanConfig_Renders_No_Visible_Red_Element()
    {
        // Clean config: a brand-new MainViewModel has an empty ErrorMessage ⇒ HasError false.
        var vm = new MainViewModel(new EdMoza.Harness.Host.HarnessHost());
        Assert.False(vm.HasError, "test precondition: a clean config must have no error");

        var window = await HeadlessUiHarness.MountMainWindowAsync(vm);

        // Every visible element that is painted red via Background or BorderBrush.
        var visibleRed = HeadlessUiHarness.Descendants(window)
            .Where(c => c.IsVisible)
            .Where(c => HeadlessUiHarness.IsRed(HeadlessUiHarness.BackgroundOf(c))
                     || HeadlessUiHarness.IsRed(HeadlessUiHarness.BorderBrushOf(c)))
            .Select(Describe)
            .ToList();

        Assert.True(
            visibleRed.Count == 0,
            "A clean config must render NO visible red element (no accent strip, no error banner). "
            + "Found visible red element(s): [" + string.Join(" | ", visibleRed) + "]");

        // No banner "!" text node is visible either.
        var visibleBang = HeadlessUiHarness.Descendants(window)
            .OfType<TextBlock>()
            .Any(t => t.IsVisible && t.Text?.Trim() == "!");
        Assert.False(visibleBang,
            "The error banner '!' indicator must not render on a clean config");
    }

    /// <summary>Complementary guard: when there IS an error, the red strip, the banner and
    /// the '!' indicator MUST be visible. Prevents the clean-config fix from over-gating
    /// into never surfacing real errors.</summary>
    [AvaloniaFact]
    public async Task ErrorConfig_Shows_Red_Strip_And_Bang()
    {
        var vm = new MainViewModel(new EdMoza.Harness.Host.HarnessHost());
        vm.ErrorMessage = "Something is wrong";   // public setter ⇒ HasError becomes true (POST-condition)
        Assert.True(vm.HasError, "test precondition: an explicit error must set HasError");

        var window = await HeadlessUiHarness.MountMainWindowAsync(vm);

        var visibleRed = HeadlessUiHarness.Descendants(window)
            .Where(c => c.IsVisible)
            .Where(c => HeadlessUiHarness.IsRed(HeadlessUiHarness.BackgroundOf(c))
                     || HeadlessUiHarness.IsRed(HeadlessUiHarness.BorderBrushOf(c)))
            .ToList();

        Assert.True(visibleRed.Count > 0,
            "With an error set, the red error surface (strip/banner) must be visible");

        var visibleBang = HeadlessUiHarness.Descendants(window)
            .OfType<TextBlock>()
            .Any(t => t.IsVisible && t.Text?.Trim() == "!");
        Assert.True(visibleBang,
            "With an error set, the '!' indicator must be visible");
    }

    private static string Describe(Control c)
    {
        var bg = HeadlessUiHarness.IsRed(HeadlessUiHarness.BackgroundOf(c)) ? "bg=red" : "bg?";
        var br = HeadlessUiHarness.IsRed(HeadlessUiHarness.BorderBrushOf(c)) ? "border=red" : "border?";
        return c.GetType().Name + "·" + (c.Name ?? "") + "·" + bg + "·" + br;
    }
}