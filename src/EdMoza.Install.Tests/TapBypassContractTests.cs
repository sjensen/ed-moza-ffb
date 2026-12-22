// W4 §6 + the card's "no registry key, no service, no driver" clause (t_cf045e18).
//
// Bypass is a STATED outcome: where the six hooks do not resolve, the install writes nothing into the
// game directory and publishes a machine-readable Bypassed record carrying the observed reason. It
// is opt-in (the caller hands the installer the tap log to check), because a log written by an older
// game build must never silently veto a later, fixed install.
//
// The last test is a structural guard for the install scope: this library must not be able to touch
// the registry, a service or a driver, so it may not reference their APIs at all.

using EdMoza.Install;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Install.Tests;

public class TapBypassContractTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private static string WriteLog(string dir, bool hooksResolved)
    {
        var path = Path.Combine(dir, "tap.log");
        if (hooksResolved)
        {
            File.WriteAllLines(path, new[]
            {
                "edmoza-tap: loaded, pid=4242",
                "edmoza-tap: PostEvent hooked at 0x7ff",
                "edmoza-tap: ExecuteActionOnEvent hooked at 0x800",
                "edmoza-tap: SetPosition hooked at 0x900",
                "edmoza-tap: SetDefaultListeners hooked at 0xA00",
                "edmoza-tap: PostEvent(name) hooked at 0xB00",
                "edmoza-tap: ExecuteActionOnEvent(name) hooked at 0xC00",
                "edmoza-tap: 4/4 hooks installed (+2/2 name-based), publishing",
            });
        }
        else
        {
            File.WriteAllLines(path, new[]
            {
                "edmoza-tap: loaded, pid=4242",
                "edmoza-tap: PostEvent export NOT FOUND",
                "edmoza-tap: ExecuteActionOnEvent export NOT FOUND",
                "edmoza-tap: SetPosition export NOT FOUND",
                "edmoza-tap: SetDefaultListeners export NOT FOUND",
                "edmoza-tap: PostEvent(name) export NOT FOUND",
                "edmoza-tap: ExecuteActionOnEvent(name) export NOT FOUND",
                "edmoza-tap: 0/4 hooks installed (+0/2 name-based), publishing",
            });
        }
        return path;
    }

    private static (TapInstaller Installer, string Game, string Manifest, string Status) Rig(string name)
    {
        var root = Fixtures.TempDir(name);
        var game = Fixtures.FakeGameDir(root);
        return (new TapInstaller(new FaultFs(), null, () => T0),
            game,
            Path.Combine(root, "state", "install-manifest.json"),
            Path.Combine(root, "state", "tap-status.json"));
    }

    [Fact]
    public void A_Log_Reporting_Zero_Hooks_Installs_Nothing_And_Publishes_Bypassed()
    {
        var (installer, game, manifestPath, statusPath) = Rig("bypass-refuse");
        var log = WriteLog(Fixtures.TempDir("bypass-refuse-log"), hooksResolved: false);
        var source = Fixtures.WriteSourceTap(Fixtures.TempDir("bypass-refuse-src"), Fixtures.TapBytes());

        var outcome = installer.Install(
            new TapInstallRequest(source, game, ManifestPath: manifestPath, StatusPath: statusPath,
                TapLogPath: log),
            new TapInstallOptions(RefuseWhenLastLoadResolvedNothing: true));

        Assert.Equal(TapStates.Bypassed, outcome.State);
        Assert.Equal(TapInstallDisposition.Bypassed, outcome.Disposition);
        Assert.False(outcome.Changed);
        Assert.False(File.Exists(Path.Combine(game, "dinput8.dll")), "the game must be left unmodified");
        Assert.False(File.Exists(manifestPath));
        Assert.Contains("0/4", outcome.Detail);

        var status = TapStatusFile.Load(statusPath);
        Assert.NotNull(status);
        Assert.Equal(TapStates.Bypassed, status!.State);
        Assert.Contains("PostEvent", status.Reason!);
        Assert.Null(status.TapPath);
    }

    [Fact]
    public void A_Log_Reporting_Resolved_Hooks_Does_Not_Block_The_Install()
    {
        var (installer, game, manifestPath, statusPath) = Rig("bypass-healthy");
        var log = WriteLog(Fixtures.TempDir("bypass-healthy-log"), hooksResolved: true);
        var source = Fixtures.WriteSourceTap(Fixtures.TempDir("bypass-healthy-src"), Fixtures.TapBytes());

        var outcome = installer.Install(
            new TapInstallRequest(source, game, ManifestPath: manifestPath, StatusPath: statusPath,
                TapLogPath: log),
            new TapInstallOptions(RefuseWhenLastLoadResolvedNothing: true));

        Assert.Equal(TapInstallDisposition.Installed, outcome.Disposition);
        Assert.True(File.Exists(Path.Combine(game, "dinput8.dll")));
    }

    [Fact]
    public void An_Unreadable_Tap_Log_Never_Becomes_A_Bypass_Verdict()
    {
        var (installer, game, manifestPath, _) = Rig("bypass-unreadable");
        var logPath = Path.Combine(Fixtures.TempDir("bypass-unreadable-log"), "tap.log");
        Directory.CreateDirectory(logPath); // unreadable on purpose
        var source = Fixtures.WriteSourceTap(Fixtures.TempDir("bypass-unreadable-src"), Fixtures.TapBytes());

        var outcome = installer.Install(
            new TapInstallRequest(source, game, ManifestPath: manifestPath, TapLogPath: logPath),
            new TapInstallOptions(RefuseWhenLastLoadResolvedNothing: true));

        Assert.NotEqual(TapStates.Bypassed, outcome.State);
        Assert.Equal(TapInstallDisposition.Installed, outcome.Disposition);
    }

    [Fact]
    public void Without_The_Opt_In_A_Previous_Bypass_Log_Does_Not_Veto_A_New_Tap()
    {
        var (installer, game, manifestPath, _) = Rig("bypass-not-opted");
        var log = WriteLog(Fixtures.TempDir("bypass-not-opted-log"), hooksResolved: false);
        var source = Fixtures.WriteSourceTap(Fixtures.TempDir("bypass-not-opted-src"), Fixtures.TapBytes());

        var outcome = installer.Install(new TapInstallRequest(source, game, ManifestPath: manifestPath,
            TapLogPath: log));

        Assert.Equal(TapInstallDisposition.Installed, outcome.Disposition);
    }

    [Fact]
    public void The_Install_Library_Cannot_Reach_The_Registry_A_Service_Or_A_Driver()
    {
        var assembly = typeof(TapInstaller).Assembly;

        var references = assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        foreach (var forbidden in new[] { "Microsoft.Win32", "System.ServiceProcess", "System.Management", "System.Diagnostics.EventLog" })
        {
            Assert.DoesNotContain(references,
                r => r.StartsWith(forbidden, StringComparison.OrdinalIgnoreCase));
        }

        var suspicious = assembly.GetTypes()
            .Select(t => t.FullName ?? t.Name)
            .Where(n => n.Contains("Registry", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("ServiceController", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("DriverInstall", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.Empty(suspicious);
    }
}