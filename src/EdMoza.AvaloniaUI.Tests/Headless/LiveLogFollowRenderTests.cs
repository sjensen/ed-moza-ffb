// HEADLESS RENDER-AND-ASSERT — Live Log auto-follow (card t_e374cd37 → fix t_698aef07).
//
// FollowLiveLog + LogTailRevision are VM facts the old contract suite locks in, but the
// bug is in the RENDER path: the shipped DiagnosticsView hosts its log ScrollViewer
// ("LogScroll") inside a vertical StackPanel, which measures a ScrollViewer with UNBOUNDED
// height — so the pane never overflows (ScrollBarMaximum.Y == 0) and the follow/ScrollToEnd
// code has nothing to scroll. That is precisely why Scott still sees a Live Log that does
// not auto-tail: the view signals follow, but the pane physically cannot scroll.
//
// This suite mounts the REAL DiagnosticsView as shipped (no test-side height forcing) and
// asserts the two things t_698aef07 must deliver:
//   * the log pane OVERFLOWS with a real maximum scroll offset (> 0) when lines stream,
//   * with Follow ON, driving the tail path moves the offset to the BOTTOM (pinned),
//   * scrolling the user AWAY pauses the follow; returning to the bottom re-arms it.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;

namespace EdMoza.AvaloniaUI.Tests;

public class LiveLogFollowRenderTests
{
    private const int OverflowLines = 400; // far more lines than the log pane can show

    [AvaloniaFact]
    public async Task LiveLog_Moves_To_Bottom_And_Pauses_When_User_Scrolls_Away()
    {
        var vm = new MainViewModel(new EdMoza.Harness.Host.HarnessHost());
        Assert.True(vm.FollowLiveLog, "test precondition: Follow defaults ON");

        // Stream a big backlog so the ScrollViewer genuinely overflows.
        for (var i = 0; i < OverflowLines; i++)
            vm.EmitLogLine($"line {i} — evt: FSDJump — the journey");

        // Mount the REAL DiagnosticsView exactly as it renders (its stack-nested log pane
        // is NOT given a test-side height, so any unbounded-height defect stays visible).
        var diag = new DiagnosticsView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(diag);

        var scroll = HeadlessUiHarness.FindByName<ScrollViewer>(diag, "LogScroll");
        Assert.NotNull(scroll);

        // THE gate for t_698aef07: on the shipped layout the LogScroll lives inside a
        // vertical StackPanel, which measures it with infinite height — the pane never
        // overflows (maxY==0), so Follow/ScrollToEnd physically have nothing to scroll.
        // A real, working live-log pane MUST overflow with a finite maximum offset.
        Assert.True(
            scroll.ScrollBarMaximum.Y > 0,
            "The Live Log pane cannot scroll: ScrollBarMaximum.Y is 0 despite a large backlog. "
            + "Card t_698aef07 — the shipped stack-nested ScrollViewer is measured UNBOUNDED, "
            + "so new lines never overflow and Follow can never pin to them. The pane must be "
            + "given a bounded viewport (resizable lower row) so it actually auto-follows.");

        var bottomAtEnd = scroll.ScrollBarMaximum.Y; // invariant: bottom offset == max

        // ---- Follow ON → pins to the newest line ------------------------------------
        HeadlessUiHarness.DriveTail(diag);
        Assert.True(
            scroll.Offset.Y >= bottomAtEnd - 1.0,
            $"Live Log must AUTO-SCROLL to the bottom while Follow is ON. "
            + $"offset.Y={scroll.Offset.Y:F1}, expected ≈{bottomAtEnd:F1}. "
            + "New entries streamed in but the ScrollViewer did NOT move — it is not following.");

        // ---- User scrolls UP to read history → follow PAUSES --------------------------
        scroll.Offset = new Vector(scroll.Offset.X, 0); // simulate the user scrolling away
        await HeadlessUiHarness.SettleAsync();

        vm.EmitLogLine("streamed while user is away — must NOT yank them down");
        vm.EmitLogLine("streamed while user is away — must NOT yank them down");
        HeadlessUiHarness.DriveTail(diag);

        Assert.True(
            scroll.Offset.Y <= 1.0,
            $"Scrolling away must PAUSE the follow; streamed lines must not yank the view back "
            + $"down. offset.Y={scroll.Offset.Y:F1}, expected ≈0 (user is reading history). "
            + "The log moved back to the bottom against the user's position.");

        // ---- User returns to the bottom → follow re-arms ------------------------------
        scroll.Offset = new Vector(scroll.Offset.X, bottomAtEnd);
        await HeadlessUiHarness.SettleAsync();
        vm.EmitLogLine("streamed after returning to the bottom");
        HeadlessUiHarness.DriveTail(diag);

        Assert.True(
            scroll.Offset.Y >= bottomAtEnd - 1.0,
            $"Returning to the bottom must re-arm the follow. offset.Y={scroll.Offset.Y:F1}, "
            + $"expected ≈{bottomAtEnd:F1}");
    }
}