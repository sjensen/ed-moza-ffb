// Shared test fakes/builders for the t_ed5f8a7b auto-update suites. Everything is
// in-memory / temp-dir; no real GitHub or HTTP call is ever made.

using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using EdMoza.AvaloniaUI.Update;

namespace EdMoza.AvaloniaUI.Tests;

/// <summary>In-memory token store (stands in for the Windows Credential Manager under WSL).</summary>
internal sealed class FakeTokenStore : IGitHubTokenStore
{
    private string? _token;
    public bool HasToken() => !string.IsNullOrEmpty(_token);
    public string? GetToken() => _token;
    public void SetToken(string token) => _token = token;
    public void Clear() => _token = null;
}

/// <summary>
/// Feed reader for the checker token-fallback tests: returns one result when called
/// ANONYMOUS (no Authorization header) and another when called with a Bearer token, so
/// the "401/404 → retry with PAT" branch is driven headless without any HTTP.
/// Records whether the authed path was actually taken.
/// </summary>
internal sealed class ScriptedFeedReader : IReleaseFeedReader
{
    private readonly FeedReadResult _anonymous;
    private readonly FeedReadResult _authed;
    public bool AuthedPathTaken { get; private set; }
    public string? LastAuthorizationHeader { get; private set; }

    public ScriptedFeedReader(FeedReadResult anonymous, FeedReadResult authed)
    {
        _anonymous = anonymous;
        _authed = authed;
    }

    public FeedReadResult Read(string uri, string? authorizationHeader)
    {
        LastAuthorizationHeader = authorizationHeader;
        if (string.IsNullOrEmpty(authorizationHeader)) return _anonymous;
        AuthedPathTaken = true;
        return _authed;
    }
}

/// <summary>Builds a GitHub releases/latest JSON string (the exact shape the real API returns).</summary>
internal static class ReleaseJson
{
    public static string Build(
        string tag,
        string assetName,
        string assetUrl,
        long size = 1024,
        string? checksumHex = null,
        string? bodyExtra = null,
        string? shaAssetName = null,
        string? shaAssetUrl = null)
    {
        var sb = new StringBuilder();
        sb.Append("{\"tag_name\":\"").Append(tag).Append("\",");
        sb.Append("\"name\":\"").Append(tag).Append("\",");
        sb.Append("\"html_url\":\"https://github.com/sjensen/ed-moza-ffb/releases/tag/").Append(tag).Append("\",");
        sb.Append("\"body\":\"");
        if (checksumHex is not null)
            sb.Append("Checksum: ").Append(checksumHex).Append("  ").Append(assetName).Append("\\n");
        if (!string.IsNullOrEmpty(bodyExtra)) sb.Append(bodyExtra);
        sb.Append("\",");
        sb.Append("\"assets\":[");
        sb.Append(Asset(assetName, assetUrl, size));
        if (shaAssetName is not null)
            sb.Append(',').Append(Asset(shaAssetName, shaAssetUrl ?? assetUrl, 65));
        sb.Append("]}");
        return sb.ToString();
    }

    private static string Asset(string name, string url, long size)
        => "{\"name\":\"" + name + "\",\"browser_download_url\":\"" + url + "\",\"size\":" + size + "}";
}

/// <summary>Build a real install zip whose layout mirrors the released package (gui/..., BUILD.txt at root).</summary>
internal static class InstallFixture
{
    /// <summary>Write a REAL zip to <paramref name="zipPath"/> with the deployed gui layout and a BUILD.txt line.</summary>
    public static string WritePackageZip(string zipPath, string version, string? runningConfigJson)
    {
        string? dir = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("gui/EdMoza.AvaloniaUI.exe");
        using (var sw = new StreamWriter(entry.Open())) sw.Write("placeholder exe bytes");
        if (runningConfigJson is not null)
        {
            var cfg = archive.CreateEntry("gui/config.json");
            using (var sw2 = new StreamWriter(cfg.Open())) sw2.Write(runningConfigJson);
        }
        archive.Dispose();
        return Sha256Verifier.ComputeHex(zipPath);
    }

    public static string CreateRunningConfigDir(string parent, string configJson)
    {
        var d = Path.Combine(parent, "running-gui");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "config.json"), configJson);
        return d;
    }

    /// <summary>Write a manifest.json (the GitHub JSON) next to the zip and return its file:// URI.</summary>
    public static string WriteFeedWithChecksum(string dir, string tag, string zipPath, string checksum)
    {
        var zipName = Path.GetFileName(zipPath);
        var manifest = ReleaseJson.Build(tag, zipName, ToFileUri(zipPath), size: new FileInfo(zipPath).Length,
            checksumHex: checksum);
        var manifestPath = Path.Combine(dir, "manifest.json");
        File.WriteAllText(manifestPath, manifest);
        return ToFileUri(manifestPath);
    }

    public static string ToFileUri(string path)
        => new Uri(path).AbsoluteUri;
}