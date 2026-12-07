// Tests for the self-contained IEEE-754 single-precision / little-endian codec.

using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

public class Float32Tests
{
    private static void AssertRounds(double input, double tolerance = 0.0)
    {
        var bits = Float32.EncodeBits(input);
        var back = Float32.DecodeBits(bits);
        Assert.True(Math.Abs(((double)back) - input) <= tolerance,
            $"round-trip {input} -> {back} (bits={bits:X8})");
    }

    [Fact]
    public void RoundTrip_Common_Values()
    {
        AssertRounds(0.0);
        AssertRounds(1.0);
        AssertRounds(1.5);
        AssertRounds(-0.5);
        AssertRounds(12.25);
        AssertRounds(-100.0);
        AssertRounds(0.1, 1e-7);
        AssertRounds(3.14159, 1e-5);
    }

    [Fact]
    public void RoundTrip_Large_And_Small_Normal()
    {
        // Single precision keeps ~7 significant digits, so compare relative.
        AssertRounds(3.0e30, 3.0e30 * 2.0e-7);
        AssertRounds(1.0e-30, 1.0e-30 * 2.0e-7);
    }

    [Fact]
    public void RoundTrip_Subnormal_Smallest()
    {
        var smallest = Math.Pow(2.0, -149);                              // ~1.4e-45
        Assert.True(smallest > 0);
        AssertRounds(smallest, 0.0);
        Assert.Equal(0L, Float32.EncodeBits(0.0));
    }

    [Fact]
    public void Known_Bit_Pattern_1_5()
    {
        // 1.5f single = 0x3FC00000 ; little-endian bytes = 00 00 C0 3F
        var bytes = new byte[4];
        Float32.EncodeLe(bytes, 0, 1.5f);
        Assert.Equal(new byte[] { 0x00, 0x00, 0xC0, 0x3F }, bytes);
        Assert.Equal(1.5f, Float32.DecodeLe(bytes, 0), 5);
    }

    [Fact]
    public void Infinity_Encodes_And_Decodes()
    {
        var pos = Float32.EncodeBits(float.PositiveInfinity);
        var neg = Float32.EncodeBits(float.NegativeInfinity);
        Assert.Equal(0x7F80_0000L, pos);
        Assert.Equal(0xFF80_0000L, neg);
        Assert.True(float.IsPositiveInfinity(Float32.DecodeBits(pos)));
        Assert.True(float.IsNegativeInfinity(Float32.DecodeBits(neg)));
    }

    [Fact]
    public void NaN_Encodes()
    {
        Assert.NotEqual(0L, Float32.EncodeBits(double.NaN) & 0x7F80_0000L);
    }

    [Fact]
    public void UInt64Le_Decodes_From_Bytes()
    {
        // Little-endian 0x0000000100000000 => bytes ...00 00 01 00 00 00 00 00
        var bytes = new byte[8];
        bytes[4] = 0x01;
        Assert.Equal(0x0000_0001_0000_0000L, Float32.UInt64Le(bytes, 0));
    }
}