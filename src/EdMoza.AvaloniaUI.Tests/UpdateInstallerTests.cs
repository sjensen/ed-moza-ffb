// t_ed5f8a7b — the install pipeline (download → SHA-256 verify → extract-to-new-dir →
// config-preserve). Driven fully headless: a REAL zip on disk served through a file://
// asset URL and the REAL ReleaseFeedReader (no HTTP), a fixed clock, and a temp target
// root. Asserts the ghost-free invariants: never install over a running engine, never
// extract on verify failure, always a NEW edmoza-live-<TS> dir, and the operator config
// is carried into the new build (UpdatePolicy.PreserveConfigOnUpdate = TRUE).

using System;
using System.IO;
using EdMoza.AvaloniaUI.Update;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class UpdateInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "edmoza-inst-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime FixedNow = new(2026, 10, 30, 12, 34, 56);
    private const string FixedTs = "20261030-123456";

    public UpdateInstallerTests() => Directory.CreateDirectory(_dir);

    private (ReleaseManifest manifest, string sha, string zipPath) MakePackage(string tag = "v2.0.0")
    {
        var zipPath = Path.Combine(_dir, "download", "EDMoza-" + tag.Trim('v') + ".zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        var sha = InstallFixture.WritePackageZip(zipPath, tag.Trim('v'), runningConfigJson: null);
        var manifest = ReleaseManifest.FromJson(ReleaseJson.Build(tag, Path.GetFileName(zipPath),
            InstallFixture.ToFileUri(zipPath), size: new FileInfo(zipPath).Length, checksumHex: sha));
        return (manifest, sha, zipPath);
    }

    private UpdateInstallOptions Options(string targetRoot, string? runningConfigDir = null, bool preserve = true)
        => new()
        {
            TargetRootDir = targetRoot,
            RunningConfigDir = runningConfigDir,
            NowProvider = () => FixedNow,
            StagingRoot = Path.Combine(_dir, "staging"),
            PreserveConfig = preserve,
        };

    [Fact]
    public void Install_Extracts_To_New_Build_Dir_And_Preserves_Config()
    {
        var (manifest, sha, _) = MakePackage();
        var runningGui = InstallFixture.CreateRunningConfigDir(_dir, "{\"masterGain\":0.7,\"schema\":1}");
        var deploys = Path.Combine(_dir, "deploys");

        var installer = new UpdateInstaller(new ReleaseFeedReader(), () => false,
            Options(deploys, runningGui));
        var result = installer.Install(manifest, sha);

        Assert.Equal(InstallOutcome.Installed, result.Outcome);
        // extract-to-new-dir naming: edmoza-live-<TS», and it did NOT exist before.
        Assert.Equal(Path.Combine(deploys, "edmoza-live-" + FixedTs), result.InstallDir);
        string installDir = result.InstallDir!;
        Assert.True(Directory.Exists(Path.Combine(installDir, "gui")), "new build dir must exist with a gui/");
        Assert.True(File.Exists(Path.Combine(installDir, "gui", "EdMoza.AvaloniaUI.exe")));
        // the preserved config landed in the NEW build's gui/.
        var newCfg = Path.Combine(installDir, "gui", "config.json");
        Assert.True(File.Exists(newCfg), "running config must be copied into the new build's gui/ (PreserveConfigOnUpdate=true)");
        Assert.Contains("0.7", File.ReadAllText(newCfg));
        Assert.EndsWith(Path.Combine(UpdatePolicy.GuiSubdir, "EdMoza.AvaloniaUI.exe").Replace('\\', '/'),
            result.LaunchExePath!.Replace('\\', '/'));
    }

    [Fact]
    public void Install_Refuses_While_Engine_Running()
    {
        var (manifest, sha, _) = MakePackage();
        var deploys = Path.Combine(_dir, "deploys");

        var installer = new UpdateInstaller(new ReleaseFeedReader(), () => true, Options(deploys));
        var result = installer.Install(manifest, sha);

        Assert.Equal(InstallOutcome.EngineRunning, result.Outcome);
        Assert.Null(result.InstallDir);
        Assert.Null(result.LaunchExePath);
        Assert.False(Directory.Exists(Path.Combine(deploys, "edmoza-live-" + FixedTs)),
            "no build dir may be created when the engine is running");
    }

    [Fact]
    public void Verify_Failure_Extracts_Nothing()
    {
        var (manifest, _, _) = MakePackage();
        var deploys = Path.Combine(_dir, "deploys");
        var wrong = "0".PadLeft(64, '0').Replace('0', '1');   // definitely wrong digest

        var installer = new UpdateInstaller(new ReleaseFeedReader(), () => false, Options(deploys));
        var result = installer.Install(manifest, wrong);

        Assert.Equal(InstallOutcome.VerifyFailed, result.Outcome);
        Assert.Null(result.InstallDir);
        Assert.False(Directory.Exists(Path.Combine(deploys, "edmoza-live-" + FixedTs)),
            "a failed SHA-256 gate must extract NOTHING (no partial install)");
        // no build dir at all under the target root
        int buildDirs = Directory.Exists(deploys) ? Directory.GetDirectories(deploys, "edmoza-live-*").Length : 0;
        Assert.Equal(0, buildDirs);
    }

    [Fact]
    public void Missing_Checksum_Refuses_To_Install()
    {
        var (manifest, _, _) = MakePackage();
        var deploys = Path.Combine(_dir, "deploys");

        var installer = new UpdateInstaller(new ReleaseFeedReader(), () => false, Options(deploys));
        var result = installer.Install(manifest, "");          // release published no checksum

        Assert.Equal(InstallOutcome.VerifyFailed, result.Outcome);
        Assert.Null(result.InstallDir);
        Assert.False(Directory.Exists(Path.Combine(deploys, "edmoza-live-" + FixedTs)));
    }

    [Fact]
    public void FreshBuild_Dir_Never_Overwrites_An_Existing_Build()
    {
        var (manifest, sha, _) = MakePackage();
        var deploys = Path.Combine(_dir, "deploys");
        Directory.CreateDirectory(Path.Combine(deploys, "edmoza-live-" + FixedTs));   // simulate an earlier same-second build

        var installer = new UpdateInstaller(new ReleaseFeedReader(), () => false, Options(deploys));
        var result = installer.Install(manifest, sha);

        Assert.Equal(InstallOutcome.Installed, result.Outcome);
        Assert.Equal(Path.Combine(deploys, "edmoza-live-" + FixedTs + "-2"), result.InstallDir);
    }

    [Fact]
    public void PreserveConfig_False_Lands_Fresh_Defaults()
    {
        var (manifest, sha, _) = MakePackage();
        var runningGui = InstallFixture.CreateRunningConfigDir(_dir, "{\"masterGain\":0.7}");
        var deploys = Path.Combine(_dir, "deploys-no-preserve");

        var installer = new UpdateInstaller(new ReleaseFeedReader(), () => false, Options(deploys, runningGui, preserve: false));
        var result = installer.Install(manifest, sha);

        Assert.Equal(InstallOutcome.Installed, result.Outcome);
        Assert.False(File.Exists(Path.Combine(result.InstallDir!, "gui", "config.json")),
            "with PreserveConfig=false the new build must NOT carry the running config.json (fresh defaults)");
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }
}