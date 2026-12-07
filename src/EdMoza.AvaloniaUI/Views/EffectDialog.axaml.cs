using Avalonia.Controls;
using Avalonia.Interactivity;
using EdMoza.AvaloniaUI.ViewModels;
using System;
using System.Collections.Generic;

namespace EdMoza.AvaloniaUI.Views
{
    /// <summary>
    /// Add-Effect dialog. Collects the operator's ACTION (the journal/event name,
    /// e.g. "SrvTurret:On") plus the full parameter set (enabled, type, magnitude,
    /// duration, axis, direction, envelope) and, on Add, emits the frozen SDD-8
    /// <see cref="Effect"/> via <c>ShowDialog&lt;Effect?&gt;</c>. Cancel returns null.
    /// The dialog rejects a blank Action AND (when <see cref="ExistingIds"/> is set,
    /// as the Configure view always does) an Action already used by another row, so a
    /// duplicate journal-event mapping can never be created.
    /// </summary>
    public partial class EffectDialog : Window
    {
        /// <summary>The set of Action/id values already configured (other rows), used
        /// to block a duplicate Action/event name in-dialog. Empty when unknown.</summary>
        public IReadOnlyCollection<string> ExistingIds { get; }

        /// <summary>When editing an existing effect, its own id is exempt from the
        /// duplicate check (the operator may keep it unchanged).</summary>
        public string? SelfId { get; }

        public EffectDialog()
        {
            ExistingIds = Array.Empty<string>();
            SelfId = null;
            InitializeComponent();
        }

        /// <summary>Constructs the dialog bound to the given editable draft.</summary>
        public EffectDialog(EffectDraft draft) : this()
        {
            DataContext = draft ?? new EffectDraft();
        }

        /// <summary>Constructs the dialog for a CREATE (Add) flow with the set of ids
        /// already configured, so the Action/event name must be non-blank AND unique.</summary>
        public EffectDialog(EffectDraft draft, IReadOnlyCollection<string>? existingIds, string? selfId = null) : this()
        {
            ExistingIds = existingIds ?? Array.Empty<string>();
            SelfId = selfId;
            DataContext = draft ?? new EffectDraft();
        }

        private void OnCancel(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }

        private void OnAdd(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not EffectDraft draft)
            {
                Close(null);
                return;
            }

            if (draft.Validate(out var error, ExistingIds, SelfId))
            {
                Close(draft.ToEffect());
            }
            else
            {
                draft.DialogError = error;
                if (ErrorText is not null) ErrorText.IsVisible = true;
            }
        }
    }
}