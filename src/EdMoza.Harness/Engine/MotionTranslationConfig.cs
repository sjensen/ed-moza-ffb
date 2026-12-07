// M3-MEM-WIRE + t_c58e1c60: the MOZA FFB TRANSLATION LAYER config surface — the
// real per-axis mapping from the DCS-FFB-MAPPING recipe (docs/DCS-FFB-MAPPING.md
// §2.4, §5.2) superseding the single-channel Surge->damper PROTO placeholder.
//
// 360 SURGE+SWAY THRUST (2026-10-16, ffb-couple verified): the earlier three-voice
// recipe (Surge->constant G-pull, Sway->sine texture, Heave->sine texture) is
// REPLACED by ONE unified THRUST voice that drives TWO INDEPENDENT AXIS FORCES:
// a Y-axis constant scaled to surge and an X-axis constant scaled to sway. The
// AB6 composites them into the correct diagonal -> a CONTINUOUS 360 (no corner
// snap, no 8-point routing). The heave sine is REMOVED (no Z axis; stacking a
// sine on the surge axis caused the 2026-10-16 oscillation regression). Single
// source (one logical thrust voice) on the shared axes = no double-fire during
// engine takeover.
//
//   Thrust (surge + sway) -> TWO single-axis CONSTANT(604), one per stick axis:
//     Y magnitude = |surge| scaled (MagnitudeScale 0.7, MaxForce 0.85 ceiling),
//       direction = fwd(0)/back(18000) by surge sign.
//     X magnitude = |sway| scaled (same calibration),
//       direction = left(9000)/right(27000) by sway sign.
//   Speed -> SPRING is owned by the separate atmosphere channel (unchanged).
//
// All magnitudes are already bounded [0,1] haptic CONDITIONING outputs (the
// north-star rule: we send haptic feedback to a stick, not motion-rig data), so
// the engine's own [0,1] clamp + 2% hysteresis apply downstream. The numbers
// below are DESIGNATED PROTO-2 placeholders calibratable from a captured
// in-game session without touching engine code; the SHAPE is what this wire
// locks in.

namespace EdMoza.Harness.Engine;

/// <summary>
/// One recipe voice: which channel(s) drive magnitude, which MOZA SDK effect
/// type renders it, which stick axis it lands on, the engage gate (rest-chatter
/// rejection), the bounded magnitude scale/cap, the curve exponent, the optional
/// high-pass for texture channels, the low-pass and the envelope.
/// </summary>
public sealed record TranslationVoiceConfig(
    bool Enabled,          // per-voice kill-switch (belt & braces)
    string Channel,        // canonical memory channel: Surge | Sway | Heave | Thrust
    string EffectType,     // MOZA SDK type: "constant" (G-pull) | "sine" (texture)
    string Axis,           // "x" | "y" | "both" — stick axis the force lands on
    double Threshold,      // engage only above this sustained magnitude (zero-chatter)
    double MagnitudeScale, // maps channel units -> [0,1): force = |channel| * scale
    double MaxForce,       // cap on the [0,1] output magnitude (Surge ceiling <= 0.40)
    double Exponent,       // G-curve curvature: 1.0 linear, 2.2 default (flatten onset)
    double HighPassAlpha,  // (0,1] high-pass for texture channels; 1 = ~no smoothing, rejects DC drift
    double DampingAlpha,   // low-pass in (0,1]; 1 = no low-pass (snappy)
    int AttackMs,          // ramp-in time to full force on engage
    int DecayMs)           // ramp-out time to silence on release
{
    /// <summary>The logical effect id this voice owns on the engine (distinct per channel).</summary>
    public string EffectName => "__mem_" + Channel.ToLowerInvariant();
}

/// <summary>
/// The full MOZA FFB translation layer: a master gain over a set of recipe voices.
/// The 2026-10-16 unified recipe is a SINGLE Thrust voice that expands to TWO
/// axis forces (Y=surge, X=sway) on separate blocks; legacy Surge/Sway/Heave
/// three-voice rows are retained on the record only for backward-compatible
/// programmatic construction (tests / custom overrides) — the shipped Defaults()
/// is Thrust.
/// </summary>
public sealed record MotionTranslationConfig(
    bool Enabled,          // layer kill-switch
    double MasterGain,     // master output gain applied to every voice (MOZA Overall analog)
    IReadOnlyList<TranslationVoiceConfig> Voices,
    // t_thrustperaxis (2026-10-16, operator): INDEPENDENT per-axis throttle kill-switches
    // + the thrust curve as user-facing knobs on the 360 thrust voice.
    // EnableThrustX = lateral/sway (X axis), EnableThrustY = pitch/surge (Y axis).
    // A disabled axis is held SILENT on the wire; the other axis and layer keep working.
    // GMax (default 4.0 G) is the resultant-force ceiling in G that resolves to FULL
    // stick force — the root-curve conditioning (StepThrust) maps G via
    // force = MaxForce * (min(1, G/GMax))^alpha; a disabled-axis or sub-threshold value
    // stays silent. MaxForce ceiling 0.85 and the 0.6 sway soft-scale are unchanged.
    bool EnableThrustX = true,
    bool EnableThrustY = true,
    // t_boostcurve (2026-10-16, operator): the acceleration curve CEILING is
    // configurable — value in G above which the stick reads as FULL force
    // (boost reads ~4 G). Root-curve delta: 1 G full-thrust ~0.425, 4 G boost ~0.85.
    double GMax = 4.0,
    // t_peraxisgain (2026-10-16, operator, Option B): PER-AXIS lightening gains on the
    // split components of the net-G master force. Surge (Y) default 1.0 (full); Sway (X)
    // default 0.6 (softer — operator: "sway is still too strong"). The operator's chosen
    // control surface: lighten either axis from the Thrust Vectors UI (surge gain / sway gain).
    double SurgeGain = 1.0,
    double SwayGain = 0.6,
    // v3.4 (2026-10-17) / v3.4.2 (2026-10-17, operator): SRV-SPECIFIC surge dampening — a
    // scale applied to the surge->Y gain ONLY when the motion sample is VehicleMode.Srv.
    // Raw SRV surge hits 11+ on hard maneuvers and slammed the 0.85 Y/surge ceiling; this
    // downsizes the Y/surge pull in the SRV without touching X/sway (which stays at SwayGain)
    // and without touching Ship/supercruise. v3.4 shipped 1.0 (current feel / NO change);
    // v3.4.2 makes the COMPILED default 0.6 so an SRV dampens Y out of the box (still fully
    // tuneable from the GUI "SRV Surge Scale" knob; a fresh/absent config resolves 0.6).
    double SrvSurgeScale = 0.6,
    // v3.4.1 (2026-10-17) / v3.4.2 (2026-10-17, operator): SRV-SPECIFIC sway/X dampening — the
    // lateral counterpart to SrvSurgeScale. A scale applied to the sway->X gain ONLY when the
    // motion sample is VehicleMode.Srv. Down-sizes the X/sway pull in the SRV (raw SRV
    // lateral bumps can overwhelm) WITHOUT touching Y/surge and WITHOUT touching
    // Ship/supercruise. v3.4.1 shipped 1.0 (current feel / NO change); v3.4.2 makes the
    // COMPILED default 0.6 so an SRV dampens X out of the box (still fully tuneable from the
    // GUI "SRV Sway Scale (X)" knob; a fresh/absent config resolves 0.6). The two SRV scales
    // are fully independent: SrvSurgeScale gates surge->Y, SrvSwayScale gates sway->X.
    double SrvSwayScale = 0.6,
    // v3.6 (2026-10-17, operator): the FSD/supercruise thrust-vector GAIN — a scale on
    // the surge->Y pull ONLY in the in-system Supercruise FlightRegime ('I also want the
    // thrust vector GAIN for FSD exposed in the UI. I believe we reduced it.'). This is
    // the GUI knob counterpart to EffectTuning.SupercruiseThrustScale (0.6); Shown == Run
    // == Tuned: the GUI "FSD Thrust Scale" writes here and the engine reads it, so a fresh
    // config (no field) resolves the same 0.6 as a cold start. Hyperspace FSDJump and
    // NormalSpace stay FULL; SRV scales / SurgeGain / SwayGain are untouched.
    double FsdThrustScale = 0.6)
{
    /// <summary>Layer OFF: armed config with the kill-switch cleared.</summary>
    public static MotionTranslationConfig Off() => new(
        false,
        MasterGain: 1.0,
        new[] { ThrustVoice(true) });

    /// <summary>
    /// Recommended shape (2026-10-16): the SINGLE 360 thrust voice -> two independent
    /// axis forces. Y magnitude = |surge|, X magnitude = |sway|, each scaled with the
    /// surge calibration (MagnitudeScale 0.7 / MaxForce 0.85, high-accel punch with
    /// 15% headroom below full device force); direction from each axis's sign. The
    /// heave Z axis is intentionally absent (it caused the 2026-10-16 oscillation
    /// regression). 0.15 G per-axis gate keeps idle flight silent.
    /// </summary>
    public static MotionTranslationConfig Defaults() => new(
        Enabled: true,
        MasterGain: 1.0,
        new[] { ThrustVoice() });

    /// <summary>
    /// t_thrustperaxis (2026-10-16, operator): build the 360 thrust voice with an
    /// explicit CURVE (alpha) and independent per-axis enable switches — the values the
    /// GUI's "Thrust Vectors" section edits. <paramref name="exponent"/> is the root-curve
    /// alpha StepThrust applies: force = MaxForce * (min(1, G/GMax))^alpha. alpha &lt; 1 =
    /// sub-linear (full 1 G thrust feels lighter, boost's extra G relatively harder);
    /// 1.0 = linear; &gt;1 = punchy only near GMax. <paramref name="gMax"/> is the G ceiling
    /// that reads as FULL force (default 4 G; boost ~4 G). Disabled axes are held silent
    /// on the wire by StepThrust while the other axis + layer keep working.
    /// </summary>
    public static MotionTranslationConfig Thrust(double exponent = 0.5, bool enableX = true, bool enableY = true,
        double gMax = 4.0, double surgeGain = 1.0, double swayGain = 0.6, double srvSurgeScale = 0.6,
        double srvSwayScale = 0.6, double fsdThrustScale = 0.6)
        => new(true, MasterGain: 1.0, new[] { ThrustVoice(exponent: exponent) },
            EnableThrustX: enableX, EnableThrustY: enableY, GMax: gMax,
            SurgeGain: surgeGain, SwayGain: swayGain, SrvSurgeScale: srvSurgeScale,
            SrvSwayScale: srvSwayScale, FsdThrustScale: fsdThrustScale);

    /// <summary>
    /// The single thrust voice: alpha 0.5 root curve (default) so a full 1 G Mil reads
    /// ~0.425 while a 4 G boost reads ~0.85 — clearly hotter, ratio ~2x not 4x.
    /// MagnitudeScale is retained on the record as the generic-channel scale (unused by
    /// the thrust root-curve path); MaxForce 0.85 remains the hard ceiling.
    /// </summary>
    private static TranslationVoiceConfig ThrustVoice(bool enabled = true, double exponent = 0.5) => new(
        Enabled: enabled, Channel: "Thrust", EffectType: "constant", Axis: "both",
        Threshold: 0.15, MagnitudeScale: 0.7, MaxForce: 0.85, Exponent: exponent,
        HighPassAlpha: 1.0, DampingAlpha: 0.60, AttackMs: 120, DecayMs: 350);
}