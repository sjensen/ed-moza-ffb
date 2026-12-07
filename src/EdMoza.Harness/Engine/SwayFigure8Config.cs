// t_360thrust (2026-10-16, operator character note): the SWAY TEXTURE.
// Distinct from the static directional THRUST push, the sway should FEEL like an
// INFINITY SIGN (sideways-8 / a slow smooth Lissajous figure-8 on the LATERAL axis):
// slow and smooth, NOT too strong. This is layered ON the axial X thrust push so
// the direction still reads, but the force gently swells/fades as though the ship
// is tracing a lazy sideways-8. It lives ONLY on the lateral (X) channel — NEVER on
// the surge/thrust Y axis (the 2026-10-16 oscillation regression came from a
// texture stacked on the surge axis).

namespace EdMoza.Harness.Engine;

/// <summary>
/// One sway figure-8 texture voice: the peak additional lateral amplitude, the slow
/// oscillation frequency, and the attack/decay envelope. Null on the runtime config =
/// channel OFF (backward compatible); a non-null config (its Enabled flag also gates)
/// arms the gentle lateral figure-8. Kept off the Y (surge) axis by design.
/// </summary>
public sealed record SwayFigure8Config(
    bool Enabled,          // per-channel kill-switch (belt & braces)
    double Amplitude,      // peak extra lateral force [0,1] burst on top of the axial sway push — LOW (e.g. 0.10)
    double FrequencyHz,    // slow figure-8 rate (e.g. 0.10 Hz ≈ 10 s/cycle, lazy)
    double AttackMs,       // ramp-in to the figure-8 texture (no hard bump)
    double DecayMs)        // ramp-out to silence on a hold
{
    /// <summary>Channel OFF: armed config with the kill-switch cleared.</summary>
    public static SwayFigure8Config Off() => new(
        Enabled: false, Amplitude: 0.10, FrequencyHz: 0.10, AttackMs: 800, DecayMs: 1200);

    /// <summary>
    /// Recommended starting shape (2026-10-16 operator note): a subtle, slow figure-8
    /// on the lateral channel. Amplitude LOW (0.10 — a gentle wave, not a hard buzz),
    /// slow (0.10 Hz ≈ 10s/cycle) so it reads as a lazy sideways-8, easing in over
    /// ~0.8s and out over ~1.2s. Layered on the axial sway push.
    /// </summary>
    public static SwayFigure8Config Defaults() => new(
        Enabled: true, Amplitude: 0.10, FrequencyHz: 0.10, AttackMs: 800, DecayMs: 1200);
}