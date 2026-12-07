// t_37863d97: the ATMOSPHERE / GLIDE AIR-RESISTANCE HAPTIC — a continuous FFB
// channel, separate from the core surge/sway/heave mapping so neither blocks the
// other. Design (DCS-FFB-MAPPING §2.4.1 dynamic-stiffness-by-speed): on a planet /
// gliding in atmosphere, stiffness reads as AIR RESISTANCE (speed-driven); in void
// space it reads as INERTIAL MASS (a constant baseline that does not grow with
// speed). Magnitude input = memory Speed (m/s); the gate = journal planet-state.
//
// The envelope is deliberately a perceptible DRAG cue, not a hard aerodynamic
// emulation (operator): a monotonic ramp towards a cap as speed builds (atmo), and
// a constant low baseline in void space (mass). Values are DESIGNATED PROTO-2
// placeholders to calibrate against a captured in-game session; the SHAPE is what
// this wire locks in.

namespace EdMoza.Harness.Engine;

/// <summary>
/// Journal-derived planet-state: OnPlanet = in atmosphere / gliding near a body
/// (air resistance); InSpace = void space (inertial mass); Unknown = no journal
/// evidence (treated conservatively as void-space — never invents air resistance).
/// </summary>
public enum AtmosphereState
{
    Unknown,
    OnPlanet,
    InSpace,
}

/// <summary>
/// The isolated conditioning surface for the atmosphere channel: the envelope
/// parameters for air resistance (on-planet) and the inertial-mass baseline
/// (void space), the stick axis, the low-pass and the attack/decay envelopes.
/// Also carries its own enable kill-switch; the parent MemoryRuntimeConfig's
/// Atmosphere field is null when the channel is off entirely.
/// </summary>
public sealed record AtmosphereForceConfig(
    bool Enabled,            // channel kill-switch (belt & braces alongside the null gate)
    string Axis,             // "x" | "y" | "both" — stick axis the force lands on
    double AtmoMaxForce,     // cap [0,1] for the speed-driven air-resistance magnitude
    double AtmoReferenceSpeed, // speed (m/s) at which air-resistance reaches the cap
    double AtmoExponent,     // curve shape: 1 = linear ramp; >1 delays drag build-up
    double SpaceMass,        // constant [0,1] inertial-mass baseline in void space
    double DampingAlpha,     // low-pass in (0,1]; 1 = no low-pass (snappy)
    int AttackMs,            // ramp-in to the envelope target on engage
    int DecayMs)             // ramp-out on release / regime change
{
    /// <summary>The logical effect id the atmosphere path owns on the engine.</summary>
    public string EffectId => "__atmo_drag";

    /// <summary>Channel OFF: armed config with the kill-switch cleared.</summary>
    public static AtmosphereForceConfig Off() => new(
        false, Axis: "both", AtmoMaxForce: 0.0, AtmoReferenceSpeed: 240.0,
        AtmoExponent: 1.0, SpaceMass: 0.0, DampingAlpha: 0.6, AttackMs: 150, DecayMs: 400);

    /// <summary>
    /// Recommended shape (PROTO-2-calibrate). Atmo cap 0.40 reached near the ship
    /// normal-space cruise class (~240 m/s); a constant 0.18 inertial-mass baseline
    /// in void space reads as mass, well below the at-speed drag so the distinction
    /// is perceptible. Attack slower than decay keeps the drag onset from snapping.
    /// </summary>
    public static AtmosphereForceConfig Defaults() => new(
        Enabled: true, Axis: "both", AtmoMaxForce: 0.40,
        AtmoReferenceSpeed: 240.0, AtmoExponent: 1.0, SpaceMass: 0.18,
        DampingAlpha: 0.60, AttackMs: 150, DecayMs: 400);
}

/// <summary>
/// The speed -> stiffness envelope (pure). Atmo maps speed monotonically to a
/// bounded force (air resistance builds with speed, capped at AtmoMaxForce);
/// void space (and the conservative Unknown) return the constant SpaceMass
/// baseline — inertial mass does not grow with speed. Always within [0,1],
/// never negative, never NaN (a non-finite/negative speed reads as 0).
/// </summary>
public static class AtmosphereEnvelope
{
    public static double Target(AtmosphereState state, double speed, AtmosphereForceConfig cfg)
    {
        if (cfg is null || !cfg.Enabled) return 0.0;
        if (!Double.IsFinite(speed) || speed < 0.0) speed = 0.0;
        if (state == AtmosphereState.OnPlanet)
        {
            double ratio = speed / Math.Max(1.0, cfg.AtmoReferenceSpeed);
            double scaled = cfg.AtmoMaxForce * Math.Pow(ratio, Math.Max(0.0, cfg.AtmoExponent));
            return Math.Min(cfg.AtmoMaxForce, Math.Max(0.0, scaled));
        }
        // InSpace / Unknown: no air-resistance evidence -> constant inertial-magnitude.
        return Math.Clamp(cfg.SpaceMass, 0.0, 1.0);
    }
}