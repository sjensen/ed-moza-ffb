using System;

namespace EdMoza.AvaloniaUI.Update
{
    /// <summary>(fetchAsset) result of one update-availability check.</summary>
    public sealed class UpdateCheckResult
    {
        /// <summary>True once the check actually contacted the feed (unlike the never-checked / errored reads).</summary>
        public bool Checked { get; init; }
        public bool UpdateAvailable { get; init; }
        public string? LatestVersion { get; init; }
        public string? RunningVersion { get; init; }
        public bool NeedingToken { get; init; }
        public string? Error { get; init; }
        /// <summary>Human status line for the Diagnostics panel ("Checking...", "Up to date", "v1.2.3 available", ...).</summary>
        public string Status { get; init; } = "";
        public ReleaseManifest? Manifest { get; init; }
        /// <summary>Resolved install SHA-256 (empty when the release published none ⇒ refuse to install).</summary>
        public string? ResolvedSha256 { get; init; }

        public static UpdateCheckResult NeverChecked(string runningVersion)
            => new() { Status = "not checked", RunningVersion = runningVersion };

        public static UpdateCheckResult CheckFailed(string error, string runningVersion)
            => new() { Status = "update check failed", Error = error, RunningVersion = runningVersion };

        public static UpdateCheckResult NeedsToken(string runningVersion)
            => new() { Checked = true, NeedingToken = true, Status = "update feed is private (no token configured)", RunningVersion = runningVersion };
    }

    /// <summary>
    /// The update CHECKER ("UpdateSource"): compares the running build's version to the
    /// latest GitHub release reported by <see cref="FeedUrl"/>. Two auth phases per the
    /// card — first an ANONYMOUS call (works with zero config: the feed repo is public);
    /// on a 401/403/404 (the private-repo signature) it falls back to a fine-grained PAT
    /// (<c>contents:read</c>) supplied by <see cref="IGitHubTokenStore"/> (Windows
    /// Credential Manager in production, never config.json). The feed is overridable for
    /// tests via <see cref="FeedUrl"/> (a <c>file://manifest.json</c> or a stubbed
    /// server), and the reader/store are mockable interfaces so all suite paths run
    /// headless under WSL. The version comparison follows <see cref="SemVersion"/> —
    /// an unknown/unparseable running version NEVER reports an update (the button stays
    /// greyed; ambiguity must not force an install).
    /// </summary>
    public sealed class UpdateSource
    {
        public const string DefaultFeedUrl = "https://api.github.com/repos/sjensen/ed-moza-ffb/releases/latest";

        private readonly IReleaseFeedReader _reader;
        private readonly IGitHubTokenStore _tokenStore;

        public UpdateSource(IReleaseFeedReader? reader = null, IGitHubTokenStore? tokenStore = null)
        {
            _reader = reader ?? new ReleaseFeedReader();
            _tokenStore = tokenStore ?? new CredentialManagerTokenStore();
        }

        /// <summary>The feed this checker polls. Defaults to the live GitHub API; tests
        /// point it at a file:// manifest (or a stubbed HTTP server).</summary>
        public string FeedUrl { get; set; } = DefaultFeedUrl;

        /// <summary>Bare token or null (injected store is null-safe; production is the Credential Manager).</summary>
        public IGitHubTokenStore TokenStore => _tokenStore;

        /// <summary>Last synchronous check result (the VM surfaces this to the panel).</summary>
        public UpdateCheckResult LastResult { get; private set; } = UpdateCheckResult.NeverChecked("");

        /// <summary>
        /// Poll the feed and decide. <paramref name="runningVersion"/> is the running
        /// build's version (from BUILD.txt's <c>version=</c> line via BuildIdentity);
        /// pass null/empty when unknown.
        /// </summary>
        public UpdateCheckResult Check(string? runningVersion)
        {
            FeedReadResult resp = _reader.Read(FeedUrl, null);

            // Anonymous first (public repo: done, zero config). Private phase: 401/403/404 → token.
            if (!resp.Succeeded && resp.RequiresToken)
            {
                var token = _tokenStore.GetToken();
                if (string.IsNullOrWhiteSpace(token))
                {
                    LastResult = UpdateCheckResult.NeedsToken(runningVersion ?? "");
                    return LastResult;
                }
                resp = _reader.Read(FeedUrl, "Bearer " + token.Trim());
                if (!resp.Succeeded && resp.RequiresToken)
                {
                    LastResult = UpdateCheckResult.CheckFailed(
                        "feed still not accessible with the stored token (token missing contents:read scope?)", runningVersion ?? "");
                    return LastResult;
                }
            }

            if (!resp.Succeeded)
            {
                LastResult = UpdateCheckResult.CheckFailed(resp.Error ?? "update feed unreachable", runningVersion ?? "");
                return LastResult;
            }

            ReleaseManifest manifest;
            try { manifest = ReleaseManifest.FromJson(resp.Content ?? ""); }
            catch (Exception ex)
            {
                LastResult = UpdateCheckResult.CheckFailed($"malformed update manifest: {ex.Message}", runningVersion ?? "");
                return LastResult;
            }
            if (!manifest.IsValid)
            {
                LastResult = UpdateCheckResult.CheckFailed("no usable release in feed", runningVersion ?? "");
                return LastResult;
            }
            if (!manifest.TryGetVersion(out var latest))
            {
                LastResult = UpdateCheckResult.CheckFailed($"release tag '{manifest.TagName}' is not a version", runningVersion ?? "");
                return LastResult;
            }

            SemVersion? running = SemVersion.TryParse(runningVersion, out var rv) ? rv : null;
            bool updateAvailable = running is not null && latest > running.Value;

            // Resolve the install digest now so the button that becomes enabled is
            // guaranteed installable (a release with no checksum will not install).
            string digest = manifest.ResolveSha256(url => _reader.Read(url, null).Content);

            LastResult = new UpdateCheckResult
            {
                Checked = true,
                UpdateAvailable = updateAvailable,
                LatestVersion = latest.ToString(),
                RunningVersion = running.HasValue ? running.Value.ToString() : (runningVersion ?? ""),
                Manifest = manifest,
                ResolvedSha256 = string.IsNullOrWhiteSpace(digest) ? null : digest,
                Status = UpdateStatusText(updateAvailable, latest, runningVersion, running),
            };
            return LastResult;
        }

        private static string UpdateStatusText(bool available, SemVersion latest, string? runningRaw, SemVersion? running)
        {
            if (!running.HasValue) return $"current version unknown (no update offered)";
            return available
                ? $"v{latest} available (running v{running.Value})"
                : $"up to date (running v{running.Value})";
        }
    }
}