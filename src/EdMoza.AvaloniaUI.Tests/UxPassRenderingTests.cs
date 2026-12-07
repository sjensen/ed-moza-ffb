// UX pass (t_26013d57) — render-time layout verification + VM-state tests.
//
// This suite verifies the UX-pass layout obligations at RENDER time on the real
// headless platform (Avalonia.Headless mounts the actual ConfigureView/DiagnosticsView
// and inspects the realized element tree), not by string-scanning the .axaml source.
// The headless harness + [assembly: AvaloniaTestApplication] bootstrap were merged to
// develop by the harness card t_e374cd37; this UX card builds on that so its layout
// guarantees are proven the same way the FIX cards' are.
//
//   1. Header/data column ALIGNMENT is proven at render: the Configured Actions header
//      'Action' cell and every realized action-row's first cell share the same X and
//      width (identical fixed ColumnDefinitions = aligned by construction AND verified
//      empirically). No fixed-pixel MinWidth floor is imposed on the WINDOW (CHIEF
//      t_26013d57); instead the Configured Actions COLUMNS are widened for readability
//      (t_35d33fc4) and the table is scoped by its own horizontal ScrollViewer so the
//      widened, wider-than-window rows are REACHABLE by scrolling, never clipped.
//   2. Diagnostics surfaces the live latency + fired-signal total as first-class
//      view-model fields (EngineSignals/LatencyReadout) rendered in a prominent,
//      wrap-safe top strip (scope 2 prominence / no clip).
//   3. The Diagnostics live strip cannot clip/overflow the Border at a narrow window.
//
// The three FIX-must-work render behaviors are gated by their own harness suites
// (RedBarCleanConfig / ConfiguredActions / LiveLogFollow) — those are the dedicated
// FIX cards' gates, not this card's. This card's DONE does NOT assert them.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class UxPassRenderingTests
{
    // ---- Configured Actions header/data ALIGNMENT, proven at render (scope 1) ----

    [AvaloniaFact]
    public async Task Configured_Action_Header_Aligns_With_Every_Data_Row_At_Render()
    {
        // The default catalog (what a pilot sees at startup) — the real shipped set.
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var effectCount = vm.ConfigureViewModel.EffectItems.Count;
        Assert.True(effectCount > 0, "precondition: default catalog has configured actions");

        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(vm);

        var header = FindActionHeader(window);
        if (header is null)
            Assert.Fail("the Configured Actions header must be realized with its Action cell");

        var headerActionX = header.Bounds.X;
        var headerActionW = header.Bounds.Width;
        Assert.True(headerActionW > 0, "header Action column must have measurable width");

        // Every realized action row's first cell (the action Id TextBlock) must sit
        // exactly under the header Action cell: same X, same width.
        var rowCells = ActionRowFirstCells(window);
        Assert.True(rowCells.Count > 0, "at least one action row must be realized");
        Assert.Equal(Math.Min(effectCount, rowCells.Count), rowCells.Count);

        foreach (var cell in rowCells)
        {
            Assert.True(
                Math.Abs(cell.Bounds.X - headerActionX) <= 0.5,
                $"row first-cell X {cell.Bounds.X:F1} vs header {headerActionX:F1} — header/data are NOT aligned");
            Assert.True(
                Math.Abs(cell.Bounds.Width - headerActionW) <= 1.0,
                $"row first-cell width {cell.Bounds.Width:F1} vs header {headerActionW:F1} — header/data columns diverge");
        }
    }

    [AvaloniaFact]
    public async Task Configured_Action_Rows_Are_Readable_And_Reachable()
    {
        // t_26013d57 forbade a hard MinWidth floor on the WINDOW. t_35d33fc4 (operator:
        // "still squeezed … cannot read all values") widens the Configured Actions COLUMNS
        // so every actionable value is readable at the default window. Because the readable
        // width (~1357px) exceeds the 1200px window, the table is scoped by its own horizontal
        // ScrollViewer: the widened rows are REACHABLE by scrolling, never clipped past the
        // window's right edge (mirrors the t_aca9621f rule that overflow must be reachable).
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(vm);

        var rows = ActionRowGrids(window);
        Assert.True(rows.Count > 0, "at least one action row must be realized");

        // Widen: each row must be meaningfully wider than the old ~1118px cramped table.
        foreach (var row in rows)
        {
            Assert.True(
                row.Bounds.Width >= 1300,
                $"action row rendered at {row.Bounds.Width:F0}px — still squeezed. Card t_35d33fc4: "
                + "the columns must be wide enough to read every value at the default window.");
        }

        // Reachable: the table's own horizontal ScrollViewer must overflow (so the right-most
        // columns are reachable, not clipped) and scrolling must actually move the viewport.
        var hscroll = ActionsHorizontalScroll(rows[0]);
        if (hscroll is null)
            Assert.Fail("the Configured Actions table must be scoped by a horizontal ScrollViewer");
        Assert.True(hscroll.ScrollBarMaximum.X > 0,
            "widened Configured Actions table must overflow horizontally so every column is reachable");
        var maxX = hscroll.ScrollBarMaximum.X;
        hscroll.Offset = new Vector(maxX, hscroll.Offset.Y);
        await HeadlessUiHarness.SettleAsync();
        Assert.True(hscroll.Offset.X >= maxX - 1.0,
            "scrolling the Configured Actions table to its right end must reach the last column "
            + "(Remove) — no value may be stranded past the right edge.");
    }

    // ---- Diagnostics live strip: prominent (scope 2) + cannot clip/overflow ----

    [AvaloniaFact]
    public async Task Diagnostics_Live_Strip_Does_Not_Overflow_At_Narrow_Width()
    {
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        vm.RefreshDiagnostics();

        foreach (var width in new[] { 640.0, 1200.0 })
        {
            var window = new Window { Width = width, Height = 800, Content = new DiagnosticsView { DataContext = vm } };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            var strip = FindLiveStrip(window);
            if (strip is null)
                Assert.Fail("the Diagnostics live-data strip Border must be realized");

            foreach (var child in HeadlessUiHarness.Descendants(strip))
            {
                if (child.Bounds.Left < -0.5 || child.Bounds.Right > strip.Bounds.Right + 0.5)
                    Assert.Fail($"live-strip child overflows the strip Border at {width:F0}px: child right={child.Bounds.Right:F1} strip right={strip.Bounds.Right:F1}");
            }
        }
    }

    // ---- VM wiring for the headline live data (scope 2 information hierarchy) ----

    private static DiagnosticsViewModel DiagFrom(
        int totalSignals, LatencySummary lat, double liveMs, bool running = true)
    {
        var snap = new HarnessSnapshot(
            Running: running,
            Mode: running ? "live" : "idle",
            TelemetryDir: "x",
            TotalCauses: 4,
            TotalSignals: totalSignals,
            DroppedNoEffect: 1,
            Latency: lat,
            LiveLatencyMs: liveMs,
            Log: new List<LogRecord>());
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(snap);
        return vm;
    }

    [Fact]
    public void Live_Signal_Total_Is_Surfaced_As_A_First_Class_Field()
    {
        var vm = DiagFrom(totalSignals: 37,
            lat: new LatencySummary(150, 12.0, 13.5, 20.0, 41.0, 14.2), liveMs: 9.4);
        Assert.Equal(37, vm.EngineSignals);
    }

    [Fact]
    public void Latency_Readout_Is_Prominent_And_Human_Readable()
    {
        var vm = DiagFrom(totalSignals: 5,
            lat: new LatencySummary(150, 12.0, 13.5, 20.0, 41.0, 14.2), liveMs: 9.4);
        Assert.Contains("9.4 ms live", vm.LatencyReadout);
        Assert.Contains("max 41.0", vm.LatencyReadout);
        Assert.Contains("n=150", vm.LatencyReadout);
        Assert.Contains("p50 13.5", vm.LatencyReadout);
    }

    [Fact]
    public void No_Samples_Does_Not_Surface_NaN_Or_Zero_As_Live_Data()
    {
        var vm = DiagFrom(totalSignals: 0,
            lat: new LatencySummary(0, null, null, null, null, null), liveMs: 0.0, running: false);
        Assert.Contains("no latency samples", vm.LatencyReadout);
        Assert.DoesNotContain("NaN", vm.LatencyReadout);
        Assert.DoesNotContain("0.0 ms live", vm.LatencyReadout);
    }

    [Fact]
    public void MainViewModel_Routes_The_Headline_Live_Data()
    {
        var vm = new MainViewModel(new HarnessHost());
        vm.RefreshDiagnostics();
        Assert.Equal(0, vm.EngineSignals);
        Assert.Contains("latency", vm.LatencyReadout);
    }

    [Fact]
    public void Reset_Clears_The_Headline_Live_Data()
    {
        var vm = DiagFrom(totalSignals: 3,
            lat: new LatencySummary(1, 5.0, 5.0, 5.0, 5.0, 5.0), liveMs: 5.0);
        Assert.NotEqual(0, vm.EngineSignals);
        vm.Reset();
        Assert.Equal(0, vm.EngineSignals);
        Assert.Contains("no samples yet", vm.LatencyReadout);
    }

    // ---- Helpers (reuse the merged headless-harness surface helpers) ----

    /// <summary>The Configured Actions HEADER grid's 'Action' first cell — the realized
    /// TextBlock with text "Action" whose parent is a Grid with ≥2 column definitions
    /// (the header grid that labels the table). Its Grid.Column is guaranteed 0.</summary>
    private static TextBlock? FindActionHeader(Window window)
    {
        foreach (var t in HeadlessUiHarness.Descendants(window).OfType<TextBlock>())
        {
            if (t.Text == "Action" && t.Parent is Grid g && g.ColumnDefinitions is not null &&
                g.ColumnDefinitions.Count >= 2)
                return t;
        }
        return null;
    }

    /// <summary>Every realized action-row grid (signature: ≥7 NumericUpDowns + 1 enable
    /// CheckBox), de-duplicated by reference, in Y order — identical to the harness suite's
    /// row selector.</summary>
    private static List<Grid> ActionRowGrids(Window window)
    {
        var rows = new System.Collections.Generic.HashSet<Grid>();
        foreach (var g in HeadlessUiHarness.Descendants(window).OfType<Grid>())
        {
            var numerics = g.Children.OfType<NumericUpDown>().Count();
            var checks = g.Children.OfType<CheckBox>().Count();
            // Configured-Actions rows uniquely pair an id TextBox with the voice
            // cells; the Status-Flag-triggers rows (t_b3e5a391) have NO TextBox.
            if (numerics >= 7 && checks == 1 && g.Children.OfType<TextBox>().Count() == 1)
                rows.Add(g);
        }
        return rows.OrderBy(g => g.Bounds.Y).ToList();
    }

    /// <summary>The horizontal ScrollViewer scoping the whole Configured-Actions table
    /// (shared by the header row + item rows). Walk up from an action row grid to its nearest
    /// ScrollViewer ancestor — the row lives inside that viewer's content, so it is exactly
    /// the one that makes the widened table horizontally reachable.</summary>
    private static ScrollViewer? ActionsHorizontalScroll(Grid row)
    {
        Control? p = row;
        while (p is not null)
        {
            if (p is ScrollViewer sv)
                return sv;
            p = p.Parent as Control;
        }
        return null;
    }

    /// <summary>The first cell (Grid.Column 0) of each action row grid — the action Id cell:
    /// a read-only TextBlock by default, or an editable TextBox (TwoWay-bound 'Id') when
    /// in-table renaming is enabled. Either way it is the row grid's leading Control child,
    /// so we take that control and measure it (both are Controls with Bounds).</summary>
    private static List<Control> ActionRowFirstCells(Window window)
    {
        var cells = new List<Control>();
        foreach (var row in ActionRowGrids(window))
        {
            var first = row.Children.OfType<Control>().FirstOrDefault();
            if (first is not null)
                cells.Add(first);
        }
        return cells;
    }

    /// <summary>The Diagnostics live-data strip Border (the light-blue box holding the three
    /// headline stats), found by locating the 'SIGNALS FIRED' label and walking up to its
    /// ancestor Border. Layout: Border > Grid > StackPanel > [label, value]; the label's
    /// 3rd ancestor is the strip's own Border.</summary>
    private static Border? FindLiveStrip(Window window)
    {
        foreach (var t in HeadlessUiHarness.Descendants(window).OfType<TextBlock>())
        {
            if (t.Text == "SIGNALS FIRED")
            {
                var b = t.Parent?.Parent?.Parent as Border;
                return b;
            }
        }
        return null;
    }
}