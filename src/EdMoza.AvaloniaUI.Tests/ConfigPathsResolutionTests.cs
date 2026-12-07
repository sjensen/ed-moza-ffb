// t_efd0c8a1 — CRITICAL: ED-MOZA could not save config.json in a default install
// (Program Files is read-only for the unprivileged app) so the engine refused to
// start. Lock in the app-side resolution: the DEFAULT config + profiles location
// must be a per-user, writable home when the CWD is read-only (the install case),
// keep the legacy CWD semantics when the CWD IS writable (dev/tests), and migrate
// a config that shipped next to the binaries into the home exactly once.

using System;
using System.IO;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests
{
    public class ConfigPathsResolutionTests : IDisposable
    {
        public void Dispose() => ConfigPaths.ResetOverrides();

        private static string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "edmoza-cfgpath-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        // (a) A WRITABLE CWD keeps the legacy default — config.json + profiles/ land
        // next to the process (dev run, isolated-CWD tests). No behaviour change.
        [Fact]
        public void Writable_Cwd_Keeps_Legacy_Cwd_Default()
        {
            var cwd = TempDir();
            ConfigPaths.OverrideForTest(writableProbe: _ => true, cwd: cwd);

            Assert.Equal(Path.Combine(cwd, "config.json"), ConfigPaths.ConfigFilePath());
            Assert.Equal(Path.Combine(cwd, "profiles"), ConfigPaths.ProfilesDirectory());
            Assert.Equal(Path.Combine(cwd, "config.json"), ConfigPaths.ResolveConfigFile(null));
            Assert.Equal(Path.Combine(cwd, "config.json"), ConfigPaths.ResolveConfigFile("config.json"));
        }

        // (b) A READ-ONLY CWD (the Program Files install): the default config must
        // redirect to a per-user writable home, never the un-writable install dir.
        [Fact]
        public void ReadOnly_Cwd_Redirects_Default_To_PerUser_Writable_Home()
        {
            var userRoot = TempDir();
            ConfigPaths.OverrideForTest(writableProbe: _ => false, userRoot: userRoot, cwd: @"C:\Program Files\ED-MOZA FFB\gui");

            var cfg = ConfigPaths.ConfigFilePath();
            Assert.StartsWith(userRoot, cfg, StringComparison.Ordinal);
            Assert.EndsWith("config.json", cfg, StringComparison.Ordinal);
            Assert.StartsWith(userRoot, ConfigPaths.ProfilesDirectory(), StringComparison.Ordinal);
            Assert.Equal(cfg, ConfigPaths.ResolveConfigFile(null));
            Assert.Equal(cfg, ConfigPaths.ResolveConfigFile("config.json"));
        }

        // (c) An EXPLICIT path given by a caller (tests, export/import, CLI) is
        // honoured verbatim and never re-routed — only the default is resolved.
        [Fact]
        public void Explicit_Path_Is_Honoured_Verbatim()
        {
            var cwd = TempDir();
            ConfigPaths.OverrideForTest(writableProbe: _ => false, userRoot: TempDir(), cwd: cwd);

            var explicitPath = Path.Combine(cwd, "explicit", "my-config.json");
            Assert.Equal(explicitPath, ConfigPaths.ResolveConfigFile(explicitPath));
        }

        // (d) Migration: when the app is running from a READ-ONLY install dir and the
        // per-user home has no config yet, a config.json found next to the binaries
        // is copied in ONCE (tolerance of the read-only install for the binaries).
        [Fact]
        public void ReadOnly_Install_Migrates_Binaries_Adjacent_Config_Once()
        {
            var userRoot = TempDir();
            var installDir = TempDir();
            ConfigPaths.OverrideForTest(writableProbe: _ => false, userRoot: userRoot, cwd: installDir);

            // Ship a config next to the app "binaries" layout the installer produces.
            var shipped = Path.Combine(installDir, "config.json");
            File.WriteAllText(shipped, "{\"masterGain\":0.77}");

            // First run: migrated into the home.
            ConfigPaths.MigrateFromInstallDirIfNeeded();
            var home = Path.Combine(userRoot, "config.json");
            Assert.True(File.Exists(home), "a read-only install must migrate its config into the per-user home");
            Assert.Contains("0.77", File.ReadAllText(home));

            // A user edit must NOT be clobbered on a later run (idempotent).
            File.WriteAllText(home, "{\"masterGain\":0.33}");
            ConfigPaths.MigrateFromInstallDirIfNeeded();
            Assert.Contains("0.33", File.ReadAllText(home));
        }

        // (e) A WRITABLE CWD never triggers migration (dev run: the CWD config IS the
        // real config; there is no separate home to migrate into).
        [Fact]
        public void Writable_Cwd_Does_Not_Migrate_Into_A_User_Home()
        {
            var cwd = TempDir();
            var userRoot = TempDir();
            File.WriteAllText(Path.Combine(cwd, "config.json"), "{\"masterGain\":0.9}");
            ConfigPaths.OverrideForTest(writableProbe: _ => true, userRoot: userRoot, cwd: cwd);

            ConfigPaths.MigrateFromInstallDirIfNeeded();
            Assert.False(File.Exists(Path.Combine(userRoot, "config.json")),
                "a writable CWD must keep using its own config, not migrate to a user home");
        }

        // (f) END-TO-END ACCEPTANCE (engine-start): Start() from a READ-ONLY install
        // CWD must still succeed — it persists config into the per-user writable home
        // and the engine runs. This is exactly the "fresh default install -> launch ->
        // config.json writable -> engine starts" contract. The override is active only
        // for the synchronous Start()/Stop() window (the static is process-global and
        // the suite is parallel), then restored before assertions.
        [Fact]
        public void Start_From_ReadOnly_Install_Cwd_Succeeds_And_Persists_To_User_Home()
        {
            var userRoot = TempDir();
            var telDir = TempDir();
            var vm = new MainViewModel(new HarnessHost());
            vm.Config.TelemetryDir = telDir;
            try
            {
                // Emulate a Program-Files-style read-only CWD that the running app
                // cannot write — active only across the synchronous Start/Stop window.
                ConfigPaths.OverrideForTest(writableProbe: _ => false, userRoot: userRoot, cwd: @"C:\Program Files\ED-MOZA FFB\gui");
                try
                {
                    // Default Start() (no explicit path) must succeed.
                    bool ok = vm.Start();
                    Assert.True(ok, "Start() must succeed from a read-only install dir");
                    Assert.True(vm.IsRunning, "the engine must start from a clean install");
                }
                finally
                {
                    try { vm.Stop(); } catch { }
                    ConfigPaths.ResetOverrides();
                }

                // The config must be writable and present in the per-user home.
                var homeCfg = Path.Combine(userRoot, "config.json");
                Assert.True(File.Exists(homeCfg), "config.json must exist in the per-user writable home");
                Assert.True(new FileInfo(homeCfg).Length > 0, "saved config must be non-empty");
            }
            finally
            {
                try { Directory.Delete(telDir, recursive: true); } catch { }
            }
        }
    }
}