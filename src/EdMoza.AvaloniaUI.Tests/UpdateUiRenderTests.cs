// t_ed5f8a7b — BUILD IDENTITY version= line + the Diagnostics UPDATE panel (headless).
// The deploy pipeline writes `version=<X.Y.Z>` on its own line (line 1 stays the compact
// "<branch> @ <commit> (<date>)"), the BuildIdentity loader must surface that version for
// the self-updater comparison without breaking the compact-line parse, and the Update
// row on the real Diagnostics view must render the install button greyed vs enabled.

using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.Update;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class BuildIdentityVersionLineTests
{
    [Fact]
    public void Version_Line_Does_Not_Break_Compact_Parse_And_Wins_For_Comparison()
    {
        // line 1 stays compact; version= is a SEPARATE line (the update source).
        const string buildTxt = "feat/autoupdate-t_ed5f8a7b @ decafbad  (2026-10-30 09:00)\nversion=3.8.1\n";
        var id = BuildIdentityLoader.Parse(buildTxt);
        Assert.Equal("feat/autoupdate-t_ed5f8a7b", id.Branch);
        Assert.Equal("decafbad", id.Commit);
        Assert.Equal("2026-10-30 09:00", id.BuiltAt);
        Assert.Equal("3.8.1", id.Version);                    // the explicit publish version
        Assert.Equal("3.8.1", id.VersionReadout);
        Assert.Equal("feat/autoupdate-t_ed5f8a7b @ decafbad", id.BuildId);
        Assert.True(id.Found);
    }

    [Fact]
    public void Version_Line_Takes_Precedence_Over_Branch_Inferred_Version()
    {
        // A release-looking branch would infer a version; the explicit line must win so the
        // comparison uses what the build PIPELINE stamped, not a branch-name coincidence.
        const string buildTxt = "build/v3.6-fsd-kick-delay @ 415ca86  (2026-10-17 18:00)\nversion=3.7.2\n";
        var id = BuildIdentityLoader.Parse(buildTxt);
        Assert.Equal("3.7.2", id.Version);
        Assert.True(SemVersion.TryParse(id.Version, out _));
    }

    [Fact]
    public void No_Version_Line_Stays_Unknown_For_Running_Version()
    {
        var id = BuildIdentityLoader.Parse("develop @ 282f29e  (2026-10-26 19:14 EDT)");
        Assert.Equal("", id.Version);                          // no explicit marker → compare disabled
    }
}

public class UpdateUiRenderTests
{
    // Mount a Diagnostics view and drive the update state on a real MainViewModel with a
    // file:// feed + injected installer options, asserting the REAL buttons/status render.
    [AvaloniaFact]
    public async Task Diagnostics_Update_Row_Renders_Button_Enabled_When_Update_Available()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var zipPath = Path.Combine(dir, "EDMoza-v2.0.0.zip");
            var sha = InstallFixture.WritePackageZip(zipPath, "2.0.0", null);
            var feedDir = Path.Combine(dir, "feed");
            Directory.CreateDirectory(feedDir);
            File.WriteAllText(Path.Combine(feedDir, "manifest.json"),
                ReleaseJson.Build("v2.0.0", "EDMoza-v2.0.0.zip", InstallFixture.ToFileUri(zipPath),
                    size: new FileInfo(zipPath).Length, checksumHex: sha));
            var source = new UpdateSource(new ReleaseFeedReader(), new FakeTokenStore())
            { FeedUrl = InstallFixture.ToFileUri(Path.Combine(feedDir, "manifest.json")) };

            var vm = new MainViewModel(new HarnessHost(),
                updateSource: source, runningVersionProvider: () => "1.0.0");
            vm.RunUpdateCheck();
            Assert.True(vm.UpdateAvailable);

            var diag = new EdMoza.AvaloniaUI.Views.DiagnosticsView { DataContext = vm };
            await HeadlessUiHarness.MountInWindowAsync(diag);

            var installButton = HeadlessUiHarness.Descendants(diag)
                .OfType<Button>().FirstOrDefault(b => (b.Content as string) == "Install Update");
            Assert.NotNull(installButton);
            Assert.True(installButton.IsEnabled, "Install Update button must be enabled when an update is available");
            var texts = HeadlessUiHarness.Descendants(diag).OfType<TextBlock>()
                .Select(t => t.Text).Where(t => t is not null).ToList();
            Assert.Contains(texts, t => t!.Contains("available", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task Diagnostics_Update_Row_Renders_Button_Greyed_When_No_Update()
    {
        var reader = new ScriptedFeedReader(FeedReadResult.Ok("{\"tag_name\":\"v1.0.0\"}"), FeedReadResult.Ok("{}"));
        var vm = new MainViewModel(new HarnessHost(),
            updateSource: new UpdateSource(reader, new FakeTokenStore()) { FeedUrl = "https://example.invalid/feed" },
            runningVersionProvider: () => "1.0.0");
        // No update (latest == running): the install button must be disabled.
        vm.RunUpdateCheck();

        var diag = new EdMoza.AvaloniaUI.Views.DiagnosticsView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(diag);

        var installButton = HeadlessUiHarness.Descendants(diag)
            .OfType<Button>().FirstOrDefault(b => (b.Content as string) == "Install Update");
        Assert.NotNull(installButton);
        Assert.False(installButton.IsEnabled, "Install Update button must be greyed with no update available");
    }
}