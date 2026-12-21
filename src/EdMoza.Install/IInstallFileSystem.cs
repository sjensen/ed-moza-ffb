// W4 install/lifecycle (t_cf045e18): the narrow file surface the installer needs.
//
// It exists for two reasons. First, the installer must never claim an atomic rename it did not
// perform, and a test that swaps the disk out from under it is the only way to prove the rollback
// path. Second, every write is forced through ONE place, so "elevate only when the write demands
// it" is a structural property: an UnauthorizedAccessException from this surface is the only
// trigger for elevation.

using System.Security.Cryptography;

namespace EdMoza.Install;

/// <summary>The minimum file operations the tap install/uninstall needs. All paths are absolute.</summary>
public interface IInstallFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    byte[] ReadAllBytes(string path);

    /// <summary>Create or truncate, write every byte, flush to the device before returning.</summary>
    void WriteAllBytes(string path, byte[] bytes);

    /// <summary>Rename within a volume. <paramref name="overwrite"/> must be a real replace.</summary>
    void Move(string source, string destination, bool overwrite);

    /// <summary>Delete a file. Missing files are a no-op; denied deletes throw.</summary>
    void Delete(string path);

    string[] EnumerateFiles(string path);
    DateTime GetLastWriteTimeUtc(string path);
}

/// <summary>The real filesystem. Writes are flushed before the rename so a power cut cannot leave a
/// short temp file that the hash check later blesses.</summary>
public sealed class PhysicalFileSystem : IInstallFileSystem
{
    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

    public void WriteAllBytes(string path, byte[] bytes)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(bytes, 0, bytes.Length);
        fs.Flush(flushToDisk: true);
    }

    public void Move(string source, string destination, bool overwrite) =>
        File.Move(source, destination, overwrite);

    public void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    public string[] EnumerateFiles(string path) => Directory.GetFiles(path);

    public DateTime GetLastWriteTimeUtc(string path) => File.GetLastWriteTimeUtc(path);
}

/// <summary>Lower-case hex SHA-256, the one hash form the manifest, the status file and the tests share.</summary>
public static class Sha256Hex
{
    public static string OfBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}