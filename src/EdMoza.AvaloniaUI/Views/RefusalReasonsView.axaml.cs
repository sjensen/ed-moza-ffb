using Avalonia.Controls;
using Avalonia.Interactivity;
using EdMoza.AvaloniaUI.ViewModels;

namespace EdMoza.AvaloniaUI.Views
{
    public partial class RefusalReasonsView : UserControl
    {
        public RefusalReasonsView()
        {
            InitializeComponent();
        }

        // Clears only the runtime's attribution-refusal buffer; engine state is untouched.
        private void Clear_Click(object? sender, RoutedEventArgs e)
        {
            if (DataContext is WeaponsViewModel vm) vm.ClearRefusals();
        }
    }
}
