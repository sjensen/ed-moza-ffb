// Plausibility gating for the motion surface. This is the M3-MEM-RESEARCH-1 §8
// response to the ecosystem's "quiet garbage" problem: when an offset goes stale or
// a struct layout drifts, reads SUCCEED but return a wrong-but-plausible float with
// no error signal (Memory.dll even rounds to 2 decimals and returns 0 on failure).
// Gating on value plausibility converts that garbage into "no signal" (NaN) so the
// kill-switch (PRD §4b) and proto-2 conditioning see silence, not false motion.
//
// Bounds are DESIGNATED PROTO-1 placeholders (research §10) to be calibrated against
// captured in-game data in M3-MEM-PROTO-2. The gate SHAPE — (value, valid), value
// never fabricated, out-of-domain -> NaN — is what proto-1 locks in.

namespace EdMoza.Memory.Offsets;

/// <summary>
/// Per-domain magnitude bounds for the seven canonical motion channels. Values at or
/// beyond a domain limit are treated as implausible (stale/garbage) and reject to
/// "no signal". Unknown fields pass through untested so gating never fabricates data.
/// </summary>
public sealed record SanityLimits(double SpeedMax, double AccelMax, double RateMax)
{
    /// <summary>Designated default bounds (PROTO-1 placeholders, calibrate in
    /// PROTO-2): m/s for Speed, G for thrust axes, rate for orientation.</summary>
    public static SanityLimits PlaceholderDefaults() => new SanityLimits(3000.0, 30.0, 100.0);

    private double LimitFor(string field)
    {
        switch (field)
        {
            case "Speed": return SpeedMax;
            case "Surge": case "Sway": case "Heave": return AccelMax;
            case "Roll": case "Pitch": case "Yaw": return RateMax;
            default: return Double.MaxValue; // unmeasured domain: don't gate
        }
    }

    /// <summary>The absolute magnitude bound (in the channel's units) applied to
    /// <paramref name="field"/> when gating. Exposed so the R1 per-field diagnostic
    /// can report the exact bound a read was judged against; Double.MaxValue for
    /// unmeasured domains.</summary>
    public double BoundFor(string field) => LimitFor(field);

    /// <summary>Human-facing description of the bound for a field (R1 diagnostic:
    /// \"sanity ±{bound}\"), e.g. \"±30 G\" for Surge. Unmeasured domains read \"no gate\".
    /// Speed is sign-floored at 0 (a real Speed is never negative — negative reads a
    /// wrong lock, t_3ff243e9 round-2), so its description carries the ≥0 floor.</summary>
    public string DescribeBound(string field)
    {
        var b = LimitFor(field);
        if (b == Double.MaxValue) return "no-gate";
        return field switch
        {
            "Speed" => $"0..{b} m/s",
            "Surge" or "Sway" or "Heave" => $"±{b} G",
            "Roll" or "Pitch" or "Yaw" => $"±{b} rad/s",
            _ => $"±{b}",
        };
    }

    /// <summary>True when <paramref name="value"/> is a finite, in-domain magnitude
    /// for the field. NaN and out-of-domain absolute values are implausible. Speed is
    /// additionally sign-floored at &gt;= 0: a live motion struct's forward speed is never
    /// negative, so a negative read (a cell that passed the scan gate then drifted below
    /// zero) must reject to \"no signal\" instead of reporting impossible telemetry as valid
    /// (t_3ff243e9 round-2: the locked struct swept Speed +2.7 -> -7.3 gate=pass).</summary>
    public bool Plausible(string field, double value)
    {
        if (Double.IsNaN(value)) return false;
        var limit = LimitFor(field);
        if (field == "Speed") return value >= 0.0 && value <= limit;
        return value >= -limit && value <= limit;
    }
}