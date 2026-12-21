using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using EdMoza.AvaloniaUI.ViewModels;

namespace EdMoza.AvaloniaUI.Views
{
    public partial class DiagnosticsView : UserControl
    {
        // Live-log tailing: a short timer drives the auto-scroll so the pane stays
        // pinned to the newest line while Follow is on. Matching MainWindow's
        // DispatcherTimer pattern (the app already polls diagnostics on a timer),
        // this keeps the geometry logic in the view while the VM owns the follow
        // state and the "content changed" signal (see MainViewModel.LogTailRevision).
        private readonly DispatcherTimer _tailTimer;

        public DiagnosticsView()
        {
            InitializeComponent();
            _tailTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _tailTimer.Tick += (_, _) => TailIfFollowing();
            _tailTimer.Start();
        }

        private void RefreshDiagnostics_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.RefreshDiagnostics();
                vm.EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Diagnostics refreshed");
            }
        }

        private void ClearLogs_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.ClearLog();
            }
        }

        /// <summary>
        /// W18 (t_4e2c3eaa / R2 §R2.5): STOP ALL FORCES. Releases every held weapon voice through the
        /// live weapons runtime and emits FfbControl(StopAll); the runtime's own record of the press
        /// is rendered next to the button.
        /// </summary>
        private void StopAllForces_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.StopAllForces();
            }
        }

        private void SaveDiagnostics_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.SaveDiagnostics();
                vm.EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Diagnostics saved to file");
            }
        }

        // ---- t_ed5f8a7b AUTO-UPDATE: check now + install now (binds to the
        // MainViewModel update state; both run on worker threads so the UI stays live).
        private async void CheckForUpdates_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not MainViewModel vm) return;
            await vm.RunUpdateCheckAsync();
            vm.EmitLogLine($"[{DateTime.Now:HH:mm:ss}] Update check complete ({vm.UpdateStatusText})");
        }

        private async void InstallUpdate_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not MainViewModel vm) return;
            // One-click install: download → verify → extract → preserve config → launch
            // the new build and exit the current process (production launch+exit path).
            await vm.RunUpdateInstallAsync(launchNewBuild: true);
        }

        // ---- Live-log auto-scroll (tail) -------------------------------
        // TailIfFollowing runs on a short timer and keeps the pane pinned to the
        // newest line while Follow is ON — but only while the user is parked at the
        // bottom, so scrolling UP to read history is never yanked back down.
        //   * _pinnedToEnd  — "the user is at the newest line". Starts TRUE so an
        //     already-overflowing backlog pins to the bottom the moment the tab
        //     opens (its initial offset 0 == TOP, which is exactly the defect here).
        //   * A deliberate scroll-UP is detected by the offset dropping BELOW where
        //     the previous pass left it (content growing at the bottom keeps the
        //     offset put, so growth alone never misreads as a manual scroll-up).
        //   * Turning the Follow toggle ON re-pins immediately.
        private bool _pinnedToEnd = true;
        private int _lastTailRevision = -1;
        private bool _lastFollow;
        private double _lastOffset;

        /// <summary>
        /// Runs one live-log tail decision (pin-to-end while following, pause on manual
        /// scroll-away). The shipped view invokes this from an internal 200ms timer; the
        /// headless UI harness invokes it directly as the deterministic render seam
        /// (card t_e374cd37) so a test need not wait on wall-clock timer ticks. Same code
        /// path, same ScrollViewer, same follow state.
        /// </summary>
        public void TailIfFollowing()
        {
            if (DataContext is not MainViewModel vm)
                return;

            double max = LogScroll.ScrollBarMaximum.Y;
            double offset = LogScroll.Offset.Y;
            bool atBottom = max <= 0.0 || offset >= max - 1.0;

            // The user (re)enabled Follow — pin to the newest line right away.
            if (vm.FollowLiveLog && !_lastFollow)
            {
                _lastFollow = true;
                _pinnedToEnd = true;
                _lastTailRevision = vm.LogTailRevision;
                LogScroll.ScrollToEnd();
                _lastOffset = LogScroll.Offset.Y;
                return;
            }
            _lastFollow = vm.FollowLiveLog;

            bool newContent = vm.LogTailRevision != _lastTailRevision;
            if (newContent)
                _lastTailRevision = vm.LogTailRevision;

            // Manual scroll-UP: the offset dropped below where a preceding pass
            // left it (content growth keeps the offset put, so this is a real
            // user scroll). Reading history then survives new streamed lines.
            if (offset < _lastOffset - 1.0)
                _pinnedToEnd = false;
            else if (atBottom)
                _pinnedToEnd = true; // user scrolled back to the newest line

            _lastOffset = offset;

            if (vm.FollowLiveLog && _pinnedToEnd && newContent)
                LogScroll.ScrollToEnd();
        }
    }
}
