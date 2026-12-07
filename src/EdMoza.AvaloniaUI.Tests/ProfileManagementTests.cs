// FEATURE (t_40ff8d10): save/load MULTIPLE named configs (profiles). Scott's
// recurring request — a profile/preset system so he can quickly switch between rig
// setups (combat, exploration, VR-comfort, debug) without hand-editing config.json.
//
// Contract tested here (drives the ViewModel seam directly, no GUI):
//   - Save-as a named profile => a profiles/<name>.json file holds the FULL config
//     (effects, MOZA toggles, memoryForces, device, gain) at that moment.
//   - Switching between N profiles restores each one's ENTIRE config (not a stub).
//   - Loading a profile applies it live to a RUNNING engine via the existing
//     PollConfigChanges / ApplyLiveConfig semantics (no manual restart required).
//   - The active profile persists across app restart (a fresh VM auto-loads it);
//     a first run with no active profile still loads config.json / defaults.
//   - Delete removes the profile file and clears the active marker.
//   - An invalid profile name is rejected (no path traversal / unsafe filenames).

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class ProfileStoreTests
{
    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-profiles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Save_Then_List_Round_Trips_The_Config_Json()
    {
        var dir = TempDir();
        try
        {
            var store = new ProfileStore(dir);
            store.Save("combat", "{\"masterGain\":0.7}");

            var names = store.ListProfileNames();
            Assert.Equal(new[] { "combat" }, names);
            Assert.Equal("{\"masterGain\":0.7}", store.Load("combat"));
            Assert.True(store.Exists("combat"));
            Assert.False(store.Exists("exploration"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Profiles_Are_Listed_Sorted_And_Independent()
    {
        var dir = TempDir();
        try
        {
            var store = new ProfileStore(dir);
            store.Save("b", "{}");
            store.Save("a", "{}");
            store.Save("c", "{}");

            Assert.Equal(new[] { "a", "b", "c" }, store.ListProfileNames());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Delete_Removes_File_From_Listing_And_Disk()
    {
        var dir = TempDir();
        try
        {
            var store = new ProfileStore(dir);
            store.Save("gone", "{}");
            Assert.True(store.Exists("gone"));

            Assert.True(store.Delete("gone"));
            Assert.False(store.Exists("gone"));
            Assert.Empty(store.ListProfileNames());
            Assert.False(File.Exists(Path.Combine(dir, "gone.json")));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a:b")]
    [InlineData("a*b")]
    public void Unsafe_Profile_Names_Are_Rejected(string name)
    {
        var dir = TempDir();
        try
        {
            var store = new ProfileStore(dir);
            Assert.False(ProfileStore.IsValidName(name, out var err), "must reject '" + name + "'");
            Assert.False(string.IsNullOrWhiteSpace(err));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Theory]
    [InlineData("combat")]
    [InlineData("Exploration-2")]
    [InlineData("VR comfort")]
    [InlineData("debug_testing")]
    [InlineData("a_b.c")]
    public void Safe_Profile_Names_Are_Accepted(string name)
    {
        var dir = TempDir();
        try
        {
            var store = new ProfileStore(dir);
            Assert.True(ProfileStore.IsValidName(name, out _), "must accept '" + name + "'");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Active_Profile_Marker_Persists_Across_Store_Instances()
    {
        var dir = TempDir();
        try
        {
            var store1 = new ProfileStore(dir);
            store1.Save("combat", "{}");
            store1.SetActiveProfile("combat");

            // A fresh store over the same directory = an app restart.
            var store2 = new ProfileStore(dir);
            Assert.Equal("combat", store2.ActiveProfile());

            store2.ClearActiveProfile();
            Assert.Null(new ProfileStore(dir).ActiveProfile());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void ActiveProfile_Returns_Null_When_Marker_References_Missing_Profile()
    {
        var dir = TempDir();
        try
        {
            var store = new ProfileStore(dir);
            store.SetActiveProfile("ghost");   // marker set but file never saved
            Assert.Null(store.ActiveProfile());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

// Fixtures (shared): a fully-populated config the profile tests use.
public static class ProfileFixture
{
    public static Config FullConfig(string telemetrySub, double gain, bool fsdTakeover,
        bool memoryForcesEnabled, string deviceName)
    {
        var cfg = new Config
        {
            TelemetryDir = "%USERPROFILE%\\Saved Games\\" + telemetrySub,
            MasterGain = gain,
        };
        cfg.MozaEvents.FsdStartup = fsdTakeover;
        cfg.MemoryForces = new MemoryForceConfig(memoryForcesEnabled, "Surge", "both", 0.15, 0.35, 0.65, 0.6, 120, 350);
        cfg.Device = new DeviceConfig(deviceName, new[] { 1000, 5000 }, "Main_CtrlFfbEnable");
        cfg.Effects.Clear();
        cfg.Effects.Add(new Effect("UnderAttack", true, EffectType.square, 0.9, 200, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
        return cfg;
    }
}

public class ConfigureViewModelProfileTests
{
    private static string TempProfilesDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-cfgprof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // (a) Each named profile holds the FULL config — effects, MOZA toggle, memoryForces,
    // device, gain — and switching between N profiles restores each one entirely.
    [Fact]
    public void Creating_N_Profiles_And_Switching_Restores_Full_Config_Each_Time()
    {
        var dir = TempProfilesDir();
        try
        {
            // "combat" — MOZA take-over ON for FSD Startup, memoryForces OFF, gain 0.7.
            var combat = new ConfigureViewModel(dir);
            combat.Config = ProfileFixture.FullConfig("combat-dir", 0.7, true, false, "MOZA FlightBase16");
            combat.RefreshProfiles();
            Assert.True(combat.SaveProfile("combat"));

            // "exploration" — MOZA take-over OFF, memoryForces ON, gain 0.4, other device.
            var exploration = new ConfigureViewModel(dir);
            exploration.Config = ProfileFixture.FullConfig("exploration-dir", 0.4, false, true, "MOZA Base16 2");
            exploration.RefreshProfiles();
            Assert.True(exploration.SaveProfile("exploration"));

            // A third profile with yet another distinct config.
            var debug = new ConfigureViewModel(dir);
            debug.Config = ProfileFixture.FullConfig("debug-dir", 1.0, true, true, "Debug Base");
            debug.RefreshProfiles();
            Assert.True(debug.SaveProfile("debug_testing"));

            // New VM over the same dir lists all three.
            var vm = new ConfigureViewModel(dir);
            vm.RefreshProfiles();
            Assert.Equal(new[] { "combat", "debug_testing", "exploration" }, vm.ProfileNames);

            // Load "combat": every field must be the combat config.
            Assert.True(vm.LoadProfile("combat"));
            Assert.Equal(0.7, vm.Config.MasterGain);
            Assert.True(vm.Config.MozaEvents.FsdStartup);
            Assert.False(vm.Config.MemoryForces.Enabled);
            Assert.Equal("MOZA FlightBase16", vm.Config.Device.PreferredName);
            Assert.Equal("combat", vm.ActiveProfileName);

            // Load "exploration": swap check on every surface.
            Assert.True(vm.LoadProfile("exploration"));
            Assert.Equal(0.4, vm.Config.MasterGain);
            Assert.False(vm.Config.MozaEvents.FsdStartup);
            Assert.True(vm.Config.MemoryForces.Enabled);
            Assert.Equal("MOZA Base16 2", vm.Config.Device.PreferredName);
            Assert.Equal("exploration", vm.ActiveProfileName);

            // Load "debug_testing": the debugging profile round-trips fully.
            Assert.True(vm.LoadProfile("debug_testing"));
            Assert.Equal(1.0, vm.Config.MasterGain);
            Assert.True(vm.Config.MozaEvents.FsdStartup);
            Assert.True(vm.Config.MemoryForces.Enabled);
            Assert.Equal("Debug Base", vm.Config.Device.PreferredName);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // Loading a profile is a clean baseline (IsDirty false) and names the banner.
    [Fact]
    public void Load_Profile_Clears_Dirty_And_Names_The_Banner()
    {
        var dir = TempProfilesDir();
        try
        {
            var src = new ConfigureViewModel(dir);
            src.Config = ProfileFixture.FullConfig("sub", 0.66, false, false, "");
            src.RefreshProfiles();
            Assert.True(src.SaveProfile("combat"));

            var vm = new MainViewModel(new HarnessHost(), profilesDir: dir);
            vm.LoadStartup();

            Assert.False(vm.IsDirty, "a freshly loaded profile must be a clean baseline");
            Assert.Equal("combat", vm.LoadedConfigName);
            Assert.Contains("combat", vm.BannerSummary, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("combat", vm.ConfigureViewModel.ActiveProfileName);
            Assert.Equal(0.66, vm.Config.MasterGain);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // (b) First run with no active profile loads defaults ("Defaults"), then a selected
    // profile persists across restarts (a fresh VM reloads it).
    [Fact]
    public void Active_Profile_Persists_Across_Restart_But_First_Run_Uses_Defaults()
    {
        var dir = TempProfilesDir();
        try
        {
            // First run: empty profiles dir, no config.json → defaults, no active profile.
            var first = new MainViewModel(new HarnessHost(), profilesDir: dir);
            first.LoadStartup();
            Assert.Equal("Defaults", first.LoadedConfigName);
            Assert.Null(first.ConfigureViewModel.Profiles.ActiveProfile());

            // Save a named profile — it becomes the ACTIVE profile (persisted marker).
            first.ConfigureViewModel.Config = ProfileFixture.FullConfig("sub", 0.55, true, false, "");
            Assert.True(first.ConfigureViewModel.SaveProfile("combat"));
            Assert.Equal("combat", first.ConfigureViewModel.ActiveProfileName);
            Assert.Equal("combat", first.ConfigureViewModel.Profiles.ActiveProfile());

            // Simulate an app restart: a brand-new VM over the same dir must auto-load
            // the active profile (not fall back to defaults).
            var restart = new MainViewModel(new HarnessHost(), profilesDir: dir);
            restart.LoadStartup();
            Assert.Equal("combat", restart.LoadedConfigName);
            Assert.Equal(0.55, restart.Config.MasterGain);
            Assert.Equal("combat", restart.ConfigureViewModel.ActiveProfileName);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // (b) config.json still loads on first run when no active profile is set.
    [Fact]
    public void First_Run_With_No_Active_Profile_Loads_Config_Json()
    {
        var dir = TempProfilesDir();
        try
        {
            // A config.json exists (the current default-load behavior), no active profile.
            File.WriteAllText(Path.Combine(dir, "config.json"),
                "{\"telemetryDir\":\"%USERPROFILE%\\\\Saved Games\\\\ED\",\"masterGain\":0.42}");

            var vm = new MainViewModel(new HarnessHost(), profilesDir: dir);
            vm.LoadStartup();

            Assert.Null(vm.ConfigureViewModel.Profiles.ActiveProfile());
            Assert.Equal(0.42, vm.Config.MasterGain);
            Assert.Contains("config.json", vm.LoadedConfigName);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // Delete removes the profile file and, when it was the active one, clears the marker.
    [Fact]
    public void Delete_Profile_Removes_File_And_Clears_Active_When_It_Was_Active()
    {
        var dir = TempProfilesDir();
        try
        {
            var vm = new ConfigureViewModel(dir);
            vm.Config = ProfileFixture.FullConfig("sub", 0.5, false, false, "");
            vm.RefreshProfiles();
            Assert.True(vm.SaveProfile("combat"));
            Assert.Equal("combat", vm.ActiveProfileName);

            Assert.True(vm.DeleteProfile("combat"));
            Assert.Empty(vm.ProfileNames);
            Assert.Equal("", vm.ActiveProfileName);
            Assert.Null(vm.Profiles.ActiveProfile());
            Assert.False(vm.Profiles.Exists("combat"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // Loading a non-existent profile must fail cleanly (no crash, clear error).
    [Fact]
    public void Load_Missing_Profile_Fails_Cleanly()
    {
        var dir = TempProfilesDir();
        try
        {
            var vm = new ConfigureViewModel(dir);
            vm.RefreshProfiles();
            Assert.False(vm.LoadProfile("ghost"));
            Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // An invalid SDD config (no enabled effects) must not be saved as a profile.
    [Fact]
    public void Invalid_Config_Cannot_Be_Saved_As_A_Profile()
    {
        var dir = TempProfilesDir();
        try
        {
            var vm = new ConfigureViewModel(dir);
            vm.RefreshProfiles();
            vm.Config.Effects.Clear();               // validation: at least one enabled effect
            Assert.False(vm.SaveProfile("broken"));
            Assert.False(vm.Profiles.Exists("broken"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // (c) Loading a profile into a RUNNING engine live-applies (no manual restart),
    // mirroring the existing PollConfigChanges / ApplyLiveConfig semantics.
    [Fact]
    public void Load_Profile_Into_Running_Engine_Live_Applies()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-liveprof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var host = new HarnessHost();
            var vm = new MainViewModel(host, profilesDir: dir);

            // Build the "combat" profile FIRST: masterGain 0.9 + an UnderAttack effect at
            // mag 0.9, so a later feed of the loaded profile scales to 0.9 * 0.9 = 0.81.
            vm.ConfigureViewModel.Config = ProfileFixture.FullConfig("combat-dir", 0.9, false, false, "");
            Assert.True(vm.ConfigureViewModel.SaveProfile("combat"));

            // Start the engine on a DIFFERENT in-memory config (gain 0.5) persisted to config.json.
            vm.ConfigureViewModel.Config = ProfileFixture.FullConfig("sub", 0.5, false, false, "");
            Assert.True(vm.Start(Path.Combine(dir, "config.json")));

            // Load the "combat" profile into the RUNNING engine: gain flips to 0.9.
            Assert.True(vm.ConfigureViewModel.LoadProfile("combat"));
            vm.PollConfigChanges();                  // the debounced live-apply seam

            Assert.True(vm.IsLiveApplied);
            var sig = host.FeedJournal("UnderAttack", observedAt: 0.0);
            Assert.NotNull(sig);
            // UnderAttack mag 0.9 (combat profile) * 0.9 gain.
            Assert.Equal(0.81, sig!.Magnitude, precision: 3);
            Assert.Equal(0.9, vm.Config.MasterGain);
            vm.Stop();
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}