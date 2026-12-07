// Tests for the self-contained hexadecimal parser used by the offset loaders.

using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

public class HexTests
{
    [Theory]
    [InlineData("04206C48", 0x04206C48)]
    [InlineData("0x8", 8)]
    [InlineData("368", 0x368)]
    [InlineData("0X1F", 0x1F)]
    [InlineData("0", 0)]
    [InlineData("5A0", 0x5A0)]
    public void Parses_Community_Forms(string input, long expected)
    {
        Assert.Equal(expected, Hex.Parse(input));
    }

    [Fact]
    public void Whitespace_Is_Tolerated()
    {
        Assert.Equal(0x4B8, Hex.Parse(" 4B8 "));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nothex")]
    [InlineData("12G4")]
    [InlineData(null)]
    public void Malformed_Or_Empty_Returns_Zero(string? input)
    {
        Assert.Equal(0L, Hex.Parse(input));
    }
}