using System;
using System.IO;

namespace EdMoza.AvaloniaUI.Update
{
    /// <summary>
    /// The single, clearly-marked place that holds the auto-update CONFIG POLICY and
    /// the per-user paths it writes to.
    ///
    /// CONFIG POLICY (STANDING — Scott directive 2026-10-30, AMENDED): the auto-update
    /// install MUST retain the operator's current configuration. The earlier
    /// "fresh-defaults override" DOES NOT apply to the auto-update path — flipping
    /// <see cref="PreserveConfigOnUpdate"/> to false is the one-line switch that
    /// returns to fresh-defaults (a future operator decision), exactly like the
    /// historical override. Config migration (schema versioned) happens at LOAD time
    /// (see ConfigSchemaMigrator), so a preserved config from an older build loads
    /// safely into a newer one.
    /// </summary>
    public static class UpdatePolicy
    {
        public const string AppDataDirName = "EDMozaBridge";
        public const string UpdatesSubdir = "updates";
        public const string PackageFileName = "pkg.zip";
        public const string GuiSubdir = "gui";
        public const string ConfigFileName = "config.json";
        /// <summary>The launcher (desktop shortcut) auto-resolves the NEWEST edmoza-live-* dir.</summary>
        public const string BuildDirPrefix = "edmoza-live-";

        /// <summary>
        /// THE SINGLE MARKED CONFIG-POLICY SWITCH for auto-update installs. TRUE
        /// (standing Scott directive, AMENDED 2026-10-30) = copy the running build's
        /// gui/config.json into the new build before launching (same as the
        /// install-EDMoza.ps1 import_config task). Flip to FALSE to return to
        /// fresh-defaults. Schema migration happens at load, so carrying the config
        /// forward is safe across version changes.
        /// </summary>
        public const bool PreserveConfigOnUpdate = true;

        /// <summary>Where the running build's gui dir sits (AppContext.BaseDirectory) — source of the preserved config.</summary>
        public static string RunningGuiDir()
            => AppContext.BaseDirectory;

        /// <summary>
        /// Per-user working root for the self-updater: %LOCALAPPDATA%\EDMozaBridge\updates.
        /// Deliberately NOT the Program Files install dir (read-only) — downloads,
        /// staged packages and temp extraction land under the user's writable app-data.
        /// </summary>
        public static string UpdatesRoot()
            => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppDataDirName, UpdatesSubdir);

        /// <summary>One per-version staging dir under the updates root.</summary>
        public static string VersionDir(string version)
            => Path.Combine(UpdatesRoot(), version);

        /// <summary>The downloaded-but-not-yet-verified package path.</summary>
        public static string PackagePath(string version)
            => Path.Combine(VersionDir(version), PackageFileName);
    }
}