// UI DEFECT (t_47353748, obs #12): Export/Import silently used a hardcoded
// default path (config.export.json / config.import.json) — the operator could
// never choose where the file went or which file to load. The fix moves the
// export/import file I/O to path-parameterized VM methods (ExportTo/ImportFrom)
// that the VIEW calls AFTER the user picks a location in a native Save-As / Open
// dialog. These tests drive the VM seam directly (no GUI) and pin the behaviours
// the dialog-less path broke: the chosen path is honoured, the file round-trips,
// and bad/missing input surfaces an error instead of silently no-oping.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class ExportImportDialogTests
{
    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-expimp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static MainViewModel FreshVm()
    {
        return new MainViewModel(new HarnessHost());
    }

    // The user picks a full export path; the VM must write the serialized config
    // to THAT path (never a hidden cwd-relative default).
    [Fact]
    public void Export_Writes_To_The_Chosen_Path_Not_A_Hidden_Default()
    {
        var dir = TempDir();
        try
        {
            var vm = FreshVm();
            vm.Config.MasterGain = 0.77;
            var chosen = Path.Combine(dir, "my_export.json");

            vm.ExportTo(chosen);

            Assert.True(File.Exists(chosen), "export must write to the user-chosen path");
            Assert.True(File.Exists(dir + "/config.export.json") == false,
                "must NOT silently write the old hardcoded config.export.json");
            var text = File.ReadAllText(chosen);
            Assert.True(text.Trim().StartsWith("{"), "exported file must be JSON");
            Assert.True(text.Contains("masterGain"), "exported JSON must carry the config fields");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // A full round-trip: what ExportTo writes must come back through ImportFrom.
    [Fact]
    public void Export_Then_Import_Round_Trips_The_Config()
    {
        var dir = TempDir();
        try
        {
            // Mutate a config so we can prove fidelity.
            var source = FreshVm();
            source.Config.TelemetryDir = "C:\\saved games\\ED";
            source.Config.MasterGain = 0.5;
            var path = Path.Combine(dir, "roundtrip.json");
            source.ExportTo(path);
            Assert.True(File.Exists(path));

            var target = FreshVm();
            Assert.True(target.LoadedConfigName == "Defaults", "import must be observable before apply");

            target.ImportFrom(path);

            Assert.True(target.LoadedConfigName.Contains("roundtrip.json"),
                "import must mark the chosen file as the loaded config, got: " + target.LoadedConfigName);
            Assert.True(target.Config.MasterGain == 0.5, "MasterGain lost in round-trip");
            Assert.True(!target.HasError, "a valid import must not surface an error");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // ImportING a missing file (user cancelled / mis-picked) must not crash and
    // must leave the current config untouched, with a status message.
    [Fact]
    public void Import_Missing_File_Does_Not_Crash_And_Keeps_Config()
    {
        var dir = TempDir();
        try
        {
            var vm = FreshVm();
            vm.Config.MasterGain = 0.9;

            vm.ImportFrom(Path.Combine(dir, "does_not_exist.json"));   // must not throw

            Assert.True(vm.Config.MasterGain == 0.9, "config must stay untouched on missing import");
            Assert.True(!string.IsNullOrWhiteSpace(vm.StatusBarText),
                "missing import must surface a status message");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // A corrupt import file must surface an explicit error (not silently apply nothing).
    [Fact]
    public void Import_Corrupt_File_Surfaces_An_Error()
    {
        var dir = TempDir();
        try
        {
            var bad = Path.Combine(dir, "corrupt.json");
            File.WriteAllText(bad, "not json {{");

            var vm = FreshVm();
            vm.ImportFrom(bad);

            Assert.True(vm.HasError, "corrupt import must set the error banner");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}