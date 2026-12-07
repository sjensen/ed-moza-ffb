// 360 surge+sway THRUST VECTOR — the single source of truth for turning the
// ship's live longitudinal (surge) and lateral (sway) acceleration into the
// MOZA AB6 constant-force (604) wire payload. This is a PURE module (no I/O,
// no state, no hardware) so it is headless-unit-testable and shared by the
// engine translator and the write path.
//
// Rig-verified 2026-10-16 (ffb-couple probe): the AB6 COMPOSITES two independent
// single-axis forces into a diagonal. A Y-forward push plus an X-right push
// (separate effect blocks) first moved the stick forward, then when X-right was
// layered on, it moved to the forward-RIGHT diagonal. CONCLUSION: there is NO
// corner-snap and NO 8-point routing — the thrust voice is TWO INDEPENDENT AXIS
// FORCES driven simultaneously:
//   (1) a Y-axis constant scaled to surge (forward/back): sign + directionY pick
//       the direction,
//   (2) an X-axis constant scaled to sway (left/right): directionX 9000/27000.
// The base composites the two into the correct diagonal, so the direction is a
// CONTINUOUS 360 — each axis scales smoothly with its own G component.
//
// Magnitude per axis = |surge| and |sway| independently (the Euclidean resultant
// is NOT needed for direction); each axis optionally clamps its total to 1 G.
//
// Reaction = OPPOSITE of ship motion (a haptic G-sense, not a motion rig):
//   +surge (accel fwd)  -> push BACK  ;  -surge (braking) -> push FWD
//   +sway  (drift right)-> push LEFT  ;  -sway  (drift left)-> push RIGHT
// Polarity per verified data (2026-10-16): single-X left = dirX 9000, right =
// dirX 27000; single-Y push FORWARD verified via field1 with dir 0, so push BACK
// uses dirY 18000 (the corner encodings' dirY 0=forward / 18000=back).
// Matches the ffb-couple harness command's single-axis single-block encoding
// (src/EdMoza.Sdk/Program.cs, FfbCouple).

using System;

namespace EdMoza.Harness.Engine;

/// <summary>
/// The two independent axis forces the thrust voice drives, resolved from a NET-G
/// master-magnitude model (Option B, 2026-10-16 operator): the resultant G is the
/// single master, split across the axes by component ratio, then each axis is
/// lightened by its per-axis gain. Each axis is a separate constant(604) on its own
/// effect block; the base composites them into the correct diagonal (continuous 360).
/// </summary>
public sealed record ThrustAxes(
    double NetG,     // master resultant G, capped at the GMax ceiling ([0, gMax])
    double YWeight,  // longitudinal share |surge|/netG (0 when netG==0)
    double XWeight,  // lateral share |sway|/netG (0 when netG==0)
    int    XDir,     // directionX corner: 9000 (push LEFT) | 27000 (push RIGHT)
    int    YDir)     // directionY corner: 0 (push FWD) | 18000 (push BACK)
{
    public bool IsEngaged => NetG > 0.0;
    // Resolved per-axis G (the operator's telemetry view): netG × component share.
    public double YMag => NetG * YWeight;   // longitudinal component G
    public double XMag => NetG * XWeight;   // lateral component G
}

public static class ThrustVector
{
    // enableAxis packed bits (bit0=X, bit1=Y, bit2=DirectionEnable) for a single
    // axis: field0 (X) alone + DirectionEnable, or field1 (Y) alone + DirectionEnable.
    public const int EnableAxisX = 0b101;   // field0 (X) + DirectionEnable
    public const int EnableAxisY = 0b110;   // field1 (Y) + DirectionEnable

    public const int DirX_Left  = 9000;   // push LEFT (drift right / +sway)
    public const int DirX_Right = 27000;  // push RIGHT (drift left / -sway)
    public const int DirY_Forward  = 0;       // push FWD (braking / -surge)
    public const int DirY_Backward = 18000;   // push BACK (accel fwd / +surge)

    /// <summary>Silence floor: an axis magnitude at or below this reads as no force.</summary>
    public const double MinMagnitude = 0.001;

    /// <summary>Enable-axis bits carried on the wire for a single-axis thrust block.</summary>
    public static int EnableBitsFor(string axis) => axis switch
    {
        "x" => EnableAxisX,
        "y" => EnableAxisY,
        _   => EnableAxisX,
    };

    /// <summary>
    /// Map live surge + sway G into the NET-G master-magnitude resolver (Option B,
    /// 2026-10-16 operator). Resultant netG = sqrt(surge² + sway²) is the single
    /// master capped at <paramref name="gMax"/> (the stick's full-force ceiling in G);
    /// the master is split across the two axes by component ratio (YWeight=|surge|/netG,
    /// XWeight=|sway|/netG) so the whole resultant presents with the true ~1.41x
    /// diagonal amplification (physically honest), then per-axis gain lightens each.
    /// Direction is the per-axis sign (reaction = opposite of motion).
    /// </summary>
    public static ThrustAxes SurgeSwayToAxes(double surge, double sway, double gMax = 4.0)
    {
        double x = Math.Abs(sway);
        double y = Math.Abs(surge);
        double net = Math.Sqrt(x * x + y * y);
        int xDir = sway < 0 ? DirX_Right : DirX_Left; // drift LEFT -> push RIGHT(27000); drift RIGHT -> push LEFT(9000)
        int yDir = surge < 0 ? DirY_Forward : DirY_Backward; // braking -> FWD(0); accel fwd -> BACK(18000)
        if (net <= MinMagnitude)
            return new ThrustAxes(0.0, 0.0, 0.0, xDir, yDir);

        double netG = Math.Min(net, gMax);   // master resultant, capped at the GMax ceiling
        double yWeight = y / net;            // longitudinal component share (sums to 1 with xWeight)
        double xWeight = x / net;            // lateral component share
        return new ThrustAxes(netG, yWeight, xWeight, xDir, yDir);
    }
}