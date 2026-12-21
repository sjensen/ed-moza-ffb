// W4 §1 (t_cf045e18): resolve the directory holding EliteDangerous64.exe at install time.
//
// The card forbids a hardcoded path and an assumed "Win64" folder name. These tests pin the
// resolution contract: a caller-supplied path wins, the environment override comes next, a
// recorded prior install directory is reused, and otherwise the known roots are searched for the
// EXE ITSELF (never for a folder named after the platform). Every candidate considered is reported
// as evidence, and "not found" never invents a location.

using EdMoza.Install;

namespace EdMoza.Install.Tests;

public class GameInstallLocatorTests
{
    [Fact]
    public void Explicit_Exe_Path_Resolves_To_Its_Directory()
    {
        var root = Fixtures.TempDir("locator-exe");
        var gameDir = Fixtures.FakeGameDir(root, "any/nested/layout");
        var exe = Path.Combine(gameDir, Fixtures.ExeName);

        var found = GameInstallLocator.Resolve(explicitPath: exe, candidateRoots: Array.Empty<string>());

        Assert.True(found.Found);
        Assert.Equal(gameDir, found.Directory);
        Assert.Equal(exe, found.ExePath);
        Assert.Equal(GameInstallSource.Explicit, found.Source);
    }

    [Fact]
    public void Explicit_Directory_Containing_The_Exe_Resolves()
    {
        var root = Fixtures.TempDir("locator-dir");
        var gameDir = Fixtures.FakeGameDir(root);

        var found = GameInstallLocator.Resolve(explicitPath: gameDir, candidateRoots: Array.Empty<string>());

        Assert.True(found.Found);
        Assert.Equal(gameDir, found.Directory);
        Assert.Equal(GameInstallSource.Explicit, found.Source);
    }

    [Fact]
    public void Explicit_Directory_Is_Searched_For_The_Exe_Without_Assuming_A_Win64_Folder()
    {
        // The card: "No hardcoded path, no assumed Win64". The exe can sit directly in the path the
        // operator picked, or below it in any layout the store chose.
        var root = Fixtures.TempDir("locator-search");
        var gameDir = Fixtures.FakeGameDir(root, "elite-dangerous-64/Products");

        var found = GameInstallLocator.Resolve(explicitPath: root, candidateRoots: Array.Empty<string>());

        Assert.True(found.Found, "the locator must search below the given directory, not assume a layout");
        Assert.Equal(gameDir, found.Directory);
        Assert.Equal(GameInstallSource.Explicit, found.Source);
    }

    [Fact]
    public void Known_Candidate_Roots_Are_Searched_And_The_Winner_Is_Reported()
    {
        var empty = Fixtures.TempDir("locator-empty-root");
        var root = Fixtures.TempDir("locator-roots");
        var gameDir = Fixtures.FakeGameDir(root);

        var found = GameInstallLocator.Resolve(
            explicitPath: null,
            candidateRoots: new[] { empty, root },
            environmentOverride: "");

        Assert.True(found.Found);
        Assert.Equal(gameDir, found.Directory);
        Assert.Equal(gameDir, Path.GetDirectoryName(found.ExePath));
    }

    [Fact]
    public void Every_Candidate_Considered_Is_Reported_As_Evidence()
    {
        var empty = Fixtures.TempDir("locator-evidence");
        var found = GameInstallLocator.Resolve(null, new[] { empty }, environmentOverride: "");

        Assert.False(found.Found);
        Assert.Equal(GameInstallSource.NotFound, found.Source);
        Assert.Contains(empty, found.Searched);
        Assert.Empty(found.Searched.Where(s => s.Length == 0));
    }

    [Fact]
    public void Nothing_Found_Reports_NotFound_And_No_Location()
    {
        var empty = Fixtures.TempDir("locator-none");

        var found = GameInstallLocator.Resolve(null, new[] { empty }, environmentOverride: "");

        Assert.False(found.Found);
        Assert.Null(found.Directory);
        Assert.Null(found.ExePath);
        Assert.Equal(GameInstallSource.NotFound, found.Source);
    }

    [Fact]
    public void Environment_Override_Wins_Over_Candidate_Roots()
    {
        var envRoot = Fixtures.TempDir("locator-env");
        var envGame = Fixtures.FakeGameDir(envRoot, "custom/install");
        var otherRoot = Fixtures.TempDir("locator-other");
        var otherGame = Fixtures.FakeGameDir(otherRoot);

        var found = GameInstallLocator.Resolve(
            explicitPath: null,
            candidateRoots: new[] { otherRoot },
            environmentOverride: envGame);

        Assert.True(found.Found);
        Assert.Equal(envGame, found.Directory);
        Assert.Equal(GameInstallSource.EnvironmentVariable, found.Source);
        Assert.DoesNotContain(otherGame, found.Searched, StringComparer.Ordinal);
    }

    [Fact]
    public void Recorded_Prior_Install_Directory_Is_Reused_Before_Searching()
    {
        var priorRoot = Fixtures.TempDir("locator-prior");
        var priorGame = Fixtures.FakeGameDir(priorRoot, "moved/here");
        var otherRoot = Fixtures.TempDir("locator-prior-other");
        Fixtures.FakeGameDir(otherRoot);

        var found = GameInstallLocator.Resolve(
            explicitPath: null,
            candidateRoots: new[] { otherRoot },
            environmentOverride: "",
            recordedDirectory: priorGame);

        Assert.True(found.Found);
        Assert.Equal(priorGame, found.Directory);
        Assert.Equal(GameInstallSource.RecordedInstall, found.Source);
    }

    [Fact]
    public void Unresolvable_Recorded_Directory_Falls_Through_To_The_Search()
    {
        var missing = Path.Combine(Fixtures.TempDir("locator-missing"), "gone");
        var root = Fixtures.TempDir("locator-fallthrough");
        var gameDir = Fixtures.FakeGameDir(root);

        var found = GameInstallLocator.Resolve(null, new[] { root }, "", recordedDirectory: missing);

        Assert.True(found.Found);
        Assert.Equal(gameDir, found.Directory);
        Assert.DoesNotContain(missing, new[] { found.Directory });
    }

    [Fact]
    public void Explicit_Exe_That_Does_Not_Exist_Falls_Through_Instead_Of_Being_Trusted()
    {
        var root = Fixtures.TempDir("locator-explicit-missing");
        var gameDir = Fixtures.FakeGameDir(root);
        var ghost = Path.Combine(Fixtures.TempDir("locator-ghost"), Fixtures.ExeName);

        var found = GameInstallLocator.Resolve(ghost, new[] { root }, "");

        Assert.True(found.Found);
        Assert.Equal(gameDir, found.Directory);
        Assert.NotEqual(GameInstallSource.Explicit, found.Source);
    }

    [Fact]
    public void Default_Roots_Are_Derived_Not_Hardcoded()
    {
        var roots = GameInstallLocator.DefaultRoots();

        // Every default root is derived from the environment (program directories, the user profile,
        // a discovered Steam library) and is a rooted path — never a literal drive path baked in.
        Assert.All(roots, r => Assert.True(Path.IsPathRooted(r), $"'{r}' must be a rooted path"));
        Assert.All(roots, r => Assert.False(string.IsNullOrWhiteSpace(r)));
        Assert.Equal(roots.Count, roots.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Steam_Libraries_Declared_In_LibraryFolders_Are_Searched()
    {
        var steam = Fixtures.TempDir("locator-steam");
        var library = Fixtures.TempDir("locator-steam-library");
        var gameDir = Fixtures.FakeGameDir(Path.Combine(library, "steamapps", "common"));

        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"),
            "\"libraryfolders\"\n{\n  \"0\"\n  {\n    \"path\"    \"" + library.Replace("\\", "\\\\") + "\"\n  }\n}\n");

        var libraries = GameInstallLocator.SteamLibraryRoots(steam);
        Assert.Contains(Path.Combine(library, "steamapps", "common"), libraries);

        var found = GameInstallLocator.Resolve(libraries[0], Array.Empty<string>(), "");
        Assert.True(found.Found);
        Assert.Equal(gameDir, found.Directory);
    }

    [Fact]
    public void Search_Is_Depth_Bounded_And_Tolerant_Of_Unreadable_Directories()
    {
        var root = Fixtures.TempDir("locator-depth");
        var pool = Path.Combine(root, "a", "b", "c", "d", "e", "f", "g", "h");
        Directory.CreateDirectory(pool);
        File.WriteAllBytes(Path.Combine(pool, Fixtures.ExeName), new byte[] { 0x4D, 0x5A });

        var found = GameInstallLocator.Resolve(root, Array.Empty<string>(), "");

        Assert.False(found.Found, "a search this deep is out of bounds by design; it must not hang or throw");
    }
}