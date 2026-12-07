using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace EdMoza.AvaloniaUI.Update
{
    public enum InstallOutcome
    {
        /// <summary>The engine is live — we refuse rather than install over a running base.</summary>
        EngineRunning,
        DownloadFailed,
        /// <summary>SHA-256 did not match (or no checksum was published) — nothing was extracted.</summary>
        VerifyFailed,
        ExtractionFailed,
        Installed
    }

    public sealed class UpdateInstallResult
    {
        public InstallOutcome Outcome { get; init; }
        public string Message { get; init; } = "";
        public string? InstallDir { get; init; }
        public string? LaunchExePath { get; init; }
        public bool Success => Outcome == InstallOutcome.Installed;
    }

    /// <summary>
    /// Per-install switchable behaviour (injectable so the suite can pin a temp target
    /// root and a fixed timestamp; production uses the live paths and the real clock).
    /// </summary>
    public sealed class UpdateInstallOptions
    {
        /// <summary>The directory that receives the new <c>edmoza-live-&lt;TS&gt;</c> build.
        /// Null ⇒ auto-resolve to the grandparent of the running gui dir (the folder
        /// that already holds the edmoza-live-* deploy dirs, which the launcher scans
        /// for the newest).</summary>
        public string? TargetRootDir { get; init; }

        /// <summary>The running build's gui dir (source of the preserved config).
        /// Null ⇒ <see cref="AppContext.BaseDirectory"/>.</summary>
        public string? RunningConfigDir { get; init; }

        /// <summary>Clock source for the new-build timestamp (tests pin a fixed value). Default: real now.</summary>
        public Func<DateTime> NowProvider { get; init; } = () => DateTime.Now;

        /// <summary>Staging root for the downloaded package. Null ⇒ the per-user
        /// %LOCALAPPDATA%\EDMozaBridge\updates root; tests pin a temp dir so no real
        /// user app-data is touched.</summary>
        public string? StagingRoot { get; init; }

        /// <summary>
        /// THE MARKED CONFIG-POLICY SWITCH (see <see cref="UpdatePolicy.PreserveConfigOnUpdate"/>).
        /// Kept on this type too so a caller can see/flip the per-install behaviour at a
        /// glance; default matches the standing directive.
        /// </summary>
        public bool PreserveConfig { get; init; } = UpdatePolicy.PreserveConfigOnUpdate;
    }

    /// <summary>
    /// Download + verify + extract-to-new-dir install. This is the ghost-free core:
    /// it performs REAL work (streams the zip, SHA-256 verifies it, extracts to a brand
    /// new <c>edmoza-live-&lt;TS&gt;</c> dir, applies the <see cref="UpdatePolicy"/> config
    /// policy via <see cref="ConfigSchemaMigrator"/>-safe copy) and is fully drivable under
    /// WSL because every I/O target is injectable and the asset download honours
    /// <c>file://</c>. The caller (MainViewModel) owns the engine-running guard surface
    /// (it passes the real <see cref="EdMoza.Harness.Host.HarnessHost.Running"/> in
    /// production) and the post-install launch; nothing here ever launches or exits a
    /// process.
    /// Safety invariants:
    ///  * refuse while the engine is live (<see cref="InstallOutcome.EngineRunning"/>);
    ///  * never extract before the SHA-256 gate passes; a verify failure leaves NO
    ///    extraction and surfaces an error (<see cref="InstallOutcome.VerifyFailed"/>);
    ///  * a failed extraction deletes the half-written new build dir (no partial install);
    ///  * the new build always lands in a FRESH directory that did not previously exist.
    /// </summary>
    public sealed class UpdateInstaller
    {
        private readonly IReleaseFeedReader _reader;
        private readonly Func<bool> _engineRunning;
        private readonly Action<double, string> _progress;
        private readonly UpdateInstallOptions _options;

        public UpdateInstaller(
            IReleaseFeedReader reader,
            Func<bool> engineRunning,
            UpdateInstallOptions? options = null,
            Action<double, string>? progress = null)
        {
            _reader = reader;
            _engineRunning = engineRunning ?? (() => false);
            _options = options ?? new UpdateInstallOptions();
            _progress = progress ?? ((_, _) => { });
        }

        public UpdateInstallResult Install(ReleaseManifest manifest, string? sha256Hex)
        {
            if (_engineRunning())
            {
                return new UpdateInstallResult
                {
                    Outcome = InstallOutcome.EngineRunning,
                    Message = "Stop the engine before installing an update"
                };
            }

            if (!manifest.TryGetVersion(out var version))
            {
                return new UpdateInstallResult { Outcome = InstallOutcome.DownloadFailed, Message = $"release tag '{manifest.TagName}' is not a version" };
            }
            var versionString = version.ToString();
            var zip = manifest.ZipAsset();
            if (zip is null)
            {
                return new UpdateInstallResult { Outcome = InstallOutcome.DownloadFailed, Message = "no EDMoza <ver>.zip asset in release" };
            }

            // ---- 1. Stage + download the package (under the writable staging root) ----
            string packagePath = _options.StagingRoot is not null
                ? Path.Combine(_options.StagingRoot, versionString, UpdatePolicy.PackageFileName)
                : UpdatePolicy.PackagePath(versionString);
            try { Directory.CreateDirectory(Path.GetDirectoryName(packagePath)!); }
            catch (Exception ex) { return Fail(InstallOutcome.DownloadFailed, "cannot create updates dir", ex); }

            var download = DownloadTo(zip.BrowserDownloadUrl, packagePath);
            if (!download.Success)
                return new UpdateInstallResult { Outcome = InstallOutcome.DownloadFailed, Message = download.Error ?? "download failed" };
            _progress(0.9, "verifying checksum");

            // ---- 2. SHA-256 gate (fail closed; no checksum ⇒ never trust the zip) ----
            if (!Sha256Verifier.Verify(packagePath, sha256Hex))
            {
                return new UpdateInstallResult
                {
                    Outcome = InstallOutcome.VerifyFailed,
                    Message = "SHA-256 checksum mismatch (or missing checkum) — install aborted, nothing was extracted"
                };
            }

            // ---- 3. Extract to a brand-new build dir ----
            string runningConfigDir = _options.RunningConfigDir ?? AppContext.BaseDirectory;
            string targetRoot = _options.TargetRootDir ?? ParentOf(ParentOf(runningConfigDir));
            string buildDir = UniqueBuildDir(targetRoot, _options.NowProvider());
            try
            {
                Directory.CreateDirectory(buildDir);
                ZipFile.ExtractToDirectory(packagePath, buildDir, overwriteFiles: false);
            }
            catch (Exception ex)
            {
                TryDelete(buildDir);           // no partial install
                return new UpdateInstallResult { Outcome = InstallOutcome.ExtractionFailed, Message = ex.Message };
            }

            // ---- 4. Config policy: preserve the running config into the new gui ----
            if (_options.PreserveConfig)
                PreserveConfigIntoTarget(runningConfigDir, buildDir);

            // ---- 5. The new gui exe the caller will launch ----
            string? foundExe = FindGuiExe(buildDir);
            if (foundExe is null)
            {
                TryDelete(buildDir);
                return new UpdateInstallResult { Outcome = InstallOutcome.ExtractionFailed, Message = "new build has no gui/EdMoza.AvaloniaUI.exe — refusing to launch" };
            }
            string launchExe = foundExe;

            _progress(1.0, "installed");
            return new UpdateInstallResult
            {
                Outcome = InstallOutcome.Installed,
                Message = $"Installed v{versionString} into {buildDir}",
                InstallDir = buildDir,
                LaunchExePath = launchExe
            };
        }

        private void PreserveConfigIntoTarget(string runningConfigDir, string buildDir)
        {
            string src = Path.Combine(runningConfigDir, UpdatePolicy.ConfigFileName);
            string dstDir = Path.Combine(buildDir, UpdatePolicy.GuiSubdir);
            if (!File.Exists(src)) return;            // nothing to preserve (fresh install)
            try
            {
                Directory.CreateDirectory(dstDir);
                File.Copy(src, Path.Combine(dstDir, UpdatePolicy.ConfigFileName), overwrite: true);
            }
            catch
            { /* a config copy failure must not roll back a good install */ }
        }

        /// <summary>gui/gui/config.json is a real layout (the deploy keeps gui/ then the launcher exe writes its own gui-relative config); find the first existing config.json under the new build's gui tree.</summary>
        private static string? FindGuiExe(string buildDir)
        {
            string guiDir = Path.Combine(buildDir, UpdatePolicy.GuiSubdir);
            string flat = Path.Combine(guiDir, "EdMoza.AvaloniaUI.exe");
            if (File.Exists(flat)) return flat;
            // Some packages nest gui one deeper (EDMoza-<ver>/gui); descend a single level.
            var subs = Directory.Exists(buildDir) ? Directory.GetDirectories(buildDir) : Array.Empty<string>();
            foreach (var sub in subs)
            {
                string nested = Path.Combine(sub, UpdatePolicy.GuiSubdir, "EdMoza.AvaloniaUI.exe");
                if (File.Exists(nested)) return nested;
            }
            return null;
        }

        private static string UniqueBuildDir(string targetRoot, DateTime now)
        {
            string ts = now.ToString("yyyyMMdd-HHmmss");
            string start = Path.Combine(targetRoot, UpdatePolicy.BuildDirPrefix + ts);
            string candidate = start;
            int n = 2;
            while (Directory.Exists(candidate))                 // never overwrite an existing build
                candidate = start + "-" + (n++);
            return candidate;
        }

        private (bool Success, string? Error) DownloadTo(string uri, string dest)
        {
            _progress(0.0, "downloading");
            if (uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                || !uri.Contains("://", StringComparison.Ordinal))
            {
                try
                {
                    File.Copy(ReleaseFeedReader.ToLocalPath(uri), dest, overwrite: true);
                    _progress(1.0, "downloaded");
                    return (true, null);
                }
                catch (Exception ex) { return (false, ex.Message); }
            }

            try
            {
                using var client = new HttpClient();
                using var resp = client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false).GetAwaiter().GetResult();
                if (!resp.IsSuccessStatusCode) return (false, $"asset download returned {(int)resp.StatusCode}");
                long total = resp.Content.Headers.ContentLength ?? -1;
                using var src = resp.Content.ReadAsStreamAsync().ConfigureAwait(false).GetAwaiter().GetResult();
                using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
                byte[] buf = new byte[81920];
                long read = 0;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    dst.Write(buf, 0, n);
                    read += n;
                    if (total > 0) _progress(0.9 * ((double)read / total), "downloading");
                }
                _progress(0.9, "downloaded");
                return (true, null);
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        private static UpdateInstallResult Fail(InstallOutcome outcome, string prefix, Exception ex)
            => new() { Outcome = outcome, Message = $"{prefix}: {ex.Message}" };

        private static string ParentOf(string dir)
        {
            var parent = Directory.GetParent(Path.GetFullPath(dir));
            return parent?.FullName ?? Path.GetFullPath(dir);
        }

        private static void TryDelete(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}