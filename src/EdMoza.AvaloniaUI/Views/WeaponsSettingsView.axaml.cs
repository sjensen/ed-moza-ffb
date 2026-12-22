using Avalonia.Controls;
using Avalonia.Interactivity;
using EdMoza.AvaloniaUI.ViewModels;

namespace EdMoza.AvaloniaUI.Views
{
    /// <summary>
    /// Code-behind for the per-weapon voice surface hosted on the Voices &amp; FFB tab: the family
    /// audition buttons and the family x size Test buttons. Both route straight into the
    /// WeaponsViewModel, which owns the deterministic outcome line — this class never plays
    /// anything itself and never swallows a refusal.
    /// </summary>
    public partial class WeaponsSettingsView : UserControl
    {
        public WeaponsSettingsView()
        {
            InitializeComponent();
        }

        private WeaponsViewModel? Vm => DataContext as WeaponsViewModel;

        private void AuditionFamily(object? sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string family }) Vm?.Audition(family);
        }

        private void TestVoiceRow(object? sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: VoiceSettingRow row }) Vm?.TestVoice(row.Family, row.Size);
        }
    }
}
