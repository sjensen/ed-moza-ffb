// HEADLESS RENDER-AND-ASSERT — Configured Actions list (card t_e374cd37 → fix t_4ad8c4cf),
// widened for readability (card t_35d33fc4).
//
// The VM-contract suite passes (EffectItems has N rows, each EffectItemViewModel has the
// right defaults) while the RENDERED table is crushed into a narrow column and rows show
// blank/placeholder cells. Only mounting the real ConfigureView and inspecting the
// realized row grid widths + control values can catch it.
//
// Width contract (t_4ad8c4cf → t_35d33fc4):
//   * the Configured Actions table renders WIDE — and each value column is READABLE at the
//     default 1200px window (operator, 2026-09-27: "still squeezed … cannot read all values").
//     The prior star-weighted 13 columns divided the ~1118px pane into 64-108px slices in
//     which the Type combo hid 'sawtoothDown' and the numeric spinners could not show their
//     value. Columns now have readable fixed widths; the header + rows share an identical
//     fixed ColumnDefinitions so they stay aligned as a table.
//   * because those readable widths total ~1357px (wider than the default window), the table
//     is wrapped with the header in a SHARED horizontal ScrollViewer so overflow is
//     REACHABLE by scrolling — no value truncated in place or stranded past the right edge
//     (mirrors the t_aca9621f scroll philosophy: overflow must be reachable, not clipped).
//   * EVERY action row is FULLY POPULATED — Type, Magnitude, Duration, Axis, Direction,
//     Attack/Fade — no null/empty/blank cell (unchanged from t_4ad8c4cf).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;

namespace EdMoza.AvaloniaUI.Tests;

public class ConfiguredActionsRenderTests
{
    [AvaloniaFact]
    public async Task ConfiguredActions_Columns_Wide_Readable_And_Reachable()
    {
        // The shipped default catalog — every row fully specified (real Type/Mag/Dur/Axis/
        // Dir/Attack/Fade), exactly what the user sees at startup.
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var effectItems = vm.ConfigureViewModel.EffectItems;
        Assert.True(effectItems.Count > 0, "test precondition: the default catalog has configured actions");

        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(vm);

        // Walk the realized row grids of the Configured-Actions table (each row is one Grid
        // with 8 parameter NumericUpDowns + an enable CheckBox), de-duplicated by reference.
        var rows = RowGrids(window);

        Assert.Equal(effectItems.Count, rows.Count);
        Assert.True(rows.Count > 0, "Configured Actions table must realize at least one row");

        // 1) WIDENED so every actionable value is READABLE at the default window size.
        //    The prior star-weighted columns crushed each value to 64-108px (unreadable —
        //    the operator's exact complaint for t_35d33fc4). A row must now span well past
        //    the old ~1118px cramped width (the readable fixed columns total ~1357px).
        foreach (var row in rows)
            Assert.True(
                row.Bounds.Width >= 1300,
                $"Action row rendered at {row.Bounds.Width:F0}px — the table is STILL SQUEEZED. "
                + "Card t_35d33fc4: widen the columns so each actionable value is readable "
                + "at the default window size, not a crushed narrow column.");

        // 2) Each value-holding control is WIDE ENOUGH to show its content (no horizontal
        //    truncation of the actionable values). Measured off one row — all rows share the
        //    identical fixed ColumnDefinitions, so they layout identically.
        var firstRow = rows[0];
        var cells = firstRow.Children.OfType<Control>().ToList();

        // col0 Action id — wide enough to read the longest shipped id ('EscapeInterdiction',
        // 18 chars) without truncation.
        Assert.True(
            cells[0].Bounds.Width >= 160,
            $"Action-id column is {cells[0].Bounds.Width:F0}px — too narrow to read the longest "
            + "shipped action id. It must be wide enough that ids are readable without truncation.");

        // col1 + col4 Type/Axis ComboBoxes — must STRETCH to fill their columns so the selected
        // value is readable ('sawtoothDown'/'sawtoothUp' are wide strings).
        var combos = cells.OfType<ComboBox>().ToList();
        foreach (var combo in combos)
            Assert.True(
                combo.Bounds.Width >= 90,
                $"A Type/Axis ComboBox cell renders at {combo.Bounds.Width:F0}px — too narrow to read "
                + "its value. The combo must stretch into its wide column so the selection is visible.");

        // Every numeric parameter — value plus its spin buttons readable (>= 90px each).
        foreach (var num in cells.OfType<NumericUpDown>())
            Assert.True(
                num.Bounds.Width >= 90,
                $"Numeric value column is {num.Bounds.Width:F0}px — too cramped to read its value "
                + "alongside its spin buttons.");

        // 3) The widened table is always REACHABLE: it is scoped by its own horizontal
        //    ScrollViewer (shared by header + rows), so content past the window's right edge
        //    is reachable by scrolling — never clipped or stranded. Mirrors the t_aca9621f
        //    requirement that overflow must be reachable, not unreachable.
        var hscroll = ActionsHorizontalScroll(firstRow);
        if (hscroll is null)
            Assert.Fail("the Configured Actions table must be scoped by a horizontal ScrollViewer so its "
                + "wider-than-window columns are reachable");
        Assert.True(
            hscroll.ScrollBarMaximum.X > 0,
            "the widened Configured Actions table must overflow its viewport horizontally "
            + "(ScrollBarMaximum.X > 0) — otherwise there is nothing to scroll and the far "
            + "columns would be clipped/unreadable past the window's right edge.");
        var maxX = hscroll.ScrollBarMaximum.X;
        hscroll.Offset = new Vector(maxX, hscroll.Offset.Y);
        await HeadlessUiHarness.SettleAsync();
        Assert.True(
            hscroll.Offset.X >= maxX - 1.0,
            $"scrolling the Configured Actions table to its right end must reach the last column "
            + $"(Remove). offset.X={hscroll.Offset.X:F1}, expected ≈{maxX:F1} — a value is stranded "
            + "past the right edge and unreachable.");

        // 4) FULLY POPULATED (unchanged from t_4ad8c4cf): every row shows its full parameter set.
        foreach (var row in rows)
            AssertRowFullyPopulated(row);
    }

    private static void AssertRowFullyPopulated(Grid row)
    {
        var controls = row.Children.OfType<Control>().ToList();

        // Type + Axis come from ComboBoxes, plus the V5 per-row Voice-assignment
        // ComboBox (t_a6c644c1) — 3 in all. A populated cell SHOWS a selection
        // (SelectedIndex ≥ 0). The shipped bindings leave this BLANK for every row
        // (SelectedIndex −1 / SelectedItem null) while the VM holds real values — that
        // is the "rows show blank/placeholder" defect (t_4ad8c4cf). The fix must make
        // each Type/Axis/Voice cell actually display its value.
        var combos = controls.OfType<ComboBox>().ToList();
        Assert.Equal(3, combos.Count);
        foreach (var combo in combos)
            Assert.True(
                combo.SelectedIndex >= 0,
                "A Type/Axis ComboBox cell is BLANK (SelectedIndex −1) — every row must show a "
                + "real selected value, never an empty/placeholder cell");

        // Magnitude, Duration, Direction, Attack/Fade are NumericUpDowns (8 per row).
        var numerics = controls.OfType<NumericUpDown>().ToList();
        Assert.Equal(8, numerics.Count);
        foreach (var num in numerics)
            Assert.True(num.Value.HasValue,
                "A numeric parameter cell is BLANK; every value cell must render a real "
                + "number, never a blank cell");

        // Enable toggle renders a concrete boolean state.
        var check = controls.OfType<CheckBox>().First();
        Assert.True(check.IsChecked.HasValue, "The enable cell must render a concrete on/off state");
    }

    /// <summary>Find the realized row grids of the Configured-Actions table. An action row is
    /// the one single Grid holding 8 parameter NumericUpDowns + 1 enable CheckBox (a signature
    /// unique to action rows — no other config grid matches), de-duplicated by reference.</summary>
    private static List<Grid> RowGrids(Window window)
    {
        var rows = new System.Collections.Generic.HashSet<Grid>();
        foreach (var g in HeadlessUiHarness.Descendants(window).OfType<Grid>())
        {
            var numerics = g.Children.OfType<NumericUpDown>().Count();
            var checks = g.Children.OfType<CheckBox>().Count();
            // Configured-Actions rows uniquely pair an id TextBox with the voice
            // cells; the Status-Flag-triggers rows (t_b3e5a391) have NO TextBox, so
            // requiring one keeps this selector scoped to the Actions table.
            if (numerics >= 7 && checks == 1 && g.Children.OfType<TextBox>().Count() == 1)
                rows.Add(g);
        }
        return rows.OrderBy(g => g.Bounds.Y).ToList();
    }

    /// <summary>The horizontal ScrollViewer that scopes the whole Configured-Actions table
    /// (the shared viewer wrapping the header + item rows). Found by walking up from a row
    /// grid to its nearest ScrollViewer ancestor — the row lives inside that viewer's content,
    /// so it is exactly the one that makes the widened table horizontally reachable.</summary>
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
}