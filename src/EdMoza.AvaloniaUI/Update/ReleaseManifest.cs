using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EdMoza.AvaloniaUI.Update
{
    /// <summary>One release ASSET in a GitHub release (the zip and optional .sha256 file).</summary>
    public sealed record ReleaseAsset(string Name, string BrowserDownloadUrl, long Size)
    {
        public override string ToString() => $"{Name} ({Size} bytes)";
    }

    /// <summary>
    /// The fields of a GitHub <c>/releases/latest</c> response we actually consume:
    /// the tag (which encodes the version), the release body (which may carry a
    /// <c>Checksum:</c> SHA-256 line), and the asset list. Parsed from the real API
    /// JSON or from a local <c>file://</c> test feed — the JSON shape is identical, so
    /// one parser serves both the live and test paths (no faked code path).
    /// </summary>
    public sealed class ReleaseManifest
    {
        public string TagName { get; init; } = "";
        public string Name { get; init; } = "";
        public string Body { get; init; } = "";
        public string HtmlUrl { get; init; } = "";
        public IReadOnlyList<ReleaseAsset> Assets { get; init; } = Array.Empty<ReleaseAsset>();

        /// <summary>Malformed-feed sentinel (parsing failed / no usable tag).</summary>
        public bool IsValid => !string.IsNullOrWhiteSpace(TagName);

        /// <summary>
        /// The semantic version encoded by the tag ("v1.2.3" → 1.2.3). Returns false
        /// when the tag is not a parseable version (e.g. "latest" or a draft name).
        /// </summary>
        public bool TryGetVersion(out SemVersion version)
        {
            var tag = TagName.Trim();
            // Accept a tag that is a bare version or carries a leading v/V.
            if (tag.Length > 1 && (tag[0] == 'v' || tag[0] == 'V') && char.IsDigit(tag[1]))
                tag = tag[1..];
            return SemVersion.TryParse(tag, out version);
        }

        /// <summary>
        /// The download asset we install: the <c>EDMoza-&lt;ver&gt;.zip</c>. Matches
        /// case-insensitively by name so a local <c>file://</c> fixture may also name it
        /// after a real archive (<c>EDMoza-vX.Y.Z.zip</c>). Returns null when absent.
        /// </summary>
        public ReleaseAsset? ZipAsset()
        {
            if (Assets.Count == 0) return null;
            foreach (var a in Assets)
            {
                if (string.IsNullOrWhiteSpace(a.Name)) continue;
                var n = a.Name.Trim();
                // Prefer the canonical EDMoza-<version>.zip; fall back to ANY .zip asset.
                if (n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(ExtractBase(n), ExtractBaseForTag(), StringComparison.OrdinalIgnoreCase))
                        return a;
                }
            }
            foreach (var a in Assets)
                if (a.Name is not null
                    && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    return a;
            return null;
        }

        private string ExtractBaseForTag() => "EDMoza-" + TagName.Trim();

        private static string ExtractBase(string name)
        {
            // "EDMoza-v1.2.3.zip" -> "EDMoza-v1.2.3"; strip extension only.
            int dot = name.LastIndexOf('.');
            return dot >= 0 ? name[..dot] : name;
        }

        /// <summary>The digest sibling asset (EDMoza-&lt;ver&gt;.sha256) if one is published.</summary>
        public ReleaseAsset? Sha256Asset()
        {
            foreach (var a in Assets)
                if (a.Name is not null
                    && a.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                    return a;
            return null;
        }

        /// <exception cref="JsonException">Thrown when the text is not the expected GitHub JSON.</exception>
        public static ReleaseManifest FromJson(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return new ReleaseManifest
            {
                TagName = GetString(root, "tag_name") ?? "",
                Name = GetString(root, "name") ?? "",
                Body = GetString(root, "body") ?? "",
                HtmlUrl = GetString(root, "html_url") ?? "",
                Assets = ReadAssets(root)
            };
        }

        private static IReadOnlyList<ReleaseAsset> ReadAssets(JsonElement root)
        {
            if (!root.TryGetProperty("assets", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return Array.Empty<ReleaseAsset>();
            var list = new List<ReleaseAsset>();
            foreach (var el in arr.EnumerateArray())
            {
                var name = GetString(el, "name") ?? "";
                var url = GetString(el, "browser_download_url") ?? "";
                long size = 0;
                if (el.TryGetProperty("size", out var sz)) _ = sz.TryGetInt64(out size);
                if (string.IsNullOrWhiteSpace(name)) continue;
                list.Add(new ReleaseAsset(name, url, size));
            }
            return list;
        }

        private static string? GetString(JsonElement el, string key)
            => el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        /// <summary>
        /// Extract the SHA-256 hex digest for the install zip. Sources, in order:
        ///  (1) A <c>Checksum:</c> line in the release body (whitespace tolerant,
        ///      case-insensitive "Checksum" prefix); the value may be bare hex or
        ///      "<hex>  filename".
        ///  (2) The sibling <c>EDMoza-&lt;ver&gt;.sha256</c> asset content, fetched via
        ///      <paramref name="fetchAsset"/> (a real HTTP/file read). Its content is
        ///      "<hex>  filename" or bare hex.
        /// Returns an empty string when no usable digest can be found (the installer
        /// MUST then refuse to install — no unverified zip is ever extracted).
        /// </summary>
        public string ResolveSha256(Func<string, string?> fetchAsset)
        {
            var fromBody = ChecksumFromBody(Body);
            if (!string.IsNullOrWhiteSpace(fromBody)) return fromBody.Trim();
            var asset = Sha256Asset();
            if (asset is not null && fetchAsset is not null)
            {
                try
                {
                    var content = fetchAsset(asset.BrowserDownloadUrl);
                    if (!string.IsNullOrWhiteSpace(content))
                    {
                        var parsed = ParseDigestLine(content);
                        if (!string.IsNullOrWhiteSpace(parsed)) return parsed;
                    }
                }
                catch { /* a failed digest fetch counts as "no checksum": refuse to install */ }
            }
            return "";
        }

        private static readonly Regex ChecksumLine =
            new(@"^\s*Checksum\s*[:=]?\s*(?<hex>[0-9a-fA-F]{64})(?:\s+.*)?$",
                RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

        /// <summary>Bare 64-hex digest from a "Checksum:" body line, or "" when absent.</summary>
        public static string ChecksumFromBody(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            var m = ChecksumLine.Match(body);
            if (m.Success && m.Groups["hex"].Success)
            {
                var hex = m.Groups["hex"].Value.Trim();
                if (hex.Length == 64) return hex;
            }
            return "";
        }

        /// <summary>Tolerate "<hex>  filename", "SHA256(...)= hex", or bare hex; returns bare 64-hex or "" .</summary>
        public static string ParseDigestLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return "";
            // "SHA256(<name>)= abcdef..." form
            int eq = line.IndexOf('=');
            if (eq >= 0)
            {
                var hex = line[(eq + 1)..].Trim();
                if (hex.Length >= 64 && IsHex(hex)) return hex[..64];
            }
            var first = line.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? "";
            if (first.Length >= 64 && IsHex(first)) return first[..64];
            return "";
        }

        private static bool IsHex(string s)
        {
            foreach (var c in s)
                if (!Uri.IsHexDigit(c)) return false;
            return true;
        }
    }
}