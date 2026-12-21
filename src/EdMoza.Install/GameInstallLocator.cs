// W4 §1 (t_cf045e18): resolve the directory holding EliteDangerous64.exe at install time.
//
// Order, and the reason for it:
//   1. the path the operator handed us (an exe, a game directory, or a launcher folder above one);
//   2. EDMOZA_GAME_DIR, for machines where the store layout is exotic;
//   3. the directory of the previous install (the manifest's record — the honest "where it was");
//   4. the known install roots, derived from the environment and the Steam library list.
//
// The exe is located by NAME, never by an assumed "Win64" folder, and the search is depth-bounded
// so a wrong root cannot turn an install into a minutes-long walk of the disk. Every candidate is
// returned as evidence: "not found" is reported with what was actually looked at.

using System.Text.RegularExpressions;

namespace EdMoza.Install;

public enum GameInstallSource
{
    NotFound = 0,
    Explicit = 1,
    EnvironmentVariable = 2,
    RecordedInstall = 3,
    KnownLibrary = 4,
}

/// <summary>Where the game exe was found, why, and what was searched to get there.</summary>
public sealed record GameInstallLocation(
    string? ExePath,
    string? Directory,
    GameInstallSource Source,
    IReadOnlyList<string> Searched)
{
    public bool Found => ExePath is not null && Directory is not null;
}

public static class GameInstallLocator
{
    /// <summary>The exe the tap must sit next to. Frontier ships the 64-bit client under this name.</summary>
    public const string ExeName = "EliteDangerous64.exe";

    /// <summary>Operator override for machines whose store layout the known roots do not cover.</summary>
    public const string EnvironmentVariable = "EDMOZA_GAME_DIR";

    /// <summary>Directories below a candidate root that are still considered part of that root.</summary>
    public const int MaxSearchDepth = 4;

    public static GameInstallLocation Resolve(
        string? explicitPath = null,
        IReadOnlyList<string>? candidateRoots = null,
        string? environmentOverride = null,
        string? recordedDirectory = null)
    {
        var searched = new List<string>();

        var explicitLocation = TryCandidate(explicitPath, GameInstallSource.Explicit, searched);
        if (explicitLocation is not null) return explicitLocation;

        var env = environmentOverride ?? Environment.GetEnvironmentVariable(EnvironmentVariable);
        var envLocation = TryCandidate(env, GameInstallSource.EnvironmentVariable, searched);
        if (envLocation is not null) return envLocation;

        var recorded = TryCandidate(recordedDirectory, GameInstallSource.RecordedInstall, searched);
        if (recorded is not null) return recorded;

        var roots = candidateRoots ?? DefaultRoots();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            searched.Add(root);
            var hit = SearchForExe(root, 0);
            if (hit is not null)
                return new GameInstallLocation(hit, Path.GetDirectoryName(hit), GameInstallSource.KnownLibrary, searched);
        }

        return new GameInstallLocation(null, null, GameInstallSource.NotFound, searched);
    }

    /// <summary>
    /// The roots this machine is likely to hold the game in: the program directories, the Steam
    /// library folders declared in libraryfolders.vdf, the Epic and Frontier default locations, and
    /// the current user's own install location. Built from the environment — no literal drive path.
    /// </summary>
    public static IReadOnlyList<string> DefaultRoots()
    {
        var roots = new List<string>();

        foreach (var programDir in new[] { "ProgramFiles(x86)", "ProgramFiles", "ProgramW6432" })
        {
            var value = Environment.GetEnvironmentVariable(programDir);
            if (string.IsNullOrWhiteSpace(value)) continue;

            roots.Add(Path.Combine(value, "Steam", "steamapps", "common"));
            roots.Add(Path.Combine(value, "Epic Games"));
            roots.Add(Path.Combine(value, "Frontier Developments"));
        }

        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            roots.Add(Path.Combine(localAppData, "Frontier", "Products"));
            roots.Add(Path.Combine(localAppData, "Frontier Developments", "Products"));
        }

        foreach (var programDir in new[] { "ProgramFiles(x86)", "ProgramFiles", "ProgramW6432" })
        {
            var value = Environment.GetEnvironmentVariable(programDir);
            if (string.IsNullOrWhiteSpace(value)) continue;
            var steam = Path.Combine(value, "Steam");
            roots.AddRange(SteamLibraryRoots(steam));
        }

        // Per-user installs (Steam under the user profile) exist on both Windows and the Linux dev
        // box, and are derived from the environment rather than named by a literal path.
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            roots.Add(Path.Combine(profile, ".steam", "steam", "steamapps", "common"));
            roots.Add(Path.Combine(profile, ".local", "share", "Steam", "steamapps", "common"));
            roots.AddRange(SteamLibraryRoots(Path.Combine(profile, ".steam", "steam")));
        }

        return roots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Steam libraries declared in <c>&lt;steam&gt;\steamapps\libraryfolders.vdf</c>, as
    /// <c>&lt;library&gt;\steamapps\common</c>. Tolerant by design: a missing or unparseable vdf
    /// simply yields no extra roots.
    /// </summary>
    public static IReadOnlyList<string> SteamLibraryRoots(string steamRoot)
    {
        var libraries = new List<string>();
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        string text;
        try
        {
            if (!File.Exists(vdf)) return libraries;
            text = File.ReadAllText(vdf);
        }
        catch (Exception)
        {
            return libraries;
        }

        // "path" "D:\\SteamLibrary" — the only field the locator needs.
        foreach (Match match in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
        {
            var path = match.Groups[1].Value.Replace("\\\\", "\\");
            if (string.IsNullOrWhiteSpace(path)) continue;
            libraries.Add(Path.Combine(path, "steamapps", "common"));
        }
        return libraries;
    }

    private static GameInstallLocation? TryCandidate(string? candidate, GameInstallSource source, List<string> searched)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        searched.Add(candidate);

        var exe = FindForCandidate(candidate);
        return exe is null
            ? null
            : new GameInstallLocation(exe, Path.GetDirectoryName(exe), source, searched);
    }

    private static string? FindForCandidate(string candidate)
    {
        try
        {
            if (File.Exists(candidate))
                return string.Equals(Path.GetFileName(candidate), ExeName, StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFullPath(candidate)
                    : null;
            if (Directory.Exists(candidate)) return SearchForExe(candidate, 0);
        }
        catch (Exception)
        {
            // An unreadable candidate is simply not a hit; the next candidate is tried.
        }
        return null;
    }

    /// <summary>Breadth-bounded search for the exe below <paramref name="directory"/>.</summary>
    private static string? SearchForExe(string directory, int depth)
    {
        try
        {
            var direct = Path.Combine(directory, ExeName);
            if (File.Exists(direct)) return Path.GetFullPath(direct);

            if (depth >= MaxSearchDepth) return null;
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                var hit = SearchForExe(child, depth + 1);
                if (hit is not null) return hit;
            }
        }
        catch (UnauthorizedAccessException)
        {
            // A protected subdirectory is not a failure of the search.
        }
        catch (IOException)
        {
            // Ditto for a vanished or transiently unavailable directory.
        }
        return null;
    }
}