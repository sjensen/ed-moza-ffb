// UX (t_ad87aeb5): config edits must apply LIVE to the running engine
// REGARDLESS of save state — no forced save-per-edit. Save is explicit
// persistence only; the UI distinguishes "applied (live)" from "persisted
// (saved)" and surfaces an always-visible loaded-config banner plus a dirty
// (unsaved changes) indicator. Last saved settings auto-load on UI start.
//
// These tests drive the ViewModel seam directly (like MainViewModelWiringTests)
// without launching the GUI:
//   - PollConfigChanges()  = the debounced "something was edited" reconciliation
//                            (wired to the window's refresh tick at runtime).
//   - IsDirty              = current in-memory config differs from last persisted.
//   - IsLiveApplied        = a running engine is on the current in-memory config.
//   - LoadedConfigName     = what the banner reports as active.
//   - LiveApplyState       = human "applied (live)" vs "stopped" readout.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using System.Text.Json;

namespace EdMoza.AvaloniaUI.Tests;

public class LiveConfigStateTests
{
    // MANDATORY: the dirty flag must be false for a pristine, never-touched VM.
    [Fact]
    public void Fresh_Vm_Is_Defaults_Loaded_And_Not_Dirty()
    {
        var vm = new MainViewModel(new HarnessHost());

        Assert.False(vm.IsDirty);
        Assert.True(vm.IsClean);
        Assert.Equal("Defaults", vm.LoadedConfigName);
        Assert.Contains("Defaults", vm.BannerSummary);
        Assert.Contains("saved", vm.BannerSummary, StringComparison.OrdinalIgnoreCase);
    }

    // Editing a field must flag unsaved-changes WITHOUT any save happening.
    [Fact]
    public void Edit_Without_Save_Flags_Dirty()
    {
        var vm = new MainViewModel(new HarnessHost());

        vm.Config.MasterGain = 2.0;
        vm.PollConfigChanges();

        Assert.True(vm.IsDirty);
        Assert.False(vm.IsClean);
        Assert.Contains("unsaved changes", vm.BannerSummary, StringComparison.OrdinalIgnoreCase);
    }

    // An explicit Save is what clears the dirty indicator (persistence only).
    [Fact]
    public void Save_Clears_Dirty_And_Surfaces_Saved_State()
    {
        // Save into an isolated temp-dir config.json — the ViewModel defaults to
        // the shared cwd "config.json", which sibling tests write concurrently
        // (a race we must not depend on). Cleanup in finally.
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-savedirt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var vm = new MainViewModel(new HarnessHost());
            vm.Config.MasterGain = 2.0;
            vm.PollConfigChanges();
            Assert.True(vm.IsDirty);

            bool saved = vm.Save(Path.Combine(dir, "config.json"));

            Assert.True(saved);
            Assert.False(vm.IsDirty);
            Assert.Contains("saved", vm.BannerSummary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("unsaved changes", vm.BannerSummary, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // A RUNNING engine must pick up an edit on PollConfigChanges even though
    // Save was never pressed — and that edit must NOT reach disk.
    [Fact]
    public void Edit_While_Running_Applies_Live_Without_Save_Or_Persist()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-livecfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        // Start persists the engine's starting config into THIS isolated
        // config.json (MainViewModel.Start(path)) — never the shared "config.json"
        // in the test working directory, which ConfigureActionsListTests writes
        // concurrently (a race we must not depend on).
        var configPath = Path.Combine(dir, "config.json");
        try
        {
            var host = new HarnessHost();
            var vm = new MainViewModel(host);
            vm.Config.TelemetryDir = dir;
            vm.Config.MasterGain = 1.0;
            vm.Config.Effects.Clear();
            // UnderAttack is non-overlapping, so the MOZA suppression model leaves it
            // fireable — this test is about the live push, not suppression.
            vm.Config.Effects.Add(new Effect("UnderAttack", true, EffectType.square, 0.9, 200, EffectAxis.x,
                new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
            Assert.True(vm.Start(configPath)); // engine running at gain 1.0 (persists 1.0)

            vm.Config.MasterGain = 0.5;       // EDIT — no Save called
            vm.PollConfigChanges();           // debounced reconciliation

            // 1) The edit reached the RUNNING engine (live): signal magnitude = 0.9 * 0.5.
            Assert.True(vm.IsLiveApplied);
            var sig = host.FeedJournal("UnderAttack", observedAt: 0.0);
            Assert.NotNull(sig);
            Assert.Equal(0.45, sig!.Magnitude, precision: 3);

            // 2) The edit was NOT persisted: disk still holds the gain from Start (1.0).
            var onDisk = File.Exists(configPath) ? File.ReadAllText(configPath) : "";
            Assert.DoesNotContain("\"masterGain\": 0.5", onDisk);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // A stopped engine cannot be "live" — the banner must say so honestly and a
    // full Save-on-disk keeps the in-memory config (used by the next Start).
    [Fact]
    public void LiveApplyState_Reports_Stopped_When_Engine_Not_Running()
    {
        var vm = new MainViewModel(new HarnessHost());

        Assert.False(vm.IsRunning);
        Assert.False(vm.IsLiveApplied);
        Assert.Contains("stopped", vm.LiveApplyState, StringComparison.OrdinalIgnoreCase);
    }

    // Loading from a file names the banner and provides the persisted baseline.
    [Fact]
    public void Load_From_File_Names_Banner_And_Clears_Dirty()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-loadcfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        try
        {
            var config = new Config { TelemetryDir = "%USERPROFILE%\\Saved Games\\ED", MasterGain = 0.55 };
            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(path, JsonSerializer.Serialize(config, options));

            var vm = new MainViewModel(new HarnessHost());
            vm.Load(path);

            Assert.False(vm.IsDirty);
            Assert.Equal("config.json", vm.LoadedConfigName);
            Assert.Contains("config.json", vm.BannerSummary);
            Assert.Equal(0.55, vm.Config.MasterGain);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // Editing, then saving to a temp file, then reloading must reproduce a CLEAN
    // state identical to what was written — the persisted baseline round-trips.
    [Fact]
    public void Save_Then_Reload_Round_Trips_To_Clean()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-roundcfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        try
        {
            var vm = new MainViewModel(new HarnessHost());
            vm.Config.MasterGain = 3.0;
            vm.Save(path);
            Assert.False(vm.IsDirty);

            vm.Config.MasterGain = 4.0;   // dirty again
            vm.PollConfigChanges();
            Assert.True(vm.IsDirty);

            vm.Load(path);                // restore last saved → clean
            Assert.False(vm.IsDirty);
            Assert.Equal(3.0, vm.Config.MasterGain);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
