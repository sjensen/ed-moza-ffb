// t_97efa630: expose the adapter success-trace toggle in the Configure UI.
// The Logging section must render a clearly-labelled checkbox that is TWO-WAY
// bound to Config.Logging.TraceAdapterSuccesses (the value that reaches the
// flight-session AdapterSink), with copy warning that adapter-trace.log has no
// rotation. This is the render-gate half of the round-trip: the CHECKBOX must
// surface the value, and the value must reach the session sink (WritePathRegressionTests).
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;

namespace EdMoza.AvaloniaUI.Tests;

public class AdapterTraceToggleRenderTests
{
    private static async Task<ConfigureView> Mount()
    {
        var vm = new ConfigureViewModel();
        var view = new ConfigureView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 800, Content = view };
        await HeadlessUiHarness.ShowAndSettleAsync(window);
        return view;
    }

    [AvaloniaFact]
    public async Task Logging_Section_Shows_The_AdapterSuccess_Trace_Checkbox()
    {
        var view = await Mount();

        // The checkbox lives in the Logging section, labelled for an audit session.
        var box = HeadlessUiHarness.FindByName<CheckBox>(view, "TraceAdapterSuccessesCheckBox");
        Assert.NotNull(box);
        Assert.Contains("adapter-trace.log", box!.Content?.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("audit", box.Content?.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task AdapterSuccess_Checkbox_Is_TwoWay_Bound_To_Config_Logging()
    {
        var vm = new ConfigureViewModel();
        var view = new ConfigureView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 800, Content = view };
        await HeadlessUiHarness.ShowAndSettleAsync(window);

        var box = HeadlessUiHarness.FindByName<CheckBox>(view, "TraceAdapterSuccessesCheckBox");
        Assert.NotNull(box);

        // Default is unchecked (quiet) — must mirror a clean Config.
        Assert.False(box!.IsChecked ?? false);
        Assert.False(vm.Config.Logging.TraceAdapterSuccesses);

        // Clicking the box flips the CONFIG value that reaches the session sink.
        box.IsChecked = true;
        // Pump a dispatcher pass so the TwoWay binding writes back into the VM.
        await Dispatcher.UIThread.InvokeAsync(() => { });
        await HeadlessUiHarness.SettleAsync();
        Assert.True(vm.Config.Logging.TraceAdapterSuccesses);
    }

    [AvaloniaFact]
    public async Task AdapterSuccess_Checkbox_Carries_The_No_Rotation_Warning()
    {
        var view = await Mount();

        var box = HeadlessUiHarness.FindByName<CheckBox>(view, "TraceAdapterSuccessesCheckBox");
        Assert.NotNull(box);

        // The audit-warning (no rotation -> grows fast) must be surfaced on hover,
        // matching the "large file" labelling ask.
        var tip = ToolTip.GetTip(box!);
        Assert.NotNull(tip);
        Assert.Contains("rotation", tip!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("large", tip?.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}