using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using EdMoza.AvaloniaUI.ViewModels;

namespace EdMoza.AvaloniaUI.Views
{
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer _refreshTimer;

        public MainWindow()
        {
            InitializeComponent();
            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _refreshTimer.Tick += (_, _) => RefreshTick();
            // The tick always runs so silent field edits are reconciled LIVE
            // (PollConfigChanges) whether or not the engine is running — this is
            // what makes config edits apply without a Save.
            _refreshTimer.Start();
        }

        private MainViewModel? Vm => DataContext as MainViewModel;

        private void StartButton_Click(object? sender, RoutedEventArgs e)
        {
            if (Vm is null) return;
            if (Vm.Start())
            {
                StartButton.IsEnabled = false;
                StopButton.IsEnabled = true;
            }
        }

        private void StopButton_Click(object? sender, RoutedEventArgs e)
        {
            StopEngine();
        }

        /// <summary>
        /// W18 (t_4e2c3eaa / R2 §R2.5): the always-visible STOP ALL FORCES panic control. Hands the
        /// press to the view-model, which releases every held weapon voice through the live runtime
        /// and asks the base for FfbControl(StopAll) — never a silent no-op: the outcome lands on
        /// the status bar and in the Diagnostics readout.
        /// </summary>
        private void StopAllForcesButton_Click(object? sender, RoutedEventArgs e)
        {
            Vm?.StopAllForces();
        }

        private void RefreshTick()
        {
            if (Vm is null) return;
            // Reconcile live-edit/dirty/banner state on every tick; if the engine
            // is running and the in-memory config changed, this pushes the change
            // to the engine WITHOUT any save. Persistence stays on Save only.
            Vm.PollConfigChanges();
            if (Vm.IsRunning)
            {
                Vm.RefreshDiagnostics();
            }
            // The Weapons panel always refreshes: pre-load it shows "waiting for
            // engine", and once the runtime is up every value comes from the live
            // snapshot (W15 t_e07ce1c5).
            Vm.RefreshWeapons();
        }

        private void StopEngine()
        {
            Vm?.Stop();
            StartButton.IsEnabled = true;
            StopButton.IsEnabled = false;
        }

        protected override void OnClosed(EventArgs e)
        {
            _refreshTimer.Stop();
            Vm?.Stop();   // tear down the engine when the window closes
            base.OnClosed(e);
        }

        private void SaveButton_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.Save();
            }
        }

        private void LoadButton_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.Load();
            }
        }

        private void ResetButton_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.Reset();
            }
        }

        // Defect t_47353748: Export/Import previously wrote/read hardcoded
        // cwd-relative files with no browse dialog, so the operator could never
        // choose or locate the file. Now each button opens a native file picker
        // (Save-As for Export, Open for Import) and hands the chosen path to
        // the parameterized VM methods.
        private async void ExportButton_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not MainViewModel vm)
                return;

            var saved = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Configuration",
                SuggestedFileName = "config.export.json",
                DefaultExtension = "json",
                ShowOverwritePrompt = true
            });

            if (saved is not null && saved.Path is not null)
            {
                vm.ExportTo(saved.Path.LocalPath);
            }
        }

        private async void ImportButton_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not MainViewModel vm)
                return;

            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import Configuration"
            });

            if (picked.Count > 0 && picked[0].Path is not null)
            {
                vm.ImportFrom(picked[0].Path.LocalPath);
            }
        }
    }
}