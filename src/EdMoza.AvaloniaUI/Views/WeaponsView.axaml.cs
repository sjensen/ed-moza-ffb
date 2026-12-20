using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using System.ComponentModel;
using EdMoza.AvaloniaUI.ViewModels;

namespace EdMoza.AvaloniaUI.Views
{
    /// <summary>
    /// W15 (t_e07ce1c5): code-behind for the Weapons panel. Owns only presentation wiring —
    /// the badge color and the reason/hint visibility are driven from the live snapshot via
    /// the WeaponsViewModel's property changes; every value itself still comes from the
    /// runtime/Config through the VM. Clicks route straight into the VM (same no-library
    /// pattern as VoicesFfbView).
    /// </summary>
    public partial class WeaponsView : UserControl
    {
        private static readonly IBrush ActiveBrush =
            new SolidColorBrush(Color.Parse("#1E7A34"));
        private static readonly IBrush OffBrush =
            new SolidColorBrush(Color.Parse("#8A2020"));
        private static readonly IBrush WaitBrush =
            new SolidColorBrush(Color.Parse("#7A6420"));

        private WeaponsViewModel? _vm;

        public WeaponsView()
        {
            InitializeComponent();
            DataContextChanged += (_, _) => AttachVm(DataContext as WeaponsViewModel);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            AttachVm(DataContext as WeaponsViewModel);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = null;
        }

        private void AttachVm(WeaponsViewModel? vm)
        {
            if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = vm;
            if (_vm is not null)
            {
                _vm.PropertyChanged += OnVmPropertyChanged;
                PaintFromVm(); // catch up with whatever the VM already holds
            }
        }

        private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(WeaponsViewModel.EngineStateText)
                || e.PropertyName == nameof(WeaponsViewModel.IsActive)
                || e.PropertyName == nameof(WeaponsViewModel.IsOff)
                || e.PropertyName == nameof(WeaponsViewModel.IsWaitingForEngine)
                || e.PropertyName == nameof(WeaponsViewModel.OffReason))
            {
                PaintFromVm();
            }
        }

        private void PaintFromVm()
        {
            var vm = _vm;
            if (vm is null || WeaponsStatusText is null) return;

            WeaponsStatusText.Text = vm.EngineStateText;
            StatusBadge.Background = vm.IsActive ? ActiveBrush
                : vm.IsWaitingForEngine ? WaitBrush
                : OffBrush;
            WeaponsWaitHint.IsVisible = vm.IsWaitingForEngine;
            WeaponsOffReason.IsVisible = vm.IsOff;
            WeaponsOffReason.Text = vm.OffReason;
        }

        private void AuditionFamily(object? sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string family }) _vm?.Audition(family);
        }

        private void ResetCounters(object? sender, RoutedEventArgs e) => _vm?.ResetCounters();
    }
}