// M3-MEM-WIRE: the SEPARATE, isolated force-config surface for the memory-motion
// path (PRD §4b #2). Distinct from the journal/event effects: it carries its own
// mapping channel, own axis, own envelopes, own scaling and its own kill-switch.
// The kill-switch lives on the parent MemoryRuntimeConfig (the read/telemetry
// surface), so the pair is controlled as separately as possible from the discrete
// event effects while both remain reachable from the one UI toggle.
//
// The numbers are DESIGNATED PROTO-2 placeholders (see SanityLimits): the SHAPE of
// the surface is what this wire locks in, so a captured in-game session can
// calibrate threshold / scale / envelope without touching engine code.

namespace EdMoza.Harness.Engine;

/// <summary>
/// The isolated conditioning surface for memory-driven haptic force (PRD §4b):
/// which channel drives magnitude, which stick axis it lands on, the engage
/// threshold, magnitude scaling, output cap, low-pass and attack/decay envelopes.
/// </summary>
public sealed record MemoryForceConfig(
    bool Enabled,          // redundant kill-switch (belt & braces on the force surface)
    string Channel,        // canonical memory channel: Speed|Surge|Sway|Heave|Roll|Pitch|Yaw
    string Axis,           // "x" | "y" | "both" — stick axis the force is sent to
    double Threshold,      // engage only above this sustained magnitude (handles zero-chatter)
    double MagnitudeScale, // maps channel units -> [0,1): force = |channel| * scale
    double MaxForce,       // cap on the [0,1] output magnitude
    double DampingAlpha,   // low-pass coefficient in (0,1]; 1 = no low-pass (snappy)
    int AttackMs,          // ramp-in time to full force on engage
    int DecayMs)           // ramp-out time to silence on release
{
    /// <summary>The logical effect id the memory-motion path owns on the engine.</summary>
    public string EffectId => "__mem_motion";

    /// <summary>Designated defaults (PROTO-2-calibrate). Surge in G, threshold
    /// 0.15 G so idle flight stays silent, 0.3 scale so 1 G reads ~0.3 stick.</summary>
    public static MemoryForceConfig Defaults() => new(
        Enabled: true, Channel: "Surge", Axis: "both", Threshold: 0.15,
        MagnitudeScale: 0.35, MaxForce: 0.65, DampingAlpha: 0.60,
        AttackMs: 120, DecayMs: 350);

    /// <summary>An off force-surface: used when the telemetry kill-switch is off.</summary>
    public static MemoryForceConfig Off() => new(false, "Surge", "both", 0.0, 0.0, 0.0, 1.0, 0, 0);
}