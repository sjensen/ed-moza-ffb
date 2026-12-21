// W4 §3 (t_cf045e18): the manifest is the install's memory.
//
// It records the path, the hash of the tap that was written, the timestamp, the tap protocol
// version, and — when a pre-existing dinput8.dll was adopted — where its byte-exact backup lives.
// Without it, uninstall cannot tell OUR dinput8.dll from another proxy's, and restoring a backup on
// a machine where the game moved would be guesswork.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace EdMoza.Install;

/// <summary>What the installer wrote, and where. All paths absolute, all hashes lower-case hex SHA-256.</summary>
public sealed record TapInstallManifest(
    [property: JsonPropertyName("gameExePath")] string GameExePath,
    [property: JsonPropertyName("gameDirectory")] string GameDirectory,
    [property: JsonPropertyName("tapPath")] string TapPath,
    [property: JsonPropertyName("tapSha256")] string TapSha256,
    [property: JsonPropertyName("tapVersion")] string TapVersion,
    [property: JsonPropertyName("installedUtc")] DateTime InstalledUtc,
    [property: JsonPropertyName("backupPath")] string? BackupPath = null,
    [property: JsonPropertyName("backupSha256")] string? BackupSha256 = null)
{
    /// <summary>The version tag recorded for the tap we write (the ring protocol it speaks).</summary>
    public static string CurrentTapVersion => EdMoza.Weapons.Diagnostics.TapRingProbe.SupportedVersion.ToString();

    /// <summary>Where the manifest lives when the caller names no path.</summary>
    public static string DefaultPath(string? localAppData = null) =>
        Path.Combine(TapStatePaths.StateDirectory(localAppData), "install-manifest.json");

    /// <summary>
    /// Load the manifest. A missing, malformed or incomplete manifest is <c>null</c> WITH A REASON —
    /// never a half-trusted record, because uninstall deletes files based on what this says.
    /// </summary>
    public static TapInstallManifest? Load(string path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "no manifest path";
            return null;
        }
        try
        {
            if (Directory.Exists(path))
            {
                error = $"manifest path '{path}' is a directory, not a file";
                return null;
            }
            if (!File.Exists(path))
            {
                error = $"no install manifest at '{path}'";
                return null;
            }

            var json = File.ReadAllText(path);
            var manifest = JsonSerializer.Deserialize<TapInstallManifest>(json);
            if (manifest is null)
            {
                error = $"install manifest '{path}' is empty or null";
                return null;
            }

            if (string.IsNullOrWhiteSpace(manifest.TapPath) || string.IsNullOrWhiteSpace(manifest.TapSha256))
            {
                error = $"install manifest '{path}' is incomplete: it carries no tap path/hash";
                return null;
            }
            if (string.IsNullOrWhiteSpace(manifest.GameDirectory))
            {
                error = $"install manifest '{path}' is incomplete: it carries no game directory";
                return null;
            }

            return manifest;
        }
        catch (Exception ex)
        {
            error = $"install manifest '{path}' could not be read: {ex.Message}";
            return null;
        }
    }

    public static TapInstallManifest? Load(string path) => Load(path, out _);

    /// <summary>
    /// Write the manifest atomically: temp file in the same directory, then a rename. The write goes
    /// through <paramref name="fileSystem"/> when the installer supplies one, so a denied or failed
    /// manifest write is exercised on the same surface as the tap write (and can be faulted).
    /// </summary>
    public static void Save(string path, TapInstallManifest manifest, IInstallFileSystem? fileSystem = null)
    {
        var fs = fileSystem ?? new PhysicalFileSystem();

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory) && !fs.DirectoryExists(directory)) fs.CreateDirectory(directory);

        var temp = path + ".edmoza-tmp-" + Guid.NewGuid().ToString("N");
        var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, SerializerOptions));
        try
        {
            fs.WriteAllBytes(temp, bytes);
            fs.Move(temp, path, overwrite: true);
        }
        catch (Exception)
        {
            try { if (fs.FileExists(temp)) fs.Delete(temp); } catch { /* best effort */ }
            throw;
        }
    }

    internal static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };
}

/// <summary>The state directory the tap, its log and the installer's records share.</summary>
public static class TapStatePaths
{
    /// <summary>%LOCALAPPDATA%\EDMozaTap — the directory src/EdMoza.Tap/tap.c writes into.</summary>
    public static string StateDirectory(string? localAppData = null)
    {
        var root = localAppData
                   ?? Environment.GetEnvironmentVariable("LOCALAPPDATA")
                   ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "EDMozaTap");
    }
}