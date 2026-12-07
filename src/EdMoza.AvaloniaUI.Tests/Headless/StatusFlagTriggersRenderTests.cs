// t_b3e5a391 acceptance-(a) render gate: the REAL ConfigureView enumerates EVERY
// Status flag (Flags 0-31 + Flags2) in the "Status Flag triggers" section — one
// row per flag, named, each with the same voice controls a journal action gets
// (edge / type / mag / duration / axis / dirx / diry / atk / fade) plus an
// enable toggle (default OFF). We mount the actual view (headless) and assert the
// realized rows — not the .axaml source — so "enumerate all flags" is proven at
// the surface a user edits.

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Engine;

namespace EdMoza.AvaloniaUI.Tests;

public class StatusFlagTriggersRenderTests
{
    [AvaloniaFact]
    public async Task StatusFlagTriggers_Section_Enumerates_Every_Flag()
    {
        var vm = new ConfigureViewModel();
        Assert.Equal(
            FlagBits.Registry.Count + FlagBits.Registry2.Count,
            vm.StatusFlagTriggerItems.Count);
        Assert.True(
            FlagBits.Registry.Count + FlagBits.Registry2.Count > 0,
            "test precondition: the VM realizes one row per enumerated status flag");

        var view = new VoicesFfbView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(view);

        // Walk ALL realized TextBlocks on the view; the flag-name cells carry the
        // canonical names, and ItemsControl (non-virtualizing) realizes every row.
        var texts = HeadlessUiHarness.Descendants(view)
            .OfType<TextBlock>()
            .Where(tb => tb.Text is not null)
            .Select(tb => tb.Text!)
            .ToList();

        // The grouped section header is present.
        Assert.Contains("Status Flag Triggers", texts);

        // EVERY enumerated flag name is rendered as a row label — that is acceptance
        // (a): one on/off + voice row per flag, default OFF (checked on the VM).
        var flagNames = FlagBits.AllNames.ToHashSet();
        var realizedFlags = texts.Where(flagNames.Contains).Distinct().ToList();
        Assert.Equal(flagNames.Count, realizedFlags.Count);
        Assert.Equal(flagNames.Count, realizedFlags.Intersect(flagNames).Count());

        // Data-correctness gate (t_b3e5a391 review round 2): the flag NAMES must match
        // the CONFIRMED ED table (docs/FLIGHT-STATE-HAPTIC-REFERENCE.md:31-42), not just
        // be self-consistent with FlagBits. Assert the corrected bits against the
        // confirmed names, so a fabricated/misleading-but-internally-consistent label
        // (e.g. a fake "SrvNearShip" for bit 14) can never pass the render gate again.
        // Bits 2/3/4/6/9/11/16/20 keep their established suppression-coupled SHORT names
        // (Gear/Hardpoints/Overheating/Supercruise/FsdCharging/FsdCooldown ...) — that
        // alignment is what honors the MOZA overlap suppression (acceptance d).
        var confirmedCritical = new Dictionary<int, string>
        {
            [5] = "FlightAssistOff",     // confirmed: bit SET means FA is OFF
            [7] = "InWing",
            [13] = "SrvUsingTurretView",
            [14] = "SrvTurretRetracted", // confirmed name (was fabricated "SrvNearShip")
        };
        foreach (var (bit, expected) in confirmedCritical)
            Assert.Equal(expected, FlagBits.BitToName(bit));

        // Default OFF: no row is enabled before the operator touches it.
        Assert.All(vm.StatusFlagTriggerItems, i => Assert.False(i.Enabled));
    }

    [AvaloniaFact]
    public async Task StatusFlagTrigger_Row_Has_Edge_And_Full_Voice_Controls()
    {
        var vm = new ConfigureViewModel();
        var view = new VoicesFfbView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(view);

        var grids = HeadlessUiHarness.Descendants(view).OfType<Grid>().ToList();
        // Locate a realized flag row (a Grid whose first cell text is a flag name).
        var flagRows = new List<Grid>();
        foreach (var g in grids)
        {
            var first = g.Children.OfType<TextBlock>().FirstOrDefault();
            if (first?.Text is not null && FlagBits.AllNames.Contains(first.Text))
                flagRows.Add(g);
        }

        Assert.NotEmpty(flagRows);
        var row = flagRows[0];
        // Edge + Type + Axis = 3 ComboBoxes, plus the V5 Voice-assignment ComboBox
        // (t_a6c644c1) = 4 in all; Mag/Dur/DirX/DirY/AtkLvl/FadeLvl/AtkMs/FadeMs
        // = 8 NumericUpDowns; the enable toggle = 1 CheckBox. Same voice breadth a
        // journal-action row provides, PLUS the edge selector and the named-voice picker.
        Assert.Equal(4, row.Children.OfType<ComboBox>().Count());
        Assert.Equal(8, row.Children.OfType<NumericUpDown>().Count());
        Assert.Single(row.Children.OfType<CheckBox>());
    }
}