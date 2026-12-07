// RELEASE v1.0 test-gap closures (judge gap analysis, t_76e94dde → t_696fca00):
// G1 / G7 / G8 — the view-level click wiring the VM-contract suite cannot see.
// The VM methods (Start/Stop, RefreshDiagnostics/ClearLog/EmitLogLine/
// SaveDiagnostics, ConfigMapper reload) are already covered at the contract level;
// these are the HEADLESS RENDER tests that click the REAL buttons on the REAL
// views and assert the handler toggles the button state and drives the VM — the
// exact regression hole (buttons stuck disabled, handler not wired to the VM)
// that contract tests are blind to.
//
// cwd note: the shipped handlers write cwd-relative files by design (Start persists
// "config.json", ConfigureView.OnSave reloads "config.json", DiagnosticsView.Save
// writes "diagnostics.json"). Each test therefore runs inside
// HeadlessUiHarness.InIsolatedCwdAsync, which pins the process current-directory to
// a fresh temp dir under a global gate (see that helper) so these tests can never
// leak a file into the shared test bin nor race a sibling class on the cwd.
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class ShellActionWiringRenderTests
{
    private static Button ButtonIn(Control root, string content)
    {
        var found = HeadlessUiHarness.Descendants(root)
            .OfType<Button>()
            .FirstOrDefault(b => string.Equals(b.Content?.ToString(), content, System.StringComparison.Ordinal));
        Assert.NotNull(found);
        return found!;
    }

    private static TControl FindByName<TControl>(Control root, string name) where TControl : Control
    {
        var found = HeadlessUiHarness.FindByName<TControl>(root, name);
        Assert.NotNull(found);
        return found!;
    }

    // G1 — HIGH: MainWindow Start/Stop button click wiring.
    [AvaloniaFact]
    public async Task MainWindow_Start_Then_Stop_Buttons_Toggle_Each_Other_And_Drive_The_Engine()
    {
        await HeadlessUiHarness.InIsolatedCwdAsync(async () =>
        {
            var telDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "edmoza-g1-" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(telDir);
            try
            {
                var vm = new MainViewModel(new HarnessHost());
                vm.Config.TelemetryDir = telDir;   // temp telemetry dir so Start() succeeds
                var window = await HeadlessUiHarness.MountMainWindowAsync(vm);

                var start = FindByName<Button>(window, "StartButton");
                var stop = FindByName<Button>(window, "StopButton");

                // Preconditions: stopped engine, Start clickable. (Both buttons default
                // to ENABLED — the XAML sets no IsEnabled binding; the handlers own the
                // toggle. So we only pin the engine state + Start here, not Stop.)
                Assert.False(vm.IsRunning);
                Assert.True(start.IsEnabled);
                Assert.True(stop.IsEnabled, "Stop must be clickable (it is a safe no-op when idle)");

                // Click Start -> engine runs, Start disables itself, Stop enables.
                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await HeadlessUiHarness.SettleAsync();

                Assert.True(vm.IsRunning, "clicking Start must start the engine");
                Assert.False(start.IsEnabled, "Start must disable itself once running");
                Assert.True(stop.IsEnabled, "Stop must enable once the engine is running");

                // Click Stop -> engine torn down, buttons reverse.
                stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await HeadlessUiHarness.SettleAsync();

                Assert.False(vm.IsRunning, "clicking Stop must stop the engine");
                Assert.True(start.IsEnabled, "Start must re-enable after the engine stops");
                Assert.False(stop.IsEnabled, "Stop must disable itself once stopped");

                window.Close();
            }
            finally
            {
                try { System.IO.Directory.Delete(telDir, recursive: true); } catch { }
            }
        });
    }

    // G7 — LOW: DiagnosticsView Refresh/Clear/Save button handlers wired to the VM.
    [AvaloniaFact]
    public async Task DiagnosticsView_Refresh_Clear_Save_Buttons_Drive_The_Vm()
    {
        await HeadlessUiHarness.InIsolatedCwdAsync(async () =>
        {
            var vm = new MainViewModel(new HarnessHost());
            var view = new DiagnosticsView { DataContext = vm };
            var window = new Window { Width = 1200, Height = 800, Content = view };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            var refresh = ButtonIn(view, "Refresh Diagnostics");
            var clear = ButtonIn(view, "Clear Logs");
            var save = ButtonIn(view, "Save Diagnostics");

            // Refresh: emits an operational line into the live log.
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessUiHarness.SettleAsync();
            Assert.Contains(vm.LogEntries,
                l => l.Contains("Diagnostics refreshed", System.StringComparison.Ordinal));

            // Clear: wipes the log and appends the "Logs cleared" marker.
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessUiHarness.SettleAsync();
            Assert.True(vm.LogEntries.Count == 1
                && vm.LogEntries[0].Contains("Logs cleared", System.StringComparison.Ordinal),
                $"clicking Clear Logs must reset the log to just the clear marker, got {vm.LogEntries.Count} line(s)");

            // Save: writes diagnostics.json (cwd-relative, isolated here) + logs it.
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessUiHarness.SettleAsync();
            Assert.True(System.IO.File.Exists("diagnostics.json"),
                "clicking Save Diagnostics must write diagnostics.json");
            Assert.Contains(vm.LogEntries,
                l => l.Contains("Diagnostics saved", System.StringComparison.Ordinal));

            window.Close();
        });
    }

    // G8 — LOW: ConfigureView.OnSave reloads Config from the just-written config.json.
    [AvaloniaFact]
    public async Task ConfigureView_Save_Reloads_Config_From_The_File()
    {
        await HeadlessUiHarness.InIsolatedCwdAsync(async () =>
        {
            var vm = new ConfigureViewModel();
            vm.Config.MasterGain = 0.5;

            var view = new ConfigureView { DataContext = vm };
            var window = new Window { Width = 1200, Height = 800, Content = view };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            var preSave = vm.Config;                      // the pre-save in-memory Config instance
            var save = ButtonIn(view, "Save Configuration");

            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessUiHarness.SettleAsync();

            // The OnSave handler persisted config.json then reassigned vm.Config from the
            // file: it must be a NEW reconstituted instance, not the same one left in place.
            Assert.False(ReferenceEquals(preSave, vm.Config),
                "OnSave must reload Config from config.json (a new reconstituted instance)");
            Assert.True(System.IO.File.Exists("config.json"), "Save Configuration must write config.json");
            Assert.Equal(0.5, vm.Config.MasterGain);      // the saved value round-trips through the reload

            window.Close();
        });
    }
}