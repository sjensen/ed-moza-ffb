// t_ed5f8a7b — the MainViewModel auto-update surface: the Diagnostics "Update Available"
// button state machine (greyed vs enabled), the engine-running install guard, and the
// full one-click install (download → verify → extract → preserve config → hand the launcher
// the new exe). All driven headless with a file:// feed + temp dirs — no real GitHub call,
// no real %LOCALAPPDATA%, and the launcher is overridden so the test host is never exited.

using System;
using System.IO;
using System.Linq;
using EdMoza.AvaloniaUI.Update;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class UpdateViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "edmoza-vm-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime FixedNow = new(2026, 10, 30, 12, 34, 56);

    public UpdateViewModelTests() => Directory.CreateDirectory(_dir);

    // Build a file:// feed + real zip; returns an UpdateSource pointing at it.
    private UpdateSource FileSourceFor(string tag, string zipPath, string checksum, string assetName)
    {
        var feedDir = Path.Combine(_dir, "feeds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(feedDir);
        var manifestPath = Path.Combine(feedDir, "manifest.json");
        File.WriteAllText(manifestPath, ReleaseJson.Build(tag, assetName,
            InstallFixture.ToFileUri(zipPath), size: new FileInfo(zipPath).Length, checksumHex: checksum));
        return new UpdateSource(new ReleaseFeedReader(), new FakeTokenStore())
        { FeedUrl = InstallFixture.ToFileUri(manifestPath) };
    }

    private UpdateInstallOptions Options(string targetRoot, string? runningGui)
        => new()
        {
            TargetRootDir = targetRoot,
            RunningConfigDir = runningGui,
            NowProvider = () => FixedNow,
            StagingRoot = Path.Combine(_dir, "vm-staging"),
        };

    [Fact]
    public void Check_When_Update_Available_Enables_The_Install_Button()
    {
        var zipPath = Path.Combine(_dir, "zip", "EDMoza-v2.0.0.zip");
        var sha = InstallFixture.WritePackageZip(zipPath, "2.0.0", null);
        var source = FileSourceFor("v2.0.0", zipPath, sha, "EDMoza-v2.0.0.zip");
        var vm = new MainViewModel(new HarnessHost(),
            updateSource: source, runningVersionProvider: () => "1.5.0");

        vm.RunUpdateCheck();

        Assert.True(vm.UpdateAvailable);
        Assert.True(vm.UpdateInstallEnabled, "the install button must be enabled once a checksum-backed update is available");
        Assert.Contains("available", vm.UpdateStatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Check_When_Up_To_Date_Leaves_Button_Greyed()
    {
        var zipPath = Path.Combine(_dir, "zip", "EDMoza-v2.0.0.zip");
        var sha = InstallFixture.WritePackageZip(zipPath, "2.0.0", null);
        var source = FileSourceFor("v2.0.0", zipPath, sha, "EDMoza-v2.0.0.zip");
        var vm = new MainViewModel(new HarnessHost(),
            updateSource: source, runningVersionProvider: () => "2.0.0");

        vm.RunUpdateCheck();

        Assert.False(vm.UpdateAvailable);
        Assert.False(vm.UpdateInstallEnabled);
    }

    [Fact]
    public void Check_With_Unknown_Running_Version_Never_Offers_Update()
    {
        var zipPath = Path.Combine(_dir, "zip", "EDMoza-v2.0.0.zip");
        var sha = InstallFixture.WritePackageZip(zipPath, "2.0.0", null);
        var source = FileSourceFor("v2.0.0", zipPath, sha, "EDMoza-v2.0.0.zip");
        var vm = new MainViewModel(new HarnessHost(),
            updateSource: source, runningVersionProvider: () => "develop @ abc1234");

        vm.RunUpdateCheck();

        Assert.False(vm.UpdateAvailable);
        Assert.False(vm.UpdateInstallEnabled);
    }

    [Fact]
    public void Install_EndToEnd_Download_Verify_Extract_Preserve_And_Hands_Launcher_The_New_Exe()
    {
        var zipPath = Path.Combine(_dir, "zip", "EDMoza-v2.0.0.zip");
        var sha = InstallFixture.WritePackageZip(zipPath, "2.0.0", null);
        var source = FileSourceFor("v2.0.0", zipPath, sha, "EDMoza-v2.0.0.zip");
        var runningGui = InstallFixture.CreateRunningConfigDir(_dir, "{\"masterGain\":0.7}");
        var deploys = Path.Combine(_dir, "deploys");
        string? launched = null;

        var vm = new MainViewModel(new HarnessHost(),
            updateSource: source, runningVersionProvider: () => "1.0.0",
            launchOverride: exe => launched = exe,
            installOptionsFactory: () => Options(deploys, runningGui));

        vm.RunUpdateCheck();
        Assert.True(vm.UpdateAvailable);

        var result = vm.RunUpdateInstall(launchNewBuild: true);

        Assert.Equal(InstallOutcome.Installed, result.Outcome);
        Assert.Equal(Path.Combine(deploys, "edmoza-live-" + FixedNow.ToString("yyyyMMdd-HHmmss")), result.InstallDir);
        Assert.NotNull(launched);
        Assert.Equal(result.LaunchExePath, launched);
        // preserved config landed in the new build's gui/.
        Assert.Contains("0.7", File.ReadAllText(Path.Combine(result.InstallDir!, "gui", "config.json")));
        Assert.True(vm.UpdateReadyToRestart);
    }

    [Fact]
    public void Install_Refuses_While_Engine_Running_Even_If_Update_Available()
    {
        var zipPath = Path.Combine(_dir, "zip", "EDMoza-v2.0.0.zip");
        var sha = InstallFixture.WritePackageZip(zipPath, "2.0.0", null);
        var source = FileSourceFor("v2.0.0", zipPath, sha, "EDMoza-v2.0.0.zip");
        var host = new HarnessHost();
        var vm = new MainViewModel(host, new FakeWriteNativeMoza(),
            updateSource: source, runningVersionProvider: () => "1.0.0");

        vm.Config.TelemetryDir = Path.GetTempPath();
        vm.Config.Logging = new EdMoza.AvaloniaUI.ViewModels.LoggingConfig(
            Path.Combine(Path.GetTempPath(), "edmoza-vm-upd-" + Guid.NewGuid().ToString("N") + ".log"),
            "warn", 1048576, 3);
        var cfgDir = Path.Combine(_dir, "cfg-run");
        Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(Path.Combine(cfgDir, "config.json")));
            Assert.True(vm.IsRunning);

            vm.RunUpdateCheck();                       // engine running is fine for the CHECK
            Assert.True(vm.UpdateAvailable);

            var result = vm.RunUpdateInstall(launchNewBuild: false);

            Assert.Equal(InstallOutcome.EngineRunning, result.Outcome);
            Assert.Contains("Stop the engine", vm.UpdateStatusText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Stop the engine", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            vm.Stop();
            try { Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }
}