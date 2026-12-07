using System;

namespace EdMoza.AvaloniaUI.Update
{
    /// <summary>
    /// Minimal Semantic Version (SemVer 2.0.0) value for update comparison. Supports
    /// <c>X.Y</c>, <c>X.Y.Z</c>, optionally with a <c>-prerelease</c> suffix. The
    /// comparison follows SemVer precedence (documented in <see cref="CompareTo"/>):
    ///  * <c>1.0.0 == 1.0.0</c>, <c>1.0.0 &gt; 1.0</c>, <c>1.2.0 &gt; 1.1.9</c>.
    ///  * A version with a prerelease is LOWER than the same version without one
    ///    (<c>1.0.0-rc.1 &lt; 1.0.0</c>), per the SemVer spec.
    ///  * An unknown/unparseable version is NOT comparable — the update checker treats
    ///    it as "no update" (the button stays greyed; ambiguity never forces an install).
    /// No build-metadata (<c>+build</c>) handling — we never publish build metadata, and
    /// comparing it would only add ambiguity. This type is deliberately in the
    /// <see cref="Update"/> namespace (not the general view-model layer) because its only
    /// producer/consumer is the self-update path.
    /// </summary>
    public readonly struct SemVersion : IEquatable<SemVersion>, IComparable<SemVersion>
    {
        public int Major { get; }
        public int Minor { get; }
        public int Patch { get; }

        /// <summary>Prerelease label after the '-' (e.g. "rc.1"), or null when a release build.</summary>
        public string? Prerelease { get; }

        /// <summary>True when this is a pre-release build (carries a '-prerelease' suffix).</summary>
        public bool IsPrerelease => Prerelease is not null;

        public SemVersion(int major, int minor, int patch, string? prerelease = null)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
            Prerelease = prerelease;
        }

        /// <summary>
        /// Parse an X.Y or X.Y.Z version, tolerating a leading 'v'/'V' (GitHub release
        /// tags are conventionally "v1.2.3") and an optional '-prerelease' suffix.
        /// Returns false for anything unparseable (empty, "latest", "3", "v.x.y", ...)
        /// so the caller never compares garbage.
        /// </summary>
        public static bool TryParse(string? s, out SemVersion version)
        {
            version = default;
            if (string.IsNullOrWhiteSpace(s)) return false;
            var text = s.Trim();
            if (text.Length > 1 && (text[0] == 'v' || text[0] == 'V')
                && char.IsDigit(text[1])) text = text[1..];

            int dash = text.IndexOf('-');
            string numeric = dash >= 0 ? text[..dash] : text;
            string? pre = dash >= 0 ? text[(dash + 1)..] : null;

            var parts = numeric.Split('.');
            if (parts.Length is < 2 or > 3) return false;

            if (!int.TryParse(parts[0], out int major) || major < 0) return false;
            if (!int.TryParse(parts[1], out int minor) || minor < 0) return false;
            int patch = 0;
            if (parts.Length == 3 && (!int.TryParse(parts[2], out patch) || patch < 0)) return false;

            version = new SemVersion(major, minor, patch, string.IsNullOrEmpty(pre) ? null : pre);
            return true;
        }

        public bool Equals(SemVersion other)
            => Major == other.Major && Minor == other.Minor && Patch == other.Patch
               && string.Equals(Prerelease, other.Prerelease, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is SemVersion v && Equals(v);

        public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Prerelease);

        public static bool operator ==(SemVersion a, SemVersion b) => a.Equals(b);
        public static bool operator !=(SemVersion a, SemVersion b) => !a.Equals(b);
        public static bool operator >(SemVersion a, SemVersion b) => a.CompareTo(b) > 0;
        public static bool operator <(SemVersion a, SemVersion b) => a.CompareTo(b) < 0;
        public static bool operator >=(SemVersion a, SemVersion b) => a.CompareTo(b) >= 0;
        public static bool operator <=(SemVersion a, SemVersion b) => a.CompareTo(b) <= 0;

        /// <summary>
        /// SemVer precedence. Numeric major/minor/patch are compared first; then a
        /// prerelease build ranks BELOW the same numbers without a prerelease
        /// (1.0.0-beta &lt; 1.0.0), and two prereleases compare by their dot-separated
        /// identifiers using numeric-on-numeric, string-on-string SemVer rules.
        /// </summary>
        public int CompareTo(SemVersion other)
        {
            int c = Major.CompareTo(other.Major);
            if (c != 0) return c;
            c = Minor.CompareTo(other.Minor);
            if (c != 0) return c;
            c = Patch.CompareTo(other.Patch);
            if (c != 0) return c;

            // SemVer: a prerelease is lower than the release with the same numbers.
            if (IsPrerelease && !other.IsPrerelease) return -1;
            if (!IsPrerelease && other.IsPrerelease) return 1;
            if (!IsPrerelease) return 0;                 // both release builds, equal numbers
            return ComparePrerelease(Prerelease!, other.Prerelease!);
        }

        /// <summary>Compare two prerelease labels per SemVer identifier rules (numeric before string, longer wins on all-else-equal).</summary>
        private static int ComparePrerelease(string a, string b)
        {
            var aParts = a.Split('.');
            var bParts = b.Split('.');
            int n = Math.Min(aParts.Length, bParts.Length);
            for (int i = 0; i < n; i++)
            {
                bool aNum = long.TryParse(aParts[i], out long aVal);
                bool bNum = long.TryParse(bParts[i], out long bVal);
                int c;
                if (aNum && bNum) c = aVal.CompareTo(bVal);
                else if (aNum) c = -1;      // numeric identifiers sort before non-numeric
                else if (bNum) c = 1;
                else c = string.CompareOrdinal(aParts[i], bParts[i]);
                if (c != 0) return c;
            }
            return aParts.Length.CompareTo(bParts.Length);
        }

        public override string ToString()
            => IsPrerelease ? $"{Major}.{Minor}.{Patch}-{Prerelease}" : $"{Major}.{Minor}.{Patch}";
    }
}