// Normalized → SDK mapping rules (SDD §4.8, FR-39).
//
// Internally magnitudes are normalized m ∈ [0,1]. The SDK constant/periodic
// magnitude is int16. HARDWARE-VALIDATED 2026-10-13: the field is FULL int16
// scale, linear to 32767 — raw 10000 felt weak, raw 32767 = strong full-
// deflection force. The legacy 0–10000 gain scale was WRONG (left 3× force on
// the table). mapped magnitude = round(m · 32767) clamped to [0, 32767].
// Sign = direction: raw +32767 pushes one way, raw −32767 the other
// (signed int16). Direction is angle·100 as uint16; axis is the enableAxis
// bits X/Y/DirectionEnable.

namespace EdMoza.Sdk.Mapping;

/// <summary>Packs axis + direction into the SDK enableAxis bit field.</summary>
public sealed record AxisBits(int X, int Y, int DirectionEnable)
{
    /// <summary>Packed integer in SDK bit order (bit0=X, bit1=Y, bit2=DirectionEnable).</summary>
    public int Packed => X | (Y << 1) | (DirectionEnable << 2);

    /// <summary>Parse a harness axis token ("x" | "y" | "both" | other).</summary>
    public static AxisBits Parse(string axis) => axis switch
    {
        "x"    => new(1, 0, 1),
        "y"    => new(0, 1, 1),
        "both" => new(1, 1, 1),
        _      => new(0, 0, 1),
    };
}

public static class SdkScale
{
    /// <summary>Maximum int16 magnitude the base firmware scales linearly to
    /// (hardware-validated 2026-10-13: 32767 = strong full deflection).</summary>
    public const int MaxInt16 = 32767;

    /// <summary>SDK constant/periodic magnitude for a normalized [0,1] value,
    /// scaled to the FULL int16 range (FR-39; hardware-validated 2026-10-13).</summary>
    public static int Magnitude(double m)
    {
        var v = (long)(m * MaxInt16 + 0.5);
        return (int)Clamp(v, 0, MaxInt16);
    }

    /// <summary>Signed magnitude for a normalized [−1,1] value — sign carries
    /// direction on the enabled axis (hardware-validated: +32767 forward,
    /// −32767 back). Used by vector-matched FFB (t_1d7927b1).</summary>
    public static int SignedMagnitude(double m)
    {
        var v = (long)(m * MaxInt16 + 0.5);
        return (int)Clamp(v, -MaxInt16, MaxInt16);
    }

    /// <summary>Clamp helper; keeps values inside uint16/uint32 bounds.</summary>
    private static long Clamp(long value, long lo, long hi)
        => value < lo ? lo : (value > hi ? hi : value);
}