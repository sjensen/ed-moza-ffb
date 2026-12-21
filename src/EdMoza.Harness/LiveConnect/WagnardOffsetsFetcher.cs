// W13-DEV (t_6bd03ec5): the production IOffsetFetcher for version-matched offsets.
// Operates against the pinned upstream repo (Wagnard "EliteDangerous-Motion-Pointer",
// MIT) via the GitHub API: list commits that touched EliteDangerous64_Offsets.xml,
// find the NEWEST commit whose message names the live game version, then fetch the
// raw file at that sha. NEVER throws (IOffsetFetcher contract: failure is a null
// return) and never hangs (hard timeout). The httpGet seam keeps the suite OFFLINE:
// tests inject canned responses; the real HttpClient path is only ever hit in
// production. On monitor-host GitHub rate limits the call just returns null.

using System;
using System.Text.Json;
using EdMoza.Memory.Offsets;

namespace EdMoza.Harness.LiveConnect;

/// <summary>
/// Fetches <c>EliteDangerous64_Offsets.xml</c> for a live game version from the
/// pinned Wagnard upstream, selecting the newest commit whose message names that
/// version. Seam: <paramref name="httpGet"/> is the only I/O path — tests inject
/// canned responses, so the suite never touches the network.
/// </summary>
public sealed class WagnardOffsetsFetcher : IOffsetFetcher
{
    /// <summary>The pinned upstream (MIT): Wagnard "EliteDangerous-Motion-Pointer".</summary>
    public const string PinnedSourceUrl =
        "https://api.github.com/repos/Wagnard/EliteDangerous-Motion-Pointer";

    /// <summary>The offsets file name every Wagnard doc ships as.</summary>
    public const string OffsetFilePath = "EliteDangerous64_Offsets.xml";

    private const string RawBase =
        "https://raw.githubusercontent.com/Wagnard/EliteDangerous-Motion-Pointer/";

    private readonly string _apiBase;
    private readonly Func<string, string?>? _httpGet;
    private readonly TimeSpan _timeout;

    public WagnardOffsetsFetcher(string? source = null, Func<string, string?>? httpGet = null, TimeSpan? timeout = null)
    {
        _apiBase = (string.IsNullOrWhiteSpace(source) ? PinnedSourceUrl : source).TrimEnd('/');
        _httpGet = httpGet;
        _timeout = timeout ?? TimeSpan.FromSeconds(12);   // hard bound, no hang
    }

    public string? Fetch(string liveGameVersion)
    {
        try
        {
            var commitsUrl = $"{_apiBase}/commits?path={OffsetFilePath}&per_page=100";
            var commitsJson = Get(commitsUrl);
            if (commitsJson is null) return null;          // offline / rate limited
            var sha = PickShaForVersion(commitsJson, liveGameVersion);
            if (sha is null) return null;                  // no commit names this version
            var xml = Get(RawBase + sha + "/" + OffsetFilePath);
            if (string.IsNullOrWhiteSpace(xml)) return null;
            return xml;
        }
        catch (Exception)
        {
            return null;                                   // never throw, never hang
        }
    }

    /// <summary>
    /// Pure, offline-testable: from a GitHub commits API JSON array (newest first),
    /// return the sha of the NEWEST commit whose message names the requested version.
    /// Messages read commit.commit.message (fall back to .message_headline). Null
    /// when malformed or nothing names the version.
    /// </summary>
    public static string? PickShaForVersion(string commitsJson, string liveGameVersion)
    {
        try
        {
            using var doc = JsonDocument.Parse(commitsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array) return null;
            foreach (var item in root.EnumerateArray())
            {
                if (!item.TryGetProperty("sha", out var shaEl)) continue;
                var sha = shaEl.GetString();
                if (string.IsNullOrWhiteSpace(sha)) continue;
                var message = ReadCommitMessage(item);
                if (message is not null && message.Contains(liveGameVersion)) return sha;
            }
        }
        catch (Exception) { }
        return null;
    }

    private static string? ReadCommitMessage(JsonElement commitEntry)
    {
        if (!commitEntry.TryGetProperty("commit", out var commit)) return null;
        if (commit.ValueKind != JsonValueKind.Object) return null;
        if (commit.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String)
            return msgEl.GetString();
        if (commit.TryGetProperty("message_headline", out var headEl) && headEl.ValueKind == JsonValueKind.String)
            return headEl.GetString();
        return null;
    }

    private string? Get(string url)
    {
        if (_httpGet is not null) return _httpGet(url);      // offline test seam
        using var client = new HttpClient();
        client.Timeout = _timeout;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("EDMozaBridge/13 (version-matched offsets)");
        return client.GetStringAsync(url).GetAwaiter().GetResult();
    }
}
