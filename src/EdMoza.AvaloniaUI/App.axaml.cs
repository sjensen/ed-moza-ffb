using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;

namespace EdMoza.AvaloniaUI
{
    public class App : Application
    {
        public App()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                // Recovery supervisor armed for production: if the MOZA base is not
                // enumerated during the ~5s Start window (or a send failure kills the
                // write path), the VM re-attempts the base-open + router re-attach on
                // this slow cadence so device writes resume MID-SESSION (t_be6c148d).
                // uiDispatch marshals the recovery-supervisor/ErrorHandler UI updates
                // (status bar, live log) onto the Avalonia UI thread — a background
                // ObservableCollection append racing the UI's enumeration is the
                // fea5737 rig-crash class, so every mutation runs on the UI thread
                // (inline when already there, posted otherwise).
                var vm = new MainViewModel(
                    writeRecoveryInterval: System.TimeSpan.FromMilliseconds(2500),
                    // v3.5 ED auto-connect supervisor cadence: the GUI keeps polling
                    // (on this cadence) for a just-launched Elite Dangerous process +
                    // live journal, and auto-starts the engine once both are present —
                    // the same Start a manual click would do. Until detected the status
                    // reads RED 'not connected — waiting for Elite Dangerous'.
                    autoConnectInterval: System.TimeSpan.FromMilliseconds(2500),
                    uiDispatch: a =>
                    {
                        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) a();
                        else Avalonia.Threading.Dispatcher.UIThread.Post(a);
                    });
                // Auto-load the last-saved settings on UI start (persist card):
                // surfaces saved "Configured Actions" at startup, not just the
                // default catalog. Edits thereafter apply LIVE regardless of save
                // state; Save is explicit persistence only. The banner shows what is active.
                vm.LoadStartup();
                // t_ed5f8a7b: check for updates once at app start (production only), plus
                // the manual "Check for Updates" button on the Diagnostics tab. Fire-and-
                // forget — the GUI keeps working while the (private-repo) feed is polled.
                _ = vm.RunUpdateCheckAsync();
                desktop.MainWindow = new MainWindow
                {
                    DataContext = vm
                };
                // W12 (t_ea1c11b8): a second launch may have raised while this window
                // was still initialising — bring it forward now that it exists. The
                // raise is consumed exactly once.
                if (SingleInstanceGuard.ConsumePendingRaise())
                {
                    desktop.MainWindow.Show();
                    desktop.MainWindow.Activate();
                    desktop.MainWindow.Topmost = true;
                    desktop.MainWindow.Topmost = false;
                }
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}