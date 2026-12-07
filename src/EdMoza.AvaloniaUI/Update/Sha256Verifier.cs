using System;
using System.IO;
using System.Security.Cryptography;

namespace EdMoza.AvaloniaUI.Update
{
    /// <summary>
    /// SHA-256 integrity gate for the downloaded update zip. The stored digest may be
    /// bare hex, or the "<hex>  filename" / "SHA256(...)= <hex>" forms the release
    /// body and .sha256 sibling usually carry; <see cref="NormalizeDigest"/> handles all
    /// of them. A MISSING digest is treated as a failed verify — the installer never
    /// extracts an unverified archive, so a release published without a checksum simply
    /// refuses to install (fail closed, no silent downgrade risk).
    /// </summary>
    public static class Sha256Verifier
    {
        /// <summary>Compute the lowercase hex SHA-256 of a file.</summary>
        public static string ComputeHex(string filePath)
        {
            using var sha = SHA256.Create();
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
        }

        /// <summary>Normalize a digest value to bare lowercase 64-hex; returns "" when not a 64-hex digest.</summary>
        public static string NormalizeDigest(string? digest)
        {
            if (string.IsNullOrWhiteSpace(digest)) return "";
            var parsed = ReleaseManifest.ParseDigestLine(digest);
            return parsed.ToLowerInvariant();
        }

        /// <summary>
        /// True when <paramref name="filePath"/>'s SHA-256 equals the given digest.
        /// A blank/unknown <paramref name="expectedDigest"/> always returns false
        /// (no checksum ⇒ do not trust the file).
        /// </summary>
        public static bool Verify(string filePath, string? expectedDigest)
        {
            var expected = NormalizeDigest(expectedDigest);
            if (expected.Length != 64) return false;
            if (!File.Exists(filePath)) return false;
            try
            {
                return string.Equals(ComputeHex(filePath), expected, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }
}