using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using EdMoza.AvaloniaUI.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace EdMoza.AvaloniaUI.Views
{
    public partial class ConfigureView : UserControl
    {
        /// <summary>The selectable EffectType names, in the order the Type column shows.
        /// Must match the string→enum mapping in <see cref="EffectItemViewModel.TypeFromName"/>.
        /// Kept here (not hardcoded in XAML) so the ComboBox can bind an ItemsSource of
        /// plain strings — a real value to show, never a blank/placeholder cell. Shared by
        /// the Configured-Actions tables hosted on the Voices &amp; FFB tab (VoicesFfbView)
        /// and the EffectDialog's Type dropdown.</summary>
        public static IReadOnlyList<string> EffectTypeOptions { get; } = new[]
        {
            "constant", "ramp", "square", "sine", "triangle",
            "sawtoothUp", "sawtoothDown", "spring", "damper", "inertia", "friction"
        };

        /// <summary>The selectable Axis names — mirrors the string→enum mapping in
        /// <see cref="EffectItemViewModel.AxisFromName"/>. Shared by the Configured-Actions
        /// tables on the Voices &amp; FFB tab and the EffectDialog's Axis dropdown.</summary>
        public static IReadOnlyList<string> EffectAxisOptions { get; } = new[]
        {
            "x", "y", "both"
        };

        /// <summary>t_b3e5a391: the selectable Status-flag trigger edges — mirrors the
        /// string→enum mapping in <see cref="StatusFlagTriggerItemViewModel.Edge"/>.</summary>
        public static IReadOnlyList<string> FlagEdgeOptions { get; } = new[]
        {
            "Set", "Cleared", "Both"
        };

        /// <summary>t_174e6060: the canonical engine log-level strings, in ascending
        /// rank order (mirrors FileLogSink.Rank: debug=0, info=1, warn=2, error=3).
        /// The sink also accepts "warning" as an alias of "warn", but the combo
        /// presents ONLY the canonical four so the persisted value ("warn" default
        /// after the quiet-logs change) always matches a listed item. STRINGS, not
        /// ComboBoxItem controls — SelectedItem is bound to Config.Logging.Level
        /// (a string), and a ComboBoxItem instance can never equal it.</summary>
        public static IReadOnlyList<string> LogLevelOptions { get; } = new[]
        {
            "debug", "info", "warn", "error"
        };

        /// <summary>t_c2893dab / t_85278799: tooltip for a Configured-Actions row. When the row is
        /// suppressed (a MOZA ED event covers this effect by default and the operator has NOT
        /// taken it over) the tip explains WHY the row is greyed out; otherwise it is empty.
        /// Referenced by the Configured-Actions row templates hosted on the Voices &amp; FFB tab.</summary>
        public static IValueConverter SuppressedTipConverter { get; } = new SuppressedTipValueConverter();

        private sealed class SuppressedTipValueConverter : IValueConverter
        {
            public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
                => value is true
                    ? "Suppressed — a MOZA ED event covers this effect by default. MOZA fires it natively, so our matching recipe is omitted to avoid double FFB. Enable the toggle to take it over with our engine."
                    : null;

            public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
                => throw new NotSupportedException();
        }

        public ConfigureView()
        {
            InitializeComponent();
        }

        private async void BrowseTelemetryDir(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not ConfigureViewModel vm)
                return;

            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
                return;

            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Telemetry Directory"
            });

            if (folders.Count > 0)
            {
                TelemetryDirTextBox.Text = folders[0].Path.LocalPath;
            }
        }

        private async void BrowseLogFile(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not ConfigureViewModel vm)
                return;

            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
                return;

            // A SAVE picker (not a folder picker) because the LoggingConfig.File is a
            // full FILE path: the dialog lets the user navigate to a folder AND
            // choose/append the filename, so path mistakes are impossible.
            var saved = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Choose Log File",
                SuggestedFileName = FileNameHint(vm.Config.Logging.File)
            });

            if (saved is not null && saved.Path is not null)
            {
                LogFileTextBox.Text = saved.Path.LocalPath;   // two-way binding persists it
            }
        }

        /// <summary>Derive a default filename from the current log path (the last path
        /// segment) so the save dialog opens pre-filled rather than blank.</summary>
        private static string FileNameHint(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "bridge.log";
            var trimmed = path.Trim();
            int i = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
            if (i < 0 || i >= trimmed.Length - 1) return trimmed.Length == 0 ? "bridge.log" : trimmed;
            return trimmed.Substring(i + 1);
        }

        private void OnSave(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm)
            {
                if (vm.Save(ConfigPaths.ResolveConfigFile(null)))
                {
                    // Save succeeded - reload from file (resolve the same default
                    // path the save used, so a read-only Program Files install
                    // still round-trips via its user-writable config home).
                    try
                    {
                        var cfgPath = ConfigPaths.ResolveConfigFile(null);
                        if (File.Exists(cfgPath))
                        {
                            var json = File.ReadAllText(cfgPath);
                            vm.Config = Config.FromPersistedJson(json, out _);   // t_c2cc76f5 legacy-migration guard
                        }
                    }
                    catch
                    {
                        // Keep current config if reload fails
                    }
                }
            }
        }

        // ---- Profiles (t_40ff8d10) ------------------------------------------
        // The handlers call ConfigureViewModel directly; loading a profile swaps the
        // shared Config, and the MainWindow refresh tick's PollConfigChanges notices
        // the running engine now diverges from _appliedJson and live-applies it (the
        // existing ApplyLiveConfig path — no full manual restart required).

        private static ConfigureViewModel? Cfg(object? sender) => (sender as Control)?.DataContext as ConfigureViewModel;

        private void LoadProfile_Click(object? sender, RoutedEventArgs e)
        {
            if (Cfg(sender) is not { } vm) return;
            var name = vm.SelectedProfileName;
            if (string.IsNullOrWhiteSpace(name))
            {
                ProfileStatusText.Text = "Select a profile to load.";
                return;
            }
            ProfileStatusText.Text = vm.LoadProfile(name) ? $"Loaded profile '{name}'." : vm.ErrorMessage;
            ClearProfileError(vm);
        }

        private void DeleteProfile_Click(object? sender, RoutedEventArgs e)
        {
            if (Cfg(sender) is not { } vm) return;
            var name = vm.SelectedProfileName;
            if (string.IsNullOrWhiteSpace(name))
            {
                ProfileStatusText.Text = "Select a profile to delete.";
                return;
            }
            ProfileStatusText.Text = vm.DeleteProfile(name) ? $"Deleted profile '{name}'." : vm.ErrorMessage;
            ClearProfileError(vm);
        }

        private void SaveProfile_Click(object? sender, RoutedEventArgs e)
        {
            if (Cfg(sender) is not { } vm) return;
            var name = NewProfileNameTextBox?.Text ?? "";
            ProfileStatusText.Text = vm.SaveProfile(name) ? $"Saved profile '{name}'. You can now switch to it at any time." : vm.ErrorMessage;
            ClearProfileError(vm);
        }

        /// <summary>The ConfigureViewModel raises IsErrorVisible for profile failures too;
        /// that drives the same red strip as config-save errors, so surface it here.</summary>
        private static void ClearProfileError(ConfigureViewModel vm)
        {
            if (vm.IsErrorVisible)
            {
                vm.IsErrorVisible = false;
            }
        }
    }
}