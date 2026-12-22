// W4 install/lifecycle (t_cf045e18): shared fixtures for the installer tests.
//
// Every test works on a REAL temp directory through the real filesystem implementation, so the
// installer's atomic-write / rename / byte-compare behaviour is exercised for real (Linux here,
// Windows CI too). Fault injection is layered on top of that same implementation — a fake that
// never touches the disk would not prove an atomic rename anything.

using System.Security.Cryptography;
using EdMoza.Install;

namespace EdMoza.Install.Tests;

internal static class Fixtures
{
    public const string ExeName = GameInstallLocator.ExeName;

    /// <summary>A fresh temp directory (unique per test, deleted with the OS temp dir).</summary>
    public static string TempDir(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-install-tests", $"{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>A fake "tap DLL": distinct bytes per call so hashes never collide by accident.</summary>
    public static byte[] TapBytes(string tag = "tap") =>
        System.Text.Encoding.UTF8.GetBytes("EDMOZA-TAP\0" + tag + "\0" + Guid.NewGuid().ToString("N"));

    public static string WriteTap(string dir, string name = "dinput8.dll", string tag = "tap")
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, TapBytes(tag));
        return path;
    }

    public static string WriteSourceTap(string dir, byte[] bytes)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "dinput8.dll");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>A game install directory: the exe the locator must find, and nothing else assumed.</summary>
    public static string FakeGameDir(string parent, string relative = "Products/elite-dangerous-64")
    {
        var dir = Path.Combine(parent, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, ExeName), new byte[] { 0x4D, 0x5A, 0x00 });
        return dir;
    }
}

/// <summary>
/// The real filesystem, with opt-in faults. Faults model the three ways the install can fail on a
/// locked-down machine: a denied write, a write that does not land intact, and a denied rename.
/// </summary>
internal sealed class FaultFs : IInstallFileSystem
{
    private readonly IInstallFileSystem _inner = new PhysicalFileSystem();

    /// <summary>Any write/move/delete under one of these prefixes throws UnauthorizedAccessException.</summary>
    public List<string> DeniedPrefixes { get; } = new();

    /// <summary>When set, the next WriteAllBytes writes this many bytes instead of the real payload.</summary>
    public int? TruncateNextWriteTo { get; set; }

    /// <summary>When set, the next Move to this destination throws.</summary>
    public string? FailMoveDestination { get; set; }

    /// <summary>When set, the next Move to this destination lands, then the bytes are corrupted —
    /// modelling a rename that succeeds but does not carry the verified bytes.</summary>
    public string? CorruptAfterMoveDestination { get; set; }

    /// <summary>Set once a denied path was attempted (proof elevation was actually attempted).</summary>
    public int DeniedAttempts { get; private set; }

    private bool Denied(string path) => DeniedPrefixes.Any(p => path.StartsWith(p, StringComparison.Ordinal));

    private void Throw() { DeniedAttempts++; throw new UnauthorizedAccessException("access denied (test fault)"); }

    public bool FileExists(string path) => _inner.FileExists(path);
    public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

    public void CreateDirectory(string path)
    {
        if (Denied(path)) Throw();
        _inner.CreateDirectory(path);
    }

    public byte[] ReadAllBytes(string path) => _inner.ReadAllBytes(path);

    public void WriteAllBytes(string path, byte[] bytes)
    {
        if (Denied(path)) Throw();
        if (TruncateNextWriteTo is { } n)
        {
            TruncateNextWriteTo = null;
            _inner.WriteAllBytes(path, bytes.Take(n).ToArray());
            return;
        }
        _inner.WriteAllBytes(path, bytes);
    }

    public void Move(string source, string destination, bool overwrite)
    {
        if (Denied(source) || Denied(destination)) Throw();
        if (FailMoveDestination is { } bad && string.Equals(destination, bad, StringComparison.Ordinal))
        {
            FailMoveDestination = null;
            throw new IOException("rename denied (test fault)");
        }
        _inner.Move(source, destination, overwrite);
        if (CorruptAfterMoveDestination is { } corrupt && string.Equals(destination, corrupt, StringComparison.Ordinal))
        {
            CorruptAfterMoveDestination = null;
            _inner.WriteAllBytes(destination, new byte[] { 0x00, 0x01, 0x02, 0x03 });
        }
    }

    public void Delete(string path)
    {
        if (Denied(path)) Throw();
        _inner.Delete(path);
    }

    public string[] EnumerateFiles(string path) => _inner.EnumerateFiles(path);
    public DateTime GetLastWriteTimeUtc(string path) => _inner.GetLastWriteTimeUtc(path);
}

/// <summary>A recorded elevation request. The installer must ask for one only when a write was denied.</summary>
internal sealed class FakeElevation : IElevationProvider
{
    public ElevationOutcome Outcome { get; set; } = ElevationOutcome.Declined;
    public List<string> Reasons { get; } = new();
    public Action? OnElevate { get; set; }

    public ElevationOutcome Elevate(string reason, IReadOnlyList<string> arguments)
    {
        Reasons.Add(reason);
        OnElevate?.Invoke();
        return Outcome;
    }
}