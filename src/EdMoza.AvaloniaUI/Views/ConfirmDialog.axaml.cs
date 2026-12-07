using Avalonia.Controls;
using Avalonia.Interactivity;

namespace EdMoza.AvaloniaUI.Views
{
    /// <summary>
    /// Lightweight Yes/No confirmation dialog (t_f697b212) used before destructive
    /// delete actions (removing a named voice). Mirrors the codebase's existing
    /// custom-dialog pattern (<see cref="EffectDialog"/>) — a plain Window returned
    /// via <c>ShowDialog&lt;bool?&gt;</c>, true when the operator confirms Yes. No new
    /// package: it is the same Fluent Window every in-repo dialog already uses, so it
    /// inherits the gold-on-navy theme automatically. Esc / clicking "No" / the
    /// close button all yield null/false (abort), so a destructive delete only ever
    /// runs on an explicit Yes.
    /// </summary>
    public partial class ConfirmDialog : Window
    {
        private readonly ConfirmDialogModel _model;

        public ConfirmDialog() : this("")
        {
        }

        public ConfirmDialog(string? message)
        {
            _model = new ConfirmDialogModel(message ?? "");
            InitializeComponent();
            DataContext = _model;
        }

        private void OnYes(object? sender, RoutedEventArgs e) => Close(true);
        private void OnNo(object? sender, RoutedEventArgs e) => Close(false);
    }

    /// <summary>Single-string data source for <see cref="ConfirmDialog"/>.</summary>
    public sealed class ConfirmDialogModel
    {
        public ConfirmDialogModel(string message) => Message = message;
        public string Message { get; }
    }
}