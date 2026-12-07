// t_ed5f8a7b — SEMANTIC VERSION COMPARE for the self-updater. The checker must offer an
// update ONLY when the latest release is GREATER than the running version; equal, newer-
// running, and unknown/unparseable MUST never offer one.

using System;
using EdMoza.AvaloniaUI.Update;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class UpdateVersionTests
{
    // ---- parsing ----
    [Theory]
    [InlineData("1.2.3", 1, 2, 3, null)]
    [InlineData("v1.2.3", 1, 2, 3, null)]
    [InlineData("V4.5", 4, 5, 0, null)]
    [InlineData("10.20.30-rc.1", 10, 20, 30, "rc.1")]
    [InlineData("1.0.0-beta", 1, 0, 0, "beta")]
    public void Parse_Recognises_Valid_Versions(string input, int maj, int min, int pat, string? pre)
    {
        Assert.True(SemVersion.TryParse(input, out var v));
        Assert.Equal(maj, v.Major);
        Assert.Equal(min, v.Minor);
        Assert.Equal(pat, v.Patch);
        Assert.Equal(pre, v.Prerelease);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("latest")]
    [InlineData("3")]
    [InlineData("v")]
    [InlineData("1..2")]
    [InlineData("1.2.3.4")]
    [InlineData("-1.2.3")]
    [InlineData("abc.def")]
    public void Parse_Rejects_Unparseable_Versions(string input)
        => Assert.False(SemVersion.TryParse(input, out _));

    // ---- comparison (the update decision) ----
    [Fact]
    public void Same_Version_Is_Not_Newer()
    {
        Assert.True(SemVersion.TryParse("1.2.3", out var a));
        Assert.True(SemVersion.TryParse("v1.2.3", out var b));
        Assert.Equal(0, a.CompareTo(b));       // "v1.2.3" == "1.2.3"
    }

    [Fact]
    public void Newer_Patch_Is_Greater()
    {
        Assert.True(SemVersion.TryParse("1.2.3", out var run));
        Assert.True(SemVersion.TryParse("1.2.4", out var latest));
        Assert.True(latest > run);
    }

    [Fact]
    public void Newer_Minor_Is_Greater()
    {
        Assert.True(SemVersion.TryParse("1.2.9", out var run));
        Assert.True(SemVersion.TryParse("1.3.0", out var latest));
        Assert.True(latest > run);
    }

    [Fact]
    public void Newer_Major_Is_Greater()
    {
        Assert.True(SemVersion.TryParse("2.0.0", out var run));
        Assert.True(SemVersion.TryParse("3.0.0", out var latest));
        Assert.True(latest > run);
    }

    [Fact]
    public void Equal_Is_Not_Newer()
    {
        Assert.True(SemVersion.TryParse("1.2.3", out var a));
        Assert.True(SemVersion.TryParse("1.2.3", out var b));
        Assert.False(b > a);
    }

    [Fact]
    public void Running_Newer_Is_Not_Update()
    {
        Assert.True(SemVersion.TryParse("1.2.3", out var run));
        Assert.True(SemVersion.TryParse("1.2.2", out var latest));
        Assert.False(latest > run);
    }

    [Fact]
    public void Two_Part_Version_Compares_As_Patch_Zero()
    {
        Assert.True(SemVersion.TryParse("1.2", out var run));
        Assert.True(SemVersion.TryParse("1.2.0", out var latest));
        Assert.False(latest > run);                  // 1.2 == 1.2.0
        Assert.True(SemVersion.TryParse("1.2.1", out var next));
        Assert.True(next > run);
    }

    // ---- prerelease (semi-spec behaviour, documented) ----
    [Fact]
    public void Prerelease_Is_Lower_Than_Same_Release()
    {
        Assert.True(SemVersion.TryParse("1.0.0-rc.1", out var pre));
        Assert.True(SemVersion.TryParse("1.0.0", out var release));
        Assert.True(release > pre);                  // SemVer: prerelease < release
        Assert.False(pre > release);
    }

    [Fact]
    public void Prerelease_Ordering_With_Release()
    {
        Assert.True(SemVersion.TryParse("1.2.0-rc.1", out var pre));
        Assert.True(SemVersion.TryParse("1.1.9", out var older));
        Assert.True(pre > older);                    // a pre of a NEWER version is still newer
    }

    [Fact]
    public void Unknown_String_Is_Not_Comparable()
        => Assert.False(SemVersion.TryParse("develop @ abc1234", out _));
}