// t_ed5f8a7b — the update CHECKER (UpdateSource). Verifies the real file:// manifest
// path (a stubbed feed, no server), the anonymous-first / token-fallback auth phases
// (repo is private today), and the version gating rules (equal/newer-running/unknown =>
// no update). No real GitHub call is made.

using System;
using System.IO;
using EdMoza.AvaloniaUI.Update;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class UpdateSourceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "edmoza-src-" + Guid.NewGuid().ToString("N"));
    public UpdateSourceTests() => Directory.CreateDirectory(_dir);

    private static UpdateSource SourceWithRealFileFeed(string feedUri, IGitHubTokenStore? store = null)
        => new(new ReleaseFeedReader(), store ?? new FakeTokenStore()) { FeedUrl = feedUri };

    private string WriteManifest(string tag, out string? checksum)
    {
        checksum = "a".PadLeft(64, '0');
        var manifestPath = Path.Combine(_dir, "manifest-"+Guid.NewGuid().ToString("N")+".json");
        File.WriteAllText(manifestPath, ReleaseJson.Build(tag, $"EDMoza-{tag}.zip",
            InstallFixture.ToFileUri(Path.Combine(_dir, $"EDMoza-{tag}.zip")), checksumHex: checksum));
        return InstallFixture.ToFileUri(manifestPath);
    }

    [Fact]
    public void FileFeed_Newer_Release_Offers_Update()
    {
        var feed = WriteManifest("v2.0.0", out _);
        var source = SourceWithRealFileFeed(feed);
        var result = source.Check("1.5.0");
        Assert.True(result.Checked);
        Assert.True(result.UpdateAvailable);
        Assert.Equal("2.0.0", result.LatestVersion);
        Assert.NotNull(result.Manifest);
        Assert.NotNull(result.ResolvedSha256);
    }

    [Fact]
    public void Equal_Version_Is_No_Update()
    {
        var feed = WriteManifest("v2.0.0", out _);
        var result = SourceWithRealFileFeed(feed).Check("2.0.0");
        Assert.True(result.Checked);
        Assert.False(result.UpdateAvailable);
    }

    [Fact]
    public void Running_Newer_Is_No_Update()
    {
        var feed = WriteManifest("v2.0.0", out _);
        var result = SourceWithRealFileFeed(feed).Check("2.1.0");
        Assert.True(result.Checked);
        Assert.False(result.UpdateAvailable);
    }

    [Fact]
    public void Unknown_Running_Version_Is_No_Update()
    {
        var feed = WriteManifest("v2.0.0", out _);
        var result = SourceWithRealFileFeed(feed).Check("develop @ abc1234");   // unparseable
        Assert.True(result.Checked);
        Assert.False(result.UpdateAvailable);                                  // ambiguity never forces install
    }

    [Fact]
    public void Release_With_No_Checksum_Is_Not_Installable()
    {
        var manifestPath = Path.Combine(_dir, "nocheck-"+Guid.NewGuid().ToString("N")+".json");
        File.WriteAllText(manifestPath, ReleaseJson.Build("v2.0.0", "EDMoza-v2.0.0.zip",
            InstallFixture.ToFileUri(Path.Combine(_dir, "EDMoza-v2.0.0.zip"))));   // no Checksum line, no .sha256 asset
        var result = SourceWithRealFileFeed(InstallFixture.ToFileUri(manifestPath)).Check("1.0.0");
        Assert.Equal("2.0.0", result.LatestVersion);
        Assert.True(result.UpdateAvailable);            // version says newer...
        Assert.Null(result.ResolvedSha256);             // ...but no install digest -> UI will NOT enable
    }

    // ---- auth phases ----

    [Fact]
    public void Anonymous_First_When_Public()
    {
        var feed = WriteManifest("v2.0.0", out _);
        var manifestContent = File.ReadAllText(ReleaseFeedReader.ToLocalPath(feed));
        var reader = new ScriptedFeedReader(FeedReadResult.Ok(manifestContent), FeedReadResult.NeedsToken());
        var source = new UpdateSource(reader, new FakeTokenStore()) { FeedUrl = "https://api.github.com/.../latest" };
        var result = source.Check("1.0.0");
        Assert.True(result.UpdateAvailable);
        Assert.False(reader.AuthedPathTaken);           // anonymous succeeded, token was never consulted
    }

    [Fact]
    public void Token_Fallback_On_401_Retries_Authed()
    {
        var feed = WriteManifest("v2.0.0", out _);
        var store = new FakeTokenStore();
        store.SetToken("ghp_fineGrainedPat");
        var manifestContent = File.ReadAllText(ReleaseFeedReader.ToLocalPath(feed));
        var reader = new ScriptedFeedReader(
            FeedReadResult.NeedsToken(),                               // anonymous 401/404 (private repo)
            FeedReadResult.Ok(manifestContent));
        var source = new UpdateSource(reader, store) { FeedUrl = "https://api.github.com/.../latest" };

        var result = source.Check("1.0.0");

        Assert.True(reader.AuthedPathTaken);
        Assert.Equal("Bearer ghp_fineGrainedPat", reader.LastAuthorizationHeader);
        Assert.True(result.UpdateAvailable);
    }

    [Fact]
    public void Private_Feed_With_No_Token_Yields_No_Update()
    {
        var reader = new ScriptedFeedReader(FeedReadResult.NeedsToken(), FeedReadResult.Ok("{}"));
        var source = new UpdateSource(reader, new FakeTokenStore()) { FeedUrl = "https://api.github.com/.../latest" };
        var result = source.Check("1.0.0");
        Assert.True(result.Checked);
        Assert.True(result.NeedingToken);
        Assert.False(result.UpdateAvailable);
        Assert.False(reader.AuthedPathTaken);
    }

    [Fact]
    public void Token_That_Still_Fails_Yields_Error_Not_Update()
    {
        var store = new FakeTokenStore();
        store.SetToken("ghp_badPat");
        var reader = new ScriptedFeedReader(FeedReadResult.NeedsToken(), FeedReadResult.NeedsToken());
        var source = new UpdateSource(reader, store) { FeedUrl = "https://api.github.com/.../latest" };
        var result = source.Check("1.0.0");
        Assert.True(reader.AuthedPathTaken);
        Assert.False(result.UpdateAvailable);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void Unreachable_Feed_Yields_Error_Not_Update()
    {
        var source = SourceWithRealFileFeed(InstallFixture.ToFileUri(Path.Combine(_dir, "missing.json")));
        var result = source.Check("1.0.0");
        Assert.False(result.UpdateAvailable);
        Assert.NotNull(result.Error);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }
}