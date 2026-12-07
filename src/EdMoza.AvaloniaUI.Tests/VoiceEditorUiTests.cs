// V5 UI tests (epic t_20e2567c): the Named Voices EDITOR and the assignment
// dropdowns on the Configure tab. Headless — the editor and assignment surfaces
// live on ConfigureViewModel (writing through to Config.Voices / VoiceBindings)
// exactly as the existing V4 test rows do, so no hardware and no mounted window
// are needed. The config-no-rebuild guarantee is asserted directly: an edit to a
// voice or a binding round-trips to a persisted config, and ConfigMapper.ToRuntime
// carries the EDITED voice/binding to the engine surface with no rebuild.

using System;
using System.IO;
using System.Linq;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Engine;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class VoiceEditorUiTests
{
    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-v5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // --------------------------------------------------------- editor open

    [Fact]
    public void OpenVoice_Builds_Editor_With_Tracks_And_Steps()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);

        Assert.True(vm.IsVoiceEditorOpen, "opening a voice must expose the editor");
        var ed = vm.VoiceEditor!;
        Assert.Equal(VoiceLibrary.Ids.CargoScoopDown, ed.Id);
        Assert.Single(ed.Tracks);
        // cargo_scoop_down seed = square 0.30/70 → triangle 0.14/2000 @150 → square 0.65/50.
        Assert.Equal(3, ed.Tracks[0].Steps.Count);
        // readable timeline is a human line (the V5 requirement), sequential steps.
        Assert.Contains("square 0.3/70ms", ed.ReadableTimeline);
        Assert.Contains("triangle 0.14/2000ms", ed.ReadableTimeline);
        Assert.DoesNotContain("pause ", ed.ReadableTimeline); // none of the seed steps is a pause
    }

    [Fact]
    public void OpenVoice_Unknown_Id_Does_Not_Open_Editor()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice("does_not_exist");
        Assert.False(vm.IsVoiceEditorOpen);
        Assert.Null(vm.VoiceEditor);
    }

    // --------------------------------------------- editor edits persist, no rebuild

    [Fact]
    public void Edit_Step_Mag_Persists_To_Config_And_Round_Trips()
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "config.json");
        try
        {
            var vm = new ConfigureViewModel();
            vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);
            vm.VoiceEditor!.Tracks[0].Steps[0].Mag = 0.87;

            // In-memory Config.Voices reflects the edit immediately (live state).
            Assert.Equal(0.87, vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Tracks[0].Seq[0].Mag);
            Assert.True(vm.IsDirty, "an editor edit must mark the config dirty");

            // SAVE persists the edited voice (config no-rebuild).
            Assert.True(vm.Save(path), vm.ErrorMessage);
            var loaded = File.ReadAllText(path);
            Assert.Contains("0.87", loaded);

            // The engine surface receives the EDITED voice — no rebuild of the app.
            var runtime = ConfigMapper.ToRuntime(vm.Config);
            Assert.Equal(0.87, runtime.Voices![VoiceLibrary.Ids.CargoScoopDown].Tracks[0].Seq[0].Mag);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Edit_Track_Step_Primitive_Fields_All_Propagate()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);
        var s = vm.VoiceEditor!.Tracks[0].Steps[2]; // the grind (triangle 0.08/2400 @30)

        s.TypeName = "sawtoothUp";
        s.Mag = 0.42;
        s.DurMs = 700;
        s.PeriodMs = 60;
        s.AxisName = "x";
        s.DirX = 9000;
        s.DirY = 18000;
        s.Phase = 45;

        var persisted = vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Tracks[0].Seq[2];
        Assert.Equal("sawtoothUp", persisted.Type);
        Assert.Equal(0.42, persisted.Mag);
        Assert.Equal(700, persisted.DurMs);
        Assert.Equal(60, persisted.PeriodMs);
        Assert.Equal("x", persisted.Axis);
        Assert.Equal(9000, persisted.DirX);
        Assert.Equal(18000, persisted.DirY);
        Assert.Equal(45, persisted.Phase);
    }

    [Fact]
    public void Edit_Voice_Name_Persists()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);
        vm.VoiceEditor!.Name = "Cargo Scoop Down (edited)";
        Assert.Equal("Cargo Scoop Down (edited)", vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Name);
        Assert.Contains("Cargo Scoop Down (edited)", vm.VoiceEditor.ReadableNameOrId);
    }

    // --------------------------------------------------- add/remove tracks + steps

    [Fact]
    public void Add_Track_And_Remove_Track_Persist()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown); // starts with 1 track

        vm.VoiceEditor!.AddTrack();
        Assert.Equal(2, vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Tracks.Count);

        vm.VoiceEditor.RemoveTrack(vm.VoiceEditor.Tracks[1]);
        Assert.Single(vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Tracks);
    }

    [Fact]
    public void Add_Step_And_Remove_Step_Persist()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown); // track0 has 3 steps
        var initial = vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Tracks[0].Seq.Count;

        vm.VoiceEditor!.Tracks[0].AddStep();
        Assert.Equal(initial + 1, vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Tracks[0].Seq.Count);

        var last = vm.VoiceEditor.Tracks[0].Steps[^1];
        vm.VoiceEditor.Tracks[0].RemoveStep(last);
        Assert.Equal(initial, vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Tracks[0].Seq.Count);
    }

    [Fact]
    public void Removing_Last_Track_Is_Allowed_And_Saved()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);
        vm.VoiceEditor!.RemoveTrack(vm.VoiceEditor.Tracks[0]);
        Assert.Empty(vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Tracks);
    }

    // ---- step<->track back-reference (editor Remove-Step control) ---------

    [Fact]
    public void Every_Step_Knows_Its_Owning_Track()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);
        var ed = vm.VoiceEditor!;
        foreach (var track in ed.Tracks)
            foreach (var step in track.Steps)
                Assert.Same(track, step.Track);
    }

    [Fact]
    public void Added_Steps_Know_Their_Track_For_The_Remove_Control()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);
        var ed = vm.VoiceEditor!;

        ed.AddTrack();
        ed.Tracks[1].AddStep(); // the +Step control's target — must attach its track

        var addedStep = ed.Tracks[1].Steps[^1];
        Assert.Same(ed.Tracks[1], addedStep.Track);
        Assert.Equal(2, ed.Tracks[1].Steps.Count);
        Assert.Equal(2, vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Tracks[1].Seq.Count);
    }

    // --------------------------------------------------------- assignment dropdowns

    [Fact]
    public void EffectRow_BoundVoice_Assigns_To_Event_Key()
    {
        var vm = new ConfigureViewModel();
        var row = vm.EffectItems.First(e => e.Id == "MaterialCollected");

        row.BoundVoice = VoiceLibrary.Ids.CargoScoopDown;

        Assert.Equal(VoiceLibrary.Ids.CargoScoopDown, vm.Config.VoiceBindings["MaterialCollected"]);
        Assert.True(vm.IsDirty);

        row.BoundVoice = "(none)";
        Assert.False(vm.Config.VoiceBindings.ContainsKey("MaterialCollected"));
    }

    [Fact]
    public void StatusFlagRow_BoundVoice_Uses_Edge_Key_Format()
    {
        var vm = new ConfigureViewModel();
        var gear = vm.StatusFlagTriggerItems.First(f => f.Flag == "Gear");

        gear.Edge = "Both";
        gear.BoundVoice = VoiceLibrary.Ids.LandingGearUp;

        // V3 binding format: "{flag}:{ON|OFF}" for a status-flag transition.
        Assert.Equal(VoiceLibrary.Ids.LandingGearUp, vm.Config.VoiceBindings["Gear:ON"]);
        Assert.Equal(VoiceLibrary.Ids.LandingGearUp, vm.Config.VoiceBindings["Gear:OFF"]);
        Assert.False(vm.Config.VoiceBindings.ContainsKey("Gear"), "plain flag name is not a binding key");

        gear.BoundVoice = "(none)";
        Assert.False(vm.Config.VoiceBindings.ContainsKey("Gear:ON"));
        Assert.False(vm.Config.VoiceBindings.ContainsKey("Gear:OFF"));
    }

    [Fact]
    public void Engine_Receives_Binding_Without_Rebuild()
    {
        var vm = new ConfigureViewModel();
        var row = vm.EffectItems.First(e => e.Id == "MaterialCollected");
        row.BoundVoice = VoiceLibrary.Ids.CargoScoopDown;

        var runtime = ConfigMapper.ToRuntime(vm.Config);
        Assert.Equal(VoiceLibrary.Ids.CargoScoopDown, runtime.VoiceBindings!["MaterialCollected"]);
        Assert.NotNull(runtime.Voices);
    }

    // ------------------------------------------- config-swap sync (no-rebuild lives here)

    [Fact]
    public void Editing_Voice_Refreshes_Its_List_Row()
    {
        var vm = new ConfigureViewModel();

        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);
        vm.VoiceEditor!.Name = "Renamed Cargo Scoop Down";

        // The list row reflects the EDITED voice immediately (config-no-rebuild: shown == run).
        var rowAfter = vm.VoiceItems.First(v => v.Id == VoiceLibrary.Ids.CargoScoopDown);
        Assert.Equal("Renamed Cargo Scoop Down", rowAfter.Name);
        Assert.Equal("Renamed Cargo Scoop Down", vm.Config.Voices[VoiceLibrary.Ids.CargoScoopDown].Name);
    }

    [Fact]
    public void Config_Swap_Re_Syncs_Voice_Editor_And_Assignment_Lists()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);
        Assert.True(vm.IsVoiceEditorOpen);

        // A whole-Config swap (Load/Import/app-start auto-load) must preserve an open
        // editor across the swap — the editor re-reads the (possibly edited) voice from
        // the new Config.Voices, and the dropdown options track the new voice set.
        var other = new Config();
        other.Voices[VoiceLibrary.Ids.CargoScoopDown] = new EdMoza.Harness.Models.Voice(
            "Fresh Name", "auto",
            new[] { new EdMoza.Harness.Models.VoiceTrack(
                new[] { new EdMoza.Harness.Models.VoiceStep("constant", 0.0, 300) }) });
        vm.Config = other;

        Assert.True(vm.IsVoiceEditorOpen, "an open editor must survive a config swap");
        var ed = vm.VoiceEditor!;
        Assert.Equal("Fresh Name", ed.Name);
        Assert.Single(ed.Tracks);
        Assert.Contains("pause 300ms", ed.ReadableTimeline);
        // Dropdown options reflect the swapped voice set (plus the "(none)" sentinel).
        Assert.Contains(VoiceLibrary.Ids.CargoScoopDown, vm.VoiceOptions);
        Assert.Contains(EdMoza.AvaloniaUI.ViewModels.ConfigureViewModel.NoVoice, vm.VoiceOptions);
    }

    [Fact]
    public void CloseVoiceEditor_Hides_Editor()
    {
        var vm = new ConfigureViewModel();
        vm.OpenVoice(VoiceLibrary.Ids.CargoScoopDown);
        Assert.True(vm.IsVoiceEditorOpen);

        vm.CloseVoiceEditor();
        Assert.False(vm.IsVoiceEditorOpen);
        Assert.Null(vm.VoiceEditor);
    }
}