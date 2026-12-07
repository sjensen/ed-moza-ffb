using Avalonia.Controls;
using Avalonia.Interactivity;
using EdMoza.AvaloniaUI.ViewModels;
using System;
using System.Linq;

namespace EdMoza.AvaloniaUI.Views
{
    /// <summary>
    /// Voices &amp; FFB tab (t_5663d1d8): hosts the voice + FFB config sections moved out
    /// of the Configure tab — Master Gain, MOZA ED Events, Thrust Vectors, and the entire
    /// Configured Actions region (PRIMITIVES / VOICES / STATUS FLAGS / EVENTS). It is a
    /// pure layout move: the DataContext is the SAME <see cref="ConfigureViewModel"/> the
    /// Configure tab uses, so every TwoWay binding (and the shared logo/theme) is preserved.
    /// The static option lists / SuppressedTipConverter stay on ConfigureView (also used by
    /// the EffectDialog); the moved row templates reference them via x:Static unchanged.
    /// </summary>
    public partial class VoicesFfbView : UserControl
    {
        public VoicesFfbView()
        {
            InitializeComponent();
        }

        private void AdjustMasterGainUp(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm)
            {
                vm.Config.MasterGain = Math.Min(10, vm.Config.MasterGain + 0.1);
                MasterGainNumeric.Value = (decimal)vm.Config.MasterGain;
            }
        }

        private void AdjustMasterGainDown(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm)
            {
                vm.Config.MasterGain = Math.Max(0, vm.Config.MasterGain - 0.1);
                MasterGainNumeric.Value = (decimal)vm.Config.MasterGain;
            }
        }

        private async void AddEffect(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not ConfigureViewModel vm)
                return;

            // Primary path: the Add-Effect dialog, which lets the operator NAME the
            // Action (the journal/event name, e.g. SrvTurret:On) and configure its full
            // parameter set. Falls back to the default append only when there is no
            // owning Window to host the dialog (headless/test host).
            if (TopLevel.GetTopLevel(this) is not Window owner)
            {
                vm.AddEffect();
                return;
            }

            // The dialog must reject an Action/event name already used by another row
            // (a duplicate journal-event mapping would be ambiguous), so it is given the
            // set of ids already configured. For a CREATE there is no self to exempt.
            var existingIds = vm.Config.Effects.Select(ef => ef.Id).ToList();

            var dialog = new EffectDialog(new EffectDraft
            {
                Name = "",
                Enabled = true,
                TypeName = "sine",
                Mag = 0.5,
                DurationMs = 300,
                AxisName = "both",
                DirectionX = 0,
                DirectionY = 0,
                AttackLevel = 0.0,
                FadeLevel = 0.0,
                AttackMs = 0,
                FadeMs = 0,
            }, existingIds);

            var created = await dialog.ShowDialog<Effect?>(owner);
            if (created is not null)
                vm.AddEffect(created);
        }

        private void RemoveEffect(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm && sender is Button { Tag: Effect effect })
            {
                vm.RemoveEffect(effect);
            }
        }

        // t_e03753ef V4: per-voice ▶ Test button — raise VoiceTestRequested so
        // MainViewModel fires the whole named voice on the rig (no ED). The button
        // never blocks the UI: the fire runs on a background thread in the VM.
        private void TestVoice(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm && sender is Button { Tag: VoiceItemViewModel item })
            {
                item.RequestTest();
            }
        }

        // t_a6c644c1 V5: the Named Voices EDITOR — open/close a single voice and
        // add/remove its tracks and steps. All edits write through to Config.Voices
        // (via VoiceEditorViewModel), so after SAVE the running engine receives the
        // edited voice with no rebuild (V3 closed the production-seeding gap).

        private void OpenVoiceEditor(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm && sender is Button { Tag: VoiceItemViewModel item })
            {
                vm.OpenVoice(item.Id);
            }
        }

        // t_f697b212: Delete a named voice. Destructive — before the row is removed
        // the operator must confirm in the lightest in-repo dialog (<see cref="ConfirmDialog"/>,
        // the same custom-Window pattern as the Add-Effect dialog — no new package). The
        // Dialog only shows when there is an owning Window; a headless/test host (no window)
        // calls <see cref="ConfigureViewModel.DeleteVoice"/> directly so the delete logic
        // stays VM-owned and unit-testable. Deleting is safe while the engine runs (a
        // playing voice keeps playing until release, exactly like the Test rule) so the
        // VM never blocks on engine state.
        private async void DeleteVoice(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not ConfigureViewModel vm || sender is not Button { Tag: VoiceItemViewModel item })
                return;

            if (TopLevel.GetTopLevel(this) is not Window owner)
            {
                vm.DeleteVoice(item);
                return;
            }

            var dialog = new ConfirmDialog(
                $"Delete voice '{item.Name}'? This removes it from every event/flag assignment.");
            var confirmed = await dialog.ShowDialog<bool?>(owner);
            if (confirmed == true) vm.DeleteVoice(item);
        }

        private void CloseVoiceEditor(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm)
            {
                vm.CloseVoiceEditor();
            }
        }

        private void AddVoiceTrack(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel { VoiceEditor: { } ed })
            {
                ed.AddTrack();
            }
        }

        private void RemoveVoiceTrack(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel { VoiceEditor: { } ed }
                && sender is Button { Tag: VoiceTrackEditorViewModel track })
            {
                ed.RemoveTrack(track);
            }
        }

        private void AddVoiceStep(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel { VoiceEditor: { } ed }
                && sender is Button { Tag: VoiceTrackEditorViewModel track })
            {
                track.AddStep();
            }
        }

        private void RemoveVoiceStep(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel { VoiceEditor: { } ed }
                && sender is Button { Tag: VoiceStepEditorViewModel step }
                && step.Track is { } track)
            {
                track.RemoveStep(step);
            }
        }

        // ---- Add-new-voice + editor Test/Cancel/Save + per-row Test -------------

        // t_addnewvoice: create a brand-new BLANK voice (empty chain) and open it in
        // the editor ready to build. It lands in Config.Voices, the voices list, and
        // every voice-assignment dropdown; it persists when the operator saves.
        private void AddVoice(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm)
            {
                vm.AddNewVoice();
            }
        }

        // t_addnewvoice: the editor's Test button — fire the voice as it CURRENTLY sits
        // (edits are write-through), so the operator feels the in-progress build.
        private void TestVoiceEditor(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm)
            {
                vm.RequestVoiceEditorTest();
            }
        }

        // t_addnewvoice: the editor's Save button — commit + persist the edited voice.
        private void SaveVoiceEditor(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm)
            {
                vm.SaveVoiceEditor();
            }
        }

        // t_addnewvoice: the editor's Cancel button — close DISCARDING unsaved edits.
        private void CancelVoiceEditor(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm)
            {
                vm.CancelVoiceEditor();
            }
        }

        // Per-row ▶ Test — an EVENTS (Configured Action) row: a voice-bound row fires
        // the whole bound voice; a flat row fires its current effect. Windows to the
        // same voice-test write path the per-voice Test button uses (no ED needed).
        private void TestAction(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm
                && sender is Button { Tag: EffectItemViewModel item })
            {
                item.RequestTest();
            }
        }

        // Per-row ▶ Test — a STATUS-FLAG Trigger row: same semantics as TestAction.
        private void TestFlag(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ConfigureViewModel vm
                && sender is Button { Tag: StatusFlagTriggerItemViewModel item })
            {
                item.RequestTest();
            }
        }
    }
}