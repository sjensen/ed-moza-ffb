using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

namespace EdMoza.AvaloniaUI.Update
{
    /// <summary>Outcome of one feed/asset read (used for the manifest and digest fetches).</summary>
    public sealed class FeedReadResult
    {
        public bool Succeeded { get; init; }
        /// <summary>True when the server demanded a token (401/403, or a 404 from a private repo).</summary>
        public bool RequiresToken { get; init; }
        public string? Content { get; init; }
        public string? Error { get; init; }

        public static FeedReadResult Ok(string content) => new() { Succeeded = true, Content = content };
        public static FeedReadResult NeedsToken() => new() { RequiresToken = true, Error = "feed requires authentication (private repository)" };
        public static FeedReadResult Failed(string error) => new() { Succeeded = false, Error = error };
    }

    /// <summary>
    /// The low-level feed seam that lets the update CHECKER and INSTALLER stay fully
    /// testable with a <c>file://</c> feed or a stubbed transport — the live GitHub
    /// API is just the default HTTP implementation. The reference feed is
    /// <c>https://api.github.com/repos/sjensen/ed-moza-ffb/releases/latest</c> — the
    /// PUBLIC release repository, so an anonymous call succeeds with zero config. The
    /// token path (fine-grained PAT, repos:contents:read) remains as the fallback for
    /// a private fork or an org-restricted feed.
    /// </summary>
    public interface IReleaseFeedReader
    {
        FeedReadResult Read(string uri, string? authorizationHeader);
    }

    /// <summary>
    /// Real feed reader: HTTP(S) via a shared <see cref="HttpClient"/> for the live
    /// GitHub path, plus <c>file://</c> (and bare local-path) support so tests and a
    /// packaged peer can point the checker at a local manifest without a server. An
    /// HTTP 401/403/404 (the private-repo anonymous signature) is reported as
    /// <see cref="FeedReadResult.RequiresToken"/> so the checker can retry with a token.
    /// </summary>
    public sealed class ReleaseFeedReader : IReleaseFeedReader, IDisposable
    {
        private readonly HttpClient _http;
        private readonly bool _ownsHttp;

        public ReleaseFeedReader(HttpClient? http = null)
        {
            _ownsHttp = http is null;
            _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
            {
                Timeout = TimeSpan.FromSeconds(20),
            };
            // Match the GitHub Releases API expectations; harmless for file:// reads.
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("ed-moza-ffb/1.0 (auto-update)");
        }

        public FeedReadResult Read(string uri, string? authorizationHeader)
        {
            if (string.IsNullOrWhiteSpace(uri)) return FeedReadResult.Failed("empty feed URI");
            if (uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                || !uri.Contains("://", StringComparison.Ordinal))
                return ReadFile(uri);

            return ReadHttp(uri, authorizationHeader);
        }

        private FeedReadResult ReadHttp(string uri, string? authorizationHeader)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                if (!string.IsNullOrWhiteSpace(authorizationHeader))
                    req.Headers.Authorization = AuthenticationHeaderValue.Parse(authorizationHeader);
                using var resp = _http.Send(req, HttpCompletionOption.ResponseHeadersRead);
                if (resp.StatusCode is System.Net.HttpStatusCode.Unauthorized
                    or System.Net.HttpStatusCode.Forbidden
                    or System.Net.HttpStatusCode.NotFound)
                    return FeedReadResult.NeedsToken();
                if (!resp.IsSuccessStatusCode)
                    return FeedReadResult.Failed($"feed returned {(int)resp.StatusCode} {resp.ReasonPhrase}");
                return FeedReadResult.Ok(resp.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult());
            }
            catch (Exception ex)
            {
                return FeedReadResult.Failed(ex.Message);
            }
        }

        private static FeedReadResult ReadFile(string uri)
        {
            try
            {
                var path = ToLocalPath(uri);
                if (!System.IO.File.Exists(path)) return FeedReadResult.Failed($"feed file not found: {path}");
                return FeedReadResult.Ok(System.IO.File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                return FeedReadResult.Failed(ex.Message);
            }
        }

        /// <summary>"file:///C:/x/y.json" or "C:\x\y.json" or "relative/path.json" → OS path.</summary>
        public static string ToLocalPath(string uri)
        {
            if (uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                var bare = uri["file://".Length..];
                // file:///C:/... → "C:/..."
                if (bare.StartsWith("/", StringComparison.Ordinal) && bare.Length > 2 && bare[2] == ':')
                    bare = bare[1..];
                return bare.Replace('/', System.IO.Path.DirectorySeparatorChar).Replace('\\', System.IO.Path.DirectorySeparatorChar);
            }
            return uri.Replace('/', System.IO.Path.DirectorySeparatorChar);
        }

        public void Dispose()
        {
            if (_ownsHttp) _http.Dispose();
        }
    }
}