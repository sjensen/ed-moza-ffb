using System;
using System.IO;

namespace EdMoza.AvaloniaUI
{
    /// <summary>
    /// Resolves where ED-MOZA reads/writes its persistent configuration and
    /// profile store.
    ///
    /// WHY THIS EXISTS (t_efd0c8a1): a default Inno Setup install places the app
    /// under <c>{autopf}\ED-MOZA FFB</c> (Program Files), which is READ-ONLY for
    /// the running unprivileged process. The app previously defaulted its
    /// <c>config.json</c> + <c>profiles/</c> to the current working directory, so
    /// on a clean default install the engine could not persist its config and
    /// refused to start. The fix is to redirect the DEFAULT writable location to a
    /// per-user directory and tolerate/migrate a read-only install dir for the
    /// read-only binaries.
    ///
    /// RULE (keeps the legacy dev/test semantics, fixes the read-only install):
    ///   * An explicit <c>EDMOZA_CONFIG_ROOT</c> environment override wins
    ///     (an ops/test seam for forcing a specific config home).
    ///   * Otherwise, if the process current working directory is writable,
    ///     config + profiles live there (CWD) — this preserves the long-standing
    ///     dev run and the many tests (incl. the headless render suite's isolated
    ///     CWD pinning) that read/write a CWD-relative <c>config.json</c>.
    ///   * Otherwise (a read-only CWD, e.g. a Program Files install) config +
    ///     profiles live under <c>%LOCALAPPDATA%\EDMozaBridge</c>, and a
    ///     <c>config.json</c> found next to the app binaries is migrated there
    ///     ONCE so an upgrade carries the operator's settings (defect history:
    ///     a stale config reverted the 8 mozaEvents toggles).
    /// </summary>
    public sealed class ConfigPaths
    {
        /// <summary>Per-user app-data dir name — reused by the durable bridge.log /
        /// recorded-defaults / adapter-trace writers, so all persistent state
        /// lands under one writable root.</summary>
        public const string AppDataDirName = "EDMozaBridge";

        /// <summary>Optional explicit config home (test/ops seam).</summary>
        public const string RootOverrideEnvVar = "EDMOZA_CONFIG_ROOT";

        private static readonly string defaultUserRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppDataDirName);

        // Injectability for tests — [ThreadStatic] so a test pinning a read-only
        // "install" never leaks into other tests (the suite has no CollectionBehavior
        // and runs classes in parallel; resolution happens synchronously on the
        // caller's thread, so thread-scoped seams are both isolated and sufficient).
        private static Func<string, bool> _writableProbe = DefaultWritableProbe;
        [ThreadStatic] private static Func<string, bool>? _writableProbeOverride;
        [ThreadStatic] private static string? _userConfigRootOverride;
        [ThreadStatic] private static string? _cwdOverride;

        /// <summary>Set the seams used by resolution (test-only). Restore via ResetOverrides.</summary>
        internal static void OverrideForTest(Func<string, bool>? writableProbe = null,
            string? userRoot = null, string? cwd = null)
        {
            _writableProbeOverride = writableProbe;
            _userConfigRootOverride = userRoot;
            _cwdOverride = cwd;
        }

        /// <summary>Reset resolution seams back to the real OS defaults (test-only).</summary>
        internal static void ResetOverrides()
        {
            _writableProbeOverride = null;
            _userConfigRootOverride = null;
            _cwdOverride = null;
        }

        /// <summary>The process current working directory (live — Headless tests
        /// re-point it per test, so it must never be snapshotted).</summary>
        private static string CurrentCwd => _cwdOverride ?? Environment.CurrentDirectory;

        private static Func<string, bool> WritableProbe =>
            _writableProbeOverride ?? _writableProbe;

        /// <summary>True when a directory accepts new files (a read/write probe).</summary>
        private static bool DefaultWritableProbe(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return false;
                var probe = Path.Combine(dir, ".edmoza-w" + Guid.NewGuid().ToString("N"));
                using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { /* creating is the probe */ }
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>The resolved per-user writable home (Program Files install case).</summary>
        private static string UserConfigRoot => _userConfigRootOverride ?? defaultUserRoot;

        /// <summary>The resolved config home directory (writable by the user).</summary>
        public static string ConfigDirectory()
        {
            var env = Environment.GetEnvironmentVariable(RootOverrideEnvVar);
            if (!string.IsNullOrWhiteSpace(env)) return env;

            var cwd = CurrentCwd;
            if (WritableProbe(cwd)) return cwd;

            // Read-only CWD (Program Files install): the per-user writable home.
            // Creating it is the migration trigger's guarantee that the target dir
            // exists before any write.
            return UserConfigRoot;
        }

        /// <summary>The resolved <c>config.json</c> path (writable).</summary>
        public static string ConfigFilePath() => Path.Combine(ConfigDirectory(), "config.json");

        /// <summary>The resolved purposeful profile store directory.</summary>
        public static string ProfilesDirectory() => Path.Combine(ConfigDirectory(), "profiles");

        /// <summary>
        /// Ensure the effective config root directory exists (never throws — a
        /// directory that we cannot create will simply fail the later save, which
        /// surfaces a clear error instead of a process crash).
        /// </summary>
        public static void EnsureConfigRoot()
        {
            var root = ConfigDirectory();
            try { if (!Directory.Exists(root)) Directory.CreateDirectory(root); }
            catch (Exception) { /* surfaced on the next save/load */ }
        }

        /// <summary>
        /// One-time migration: when the resolved config home is the per-user root
        /// (i.e. the app is NOT running from a writable CWD — the installed case),
        /// copy a config.json found next to the app binaries (or in the read-only
        /// CWD/install dir) into the per-user home IF the home does not yet have
        /// one. This carries the operator's settings across an install/upgrade and
        /// never overwrites a newer per-user config (idempotent; the source is only
        /// ever READ, so a read-only install dir is tolerated).
        /// </summary>
        public static void MigrateFromInstallDirIfNeeded()
        {
            var home = ConfigDirectory();
            var cwd = CurrentCwd;
            var target = Path.Combine(home, "config.json");
            if (File.Exists(target)) return;           // already migrated / newer config
            if (!string.Equals(home, cwd, StringComparison.OrdinalIgnoreCase)
                && !WritableProbe(cwd))              // only migrate when leaving a read-only CWD
            {
                // Candidate sources: next to the exe (published layout gui\config.json
                // ends up in AppContext.BaseDirectory's parent context; the flat package
                // may place it in CWD too), then the CWD.
                string[] candidates =
                {
                    Path.Combine(AppContext.BaseDirectory, "config.json"),
                    Path.Combine(cwd, "config.json")
                };
                foreach (var src in candidates)
                {
                    if (!File.Exists(src)) continue;
                    try
                    {
                        EnsureConfigRoot();
                        File.Copy(src, target, overwrite: false);
                        return;
                    }
                    catch (Exception)
                    {
                        // fall through; a migration failure must never crash startup
                    }
                }
            }
        }

        /// <summary>
        /// Resolve a request for the default config file to an actual writable path.
        /// A caller that passes nothing, an empty value, or the legacy relative
        /// <c>"config.json"</c> gets the resolver's writable default; a caller that
        /// passes an explicit path (tests, export/import, CLI) is honoured verbatim.
        /// </summary>
        public static string ResolveConfigFile(string? requested)
        {
            if (!string.IsNullOrWhiteSpace(requested)
                && !string.Equals(requested, "config.json", StringComparison.Ordinal))
                return requested!;
            return ConfigFilePath();
        }
    }
}