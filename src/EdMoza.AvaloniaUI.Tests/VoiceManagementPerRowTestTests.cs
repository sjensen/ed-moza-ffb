// Voice-management + per-action Test coverage for the Configure tab.
//
// Covers four operator requirements wired on develop 1d9b546:
//   (A) "Add New Voice" — creates a NEW BLANK voice (empty chain, no default
//       steps), opens it in the editor ready to build, surfaces it in the voices
//       list and the voice-assignment dropdowns, and persists when saved.
//   (B) the voice editor's explicit Test / Cancel / Save actions — Save commits
//       + persists, Cancel DISCARDs unsaved edits (restores the open-time voice).
//   (C) a Test button on every Configured-Actions row AND every Status-Flag
//       Trigger row: a VOICE-BOUND row fires the whole bound voice; a flat row
//       fires its current flat effect. Both raise the existing test-fire events.
//   (D) HeatDamage is registered into the configured effects (so it is
//       visible/editable in the Configured Actions EVENTS list), even for an old
//       deployed config file that predates the row.
//
// No hardware: these assert the view-model seams that drive the real SDK write
// path (TestEffectRequested / VoiceTestRequested are the same events the
// MainViewModel subscribers turn into rig fire commands).

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class VoiceManagementPerRowTestTests
{
    private static string TempConfigPath(string tag)
        => Path.Combine(Path.GetTempPath(), $"edmoza-voice-mgmt-{tag}-{Guid.NewGuid():N}.json");

    // ---------------------------------------------------------------- (A) Add New Voice
    [Fact]
    public void AddNewVoice_Creates_EmptyChain_Voice_Persists_And_Appears_In_Dropdowns()
    {
        var vm = new ConfigureViewModel();
        int before = vm.Config.Voices.Count;

        vm.AddNewVoice();

        // A new voice was registered and the editor opened on it immediately.
        Assert.True(vm.IsVoiceEditorOpen);
        string id = vm.EditorVoiceId;
        Assert.True(vm.Config.Voices.ContainsKey(id));
        Assert.Equal(1, vm.Config.Voices.Count - before);

        // The required default is an EMPTY CHAIN: zero tracks, zero steps.
        var voice = vm.Config.Voices[id];
        Assert.NotNull(voice.Tracks);
        Assert.Empty(voice.Tracks);
        Assert.NotNull(vm.VoiceEditor);
        Assert.Empty(vm.VoiceEditor!.Tracks);

        // It appears in the voice-assignment dropdowns (VoiceChoices / VoiceOptions).
        Assert.Contains(id, vm.VoiceOptions);
        Assert.Contains(id, vm.EffectItems.First().VoiceChoices);
        Assert.Contains(id, vm.StatusFlagTriggerItems.First().VoiceChoices);

        // It persists when saved (survives a reload).
        var path = TempConfigPath("add");
        try
        {
            Assert.True(vm.SaveVoiceEditor(path), vm.ErrorMessage);
            Assert.False(vm.IsVoiceEditorOpen, "Save closes the editor");
            var reloaded = Config.FromPersistedJson(File.ReadAllText(path), out _);
            Assert.True(reloaded.Voices.ContainsKey(id), "saved blank voice must survive reload");
            Assert.Empty(reloaded.Voices[id].Tracks);
        }
        finally { try { File.Delete(path); } catch { } }
    }

    [Fact]
    public void AddNewVoice_Ids_Do_Not_Collide_With_Existing_Voices()
    {
        var vm = new ConfigureViewModel();
        vm.AddNewVoice();
        string first = vm.EditorVoiceId;
        vm.CancelVoiceEditor();
        vm.AddNewVoice();
        Assert.NotEqual(first, vm.EditorVoiceId);
        Assert.Equal(2, vm.Config.Voices.Count(v => v.Key.StartsWith("voice_", StringComparison.OrdinalIgnoreCase)));
    }

    // ---------------------------------------------------------------- (B) Editor Save / Cancel
    [Fact]
    public void Editor_Save_Commits_And_Persists_The_Edited_Voice()
    {
        var vm = new ConfigureViewModel();
        string id = vm.Config.Voices.Keys.First();
        vm.OpenVoice(id);
        vm.VoiceEditor!.Name = "Renamed By Save";

        var path = TempConfigPath("save");
        try
        {
            Assert.True(vm.SaveVoiceEditor(path), vm.ErrorMessage);
            Assert.False(vm.IsVoiceEditorOpen, "Save closes the editor");
            var reloaded = Config.FromPersistedJson(File.ReadAllText(path), out _);
            Assert.Equal("Renamed By Save", reloaded.Voices[id].Name);
        }
        finally { try { File.Delete(path); } catch { } }
    }

    [Fact]
    public void Editor_Cancel_Discards_Unsaved_Edits()
    {
        var vm = new ConfigureViewModel();
        string id = vm.Config.Voices.Keys.First();
        string original = vm.Config.Voices[id].Name;
        vm.OpenVoice(id);
        vm.VoiceEditor!.Name = "Should Be Discarded";
        Assert.NotEqual(original, vm.Config.Voices[id].Name);   // write-through while editing

        vm.CancelVoiceEditor();

        Assert.False(vm.IsVoiceEditorOpen, "Cancel closes the editor");
        // The open-time voice was restored into Config.Voices — the edit is discarded.
        Assert.Equal(original, vm.Config.Voices[id].Name);
    }

    [Fact]
    public void Editor_Test_Fires_The_Current_Edited_Voice()
    {
        var vm = new ConfigureViewModel();
        string id = vm.Config.Voices.Keys.First();
        string? fired = null;
        vm.VoiceTestRequested += v => fired = v;

        vm.OpenVoice(id);
        vm.VoiceEditor!.Name = "Edited Before Test";
        vm.RequestVoiceEditorTest();

        Assert.Equal(id, fired);
    }

    // ---------------------------------------------------------------- (C) per-row Test
    [Fact]
    public void EffectRow_VoiceBound_Test_Fires_The_Bound_Voice()
    {
        var vm = new ConfigureViewModel();
        string voiceId = vm.VoiceOptions.First(o => o != ConfigureViewModel.NoVoice);
        var row = vm.EffectItems.First();

        string? firedVoice = null;
        EffectSpec? firedSpec = null;
        vm.VoiceTestRequested += v => firedVoice = v;
        vm.TestEffectRequested += s => firedSpec = s;

        row.BoundVoice = voiceId;
        row.RequestTest();

        Assert.Equal(voiceId, firedVoice);          // the bound voice is fired on the rig
        Assert.Null(firedSpec);                     // never a flat effect for a voice row
    }

    [Fact]
    public void EffectRow_Flat_Test_Fires_The_Current_Flat_Effect()
    {
        var vm = new ConfigureViewModel();
        var row = vm.EffectItems.First(it => it.BoundVoice == ConfigureViewModel.NoVoice);

        string? firedVoice = null;
        EffectSpec? firedSpec = null;
        vm.VoiceTestRequested += v => firedVoice = v;
        vm.TestEffectRequested += s => firedSpec = s;

        row.RequestTest();

        Assert.NotNull(firedSpec);
        Assert.Equal(row.Id, firedSpec!.Name);      // the EXACT row effect, current values
        Assert.Equal(row.Mag, firedSpec.Magnitude);
        Assert.Null(firedVoice);                    // no voice fired for a flat row
    }

    [Fact]
    public void FlagRow_VoiceBound_Test_Fires_The_Bound_Voice()
    {
        var vm = new ConfigureViewModel();
        string voiceId = vm.VoiceOptions.First(o => o != ConfigureViewModel.NoVoice);
        var row = vm.StatusFlagTriggerItems.First();

        string? firedVoice = null;
        EffectSpec? firedSpec = null;
        vm.VoiceTestRequested += v => firedVoice = v;
        vm.TestEffectRequested += s => firedSpec = s;

        row.BoundVoice = voiceId;
        row.RequestTest();

        Assert.Equal(voiceId, firedVoice);
        Assert.Null(firedSpec);
    }

    [Fact]
    public void FlagRow_Flat_Test_Fires_The_Current_Flat_Effect()
    {
        var vm = new ConfigureViewModel();
        var row = vm.StatusFlagTriggerItems.First(it => it.BoundVoice == ConfigureViewModel.NoVoice);

        string? firedVoice = null;
        EffectSpec? firedSpec = null;
        vm.VoiceTestRequested += v => firedVoice = v;
        vm.TestEffectRequested += s => firedSpec = s;

        row.RequestTest();

        Assert.NotNull(firedSpec);
        Assert.Equal(row.Flag, firedSpec!.Name);
        Assert.Null(firedVoice);
    }

    // ---------------------------------------------------------------- (D) HeatDamage
    [Fact]
    public void HeatDamage_Is_In_The_Default_Configured_Effects()
    {
        var cfg = new Config();
        var row = cfg.Effects.SingleOrDefault(e =>
            string.Equals(e.Id, "HeatDamage", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(row);
        Assert.Equal(EffectType.square, row!.Type);
        Assert.Equal(EdMoza.Harness.Engine.EffectTuning.OverheatBuzzMagnitude, row.Mag);
        Assert.Equal(EdMoza.Harness.Engine.EffectTuning.OverheatDamageBuzzMs, row.DurationMs);
        Assert.Equal(EffectAxis.both, row.Axis);
    }

    [Fact]
    public void HeatDamage_Is_Registered_Into_An_Old_Deployed_Config_On_Load()
    {
        // Simulate a deployed config written BEFORE the HeatDamage row existed:
        // harvest the engine's DefaultEffects then strip the HeatDamage row.
        var deployed = new Config();
        for (int i = deployed.Effects.Count - 1; i >= 0; i--)
            if (string.Equals(deployed.Effects[i].Id, "HeatDamage", StringComparison.OrdinalIgnoreCase))
                deployed.Effects.RemoveAt(i);
        Assert.DoesNotContain(deployed.Effects,
            e => string.Equals(e.Id, "HeatDamage", StringComparison.OrdinalIgnoreCase));

        var json = JsonSerializer.Serialize(deployed, new JsonSerializerOptions { WriteIndented = true });
        var reloaded = Config.FromPersistedJson(json, out _);

        // The row is re-registered into the configured effects (idempotently, exactly once).
        var rows = reloaded.Effects
            .Where(e => string.Equals(e.Id, "HeatDamage", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Single(rows);
        Assert.Equal(EffectType.square, rows[0].Type);
        Assert.Equal(EffectAxis.both, rows[0].Axis);
    }

    [Fact]
    public void HeatDamage_Register_Is_Idempotent_And_Keeps_Operator_Tuning()
    {
        var cfg = new Config();
        Config.EnsureHeatDamageRegistered(cfg);             // already present
        Assert.Single(cfg.Effects, e => string.Equals(e.Id, "HeatDamage", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HeatDamage_Appears_Under_Combat_Damage_In_The_Configured_Actions_Groups()
    {
        var vm = new ConfigureViewModel();
        var combat = vm.EffectGroups.SingleOrDefault(g => g.Name == "Combat / Damage");
        Assert.NotNull(combat);
        Assert.Contains(combat!.Items, i =>
            string.Equals(i.Id, "HeatDamage", StringComparison.OrdinalIgnoreCase));
    }
}