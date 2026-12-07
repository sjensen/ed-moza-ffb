// HEADLESS RENDER-AND-ASSERT — Locked Struct (live) pane (card t_e1df8409).
//
// R2 rule: any UI change must be validated by the headless render-and-assert harness.
// This mounts the REAL DiagnosticsView and asserts on the PAINTED state:
//   * when a specific mem address is SET (the tracker's winner carried on the snapshot via
//     HarnessHost.SurfaceLockedCandidates), the "Locked Struct (live)" pane is VISIBLE and
//     surfaces the live per-tick Speed/Pitch/Roll/Yaw table + the journal game-state;
//   * when no address is set, the pane is not rendered (hidden).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class LockedStructRenderTests
{
    private const long LockBase = 0x1_0000_2000L;

    [AvaloniaFact]
    public async Task LockedStruct_Table_Is_Rendered_When_MemAddress_Is_Set()
    {
        var host = new HarnessHost();
        host.SurfaceLockedCandidates(LockBase,
            "live tracked=2 game-state: \"mode=ship\"  \"base | speed | pitch | roll | yaw | state\"\n"
            + "live 588EEE4B00 speed=739.2 pitch=0.857 roll=0.907 yaw=0.000 [changed]\n"
            + "live 588EEE5588 speed=1.000 pitch=0.800 roll=0.900 yaw=0.000 [frozen]",
            "mode=ship");

        var vm = new MainViewModel(host);
        vm.RefreshDiagnostics();
        Assert.True(vm.HasLockedCandidates, "a specific mem address is set => pane must surface");
        Assert.Contains("speed=", vm.LockedCandidateReadout);

        var diag = new DiagnosticsView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(diag);

        var panel = HeadlessUiHarness.FindByName<Border>(diag, "LockedStructPanel");
        Assert.NotNull(panel);
        Assert.True(panel.IsVisible, "Locked Struct pane must be VISIBLE once the mem address is set");

        var texts = new List<string>();
        foreach (var tb in HeadlessUiHarness.Descendants(diag).OfType<TextBlock>())
            if (tb.Text is not null) texts.Add(tb.Text);
        // The pane labels the live table and renders each survivor's Speed/Pitch/Roll/Yaw.
        Assert.Contains(texts, x => x.Contains("Locked Struct"));
        Assert.Contains(texts, x => x.Contains("speed="));
        Assert.Contains(texts, x => x.Contains("pitch="));
        Assert.Contains(texts, x => x.Contains("739.2"));
        // The journal-derived game-state rides alongside for correlation.
        Assert.Contains(texts, x => x.Contains("mode=ship"));
    }

    [AvaloniaFact]
    public async Task LockedStruct_Table_Is_Hidden_When_No_MemAddress_Is_Set()
    {
        var host = new HarnessHost();
        var vm = new MainViewModel(host);
        vm.RefreshDiagnostics();
        Assert.False(vm.HasLockedCandidates, "no address set => pane stays hidden");

        var diag = new DiagnosticsView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(diag);

        var panel = HeadlessUiHarness.FindByName<Border>(diag, "LockedStructPanel");
        Assert.NotNull(panel);
        Assert.False(panel.IsVisible,
            "Locked Struct pane must stay HIDDEN while no specific mem address is set");
        // Being IsVisible=false the pane is not painted: it is not effectively visible
        // (and Descendants still walks hidden nodes, so the render-level gate is
        // effectiveness, not text presence).
        Assert.False(panel.IsEffectivelyVisible,
            "Locked Struct pane must not be effectively visible while no address is set");
        var labelVisible = HeadlessUiHarness.Descendants(diag).OfType<TextBlock>()
            .Any(t => t.Text is not null && t.Text.Contains("Locked Struct") && t.IsEffectivelyVisible);
        Assert.False(labelVisible, "no effectively-visible 'Locked Struct' label without an address set");
    }
}