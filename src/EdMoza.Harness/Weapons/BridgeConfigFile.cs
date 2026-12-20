using System.IO;
using System.Text.Json;

namespace EdMoza.Harness.Weapons;

/// <summary>
/// W10 (t_79621b29): reads the bridge's <c>weapons:</c> section from the SAME
/// config.json the GUI persists (one config file drives both the GUI bridge and
/// the CLI bridge). Path resolution mirrors the AvaloniaUI ConfigPaths rules:
/// an explicit <c>--config</c> path wins, then <c>EDMOZA_CONFIG_ROOT</c>, then a
/// writable CWD, then <c>%LOCALAPPDATA%\EDMozaBridge</c>. Every failure is
/// survivable: a missing file is the silent today-behavior, a malformed file
/// logs ONE clear line and keeps weapons off — the bridge never crashes on config.
/// </summary>
public static class BridgeConfigFile
{
    /// <summary>Per-user app-data dir name, matching ConfigPaths.AppDataDirName.</summary>
    public const string AppDataDirName = "EDMozaBridge";

    /// <summary>
    /// Load the weapons section from the resolved config file.
    /// Null = weapons off: a missing file (or absent <c>weapons:</c> key) is
    /// SILENT — exactly today's default; an unreadable or malformed file logs
    /// one clear line. Never throws.
    /// </summary>
    public static WeaponsConfig? Load(string? requestedPath, Action<string>? log = null)
    {
        string path;
        try { path = ResolveConfigPath(requestedPath); }
        catch (Exception e)
        {
            log?.Invoke($"weapons config: cannot resolve the config path ({e.Message}) - weapons off");
            return null;
        }

        // A directory in the file's place is an operator error worth ONE clear
        // line (File.Exists would silently return false for it).
        if (Directory.Exists(path))
        {
            log?.Invoke($"weapons config: '{path}' unreadable (it is a directory, not a file) - weapons off");
            return null;
        }
        if (!File.Exists(path)) return null;   // no config at all = the silent today-default

        string json;
        try { json = File.ReadAllText(path); }
        catch (Exception e)
        {
            log?.Invoke($"weapons config: '{path}' unreadable ({e.Message}) - weapons off");
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("weapons", out var section)) return null; // absent = default off
            var cfg = JsonSerializer.Deserialize<WeaponsConfig>(section.GetRawText());
            if (cfg is null)
            {
                log?.Invoke("weapons config: the 'weapons' section is empty - weapons off");
                return null;
            }
            return cfg;
        }
        catch (Exception e)
        {
            log?.Invoke($"weapons config: '{path}' is not valid JSON ({e.Message}) - weapons off");
            return null;
        }
    }

    /// <summary>
    /// The same resolution the GUI uses (ConfigPaths): an explicit path (or the
    /// legacy relative "config.json") falls through to the rules; otherwise
    /// EDMOZA_CONFIG_ROOT, then a writable CWD, then %LOCALAPPDATA%\EDMozaBridge.
    /// The CWD/local-app-data/env seams are injectable for tests (mirrors
    /// ConfigPaths.OverrideForTest).
    /// </summary>
    internal static string ResolveConfigPath(string? requested,
        string? cwd = null, string? envRoot = null, string? localAppData = null,
        Func<string, bool>? writableProbe = null)
    {
        if (!string.IsNullOrWhiteSpace(requested)
            && !string.Equals(requested, "config.json", StringComparison.Ordinal))
            return requested!;

        var env = envRoot ?? Environment.GetEnvironmentVariable("EDMOZA_CONFIG_ROOT");
        if (!string.IsNullOrWhiteSpace(env)) return Path.Combine(env, "config.json");

        var cwdDir = cwd ?? Directory.GetCurrentDirectory();
        var probe = writableProbe ?? DefaultWritableProbe;
        if (probe(cwdDir)) return Path.Combine(cwdDir, "config.json");

        var local = localAppData
            ?? Environment.GetEnvironmentVariable("LOCALAPPDATA")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, AppDataDirName, "config.json");
    }

    /// <summary>True when a directory accepts new files (a read/write probe,
    /// mirroring ConfigPaths.DefaultWritableProbe).</summary>
    private static bool DefaultWritableProbe(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            var probe = Path.Combine(dir, ".edmoza-w" + Guid.NewGuid().ToString("N"));
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { /* creating is the probe */ }
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
