// HEADLESS RENDER-AND-ASSERT — card t_ffc806ae reopen.
//
// Two adjacent defects in the Configure view:
//  [A] the expanded numeric parameter columns are STILL too tight for a NumericUpDown
//      + spin buttons at the default 1200px window (operator: "Mag cannot show one digit,
//      DirX/DirY/AtkLvl/FadeLvl one digit each").
//  [B] "Add Effect" must open a FULL parameter dialog INCLUDING the Action, validate
//      (mandatory + unique + ranges), and only commit on OK (Cancel adds nothing).
//
// Only mounting the REAL ConfigureView and the REAL EffectDialog and inspecting the
// realized tree can verify either — VM contract tests cannot see rendering.
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using System;
using System.Collections.Generic;
using System.Linq;

namespace EdMoza.AvaloniaUI.Tests;

public class ConfiguredActionsWidenDialogRenderTests
{
    /// <summary>All Grids that carry the action row signature: >=7 NumericUpDown + 1
    /// CheckBox, ordered top-to-bottom (the realized data rows of the table).</summary>
    private static List<Grid> RowGrids(Window window)
    {
        var rows = new HashSet<Grid>();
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

    /// <summary>The header Grid of the Configured-Actions table: a Grid whose children are
    /// TextBlock column labels. Identified by the "Remove" column header (unique to the
    /// EVENTS table — the STATUS-FLAGS header has no Remove; the VOICES list has no row
    /// header grid), so it disambiguates from the STATUS-FLAGS header now that both are
    /// 15 labels wide (a Test column was added to both row tables).</summary>
    private static Grid? HeaderGrid(Window window)
        => HeadlessUiHarness.Descendants(window)
            .OfType<Grid>()
            .FirstOrDefault(g => g.Children.Count >= 14
                && g.Children.OfType<TextBlock>().Count() == g.Children.Count
                && g.Children.OfType<TextBlock>().Any(t => t.Text == "Remove"));

    private static double ColumnWidth(Grid grid, int col)
        => grid.ColumnDefinitions[col].Width.Value;

    private static T? Cell<T>(Grid row, int col) where T : Control
        => row.Children.OfType<T>().FirstOrDefault(c => Grid.GetColumn(c) == col);

    /// <summary>The EffectDialog opened by the Configure tab's "Add Effect" when it is
    /// shown over the mounted window (a shown modal dialog is an owned window of its
    /// owner). Returns null if no dialog is currently open.</summary>
    private static EffectDialog? OpenEffectDialog(Window owner)
        => owner.OwnedWindows.OfType<EffectDialog>().FirstOrDefault();

    // =============================================================================
    // [A] EXPANDED COLUMNS RENDER WIDE + FULL VALUE, no truncation ---------------
    // =============================================================================
    [AvaloniaFact]
    public async Task Expanded_Numeric_Columns_Render_Wide_With_Full_Values()
    {
        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(
            HeadlessUiHarness.CleanConfiguredActionsVm());

        var rows = RowGrids(window);
        Assert.True(rows.Count > 0, "test precondition: the Configured Actions table realizes rows");
        var first = rows[0];

        // The five columns the operator flags — Mag(3), DirX(6), DirY(7), AtkLvl(8),
        // FadeLvl(9) (indices shifted +1 by the leading Enabled column t_20261027) —
        // must each be an adequate fixed column (>= 120px) so a sign + 3
        // digits ("-100") or "1.00" renders with the up/down spin buttons unclipped.
        int[] flagged = { 3, 6, 7, 8, 9 };
        foreach (var col in flagged)
        {
            Assert.True(
                ColumnWidth(first, col) >= 120,
                $"Action row column {col} is {ColumnWidth(first, col):F0}px — the reopen says the "
                + "numeric columns are STILL too tight. Card t_ffc806ae requires each flagged "
                + "numeric column (Mag/DirX/DirY/AtkLvl/FadeLvl) to be >=120px so value + spin "
                + "buttons are fully readable at the default 1200px window.");

            var num = Cell<NumericUpDown>(first, col);
            Assert.True(num is not null, $"flagged numeric control missing in column {col}");
            Assert.True(
                num!.Bounds.Width >= 120,
                $"Mag/DirX/DirY/AtkLvl/FadeLvl NumericUpDown (col {col}) renders at "
                + $"{num.Bounds.Width:F0}px — too cramped to show its value alongside the spin "
                + "buttons without horizontal truncation.");
        }
    }

    [AvaloniaFact]
    public async Task Expanded_Columns_Render_The_Acceptance_Values_Unclipped()
    {
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        // Shape the first row to the acceptance values so we can assert what is actually
        // on screen: DirX=-100, Mag=1.00 alongside DirY=100, AtkLvl=1.0, FadeLvl=1.0.
        // Editing through EffectItemViewModel pushes the record into Config.Effects too.
        var item = vm.ConfigureViewModel.EffectItems[0];
        item.Mag = 1.0;
        item.DirectionX = -100;
        item.DirectionY = 100;
        item.AttackLevel = 1.0;
        item.FadeLevel = 1.0;

        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(vm);
        var first = RowGrids(window)[0];

        // Columns shifted +1 by the leading Enabled column (t_20261027): Mag=3, DirX=6,
        // DirY=7, AtkLvl=8, FadeLvl=9.
        var mag = Cell<NumericUpDown>(first, 3);
        var dirX = Cell<NumericUpDown>(first, 6);
        var dirY = Cell<NumericUpDown>(first, 7);
        var atkLvl = Cell<NumericUpDown>(first, 8);
        var fadeLvl = Cell<NumericUpDown>(first, 9);

        Assert.NotNull(mag); Assert.NotNull(dirX); Assert.NotNull(dirY);
        Assert.NotNull(atkLvl); Assert.NotNull(fadeLvl);

        // The acceptance values must be present (the thing the operator must read: "-100"/"1.00").
        Assert.Equal(-100m, dirX!.Value);
        Assert.Equal(100m, dirY!.Value);
        Assert.Equal(1.00m, mag!.Value);
        Assert.Equal(1.00m, atkLvl!.Value);
        Assert.Equal(1.00m, fadeLvl!.Value);

        // Real spin buttons are present because the NumericUpDowns were given a >=120px
        // column — the fix for "cannot show one digit".
        foreach (var num in new[] { mag, dirX, dirY, atkLvl, fadeLvl })
            Assert.True(num!.Bounds.Width >= 120, "flagged numeric cell must be >=120px wide");
    }

    // =============================================================================
    // [A2] HEADER + ROW GRIDS CARRY IDENTICAL ColumnDefinitions (aligned table) ----
    // =============================================================================
    [AvaloniaFact]
    public async Task Header_And_Item_Grids_Have_Identical_ColumnWidths()
    {
        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(
            HeadlessUiHarness.CleanConfiguredActionsVm());

        var header = HeaderGrid(window);
        Assert.NotNull(header);
        var rows = RowGrids(window);
        Assert.True(rows.Count > 0);

        foreach (var row in rows)
        {
            Assert.Equal(header!.ColumnDefinitions.Count, row.ColumnDefinitions.Count);
            for (int c = 0; c < header.ColumnDefinitions.Count; c++)
                Assert.True(
                    ColumnWidth(header, c) == ColumnWidth(row, c),
                    $"header and item row must share identical width at column {c} — drift "
                    + "silently breaks table alignment (t_ffc806ae A2)");
        }
    }

    // =============================================================================
    // [B] "ADD EFFECT" OPENS A FULL PARAMETER DIALOG (incl. Action) --------------
    // =============================================================================
    [AvaloniaFact]
    public async Task AddEffect_Click_Opens_Dialog_With_All_Parameters_Including_Action()
    {
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var configure = vm.ConfigureViewModel;
        var before = configure.Config.Effects.Count;
        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(vm);

        ClickAddEffect(window);
        await HeadlessUiHarness.SettleAsync();

        var dialog = OpenEffectDialog(window);
        Assert.NotNull(dialog);
        try
        {
            // It is wired to block duplicate Actions against what is already configured.
            Assert.True(dialog!.ExistingIds.Count > 0,
                "Add-Effect dialog must be created with the already-configured Action ids "
                + "so a duplicate journal-event mapping is blocked (t_ffc806ae B2).");

            // [B1] ALL parameters including the Action render in the dialog:
            //   an Action TextBox (NOT one of the NumericUpDown template's internal
            //   editors) + 2 ComboBoxes (Type, Axis) + 8 NumericUpDowns (Mag, Dur, DirX,
            //   DirY, AtkLvl, FadeLvl, AtkMs, FadeMs) + an Enabled CheckBox.
            var fields = HeadlessUiHarness.Descendants(dialog).ToList();
            var actionBox = fields.OfType<TextBox>().FirstOrDefault();
            Assert.False(actionBox is null, "the dialog must render an Action TextBox");
            Assert.False(
                IsInsideNumericUpDown(actionBox!),
                "the Action field must be a real top-level TextBox, not a NumericUpDown's "
                + "internal value editor — the operator must be able to type the Action name.");
            Assert.Equal(2, fields.OfType<ComboBox>().Count());
            Assert.Equal(8, fields.OfType<NumericUpDown>().Count());
            Assert.True(fields.OfType<CheckBox>().Any());
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
        }
    }

    [AvaloniaFact]
    public async Task AddEffect_Dialog_Cancel_Adds_Nothing()
    {
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var configure = vm.ConfigureViewModel;
        var before = configure.Config.Effects.Count;
        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(vm);

        ClickAddEffect(window);
        await HeadlessUiHarness.SettleAsync();
        var dialog = OpenEffectDialog(window);
        Assert.NotNull(dialog);

        try
        {
            var cancel = HeadlessUiHarness.Descendants(dialog!)
                .OfType<Button>().First(b => b.Content?.ToString() == "Cancel");
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessUiHarness.SettleAsync();

            Assert.Equal(before, configure.Config.Effects.Count);
            Assert.Equal(before, configure.EffectItems.Count);
        }
        finally
        {
            if (dialog!.IsVisible) dialog.Close();
        }
    }

    [AvaloniaFact]
    public async Task AddEffect_Dialog_Ok_With_Unique_Action_Commits_Fully_Configured_Row()
    {
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var configure = vm.ConfigureViewModel;
        var before = configure.Config.Effects.Count;
        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(vm);

        ClickAddEffect(window);
        await HeadlessUiHarness.SettleAsync();
        var dialog = OpenEffectDialog(window);
        Assert.NotNull(dialog);

        try
        {
            var draft = dialog.DataContext as EffectDraft
                ?? throw new InvalidOperationException("Add dialog must host an EffectDraft");

            // Type the ACTION into the real TextBox binding (a name not already configured).
            var actionBox = HeadlessUiHarness.Descendants(dialog).OfType<TextBox>().First();
            actionBox.Text = "EscapeInterdictionCustom";
            await HeadlessUiHarness.SettleAsync();
            Assert.Equal("EscapeInterdictionCustom", draft.Name);

            // OK commits the fully-specified effect.
            var ok = HeadlessUiHarness.Descendants(dialog)
                .OfType<Button>().First(b => b.Content?.ToString() == "Add Effect");
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessUiHarness.SettleAsync();

            Assert.Equal(before + 1, configure.Config.Effects.Count);
            Assert.Equal(before + 1, configure.EffectItems.Count);
            var added = configure.Config.Effects[^1];
            Assert.Equal("EscapeInterdictionCustom", added.Id);
            Assert.True(added.Enabled);
        }
        finally
        {
            if (dialog!.IsVisible) dialog.Close();
        }
    }

    [AvaloniaFact]
    public async Task AddEffect_Dialog_Blocks_Duplicate_Action_Until_Fixed()
    {
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var configure = vm.ConfigureViewModel;
        var before = configure.Config.Effects.Count;
        var window = await HeadlessUiHarness.MountMainWindowVoicesTabAsync(vm);

        ClickAddEffect(window);
        await HeadlessUiHarness.SettleAsync();
        var dialog = OpenEffectDialog(window);
        Assert.NotNull(dialog);

        try
        {
            var draft = dialog.DataContext as EffectDraft
                ?? throw new InvalidOperationException("Add dialog must host an EffectDraft");
            var actionBox = HeadlessUiHarness.Descendants(dialog).OfType<TextBox>().First();

            // Re-enter an id that is ALREADY in the shipped catalog.
            actionBox.Text = "FSDJump";
            await HeadlessUiHarness.SettleAsync();

            var ok = HeadlessUiHarness.Descendants(dialog)
                .OfType<Button>().First(b => b.Content?.ToString() == "Add Effect");
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessUiHarness.SettleAsync();

            // Duplicate is blocked in-dialog: dialog stays open, nothing added, error shown.
            Assert.True(dialog.IsVisible, "dialog must stay open when the Action is a duplicate");
            Assert.Equal(before, configure.Config.Effects.Count);
            Assert.Contains("already", draft.DialogError, StringComparison.OrdinalIgnoreCase);

            // Correcting the Action then OK commits.
            actionBox.Text = "CmdUnknownEvent";
            await HeadlessUiHarness.SettleAsync();
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessUiHarness.SettleAsync();

            Assert.Equal(before + 1, configure.Config.Effects.Count);
            Assert.Equal("CmdUnknownEvent", configure.Config.Effects[^1].Id);
        }
        finally
        {
            if (dialog!.IsVisible) dialog.Close();
        }
    }

    /// <summary>True when the control (or any ancestor) is the internal template of a
    /// NumericUpDown — used to distinguish the dialog's real Action TextBox from the
    /// NumericUpDown value editors their templates also contain.</summary>
    private static bool IsInsideNumericUpDown(Control c)
    {
        Control? p = c;
        while (p is not null)
        {
            if (p is NumericUpDown) return true;
            p = p.Parent as Control;
        }
        return false;
    }

    /// <summary>Raise the Configure tab's "Add Effect" button click (sync entry into the
    /// async handler, which then shows the modal dialog).</summary>
    private static void ClickAddEffect(Window window)
    {
        var btn = HeadlessUiHarness.Descendants(window)
            .OfType<Button>()
            .First(b => b.Content?.ToString() == "Add Effect");
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}