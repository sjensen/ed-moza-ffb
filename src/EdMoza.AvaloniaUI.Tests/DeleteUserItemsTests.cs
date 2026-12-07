// t_f697b212 — delete user-created (and seeded) named voices and events, with full
// binding cleanup. Deleting a voice closes its editor (if open), drops it from
// Config.Voices, and cleans EVERY reference: the event/flag Config.VoiceBindings
// entries that pointed at it, which resets the bound rows to their flat primitive.
// RemoveEffect now also hardens after dropping an event by pruning the event's own
// voice binding key plus any "{eventId}:ON"/"{eventId}:OFF" status-flag transition
// bindings (shared catalog-id namespace, e.g. HeatDamage). All headless/VM-owned —
// the confirm dialog lives in the View, so the delete logic stays unit-testable.

using System.Linq;
using EdMoza.AvaloniaUI.ViewModels;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class DeleteUserItemsTests
{
    // ---- DeleteVoice: bindings cleanup --------------------------------------

    [Fact]
    public void DeleteVoice_RemovesVoice_And_Cleans_Event_And_Flag_Bindings()
    {
        var vm = new ConfigureViewModel();
        var voiceId = vm.VoiceOptions[1];   // first real voice id (after "(none)")

        // Bind the voice to a Configured-Action event row...
        var eventRow = vm.EffectItems.First(e => e.Id == "StartJump");
        eventRow.BoundVoice = voiceId;
        // ...and to every transition of a Status-Flag row (Both edge).
        var flagRow = vm.StatusFlagTriggerItems.First(f => f.Flag == "HasLatLong");
        flagRow.Edge = FlagEdge.Both.ToString();
        flagRow.BoundVoice = voiceId;
        Assert.True(vm.Config.VoiceBindings.ContainsKey(eventRow.Id));
        Assert.True(vm.Config.VoiceBindings.ContainsKey("HasLatLong:ON"));
        Assert.True(vm.Config.VoiceBindings.ContainsKey("HasLatLong:OFF"));

        var voiceItem = vm.VoiceItems.First(v => v.Id == voiceId);
        vm.DeleteVoice(voiceItem);

        // The voice is gone from Config.Voices and every dropdown.
        Assert.False(vm.Config.Voices.ContainsKey(voiceId));
        Assert.DoesNotContain(voiceId, vm.VoiceOptions);

        // Every binding that referenced it is gone.
        Assert.False(vm.Config.VoiceBindings.ContainsKey(eventRow.Id));
        Assert.False(vm.Config.VoiceBindings.ContainsKey("HasLatLong:ON"));
        Assert.False(vm.Config.VoiceBindings.ContainsKey("HasLatLong:OFF"));

        // Both rows fall back to their flat primitive.
        Assert.Equal(ConfigureViewModel.NoVoice, eventRow.BoundVoice);
        Assert.False(eventRow.VoiceIsBound);
        Assert.False(eventRow.IsVoiceType);
        Assert.Equal("sine", eventRow.TypeName);          // StartJump's flat default

        Assert.Equal(ConfigureViewModel.NoVoice, flagRow.BoundVoice);
        Assert.False(flagRow.VoiceIsBound);
        Assert.False(flagRow.IsVoiceType);
    }

    [Fact]
    public void DeleteVoice_ClosesOpenEditor_And_Removes_Newly_Added_Voice()
    {
        var vm = new ConfigureViewModel();
        var seededCount = vm.Config.Voices.Count;

        vm.AddNewVoice();                    // creates a blank voice AND opens its editor
        var newId = vm.EditorVoiceId;
        Assert.False(string.IsNullOrEmpty(newId));
        Assert.True(vm.IsVoiceEditorOpen);
        Assert.True(vm.Config.Voices.ContainsKey(newId!));

        var item = vm.VoiceItems.First(v => v.Id == newId);
        vm.DeleteVoice(item);

        // The freshly-created voice is removed and its editor closed.
        Assert.False(vm.Config.Voices.ContainsKey(newId!));
        Assert.False(vm.IsVoiceEditorOpen);
        Assert.Empty(vm.VoiceItems.Where(v => v.Id == newId));
        Assert.Equal(seededCount, vm.Config.Voices.Count);
        Assert.DoesNotContain(newId!, vm.VoiceOptions);
    }

    [Fact]
    public void DeleteVoice_Surfaces_A_Status_Message()
    {
        var vm = new ConfigureViewModel();
        string? message = null;
        vm.StatusMessageRequested += m => message = m;

        var voiceItem = vm.VoiceItems.First();
        vm.DeleteVoice(voiceItem);

        Assert.NotNull(message);
        Assert.Contains("Deleted voice", message);
    }

    // ---- RemoveEffect: hardened event cleanup --------------------------------

    [Fact]
    public void RemoveEffect_Removes_Event_And_Its_Voice_And_Flag_Transition_Bindings()
    {
        var vm = new ConfigureViewModel();
        // HeatDamage is the canonical shared-id case: an EVENTS row AND a name in the
        // status-flag catalog namespace, so its transition keys must also be pruned.
        var heatDamage = vm.Config.Effects.First(e => e.Id == "HeatDamage");
        vm.Config.VoiceBindings["HeatDamage"] = "some_voice";
        vm.Config.VoiceBindings["HeatDamage:ON"] = "some_voice";
        vm.Config.VoiceBindings["HeatDamage:OFF"] = "some_voice";

        vm.RemoveEffect(heatDamage);

        Assert.DoesNotContain(heatDamage, vm.Config.Effects);
        Assert.Empty(vm.EffectItems.Where(i => ReferenceEquals(i.Effect, heatDamage)));
        Assert.False(vm.Config.VoiceBindings.ContainsKey("HeatDamage"));
        Assert.False(vm.Config.VoiceBindings.ContainsKey("HeatDamage:ON"));
        Assert.False(vm.Config.VoiceBindings.ContainsKey("HeatDamage:OFF"));
    }
}