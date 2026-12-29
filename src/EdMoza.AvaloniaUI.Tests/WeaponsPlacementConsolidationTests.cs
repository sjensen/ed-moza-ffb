// t_f867920c — placement consolidation guard.
//
// The removed fourth "Weapons" tab was split across the three screens a user already opens:
//   * enable toggle            -> Configure
//   * hardpoints + voice/level -> Voices & FFB
//   * status/counters/unmapped -> Diagnostics (with the refusal-reasons block)
//
// The failure modes this suite pins at RENDER time (real MainWindow, real compiled XAML):
//   * a second copy of a moved panel instead of a relocation (duplicate controls), and
//   * an orphaned panel left behind on the wrong screen.
//
// It counts the realized instances of each moved control per tab and in total, so a duplicate
// or an orphan fails loudly instead of shipping.
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class WeaponsPlacementConsolidationTests
{
    private static MainViewModel Vm() => new(new HarnessHost());

    private static TabControl Tabs(MainWindow window)
        => HeadlessUiHarness.Descendants(window).OfType<TabControl>().Single();

    private static int CountIn(Visual root, System.Type type)
        => HeadlessUiHarness.Descendants(root).Count(c => type.IsInstanceOfType(c));

    [AvaloniaFact]
    public async Task ExactlyThreeTabs_NoWeaponsTab_AndNoDuplicateOrOrphanedPanels()
    {
        var window = await HeadlessUiHarness.MountMainWindowAsync(Vm());
        try
        {
            var tabs = Tabs(window);
            var items = tabs.Items.OfType<TabItem>().ToList();
            Assert.Equal(3, items.Count);
            Assert.Equal(new[] { "Configure", "Voices & FFB", "Diagnostics" },
                items.Select(t => t.Header?.ToString() ?? "").ToArray());
            Assert.DoesNotContain("Weapons", items.Select(t => t.Header?.ToString() ?? ""));

            // ---- Configure: the enable toggle lives here, and NO weapons panel does ----
            tabs.SelectedIndex = 0;
            await HeadlessUiHarness.SettleAsync();
            Assert.NotNull(HeadlessUiHarness.FindByName<CheckBox>(window, "WeaponsEnabledCheck"));
            Assert.Equal(0, CountIn(window, typeof(WeaponsView)));
            Assert.Equal(0, CountIn(window, typeof(WeaponsSettingsView)));

            // ---- Voices & FFB: the settings surface lives here, exactly once ----
            tabs.SelectedIndex = 1;
            await HeadlessUiHarness.SettleAsync();
            Assert.Equal(1, CountIn(window, typeof(WeaponsSettingsView)));
            Assert.Equal(0, CountIn(window, typeof(WeaponsView)));

            // ---- Diagnostics: the pipeline status surface lives here, exactly once ----
            tabs.SelectedIndex = 2;
            await HeadlessUiHarness.SettleAsync();
            Assert.Equal(1, CountIn(window, typeof(WeaponsView)));
            Assert.Equal(0, CountIn(window, typeof(WeaponsSettingsView)));

            // The named hosts are the ones the app binds; a second unnamed copy would show up
            // in the counts above, and a missing host fails here.
            Assert.NotNull(HeadlessUiHarness.FindByName<WeaponsView>(window, "WeaponsPipelineView"));
            Assert.NotNull(HeadlessUiHarness.FindByName<RefusalReasonsView>(window, "AttributionReasonsView"));
        }
        finally { window.Close(); }
    }
}
