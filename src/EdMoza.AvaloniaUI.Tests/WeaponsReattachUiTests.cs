// t_e6bccf5e: the GUI side of "the app is restarted far more often than the game".
// An inert runtime used to be a latch: the widget showed OFF, nothing retried, and the only cure was
// another app restart. These tests pin the two GUI-visible behaviours that close that hole.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using System.Runtime.CompilerServices;

namespace EdMoza.AvaloniaUI.Tests;

/// <summary>
/// t_e6bccf5e: any test that starts the view model with weapons enabled makes the runtime write its
/// attach verdict somewhere. Point that somewhere at a temp directory for the whole test process so
/// a run never appends to the operator's real %LOCALAPPDATA%\EDMozaTap\weapons-runtime.log.
/// </summary>
internal static class TestDiagnosticsIsolation
{
    internal static readonly string Dir =
        Path.Combine(Path.GetTempPath(), "edmoza-test-weapons-" + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Redirect()
    {
        Directory.CreateDirectory(Dir);
        Environment.SetEnvironmentVariable("EDMOZA_WEAPONS_LOG_DIR", Dir);
    }
}

public class WeaponsReattachUiTests
{
    private const string CueMap = """
{
  "game_version": "ui-restart",
  "source": "derived",
  "captured_at": "2026-12-19T00:00:00Z",
  "cues": [
    { "event_id": 101, "family": "pulse", "size": "medium", "voice": "weapon_pulse_medium",
      "kind": "post", "magnitude": 0.5, "evidence": "t_e6bccf5e" }
  ],
  "ignored": []
}
""";

    private static string Sandbox()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-reattach-ui", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "cue-map.json"), CueMap);
        File.WriteAllText(Path.Combine(dir, "tap.log"), "");
        Directory.CreateDirectory(Path.Combine(dir, "journal"));
        return dir;
    }

    private static void Prepare(MainViewModel vm, WeaponsConfig weapons, string logDir)
    {
        vm.Config.TelemetryDir = Path.GetTempPath();
        vm.Config.Logging = new LoggingConfig(
            Path.Combine(Path.GetTempPath(), "edmoza-reattach-" + Guid.NewGuid().ToString("N") + ".log"),
            "info", 1048576, 3);
        vm.Config.Weapons = weapons;
        Environment.SetEnvironmentVariable("EDMOZA_WEAPONS_LOG_DIR", logDir);
    }

    private static void Cleanup(MainViewModel vm, params string[] dirs)
    {
        vm.Stop();
        Environment.SetEnvironmentVariable("EDMOZA_WEAPONS_LOG_DIR", TestDiagnosticsIsolation.Dir);
        foreach (var dir in dirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ApplyLiveConfig_ReArmsAnInertRuntime_WithoutAnAppRestart()
    {
        var sandbox = Sandbox();
        var logs = Path.Combine(sandbox, "logs");
        var cfgDir = Path.Combine(sandbox, "cfg");
        Directory.CreateDirectory(cfgDir);
        var vm = new MainViewModel(new HarnessHost());
        var mapPath = Path.Combine(sandbox, "cue-map.json");
        var mapBackup = mapPath + ".bak";
        File.Copy(mapPath, mapBackup);

        try
        {
            // The restart happened while the cue map could not be read: the runtime is inert, which
            // is the state the field saw as "everything went silent".
            File.Delete(mapPath);
            Prepare(vm, new WeaponsConfig(
                Enabled: true,
                TapLog: Path.Combine(sandbox, "tap.log"),
                JournalDir: Path.Combine(sandbox, "journal"),
                CueMap: mapPath), logs);

            Assert.True(vm.Start(Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.NotNull(vm.LiveWeaponsRuntime);
            Assert.True(vm.LiveWeaponsRuntime!.Inert, "the fixture must leave the runtime inert");

            // The operator fixes the install and presses Apply: the runtime must arm NOW, with no
            // app restart and no game restart.
            File.Copy(mapBackup, mapPath);
            vm.ApplyLiveConfig();

            Assert.NotNull(vm.LiveWeaponsRuntime);
            Assert.False(vm.LiveWeaponsRuntime!.Inert, "Apply must re-arm the runtime instead of leaving it dead");
        }
        finally
        {
            Cleanup(vm, sandbox);
        }
    }

    [Fact]
    public void WeaponsDisabledInConfig_SaysSoOnDisk_BecauseSilenceLooksIdenticalToAFailedAttach()
    {
        var sandbox = Sandbox();
        var logs = Path.Combine(sandbox, "logs");
        var cfgDir = Path.Combine(sandbox, "cfg");
        Directory.CreateDirectory(cfgDir);
        var vm = new MainViewModel(new HarnessHost());

        try
        {
            Prepare(vm, new WeaponsConfig(Enabled: false), logs);
            Assert.True(vm.Start(Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.Null(vm.LiveWeaponsRuntime);

            var log = Path.Combine(logs, "weapons-runtime.log");
            Assert.True(File.Exists(log), $"expected a durable note at '{log}'");
            var text = File.ReadAllText(log);
            Assert.Contains("not attached - disabled in config.json", text);
            Assert.Contains("weapons.enabled=true", text);
        }
        finally
        {
            Cleanup(vm, sandbox);
        }
    }
}