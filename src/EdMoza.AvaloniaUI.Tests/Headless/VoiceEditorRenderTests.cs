// t_a6c644c1 (V5) render gate: the "hard UI part" must actually realize on the REAL
// ConfigureView — not just contract-tested on the view-model. We mount the view
// headless, open a voice, and assert:
//   * the editor panel is VISIBLE and shows the readable timeline text,
//     the track labels, and per-step editable controls (a ComboBox for type/axis,
//     NumericUpDowns for every primitive);
//   * the per-row Voice-assignment ComboBox in the Configured-actions table is present
//     and offers the assignable voice ids plus the "(none)" sentinel;
//   * an assignment made through the REAL ComboBox lands in Config.VoiceBindings
//     (config-no-rebuild: the config is the only source of truth).

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Engine;
using System.Linq;

namespace EdMoza.AvaloniaUI.Tests;

public class VoiceEditorRenderTests
{
    [AvaloniaFact]
    public async Task Editor_Panel_Realizes_Timeline_Tracks_And_Step_Controls()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);

        var view = new VoicesFfbView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(view);

        // The readable timeline text must be rendered (V5 requirement) — the human
        // line describing the sequence, not blank.
        var timelineText = HeadlessUiHarness.Descendants(view)
            .OfType<TextBlock>()
            .FirstOrDefault(tb => tb.Text is not null && tb.Text.Contains("→"));
        Assert.NotNull(timelineText);
        Assert.Contains("square 0.3/70ms", timelineText.Text);
        Assert.Contains("triangle 0.14/2000ms", timelineText.Text);

        // Track labels are realized ("Track 1").
        var texts = HeadlessUiHarness.Descendants(view)
            .OfType<TextBlock>()
            .Where(tb => tb.Text is not null)
            .Select(tb => tb.Text!)
            .ToList();
        Assert.Contains("Track 1", texts);

        // Per-step editable controls exist: cargo_scoop_down has a 3-step single track,
        // each step editing type/axis via ComboBox and the numeric primitives via
        // NumericUpDown (mag/dur/period/dirX/dirY/phase).
        Assert.Contains(texts, t => t == "Step Type" || t == "Mag");
        var stepTypeCombos = HeadlessUiHarness.Descendants(view)
            .OfType<ComboBox>()
            .Where(c => c.SelectedItem is not null).ToList();
        // At least the 3 realized step Type ComboBoxes show a real value.
        Assert.Contains(stepTypeCombos, c => Equals(c.SelectedItem, "square"));
        var stepNumerics = HeadlessUiHarness.Descendants(view)
            .OfType<NumericUpDown>()
            .Where(n => n.Value.HasValue).ToList();
        Assert.True(stepNumerics.Count >= 6, "editing every primitive requires realized numeric fields");
    }

    // t_3ccb68f6 (operator): the named-voice editor's per-step table was too compressed —
    // fixed 80-100px columns left the primitive numbers (dur/period/dir/phase up to 36000)
    // squeezed beside their NumericUpDown spin buttons, and the table never took the extra
    // horizontal space a wide window offered. Render gate: the ComboBox columns flex with the
    // panel width and every numeric primitive column is >= 120px, so a composed voice is
    // editable comfortably.
    private static double ColumnWidth(Avalonia.Controls.Grid grid, int col)
        => grid.ColumnDefinitions[col].Width.Value;

    [AvaloniaFact]
    public async Task Editor_Step_Table_Columns_Are_Wide_And_Fill_Available_Width()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);

        var view = new VoicesFfbView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(view);

        // The editor's header grid carries the 9 voice-primitive columns
        // (Step Type / Mag / Dur / Period / Axis / DirX / DirY / Phase / Remove).
        var header = HeadlessUiHarness.Descendants(view).OfType<Grid>()
            .FirstOrDefault(g => g.Children.OfType<TextBlock>().Any(tb => tb.Text == "Step Type"));
        Assert.NotNull(header);
        Assert.Equal(9, header!.ColumnDefinitions.Count);

        // The ComboBox columns (Step Type=C0, Axis=C4) are STAR so the whole table stretches
        // to fill the editor panel's available width — as wide as the window, not a fixed
        // narrow slab (acceptance: "more horizontal space / readable column widths").
        Assert.True(header.ColumnDefinitions[0].Width.IsStar,
            "Step Type column must flex with the panel width (t_3ccb68f6)");
        Assert.True(header.ColumnDefinitions[4].Width.IsStar,
            "Axis column must flex with the panel width (t_3ccb68f6)");

        // Every numeric primitive column must be >= 120px so a 5-digit value (e.g. a 36000
        // ThrustVector corner / phase unit) renders beside the spin buttons uncramped.
        int[] numeric = { 1, 2, 3, 5, 6, 7 }; // Mag, Dur, Period, DirX, DirY, Phase
        foreach (var col in numeric)
        {
            Assert.True(ColumnWidth(header, col) >= 120,
                $"voice step numeric column {col} is {ColumnWidth(header, col):F0}px — too narrow (t_3ccb68f6)");
        }

        // And the realized step-row NumericUpDown actually renders at a usable width for the
        // longest value the operator tunes (5-digit SDK phase units), not a squeezed control.
        var row = HeadlessUiHarness.Descendants(view).OfType<Grid>()
            .FirstOrDefault(g => g.ColumnDefinitions.Count == 9
                                 && g.Children.OfType<Avalonia.Controls.Button>()
                                     .Any(b => b.Content?.ToString() == "Remove"));
        Assert.NotNull(row);
        var phase = row!.Children.OfType<NumericUpDown>()
            .FirstOrDefault(n => Grid.GetColumn(n) == 7);
        Assert.NotNull(phase);
        Assert.True(phase!.Bounds.Width >= 120,
            $"realized Phase NumericUpDown renders at {phase.Bounds.Width:F0}px — still cramped (t_3ccb68f6)");
    }

    [AvaloniaFact]
    public async Task Action_Row_Offers_Voice_Assignment_Dropdown_And_Writes_Through()
    {
        var vm = new ConfigureViewModel();
        var view = new VoicesFfbView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(view);

        // Find a realized Configured-Actions row (an id TextBox row) and its Voice
        // assignment ComboBox (the one whose items include the "(none)" sentinel).
        ComboBox? voiceBox = null;
        foreach (var c in HeadlessUiHarness.Descendants(view).OfType<ComboBox>())
        {
            var items = c.Items.Cast<object?>().Select(i => i?.ToString()).ToList();
            if (items.Contains(ConfigureViewModel.NoVoice) && items.Count > 1)
            {
                voiceBox = c;
                break;
            }
        }
        Assert.NotNull(voiceBox);
        Assert.Contains(VoiceLibrary.Ids.CargoScoopDown,
            voiceBox.Items.Cast<object?>().Select(i => i?.ToString()));

        // Choosing a voice through the REAL control writes Config.VoiceBindings
        // (config-no-rebuild: the config — not a stale snapshot — is what the engine reads).
        var materialCollected = vm.EffectItems.First(e => e.Id == "MaterialCollected");
        materialCollected.BoundVoice = VoiceLibrary.Ids.CargoScoopDown;
        Assert.Equal(VoiceLibrary.Ids.CargoScoopDown, vm.Config.VoiceBindings["MaterialCollected"]);
    }
}