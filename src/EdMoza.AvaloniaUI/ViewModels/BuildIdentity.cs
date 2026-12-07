using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// At-a-glance identity of the RUNNING build, read from the shipped package rather
    /// than a hardcoded constant. The GUI exe runs from the deploy's <c>gui/</c> directory;
    /// the deploy script writes a <c>BUILD.txt</c> provenance file at the package root
    /// (one level above the exe) and copies <c>MOZA_SDK.dll</c> app-local into <c>gui/</c>.
    /// This value object captures everything valuable from that file: the release version
    /// (e.g. 3.6, from the <c>-- vX.Y --</c> header or the <c>build/v3.Y-…</c> branch name),
    /// the branch @ commit build id, the build date/time, and the MOZA SDK DLL version.
    /// </summary>
    public sealed record BuildIdentity(
        string Version,
        string Branch,
        string Commit,
        string BuiltAt,
        string MozaSdkVersion)
    {
        /// <summary>Sentinel for "no provenance found" — every string empty.</summary>
        public static BuildIdentity Unknown { get; } = new("", "", "", "", "");

        /// <summary>True when any build id/provenance was located in the package.</summary>
        public bool Found => Branch.Length > 0 || Commit.Length > 0;

        /// <summary>Human "branch @ commit" build id, tolerant of either part missing.</summary>
        public string BuildId { get; } = BuildIdFrom(Branch, Commit);

        /// <summary>Toggle for the Diagnostics Build panel's "present" vs "unknown" state.</summary>
        /// True when a release version marker was found OR any build provenance exists —
        /// a build id alone still counts as a present identity so a non-versioned (develop)
        /// build is never blanked to "unknown".
        public bool HasVersion => Version.Length > 0 || Found;

        /// <summary>Version shown, or a real fallback when none was found.</summary>
        /// A release branch/header yields its vX.Y (e.g. 3.7); otherwise — a plain
        /// <c>develop</c> build whose BUILD.txt carries only the branch @ commit id — the
        /// version readout falls back to the build id so the panel never shows a bare
        /// "unknown" for a build we did ship.
        public string VersionReadout =>
            Version.Length > 0 ? Version : (Found ? BuildId : UnknownLabel);

        private const string UnknownLabel = "unknown";

        private static string BuildIdFrom(string branch, string commit)
        {
            if (branch.Length == 0 && commit.Length == 0) return "no build id found";
            if (branch.Length == 0) return $"commit {commit}";
            if (commit.Length == 0) return branch;
            return $"{branch} @ {commit}";
        }
    }

    /// <summary>
    /// Locates and parses the deployed build's provenance. <see cref="FromDirectory"/> finds
    /// <c>BUILD.txt</c> and <c>MOZA_SDK.dll</c> relative to a base directory (the GUI exe's
    /// <see cref="AppContext.BaseDirectory"/> in production) and returns a <see cref="BuildIdentity"/>.
    /// Every failure path degrades to <see cref="BuildIdentity.Unknown"/> — a missing or
    /// malformed provenance file must never break the GUI, it only blanks the panel.
    /// </summary>
    public static class BuildIdentityLoader
    {
        // Compact, one-line provenance written by the current deploy pipeline:
        //   "fix/ci-green-t_ac868897 @ 65e0f8d  (2026-10-20 18:35)"
        private static readonly Regex CompactLine =
            new(@"^\s*(?<branch>\S+)\s+@\s+(?<commit>[0-9a-f]{7,40})(?:\s*\((?<built>[^)]*)\))?\s*$",
                RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Structured provenance (older format):
        //   "ED-MOZA FFB -- BUILD INDICATOR -- v3.3"  +  "Branch   : build/v3.3-…" / "Commit   : daaa842" / "Built    : 2026-10-17 (EDT)"
        // Version appears after a "--" marker either as "-- v3.3" (end of line) or
        // "-- vX.Y --" (a bracketed marker); the token is v\d+(\.\d+)+ either way.
        private static readonly Regex VersionHeader =
            new(@"--\s*v(?<ver>[0-9]+(?:\.[0-9]+)+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex VersionInBranch =
            new(@"v(?<ver>[0-9]+(?:\.[0-9]+)+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // t_ed5f8a7b: the deploy pipeline now writes an explicit release-version line
        // (`version=<X.Y.Z>`) that the self-updater compares against. It wins over the
        // inferred header/branch version so the comparison uses exactly what shipped.
        private static readonly Regex VersionLine =
            new(@"^\s*version\s*=\s*(?<ver>[0-9]+(?:\.[0-9]+)+)\s*$",
                RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);
        private static readonly Regex Field =
            new(@"^\s*(?<name>Branch|Commit|Built)\s*:\s*(?<val>.+?)\s*$",
                RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

        /// <summary>
        /// Resolve the running build's identity from a base directory. Searches for
        /// <c>BUILD.txt</c> in the base dir, then one/two levels up (the compact deploy puts
        /// it at the package root, one level above <c>gui/</c>; older layouts ship it inside
        /// the gui dir). Also reads <see cref="AppContext.BaseDirectory"/>-relative
        /// <c>MOZA_SDK.dll</c> for the SDK version. Never throws.
        /// </summary>
        public static BuildIdentity FromDirectory(string baseDir)
        {
            try
            {
                var buildTxt = LocateBuildTxt(baseDir);
                if (buildTxt is null)
                    return new BuildIdentity("", "", "", "", MozaSdkVersionFrom(baseDir));

                var identity = Parse(File.ReadAllText(buildTxt));
                return identity with { MozaSdkVersion = MozaSdkVersionFrom(baseDir) };
            }
            catch (Exception)
            {
                return BuildIdentity.Unknown;
            }
        }

        /// <summary>Parse BUILD.txt text (either the compact one-line or structured format).</summary>
        public static BuildIdentity Parse(string buildTxt)
        {
            // Structured fields first (they may coexist with the compact line).
            string? branch = null, commit = null, built = null;
            foreach (Match m in Field.Matches(buildTxt))
            {
                var val = m.Groups["val"].Value.Trim();
                switch (m.Groups["name"].Value.ToLowerInvariant())
                {
                    case "branch": branch ??= val; break;
                    case "commit": commit ??= val; break;
                    case "built":  built  ??= val; break;
                }
            }

            // Compact first line ("branch @ commit (date)") wins over structured when present.
            var compact = CompactLine.Match(buildTxt.TrimStart().Split('\n')[0].Trim());
            if (compact.Success)
            {
                branch = compact.Groups["branch"].Value;
                commit = compact.Groups["commit"].Value;
                if (compact.Groups["built"].Success) built = compact.Groups["built"].Value;
            }

            var version = ExtractVersion(buildTxt, branch);
            return new BuildIdentity(version ?? "", branch ?? "", commit ?? "", built ?? "", "");
        }

        /// <summary>Version from a <c>-- vX.Y --</c> header, else from the branch name.</summary>
        private static string? ExtractVersion(string buildTxt, string? branch)
        {
            // t_ed5f8a7b: an explicit `version=<X.Y.Z>` line (the self-update source)
            // wins over any inference.
            var vline = VersionLine.Match(buildTxt);
            if (vline.Success && vline.Groups["ver"].Success)
                return vline.Groups["ver"].Value;

            var header = VersionHeader.Match(buildTxt);
            if (header.Success && header.Groups["ver"].Success)
                return header.Groups["ver"].Value;

            if (branch is not null)
            {
                var inBranch = VersionInBranch.Match(branch);
                if (inBranch.Success && inBranch.Groups["ver"].Success)
                    return inBranch.Groups["ver"].Value;
            }
            return null;
        }

        /// <summary>Find BUILD.txt in baseDir, baseDir/.., baseDir/../.. (first hit wins).</summary>
        private static string? LocateBuildTxt(string baseDir)
        {
            foreach (var candidate in new[]
                     {
                         Path.Combine(baseDir, "BUILD.txt"),
                         Path.Combine(baseDir, "..", "BUILD.txt"),
                         Path.Combine(baseDir, "..", "..", "BUILD.txt"),
                     })
            {
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            return null;
        }

        /// <summary>File-version of the app-local MOZA_SDK.dll, or "" when absent/unreadable.</summary>
        private static string MozaSdkVersionFrom(string baseDir)
        {
            try
            {
                var dll = Path.Combine(baseDir, "MOZA_SDK.dll");
                if (!File.Exists(dll)) return "";
                var v = FileVersionInfo.GetVersionInfo(dll);
                return v.FileVersion ?? v.ProductVersion ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}