using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using System;

namespace EdMoza.AvaloniaUI
{
    class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // W12 single-instance guard (t_ea1c11b8): one bridge only. A second
            // launch exits 0 inside EntryPoint — the app (and therefore any
            // engine/device allocation) is never constructed.
            using var guard = new SingleInstanceGuard();
            return EntryPoint(guard, () => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args));
        }

        /// <summary>The single-instance decision seam, testable in-process: the app
        /// body (the ONLY place an engine/device is allocated) runs solely for the
        /// first instance. A second launch raises the running window and exits 0 —
        /// quietly, with no second engine.</summary>
        internal static int EntryPoint(SingleInstanceGuard guard, Func<int> runApp)
        {
            if (!guard.IsFirstInstance)
            {
                guard.Raise();   // best-effort: bring the running window forward
                return 0;        // exit quietly — never a second engine/device
            }
            // When a second launch happens AFTER startup, the watcher fires on its
            // own thread — hop to the UI thread and activate the existing window.
            guard.BringToFront = () => Dispatcher.UIThread.Post(() =>
            {
                if (Application.Current?.ApplicationLifetime
                        is IClassicDesktopStyleApplicationLifetime { MainWindow: { } w })
                {
                    w.Show();
                    w.Activate();
                    w.Topmost = true;   // force over other windows, then release
                    w.Topmost = false;
                }
            });
            return runApp();
        }

        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .WithInterFont();
    }
}
