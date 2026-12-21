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
        /// never a second engine — but the refusal is VISIBLE: it is written to the
        /// durable app log and shown to the operator (t_1613ac09; the raise alone was
        /// silent when it failed, so nothing appeared to happen).</summary>
        internal static int EntryPoint(SingleInstanceGuard guard, Func<int> runApp)
            => EntryPoint(guard, runApp, LaunchRefusalReporter.CreateDefault());

        /// <summary>Same decision with an injected refusal reporter (tests capture
        /// the message instead of opening a real dialog).</summary>
        internal static int EntryPoint(SingleInstanceGuard guard, Func<int> runApp,
                                       LaunchRefusalReporter refusal)
        {
            if (!guard.IsFirstInstance)
            {
                // Raise() reports whether the running instance actually acknowledged
                // the signal, so the operator is told the truth either way.
                bool windowRaised = guard.Raise();
                refusal.Report(windowRaised);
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
