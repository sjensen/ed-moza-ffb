// Domain models for the ED-MOZA FFB diagnostics harness.

namespace EdMoza.Harness.Models;

/// <summary>
/// Frequency↔period conversion for periodic effects (t_84d726f1 / ffb-fire).
/// Lives in Harness so both the engine's recipe builder (HarnessEffectBuilder)
/// and the SDK wire layer (SignalToCommand) share ONE conversion. period = 1000/f.
/// A non-positive frequency = "no override" → the legacy default period.
/// </summary>
public static class WaveformPeriod
{
    /// <summary>Default periodic period for continuous/one-shot periodic effects, ms.</summary>
    public const int DefaultPeriodMs = 200;

    public static long FrequencyToPeriodMs(double frequencyHz)
    {
        if (!(frequencyHz > 0.0)) return DefaultPeriodMs;
        double period = 1000.0 / frequencyHz;
        if (period < 1.0) return 1;
        if (period > 60000.0) return 60000;
        return (long)Math.Round(period);
    }
}

/// <summary>ONE phase of a multi-phase FFB timeline (t_scoopseq). A sequence of
/// phases is what the operator tuned for the cargo-scoop deploy/retract (a
/// mechanical 2–3 step gesture, NOT a single effect). Each phase is played for
/// its own <see cref="DurationMs"/> then superseded by the next, all on one
/// engine block — no per-phase reopen.</summary>
/// <param name="EffectType">One of the 11 SDK types (square/triangle/…).</param>
/// <param name="Magnitude">Normalized magnitude [0,1].</param>
/// <param name="DurationMs">How long THIS phase holds before the next supersedes it.</param>
/// <param name="PeriodMs">Waveform period for periodic phases (triangle ~6.7Hz ⇒ 150ms).</param>
/// <param name="Axis">"y" for the pivot; the scoop is single-Y.</param>
/// <param name="DirectionX">Lateral direction corner (0 for the single-Y scoop).</param>
/// <param name="DirectionY">Longitudinal corner: 0=FORWARD (deploy), 18000=BACKWARD (retract).</param>
public sealed record ScoopPhase(
    string EffectType,
    double Magnitude,
    int DurationMs,
    int PeriodMs,
    string Axis,
    int DirectionX = 0,
    int DirectionY = 0,
    /// <summary>Waveform PHASE for a periodic send, in SDK units (0..36000 = the full
    /// cycle). Only the double-frequency axis of the two-voice Lissajous carries a
    /// nonzero phase (its second pass lands between the slow axis's cycles); every other
    /// phase carries 0, so existing constructions are unchanged.</summary>
    int Phase = 0);

/// <summary>A fully-specified FFB effect the bridge would send to the stick.</summary>
/// <param name="Name">Logical effect id (the config override key, SDD §8).</param>
/// <param name="EffectType">One of the 11 SDK effect types (constant, ramp, square, sine, …).</param>
/// <param name="Magnitude">Normalized magnitude in [0,1] (FR-39, SDD §4.8).</param>
/// <param name="DurationMs">Effect duration in ms, or 0 for a continuous/loop effect.</param>
/// <param name="Axis">"x", "y" or "both" (SDD §5 preamble).</param>
/// <param name="Continuous">True if this is a loop effect needing an explicit OFF/release.</param>
/// <param name="PeriodMs">Waveform period for periodic effects (sine/square/triangle/…),
/// default 200ms (5Hz). A recipe may raise the frequency (shorter period) for a
/// vibration/buzz feel (t_fsdbuzz).</param>
public sealed record EffectSpec(
    string Name,
    string EffectType,
    double Magnitude,
    int DurationMs,
    string Axis,
    bool Continuous = false,
    int PeriodMs = 200,
    /// <summary>Per-axis direction corner X (lateral 9000/27000) for constant/ramp
    /// sends; 0 when the effect carries no lateral direction (engine defaults a
    /// pure-X/'both' effect to a valid lateral angle via EffectiveXDirection).</summary>
    int DirectionX = 0,
    /// <summary>Per-axis direction corner Y (longitudinal 0/18000) for constant/ramp
    /// sends; 0 when the effect carries no longitudinal direction (forward default).</summary>
    int DirectionY = 0,
    /// <summary>OPTIONAL multi-phase timeline (t_scoopseq). When non-null and non-empty,
    /// this spec is NOT a single one-shot — it is an ordered series of phases the engine
    /// plays back-to-back on ONE block (each phase supersedes the previous after its
    /// duration). Only the cargo-scoop deploy/retract voices use this; every other spec
    /// leaves it null.</summary>
    System.Collections.Generic.IReadOnlyList<ScoopPhase>? Phases = null,
    /// <summary>Waveform PHASE for a periodic send, in SDK phase units (0 otherwise —
    /// 0..36000 = the full cycle, matching the DirectionX/DirectionY angular scale).
    /// The Lissajous sway voice uses this to offset the fast axis from the slow axis so
    /// the resulting figure is the sideways-8 (t_hyperspaceLissajous).</summary>
    int Phase = 0,
    /// <summary>OPTIONAL start delay (t_fsdkickdelay, v3.6): when &gt; 0 the one-shot's
    /// register/send/start emit is DEFERRED to <c>StartDelayMs</c> after the event is
    /// observed (the base block is allocated at LANDFALL — the time the force actually
    /// hits the stick — NOT at schedule time). Default 0 = fire immediately, so every
    /// other voice is byte-for-byte unchanged. Only the hyperspace-ENTRY jolt and the
    /// FSDJump end-kick ('FSD bump') carry a delay today (operator 2026-10-17: the jumps
    /// happened too early, wait 3s then fire).</summary>
    int StartDelayMs = 0)
{
    /// <summary>The SDK numeric effect type code (Appendix B).</summary>
    public int TypeCode => EffectType switch
    {
        "constant" => 1,
        "ramp" => 2,
        "square" => 3,
        "sine" => 4,
        "triangle" => 5,
        "sawtooth_up" => 6,
        "sawtooth_down" => 7,
        "spring" => 8,
        "damper" => 9,
        "inertia" => 10,
        "friction" => 11,
        _ => 0,
    };

    /// <summary>The SDK parameter command id for this effect type (Table §4.5).</summary>
    public int SendCommandId => EffectType switch
    {
        "constant" => 604,
        "ramp" => 605,
        "sine" or "square" or "triangle" or "sawtooth_up" or "sawtooth_down" => 606,
        "damper" or "spring" or "inertia" or "friction" => 607,
        _ => 604,
    };
}

/// <summary>One SDK effect command the bridge would send to the stick.</summary>
/// <param name="EmittedAtSec">Monotonic time (s) the engine produced the command.</param>
/// <param name="Operation">register | send | start | stop | free | release.</param>
/// <param name="EffectName">Logical id (e.g. "FSDJump", "Overheating").</param>
/// <param name="EffectType">constant | ramp | sine | square | damper | ….</param>
/// <param name="Magnitude">Normalized 0..1.</param>
/// <param name="DurationMs">0 = continuous.</param>
/// <param name="Axis">x | y | both.</param>
/// <param name="EffectBlock">1..80 slot on the base.</param>
/// <param name="CommandId">SDK command id (603–610 family).</param>
/// <param name="SourceKind">"journal" | "status" | "motion".</param>
/// <param name="SourceName">Cause: event name or "&lt;Flag&gt;:ON|OFF".</param>
/// <param name="LatencyMs">ms between cause observation and this signal.</param>
/// <param name="DirectionX">Per-axis direction corner X (lateral 9000/27000) for
/// constant/ramp sends (t_360thrust); 0 when the effect carries no direction.</param>
/// <param name="DirectionY">Per-axis direction corner Y (longitudinal 0/18000) for
/// constant/ramp sends (t_360thrust); 0 when the effect carries no direction.</param>
/// <param name="PeriodMs">Waveform period for periodic sends (t_fsdbuzz); the default
/// 200ms (5Hz) unless the recipe raises the frequency.</param>
/// <param name="Phase">Waveform PHASE in SDK units (0..36000 = full cycle) for a
/// periodic send; the Lissajous sway's fast-axis offset (t_hyperspaceLissajous).</param>
public sealed record Signal(
    double EmittedAtSec,
    string Operation,
    string EffectName,
    string EffectType,
    double Magnitude,
    int DurationMs,
    string Axis,
    int EffectBlock,
    int CommandId,
    string SourceKind,
    string SourceName,
    double LatencyMs,
    int DirectionX = 0,
    int DirectionY = 0,
    int PeriodMs = 200,
    int Phase = 0);