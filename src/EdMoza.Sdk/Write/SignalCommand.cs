// Builders that turn normalized effect parameters into ready FFB commands.
// Shared by MozaSdkAdapter's convenience API. All magnitudes are [0,1] and are
// scaled to the SDK's FULL int16 magnitude (32767, hardware-validated
// 2026-10-13) at build time (SDD §4.8, FR-39).

using EdMoza.Sdk.Mapping;
using EdMoza.Sdk.Models;

namespace EdMoza.Sdk.Write;

public static class SignalCommand
{
    public static FfbCommand constant(int block, double m, int durationMs, string axis,
        int dirX = 0, int dirY = 0)
    {
        int bits = AxisBits.Parse(axis).Packed;
        var payload = new FfbConstant(block, SdkScale.Magnitude(m), durationMs, bits, dirX, dirY);
        return new FfbCommand(FfbCommandIds.Constant, payload.ToArguments());
    }

    public static FfbCommand ramp(int block, double start, double end, int durationMs, string axis,
        int dirX = 0, int dirY = 0)
    {
        int bits = AxisBits.Parse(axis).Packed;
        var payload = new FfbRamp(block, SdkScale.Magnitude(start), SdkScale.Magnitude(end),
                                  durationMs, bits, dirX, dirY);
        return new FfbCommand(FfbCommandIds.Ramp, payload.ToArguments());
    }

    public static FfbCommand periodic(int block, double m, long period, int durationMs, string axis,
        int dirX = 0, int dirY = 0, int phase = 0)
    {
        int bits = AxisBits.Parse(axis).Packed;
        var payload = new FfbPeriodic(block, SdkScale.Magnitude(m), 0, phase, period,
                                      durationMs, bits, dirX, dirY);
        return new FfbCommand(FfbCommandIds.Periodic, payload.ToArguments());
    }

    public static FfbCommand condition(int block, double coefficient, int durationMs, string axis,
        string conditionType = "damper")
    {
        int bits = AxisBits.Parse(axis).Packed;
        int c = SdkScale.Magnitude(coefficient);
        // The MOZA/DirectInput condition SUBTYPE (spring=8/damper=9/inertia=10/
        // friction=11) is carried by the effect REGISTER (603 FfbNewEffect type
        // code), not by the 607 FfbCondition update — the 607 message encodes
        // only the coefficient/saturation fields common to every condition type.
        // <paramref name="conditionType"/> is surfaced here so a caller building a
        // genuine inertia/friction/spring can pair the correct register type with
        // this update; the payload is identical across subtypes by SDK design
        // (t_inertia subtype fix: registering the effect with the right type code
        // is what makes a REAL inertia render, not a stiffer damper).
        _ = conditionType;
        var payload = new FfbCondition(block, 0, 0, c, c, c, c, 0, durationMs, bits, 0, 0);
        return new FfbCommand(FfbCommandIds.Condition, payload.ToArguments());
    }

    public static FfbCommand envelope(int block, double attack, double fade)
    {
        var payload = new FfbEnvelope(block, SdkScale.Magnitude(attack), SdkScale.Magnitude(fade), 0, 0);
        return new FfbCommand(FfbCommandIds.Envelope, payload.ToArguments());
    }
}