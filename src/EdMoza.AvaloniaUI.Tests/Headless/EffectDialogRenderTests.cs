// HEADLESS RENDER-AND-ASSERT — the Add/Edit Effect dialog's Type and Axis
// ComboBoxes (card t_cdfe4caa, review round 1).
//
// The VM-contract suite passes — EffectDraft_Accepts_Every_SDK_Effect_Type and
// EffectDraft_ToEffect_Populates_Every_Parameter set TypeName/AxisName directly on
// the draft, bypassing the ComboBox — while the *rendered* dialog was silently broken:
// it declared inline <ComboBoxItem> children but bound SelectedItem to a STRING, so
// (a) a preset default (TypeName="sine" / AxisName="both") never displayed
// (SelectedIndex = -1) and (b) picking an item wrote the ComboBoxItem object's
// ToString ("Avalonia.Controls.ComboBoxItem") into the string property, forcing every
// effect created through the dialog to Type=constant / Axis=x. Only mounting the real
// dialog and exercising its ComboBoxes can catch it.
//
// Fix: the dialog's Type/Axis combos are bound to the same string ItemsSource the
// (working) table rows use — local:ConfigureView.EffectTypeOptions / EffectAxisOptions.
// These tests lock in (a) real preselection of a preset TypeName/AxisName and (b) a
// real two-way string round-trip through the ComboBox into the created Effect.
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;

namespace EdMoza.AvaloniaUI.Tests;

public class EffectDialogRenderTests
{
    /// <summary>Find a dialog's Type ComboBox — the first ComboBox in the rendered
    /// tree (row 0 of the parameter grid), before any other combo.</summary>
    private static ComboBox TypeCombo(EffectDialog dialog)
        => HeadlessUiHarness.Descendants(dialog).OfType<ComboBox>().First();

    /// <summary>The Axis ComboBox is the second (row 3 of the parameter grid).</summary>
    private static ComboBox AxisCombo(EffectDialog dialog)
        => HeadlessUiHarness.Descendants(dialog).OfType<ComboBox>().Skip(1).First();

    [AvaloniaFact]
    public async Task EffectDialog_Preselects_Type_And_Axis_From_Preset_Draft()
    {
        // A draft pre-set to a non-default Type/Axis must be VISIBLY selected when the
        // dialog opens — the operator sees the effect's real type/axis, not a blank box.
        var draft = new EffectDraft
        {
            Name = "HullDamage",
            TypeName = "square",
            AxisName = "y",
        };
        var dialog = new EffectDialog(draft);

        await HeadlessUiHarness.ShowAndSettleAsync(dialog);

        var type = TypeCombo(dialog);
        Assert.Equal("square", type.SelectedItem);          // a string item is selected…
        Assert.True(type.SelectedIndex >= 0,                // …and it is a REAL selection, not blank
            $"Type ComboBox for preset TypeName=\"square\" rendered blank " +
            $"(SelectedIndex={type.SelectedIndex}). Must preselect the draft's type.");
        Assert.Equal(typeof(string), type.SelectedItem?.GetType());

        var axis = AxisCombo(dialog);
        Assert.Equal("y", axis.SelectedItem);
        Assert.True(axis.SelectedIndex >= 0,
            $"Axis ComboBox for preset AxisName=\"y\" rendered blank " +
            $"(SelectedIndex={axis.SelectedIndex}). Must preselect the draft's axis.");
        Assert.Equal(typeof(string), axis.SelectedItem?.GetType());

        dialog.Close();
    }

    [AvaloniaFact]
    public async Task EffectDialog_Selecting_Type_RoundTrips_Exact_String_Into_Effect()
    {
        var draft = new EffectDraft { Name = "UnderAttack", TypeName = "sine", AxisName = "both" };
        var dialog = new EffectDialog(draft);
        await HeadlessUiHarness.ShowAndSettleAsync(dialog);

        // Selecting an item writes the EXACT string (not a ComboBoxItem ToString) into
        // the draft, which ToEffect() maps to the matching enum.
        TypeCombo(dialog).SelectedItem = "sawtoothDown";

        await HeadlessUiHarness.SettleAsync();
        Assert.Equal("sawtoothDown", draft.TypeName);
        Assert.Equal(EffectType.sawtoothDown, draft.ToEffect().Type);

        // And a second selection updates the same draft in place.
        TypeCombo(dialog).SelectedItem = "ramp";
        await HeadlessUiHarness.SettleAsync();
        Assert.Equal("ramp", draft.TypeName);
        Assert.Equal(EffectType.ramp, draft.ToEffect().Type);

        dialog.Close();
    }

    [AvaloniaFact]
    public async Task EffectDialog_Selecting_Axis_RoundTrips_Exact_String_Into_Effect()
    {
        var draft = new EffectDraft { Name = "UnderAttack", TypeName = "sine", AxisName = "x" };
        var dialog = new EffectDialog(draft);
        await HeadlessUiHarness.ShowAndSettleAsync(dialog);

        AxisCombo(dialog).SelectedItem = "both";

        await HeadlessUiHarness.SettleAsync();
        Assert.Equal("both", draft.AxisName);
        Assert.Equal(EffectAxis.both, draft.ToEffect().Axis);

        AxisCombo(dialog).SelectedItem = "y";
        await HeadlessUiHarness.SettleAsync();
        Assert.Equal("y", draft.AxisName);
        Assert.Equal(EffectAxis.y, draft.ToEffect().Axis);

        dialog.Close();
    }

    [AvaloniaFact]
    public async Task EffectDialog_Name_Binds_To_Draft_And_ToEffect_Carries_It()
    {
        // Acceptance #1: the operator types a name matching a diagnostics signal and it
        // flows, through the real Name TextBox binding, into the created effect's Id.
        var draft = new EffectDraft { Name = "SrvTurret:On", TypeName = "sine", AxisName = "both" };
        var dialog = new EffectDialog(draft);
        await HeadlessUiHarness.ShowAndSettleAsync(dialog);

        var nameBox = HeadlessUiHarness.Descendants(dialog).OfType<TextBox>().First();
        Assert.Equal("SrvTurret:On", nameBox.Text);
        Assert.Equal("SrvTurret:On", draft.ToEffect().Id);

        dialog.Close();
    }
}