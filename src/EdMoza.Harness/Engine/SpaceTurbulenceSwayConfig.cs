// t_hyperspaceLissajous (2026-10-16, operator character find): the hyperspace /
// space-turbulence tunnel sway must trace an INFINITY sign (sideways-8) on the
// stick — a slow, smooth, gentle Lissajous figure-8 — NOT the rigid diagonal that
// a single in-phase 'both'-axis sine produces (both X and Y channels sharing the
// same phase make the stick travel only a straight diagonal).
//
// MOZA constraint (rig-verified 2026-10-16): ONE MOZA effect = ONE resultant force
// (a magnitude + a single DirectionX/DirectionY angle). You CANNOT trace a Lissajous
// / figure-8 with a single periodic effect because its direction angle is fixed.
// To trace the sideways-8 you MUST spawn TWO periodic effects, one per axis:
//   X channel sine at frequency f  (period Tx)      — DirX 9000  (lateral inward)
//   Y channel sine at frequency 2f (period Ty=Tx/2) — DirY 0    (longitudinal fwd)
// Y completing two cycles per X cycle traces the sideways-8 (lemniscate) when the
// two are phase-aligned the RIGHT way. If the natural motion instead reads as a
// VERTICAL 8, flip DoubledAxis to "x" (X at 2x Y) with no rebuild — the ratio and
// which-axis-doubles are tunable constants, AND persistable via ffb-save --sway so
// the operator can re-tune the deployed build with no source rebuild.
//
// Defaults are the operator's 2026-10-16 feel candidates: ~0.22 magnitude and
// ~1800ms base period (the slow/X axis) — near the right size/speed, to A/B from.

namespace EdMoza.Harness.Engine;

/// <summary>
/// The two-voice Lissajous sway configuration. Null on the runtime path or
/// Enabled=false = tunnel sway OFF (backward compatible); a non-null config with
/// Enabled=true arms the two-voice sideways-8 sway. Persistable via the
/// EffectTuning sway overlay (ffb-save --sway) so post-deploy re-tuning needs no
/// source rebuild.
/// </summary>
public sealed record SpaceTurbulenceSwayConfig(
    bool Enabled,
    double MagnitudeX,       // lateral (X) voice peak force [0,1] — ~0.22
    double MagnitudeY,       // longitudinal (Y) voice peak force [0,1] — ~0.22
    int BasePeriodMs,        // the SLOW axis period (the base / X-at-f when DoubledAxis=y) — ~1800ms
    double FrequencyRatio,   // fast : slow frequency ratio — 2.0 (Y at 2x X = sideways-8)
    string DoubledAxis,      // which axis runs at 2x — "y" (Y at 2f, sideways-8 ∞) or "x" (vertical 8)
    int PhaseUnits)          // fast-axis phase offset in SDK units (0..36000 = full cycle); 0 = natural 8
{
    public static string DoubledY = "y";
    public static string DoubledX = "x";

    /// <summary>Tunnel sway OFF: armed config with the kill-switch cleared.</summary>
    public static SpaceTurbulenceSwayConfig Off() => new(
        Enabled: false, MagnitudeX: EffectTuning.SpaceTurbulenceMagnitude,
        MagnitudeY: EffectTuning.SpaceTurbulenceMagnitude,
        BasePeriodMs: EffectTuning.SpaceTurbulencePeriodMs,
        FrequencyRatio: EffectTuning.SpaceTurbulenceRatio,
        DoubledAxis: EffectTuning.SpaceTurbulenceDoubledAxis,
        PhaseUnits: EffectTuning.SpaceTurbulencePhaseUnits);

    /// <summary>Recommended start shape (2026-10-16 operator feel candidates):
    /// ~0.22 magnitude, ~1800ms slow-axis period, Y at 2x X (sideways-8), natural
    /// phase. The operator A/Bs from here.</summary>
    public static SpaceTurbulenceSwayConfig Defaults() => new(
        Enabled: true,
        MagnitudeX: EffectTuning.SpaceTurbulenceMagnitude,
        MagnitudeY: EffectTuning.SpaceTurbulenceMagnitude,
        BasePeriodMs: EffectTuning.SpaceTurbulencePeriodMs,
        FrequencyRatio: EffectTuning.SpaceTurbulenceRatio,
        DoubledAxis: EffectTuning.SpaceTurbulenceDoubledAxis,
        PhaseUnits: EffectTuning.SpaceTurbulencePhaseUnits);

    public bool ConfiguresDoubledX => !string.IsNullOrWhiteSpace(DoubledAxis)
        && string.Equals(DoubledAxis.Trim(), DoubledX, StringComparison.OrdinalIgnoreCase);

    /// <summary>The waveform period for a voice on the given axis: the base (slow)
    /// period when that axis is NOT the doubled one, else BasePeriodMs / ratio
    /// (the 2x-fast axis completes two cycles per slow cycle).</summary>
    public int PeriodFor(string axis)
    {
        bool isX = string.Equals(axis, "x", StringComparison.OrdinalIgnoreCase);
        bool doubled = isX ? ConfiguresDoubledX : !ConfiguresDoubledX;
        if (!doubled) return Math.Max(1, BasePeriodMs);
        double fast = Math.Max(1, BasePeriodMs / Math.Max(1.0, FrequencyRatio));
        return (int)Math.Round(fast);
    }

    public double MagnitudeFor(string axis)
        => string.Equals(axis, "x", StringComparison.OrdinalIgnoreCase) ? MagnitudeX : MagnitudeY;

    /// <summary>Phase offset applied to the FAST (doubled) axis so its second pass
    /// lands between the slow axis's cycles; the slow axis carries phase 0.</summary>
    public int PhaseFor(string axis)
    {
        bool isX = string.Equals(axis, "x", StringComparison.OrdinalIgnoreCase);
        bool doubled = isX ? ConfiguresDoubledX : !ConfiguresDoubledX;
        return doubled ? PhaseUnits : 0;
    }
}