// t_19d96e04 — BUILD IDENTITY: the Diagnostics window must surface the running build's
// identity (Version + Build ID from BUILD.txt, plus the app-local MOZA_SDK.dll version),
// READ FROM THE DEPLOYED PACKAGE rather than a hardcoded constant. This suite tests the
// BuildIdentityLoader parser/locator and the DiagnosticsViewModel/MainViewModel routing.

using System;
using System.IO;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class BuildIdentityParserTests
{
    [Fact]
    public void Compact_One_Line_Format_Parses_Branch_Commit_Date()
    {
        // The current deploy pipeline's BUILD.txt first line:
        //   "fix/ci-green-t_ac868897 @ 65e0f8d  (2026-10-20 18:35)"
        var id = BuildIdentityLoader.Parse("fix/ci-green-t_ac868897 @ 65e0f8d  (2026-10-20 18:35)");
        Assert.Equal("fix/ci-green-t_ac868897", id.Branch);
        Assert.Equal("65e0f8d", id.Commit);
        Assert.Equal("2026-10-20 18:35", id.BuiltAt);
        Assert.Equal("fix/ci-green-t_ac868897 @ 65e0f8d", id.BuildId);
        Assert.True(id.Found);
    }

    [Fact]
    public void Structured_Format_Parses_Version_Branch_Commit_Built()
    {
        // The older repo-root BUILD.txt structured format:
        //   "ED-MOZA FFB -- BUILD INDICATOR -- v3.3" + Branch/Commit/Built fields.
        const string txt =
            "ED-MOZA FFB -- BUILD INDICATOR -- v3.3\n" +
            "=======================================\n" +
            "Branch   : build/v3.3-gear-forward-lock-4p5s-constant\n" +
            "Commit   : daaa842\n" +
            "Built    : 2026-10-17 (EDT)\n";
        var id = BuildIdentityLoader.Parse(txt);
        Assert.Equal("3.3", id.Version);
        Assert.Equal("build/v3.3-gear-forward-lock-4p5s-constant", id.Branch);
        Assert.Equal("daaa842", id.Commit);
        Assert.Equal("2026-10-17 (EDT)", id.BuiltAt);
        Assert.Equal("build/v3.3-gear-forward-lock-4p5s-constant @ daaa842", id.BuildId);
    }

    [Fact]
    public void Version_Is_Extracted_From_Branch_When_No_Header()
    {
        // Release branch names carry the version ("build/v3.6-fsd-kick-delay") even when the
        // compact BUILD.txt has no -- vX.Y -- header.
        var id = BuildIdentityLoader.Parse("build/v3.6-fsd-kick-delay @ 415ca86  (2026-10-17 18:00)");
        Assert.Equal("3.6", id.Version);
    }

    [Fact]
    public void Malformed_Text_Stays_Non_Throwing_And_Unknown()
    {
        var id = BuildIdentityLoader.Parse("no provenance here at all");
        Assert.False(id.Found);
        Assert.Equal("no build id found", id.BuildId);
        Assert.Equal("unknown", id.VersionReadout);
        Assert.Equal("", id.Version);
    }

    [Fact]
    public void Full_Sha_Is_Accepted_As_Commit()
    {
        var full = "dev @ 4964c318189aa92b97e075f7db4f93b97d851535 (2026-10-21 09:00)";
        var id = BuildIdentityLoader.Parse(full);
        Assert.Equal("4964c318189aa92b97e075f7db4f93b97d851535", id.Commit);
        Assert.Equal("dev @ 4964c318189aa92b97e075f7db4f93b97d851535", id.BuildId);
    }

    [Fact]
    public void Develop_Branch_Without_Version_Falls_Back_To_BuildId()
    {
        // The reported symptom: the live deploy's BUILD.txt first line is a plain
        // "develop @ <commit>" with no -- vX.Y -- header and no version token in the
        // branch name, so Version previously resolved to "" and read "unknown" even
        // though the build WAS shipped. A found build id must stand in for the version.
        var id = BuildIdentityLoader.Parse("develop @ 282f29e  (2026-10-26 19:14 EDT)");
        Assert.True(id.Found);
        Assert.Equal("", id.Version);                       // no explicit marker
        Assert.True(id.HasVersion, "a shipped build id must count as a present version");
        Assert.Equal("develop @ 282f29e", id.VersionReadout); // not "unknown"
        Assert.Equal("develop @ 282f29e", id.BuildId);
    }
}

public class BuildIdentityLoaderTests
{
    [Fact]
    public void FromDirectory_Finds_BUILD_Txt_One_Level_Up_From_BaseDir()
    {
        // Deploy layout: <pkg>/BUILD.txt, exe runs from <pkg>/gui/.
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "BUILD.txt"),
            "build/v3.6-fsd-kick-delay @ 415ca86  (2026-10-17 18:00)");
        Directory.CreateDirectory(Path.Combine(tmp.Path, "gui"));

        var id = BuildIdentityLoader.FromDirectory(Path.Combine(tmp.Path, "gui"));
        Assert.True(id.Found);
        Assert.Equal("3.6", id.Version);
        Assert.Equal("build/v3.6-fsd-kick-delay", id.Branch);
        Assert.Equal("415ca86", id.Commit);
    }

    [Fact]
    public void FromDirectory_With_No_BuildTxt_Returns_Unknown_Without_Throwing()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Path, "gui"));
        var id = BuildIdentityLoader.FromDirectory(Path.Combine(tmp.Path, "gui"));
        Assert.False(id.Found);
        Assert.Equal("unknown", id.VersionReadout);
        Assert.Equal("no build id found", id.BuildId);
    }

    [Fact]
    public void MozaSdk_Version_Is_Read_From_AppLocal_Dll()
    {
        // Write a tiny valid .NET assembly (the test host's own assembly DLL carries a real
        // file-version resource) as a stand-in for MOZA_SDK.dll.
        using var tmp = new TempDir();
        var sdk = Path.Combine(tmp.Path, "MOZA_SDK.dll");
        var source = typeof(BuildIdentityParserTests).Assembly.Location;
        File.Copy(source, sdk);

        var id = BuildIdentityLoader.FromDirectory(tmp.Path);
        Assert.True(id.MozaSdkVersion.Length > 0, "a copied managed dll must expose a file version");
    }

    [Fact]
    public void Missing_MozaSdk_Dll_Yields_Empty_Version_Rather_Than_Throw()
    {
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "BUILD.txt"), "build/v3.6 @ abc1234 (2026-10-01 00:00)");
        var id = BuildIdentityLoader.FromDirectory(tmp.Path);
        Assert.Equal("", id.MozaSdkVersion);
        Assert.Equal("3.6", id.Version);
    }
}

public class BuildIdentityVmRoutingTests
{
    [Fact]
    public void DiagnosticsViewModel_LoadBuildIdentity_Surfaces_Readouts()
    {
        var vm = new DiagnosticsViewModel();
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "BUILD.txt"),
            "build/v3.6-fsd-kick-delay @ 415ca86  (2026-10-17 18:00)");

        vm.LoadBuildIdentity(tmp.Path);

        Assert.True(vm.HasBuildIdentity);
        Assert.Equal("3.6", vm.BuildVersionReadout);
        Assert.Equal("build/v3.6-fsd-kick-delay @ 415ca86", vm.BuildIdReadout);
        Assert.Equal("2026-10-17 18:00", vm.BuildDateReadout);
    }

    [Fact]
    public void DiagnosticsViewModel_Develop_Build_Shows_BuildId_As_Version()
    {
        // A develop-branch deploy (no explicit release version) must NOT render a bare
        // "unknown" in the VERSION slot once a build id was shipped.
        var vm = new DiagnosticsViewModel();
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "BUILD.txt"),
            "develop @ 282f29e  (2026-10-26 19:14 EDT)");

        vm.LoadBuildIdentity(tmp.Path);

        Assert.True(vm.HasBuildIdentity);
        Assert.True(vm.BuildIdentity.HasVersion);
        Assert.Equal("develop @ 282f29e", vm.BuildVersionReadout);
        Assert.NotEqual("unknown", vm.BuildVersionReadout);
        Assert.Equal("2026-10-26 19:14 EDT", vm.BuildDateReadout);
    }

    [Fact]
    public void Reset_Does_Not_Clear_Build_Identity()
    {
        var vm = new DiagnosticsViewModel();
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "BUILD.txt"), "build/v3.6 @ abc1234 (2026-10-01 00:00)");
        vm.LoadBuildIdentity(tmp.Path);

        vm.Reset();

        // The build identity is static per run; engine Stop/Reset must not blank it.
        Assert.True(vm.HasBuildIdentity);
        Assert.Equal("3.6", vm.BuildVersionReadout);
        Assert.Equal("build/v3.6 @ abc1234", vm.BuildIdReadout);
    }

    [Fact]
    public void Unknown_Identity_Reads_As_Unknown_Not_Throw()
    {
        var vm = new DiagnosticsViewModel();
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Path, "gui"));
        vm.LoadBuildIdentity(Path.Combine(tmp.Path, "gui"));
        Assert.False(vm.HasBuildIdentity);
        Assert.Equal("unknown", vm.BuildVersionReadout);
        Assert.Equal("no build id found", vm.BuildIdReadout);
    }

    [Fact]
    public void MainViewModel_Loads_Build_Identity_From_Exe_Dir()
    {
        // The production MainViewModel ctor calls LoadBuildIdentity(AppContext.BaseDirectory).
        // Here the exe dir is the test bin dir, which typically has no BUILD.txt — the readout
        // must degrade to Unknown without throwing (the crash-proof contract).
        var vm = new MainViewModel(new HarnessHost());
        Assert.False(vm.HasBuildIdentity);
        Assert.Equal("unknown", vm.BuildVersionReadout);
        Assert.Equal("no build id found", vm.BuildIdReadout);
    }
}

/// <summary>IDisposable temp dir helper for the loader tests.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), "edmoza_build_id_" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
    }
}

// ---- Headless render gate (t_19d96e04): the Diagnostics tab's BUILD panel must
// render the resolved version + build id on the REAL view, not just exist on the VM.
// Mounts the real MainWindow (Diagnostics tab realized) with the build identity seeded
// from a temp BUILD.txt, then asserts the realized text reads shipped values.

public class BuildIdentityRenderTests
{
    [AvaloniaFact]
    public async Task Diagnostics_View_Renders_Version_And_BuildId_From_Shipped_BuildTxt()
    {
        // Seed a real BUILD.txt on disk the way the deploy script does (package root,
        // one level above the exe dir the VM reads from).
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Path, "gui"));
        File.WriteAllText(Path.Combine(tmp.Path, "BUILD.txt"),
            "build/v3.7-version-panel @ decafbad  (2026-10-21 09:30)");

        var vm = new MainViewModel(new HarnessHost());
        vm.DiagnosticsViewModel.LoadBuildIdentity(Path.Combine(tmp.Path, "gui"));

        // Mount the REAL DiagnosticsView exactly as it renders (it binds to the
        // MainViewModel passthroughs, so the resolved readouts reach the panel).
        var diag = new EdMoza.AvaloniaUI.Views.DiagnosticsView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(diag);

        var texts = HeadlessUiHarness.Descendants(diag).OfType<Avalonia.Controls.TextBlock>()
            .Select(t => t.Text).Where(t => t is not null).ToList();

        Assert.Contains(texts, t => t == "3.7");
        Assert.Contains(texts, t => t == "build/v3.7-version-panel @ decafbad");
        Assert.Contains(texts, t => t == "2026-10-21 09:30");
    }

    [AvaloniaFact]
    public async Task Diagnostics_View_Renders_Unknown_BuildId_When_No_BuildTxt()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Path, "gui"));

        var vm = new MainViewModel(new HarnessHost());
        vm.DiagnosticsViewModel.LoadBuildIdentity(Path.Combine(tmp.Path, "gui"));

        var diag = new EdMoza.AvaloniaUI.Views.DiagnosticsView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(diag);

        var texts = HeadlessUiHarness.Descendants(diag).OfType<Avalonia.Controls.TextBlock>()
            .Select(t => t.Text).Where(t => t is not null).ToList();

        Assert.Contains(texts, t => t == "unknown");
        Assert.Contains(texts, t => t == "no build id found");
    }
}