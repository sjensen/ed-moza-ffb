// Self-contained IEEE-754 single-precision + little-endian codec.
// Written explicitly (no BitConverter dependency) so semantics are exact and
// cross-platform. Used by the chain walker to decode the community pointer data.

namespace EdMoza.Memory.Offsets;

public static class Float32
{
    /// <summary>Little-endian unsigned 64-bit integer at a byte offset.</summary>
    public static long UInt64Le(byte[] bytes, int offset)
    {
        long v = 0;
        for (var i = 0; i < 8; i++) v |= ((long)(bytes[offset + i] & 0xFF)) << (8 * i);
        return v;
    }

    /// <summary>Decode a little-endian IEEE-754 single at a byte offset to a float.</summary>
    public static float DecodeLe(byte[] bytes, int offset)
    {
        long bits = 0;
        for (var i = 0; i < 4; i++) bits |= ((long)(bytes[offset + i] & 0xFF)) << (8 * i);
        return DecodeBits(bits);
    }

    /// <summary>Decode an IEEE-754 single given its 32-bit value bit pattern.</summary>
    public static float DecodeBits(long bits)
    {
        var isNeg = (bits & 0x8000_0000L) != 0;
        var exponent = (int)((bits >> 23) & 0xFF);
        var mantissa = (long)(bits & 0x7F_FFFF);

        if (exponent == 0xFF)
            // All ones exponent: mantissa 0 is ±Infinity, anything else is NaN.
            // NaN must round-trip as NaN — the sampler relies on a NaN read to mean
            // "offset stale, recover me", so collapsing NaN to +Infinity would swallow
            // that signal (t_d06f1838).
            return mantissa != 0 ? float.NaN : (isNeg ? float.NegativeInfinity : float.PositiveInfinity);

        double value;
        if (exponent == 0)
            value = mantissa * Math.Pow(2.0, -149);                       // subnormal
        else
            value = (1.0 + mantissa / 8388608.0) * Math.Pow(2.0, exponent - 127);

        return (float)(isNeg ? -value : value);
    }

    /// <summary>Write a little-endian IEEE-754 single (used mainly by test fixtures).</summary>
    public static void EncodeLe(byte[] bytes, int offset, float value)
    {
        var bits = EncodeBits(value);
        for (var i = 0; i < 4; i++) bytes[offset + i] = (byte)((bits >> (8 * i)) & 0xFF);
    }

    /// <summary>Produce the IEEE-754 single bit pattern for a float (rounds a double).</summary>
    public static long EncodeBits(double value)
    {
        if (value == 0.0) return 0L;
        if (double.IsNaN(value)) return 0x7FC0_0000L;                     // NaN

        var isNeg = value < 0;
        var a = isNeg ? -value : value;
        if (a >= Math.Pow(2.0, 128) || a == float.PositiveInfinity)
            return (isNeg ? 0x8000_0000L : 0) | 0x7F80_0000L;            // ±Inf

        // Scale a into [1,2) by halving/doubling to get the binary exponent.
        var exponent = 0;
        if (a >= 1.0) while (a >= 2.0) { a *= 0.5; exponent++; }
        else          while (a < 1.0)  { a *= 2.0; exponent--; }

        long expField;
        long manField;
        if (exponent >= -126)
        {
            expField = ((long)(exponent + 127)) << 23;
            manField = (long)((a - 1.0) * 8388608.0 + 0.5);
        }
        else
        {
            expField = 0;                                                 // subnormal
            var scaled = a * 8388608.0 * Math.Pow(2.0, exponent + 126) + 0.5;
            manField = scaled >= 8388608.0 ? 0x7F_FFFF : (long)scaled;
        }
        return (isNeg ? 0x8000_0000L : 0) | (expField & 0xFF80_0000L) | (manField & 0x7F_FFFFL);
    }
}