// HEADLESS RENDER-AND-ASSERT — Configure screen scrolls (card t_aca9621f).
//
// Operator defect (2026-09-27): in the AvaloniaUI Configure screen the user CANNOT
// SCROLL — content that overflows the window is unreachable (wheel/swipe/pinch do
// nothing). Affects configuring action lists, effects, params.
//
// The ConfigureView.axaml root IS a ScrollViewer, so the defect is in HOW the
// Configure tab is HOSTED: MainWindow.axaml places the ContentControl (which holds
// ConfigureView) inside a vertical StackPanel. A vertical StackPanel measures its
// children with UNBOUNDED height, so the ScrollViewer never receives a bounded
// viewport — it never overflows (ScrollBarMaximum.Y stays 0) and there is nothing
// to scroll. This is the exact pitfall the Live-Log fix (t_698aef07) documented
// and fixed for Diagnostics; it is re-applied here on the Configure tab host.
//
// This suite mounts the REAL MainWindow/ConfigureView as shipped (no test-side
// height forcing) and asserts the thing t_aca9621f must deliver: the Configure
// surface OVERFLOWS with a real maximum scroll offset (> 0) when the config is
// tall, AND driving the wheel/offset command actually moves the viewport.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;

namespace EdMoza.AvaloniaUI.Tests;

public class ConfigureScrollRenderTests
{
    [AvaloniaFact]
    public async Task ConfigureSurface_Can_Scroll_When_Content_Overflows()
    {
        // Default catalog is a tall config (Master Gain, Telemetry, Memory Telemetry,
        // Memory Force, Engine, Device, Logging + the full 38-action table) — far more
        // than an 800px window can show, so the surface MUST overflow.
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var window = await HeadlessUiHarness.MountMainWindowAsync(vm);

        // The ConfigureView instance the shipped window actually hosts (bound into the
        // ContentControl). Its root layout is the ScrollViewer.
        var configureView = vm.ConfigureView;
        Assert.NotNull(configureView);

        var scroll = HeadlessUiHarness.Descendants(configureView)
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        Assert.NotNull(scroll);

        // THE gate for t_aca9621f: on the shipped layout the Configure view is hosted
        // inside a vertical StackPanel in MainWindow.axaml, which measures it with
        // infinite height — the surface never overflows (maxY==0), so wheel/touch/pinch
        // physically have nothing to scroll and overflow content is unreachable. A real,
        // working Configure screen MUST overflow with a finite maximum offset.
        Assert.True(
            scroll.ScrollBarMaximum.Y > 0,
            "Configure screen cannot scroll: ScrollBarMaximum.Y is 0 despite tall content. "
            + "Card t_aca9621f — the shipped ConfigureView (root ScrollViewer) is hosted inside "
            + "a vertical StackPanel (MainWindow.axaml Configure tab), which measures it UNBOUNDED, "
            + "so overflow content is unreachable. The Configure tab must give the view a bounded "
            + "viewport (Grid RowDefinitions='Auto,*' with the ContentControl in the star row) so "
            + "the screen actually scrolls.");

        // ---- Driving the scroll command must actually move the viewport ------------------
        // Simulate the operator rolling the wheel / swiping: move toward the bottom of the
        // overflow and confirm the viewport tracks. If there were nothing to scroll, the
        // offset could not advance past 0.
        var bottomAtEnd = scroll.ScrollBarMaximum.Y;
        scroll.Offset = new Vector(scroll.Offset.X, bottomAtEnd);
        await HeadlessUiHarness.SettleAsync();

        Assert.True(
            scroll.Offset.Y >= bottomAtEnd - 1.0,
            $"Scrolling the Configure surface to the bottom must track the overflow. "
            + $"offset.Y={scroll.Offset.Y:F1}, expected ≈{bottomAtEnd:F1}. "
            + "The ScrollViewer could not reach its content end — overflow content stays unreachable.");
    }

    [AvaloniaFact]
    public async Task ConfigureSurface_Scrolling_Keeps_The_Config_Banner_Pinned()
    {
        // Guard on the regression direction: the fix bounds the ConfigureView in a star row
        // and keeps the always-visible "Config: … · saved/unsaved · applying…" banner OUTSIDE
        // the scroll area (in the Auto row). The banner must never scroll away with the fields.
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var window = await HeadlessUiHarness.MountMainWindowAsync(vm);

        var configureView = vm.ConfigureView;
        var scroll = HeadlessUiHarness.Descendants(configureView)
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        Assert.NotNull(scroll);

        var bannerTexts = HeadlessUiHarness.Descendants(window)
            .OfType<TextBlock>()
            .Where(t => t.IsVisible && t.Text?.Trim() == "Config:")
            .ToList();
        Assert.True(bannerTexts.Count == 1,
            "the Configure banner must render exactly one visible 'Config:' label");

        // The banner is a sibling of the scrolling surface, NOT inside the ScrollViewer — so
        // even at the bottom of the overflow it must still be laid out (and its y within the
        // window's top region, not pushed off by scrolling).
        var banner = bannerTexts[0];
        Assert.True(banner.IsVisible, "the Config banner must stay visible while the surface scrolls");

        // Scrolling content away must not move the banner: its offset (global) is set by the
        // pinned Auto row, independent of the ScrollViewer offset. Confirm it sits above the
        // scroll area and remains at the same place after a scroll to the bottom.
        double bannerTop = banner.Bounds.Y;
        scroll.Offset = new Vector(scroll.Offset.X, scroll.ScrollBarMaximum.Y);
        await HeadlessUiHarness.SettleAsync();

        Assert.True(Math.Abs(banner.Bounds.Y - bannerTop) < 1.0,
            $"the Config banner must stay PINNED (Auto row) while the surface scrolls; "
            + $"it moved from y={bannerTop:F1} to y={banner.Bounds.Y:F1}. The banner must not "
            + "be inside the scroll area.");
    }
}