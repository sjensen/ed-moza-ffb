// t_ed5f8a7b — SHA-256 integrity gate for the downloaded update zip: a correct digest
// passes, a wrong digest FAILS (no extraction downstream), and a MISSING digest is
// treated as a FAIL (fail closed — the installer never trusts an unchecksummed file).

using System;
using System.IO;
using EdMoza.AvaloniaUI.Update;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class UpdateSha256VerifierTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "edmoza-sha-" + Guid.NewGuid().ToString("N"));
    public UpdateSha256VerifierTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public void Correct_Digest_Passes()
    {
        var file = Path.Combine(_dir, "pkg.bin");
        File.WriteAllText(file, "some update bytes");
        var digest = Sha256Verifier.ComputeHex(file);
        Assert.True(Sha256Verifier.Verify(file, digest));
    }

    [Fact]
    public void Wrong_Digest_Fails()
    {
        var file = Path.Combine(_dir, "pkg.bin");
        File.WriteAllText(file, "bytes that were tampered with");
        var digest = Sha256Verifier.ComputeHex(file);
        var wrong = digest == "0".PadLeft(64, '0') ? "1".PadLeft(64, '0') : "0".PadLeft(64, '0');
        Assert.False(Sha256Verifier.Verify(file, wrong));
        // and specifically NOT equal to the correct one
        Assert.NotEqual(digest, wrong);
    }

    [Fact]
    public void Missing_Checksum_Is_Handled_As_Fail()
    {
        var file = Path.Combine(_dir, "pkg.bin");
        File.WriteAllText(file, "some update bytes");
        Assert.False(Sha256Verifier.Verify(file, ""));     // no digest -> never trust
        Assert.False(Sha256Verifier.Verify(file, null));   // null digest -> never trust
    }

    [Fact]
    public void Digest_Parsing_Tolerates_Filename_Suffix_And_Case()
    {
        var file = Path.Combine(_dir, "pkg.bin");
        File.WriteAllText(file, "some update bytes");
        var digest = Sha256Verifier.ComputeHex(file);
        Assert.True(Sha256Verifier.Verify(file, digest + "  pkg.bin"));
        Assert.True(Sha256Verifier.Verify(file, digest.ToUpperInvariant()));
    }

    [Fact]
    public void Missing_File_Fails()
    {
        Assert.False(Sha256Verifier.Verify(Path.Combine(_dir, "nope.bin"), "0".PadLeft(64, '0')));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }
}