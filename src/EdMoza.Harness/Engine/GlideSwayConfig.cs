// t_a5017a23: the GLIDE SWAY config surface — the knob the operator tunes so the
// subtle directional sway during the glide descent feels "larger" than the
// orbital-cruise vibration, while still never a hard bump.
//
// The sway is a LOW-frequency, signed, directional oscillation on the stick
// (hyperspace-turbulence character) generated while GlideState == Gliding. It is
// rendered as a signed `constant` effect on its own FFB block (the Surge/vector
// pattern extended), with an attack envelope that EASES IN on glide entry
// (no hard bump) and a decay that eases out on exit.

namespace EdMoza.Harness.Engine;

/// <summary>
/// One glide-sway voice: the peak signed sway force ([0,1]), the low oscillation
/// frequency, the stick axis it lands on, and the attack/decay envelope. Null on
/// the runtime config = channel OFF; a non-null config (its Enabled flag also
/// gates) arms the glide sway.
/// </summary>
public sealed record GlideSwayConfig(
    bool Enabled,          // per-channel kill-switch (belt & braces)
    double Amplitude,      // peak signed sway force [0,1] — "larger than orbital-cruise" ~0.30
    double FrequencyHz,    // low-frequency sway oscillation rate (e.g. 0.5 Hz ≈ 2 s/cycle)
    string Axis,           // "x" | "y" | "both" — stick axis the sway lands on
    double AttackMs,       // ramp-in to full sway on glide entry (no hard bump)
    double DecayMs)        // ramp-out to silence on glide exit
{
    /// <summary>The logical effect id this voice owns on the engine (distinct block).</summary>
    public string EffectName => "__glide_sway";

    /// <summary>Channel OFF: armed config with the kill-switch cleared.</summary>
    public static GlideSwayConfig Off() => new(
        Enabled: false, Amplitude: 0.30, FrequencyHz: 0.5, Axis: "y",
        AttackMs: 400, DecayMs: 800);

    /// <summary>
    /// Recommended starting shape (PROTO-2-calibrate on the rig): a subtle-but-evident
    /// 0.30 peak sway at ~0.5 Hz on the pitch (Y) axis — the same directional axis as the
    /// Surge G-pull — easing in over 400 ms (no hard bump) and out over 800 ms.
    /// </summary>
    public static GlideSwayConfig Defaults() => new(
        Enabled: true, Amplitude: 0.30, FrequencyHz: 0.5, Axis: "y",
        AttackMs: 400, DecayMs: 800);
}