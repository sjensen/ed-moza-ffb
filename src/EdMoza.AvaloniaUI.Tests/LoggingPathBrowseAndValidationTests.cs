// Logging-path browse + validation (task t_91d38fe3): the Configure tab's Logging
// File field is a plain text box and the FileLogSink is deliberately crash-proof
// (never throws on a bad path), so pointing it at a bare DIRECTORY failed SILENTLY
// — no file written, no error shown. These tests lock in the save-time validation
// guard (task scope-add): on Save/Start the picked Logging File value must be
// checked BEFORE the engine starts — an existing directory, an un-writable target,
// or an empty value must surface a clear error instead of silently no-oping — and
// the edited/picked path must persist into config.json unmangled.

using System;
using System.IO;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using System.Text.Json;

namespace EdMoza.AvaloniaUI.Tests;

public class LoggingPathValidationTests
{
    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-logpath-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static ConfigureViewModel FreshVm(string logFile)
    {
        var vm = new ConfigureViewModel();
        vm.Config.Logging = new LoggingConfig(logFile, "info", 1048576, 3);
        return vm;
    }

    [Fact]
    public void Set_To_Existing_Directory_Save_Is_Rejected_With_Clear_Error()
    {
        var dir = TempDir();
        try
        {
            var vm = FreshVm(dir);   // Scott's #1 mistake: a bare DIRECTORY, not a file path

            bool ok = vm.Save();

            Assert.False(ok, "saving a LOGGING FILE path that is a directory must be rejected");
            Assert.True(vm.IsErrorVisible, "the validation banner must show the error");
            Assert.True(!string.IsNullOrWhiteSpace(vm.ErrorMessage), "a clear error message is required");
            Assert.True(vm.ErrorMessage.ToLowerInvariant().Contains("director"),
                $"error should call out the directory mistake: {vm.ErrorMessage}");
            Assert.True(vm.LogFileError.ToLowerInvariant().Contains("director"),
                $"the per-field error must surface under the input: {vm.LogFileError}");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Empty_Log_File_Path_Is_Rejected_As_Required()
    {
        var vm = FreshVm("   ");

        bool ok = vm.Save();

        Assert.False(ok, "a blank log file path must be rejected");
        Assert.True(vm.LogFileError.ToLowerInvariant().Contains("required"),
            $"expected an 'is required' message, got: {vm.LogFileError}");
    }

    [Fact]
    public void Valid_Writable_Log_File_Save_Succeeds_And_Persists_Unmangled()
    {
        var dir = TempDir();
        try
        {
            var file = Path.Combine(dir, "sub", "bridge.log");   // parent created on demand
            var vm = FreshVm(file);

            // Save into an isolated config.json (the ViewModel defaults to the shared
            // cwd "config.json", which other tests write concurrently — a race we must
            // not depend on). The file is still named config.json, just in our temp dir.
            var target = Path.Combine(dir, "config.json");
            bool ok = vm.Save(target);

            Assert.True(ok, "a valid, writable log file path must save");
            Assert.False(vm.IsErrorVisible);

            // The picked/edited path must land in the saved config exactly as configured.
            var loaded = JsonSerializer.Deserialize<Config>(File.ReadAllText(target)) ?? new Config();
            Assert.Equal(file, loaded.Logging.File);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Start_Is_Blocked_When_Log_File_Is_A_Directory()
    {
        var dir = TempDir();
        try
        {
            var host = new HarnessHost();
            var vm = new MainViewModel(host);
            vm.Config.Logging = new LoggingConfig(dir, "info", 1048576, 3);

            bool ok = vm.Start();

            Assert.False(ok, "Start must refuse to run when the log path is a directory");
            Assert.False(vm.IsRunning, "the engine must not start on an invalid log path");
            Assert.True(!string.IsNullOrWhiteSpace(vm.ErrorMessage),
                "the validation error must surface on the window banner");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}