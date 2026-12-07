// Translates a harness `Signal` (the stream the M1 engine emits) into the
// exact 603–610 SDK command the base accepts. This is the write path's core:
// it is pure (no native I/O), so it is fully testable headless and produces a
// deterministic byte-level stream for the zero-HW replay mode.
//
// Signal.Operation → command family (SDD §4.5):
//   register → 603 FfbNewEffect(type=TypeCode, index)
//   send     → 604/605/606/607/608 by EffectType (constant/ramp/periodic/condition/envelope)
//   start    → 609 FfbEffectOperation(index, Start=1)
//   stop     → 609 FfbEffectOperation(index, Stop=0)
//   free     → 609 FfbEffectOperation(index, Free=2)
//   release  → 609 FfbEffectOperation(index, Stop=0)   (continuous OFF handler)
//   control  → 610 FfbControl(code)

using System;
using System.Collections.Generic;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Mapping;
using EdMoza.Sdk.Models;

namespace EdMoza.Sdk.Write;

public sealed class SignalToCommand
{
    /// <summary>Default periodic period for continuous/one-shot periodic effects, ms.</summary>
    public static readonly int DefaultPeriodMs = WaveformPeriod.DefaultPeriodMs;

    /// <summary>
    /// Convert a frequency (Hz) into the SDK waveform period (ms) sent on a 606
    /// periodic command. t_84d726f1 + ffb-fire: the CLI/GUI expose a FREQUENCY knob
    /// so the operator can separate a tight buzz (FSD charge ~30-60 Hz) from a broad
    /// low-frequency sway (~0.5-2 Hz); period = 1000/f. A non-positive frequency
    /// means "no override" → the legacy default period, so an effect without a
    /// frequency behaves exactly as before. Clamped to a sane wire range (1ms..60s)
    /// — no div-by-zero, no absurd slope. Single conversion lives in
    /// <see cref="WaveformPeriod"/> (shared by the engine + wire).</summary>
    public static long FrequencyToPeriodMs(double frequencyHz)
        => WaveformPeriod.FrequencyToPeriodMs(frequencyHz);

    /// <summary>Translate one signal into one SDK command. Never null.</summary>
    public FfbCommand Translate(Signal signal)
    {
        var op = signal.Operation;
        return op switch
        {
            "register" => NewEffect(signal),
            "send"     => Send(signal),
            "start"    => OperationCmd(signal, FfbOperation.Start),
            "stop"     => OperationCmd(signal, FfbOperation.Stop),
            "free"     => OperationCmd(signal, FfbOperation.Free),
            "release"  => OperationCmd(signal, FfbOperation.Stop),   // continuous OFF → stop
            "control"  => new FfbCommand(FfbCommandIds.Control,
                                 new FfbControl(signal.DurationMs).ToArguments()),
            _ => OperationCmd(signal, FfbOperation.Stop),            // unknown → stop (safe)
        };
    }

    // ------------------------------------------------------------- fabrics

    private FfbCommand NewEffect(Signal s)
    {
        int type = TypeCodeOf(s.EffectType);
        var payload = new FfbNewEffect(type, s.EffectBlock).ToArguments();
        return new FfbCommand(FfbCommandIds.NewEffect, payload);
    }

    /// <summary>Build the parameter-send command for the signal's effect type.</summary>
    private FfbCommand Send(Signal s)
    {
        int block = s.EffectBlock;
        // Signed magnitude: sign carries DIRECTION (t_1d7927b1 — +32767 forward,
        // -32767 backward on the enabled axis). The engine emits a signed signal
        // magnitude for vector-matched force; preserve the sign on the wire instead
        // of clamping to positive-only, else reverse force is lost.
        int m = SdkScale.SignedMagnitude(s.Magnitude);
        int bits = AxisBits.Parse(s.Axis).Packed;

        // Every command is built in the SDK's exact field order.
        var args = s.EffectType switch
        {
            // t_360thrust: constant/ramp carry the per-axis direction corners
            // (DirectionX lateral 9000/27000, DirectionY longitudinal 0/18000) so the
            // two independent axis forces reach the base; it composites them into the
            // continuous 360 diagonal.
            "constant" => new FfbConstant(block, m, s.DurationMs, bits, s.DirectionX, s.DirectionY).ToArguments(),
            "ramp"     => new FfbRamp(block, 0, m, s.DurationMs, bits, s.DirectionX, s.DirectionY).ToArguments(),
            "damper" or "spring" or "inertia" or "friction" =>
                ConditionCmd(s, block, bits).ToArguments(),
            "envelope" => new FfbEnvelope(block, m, m, 0, 0).ToArguments(),
            _          => PeriodicCmd(s, block, m, bits).ToArguments(),  // square/sine/triangle/saw
        };
        int id = ParamCommandIdFor(s.EffectType);
        return new FfbCommand(id, args);
    }

    /// <summary>Condition-type parameters (damper/spring/inertia/friction) → 607.</summary>
    private FfbCondition ConditionCmd(Signal s, int block, int bits)
    {
        int c = SdkScale.Magnitude(s.Magnitude);
        // coefficient/saturation share the scaled magnitude; center + deadband neutral.
        return new FfbCondition(block, 0, 0, c, c, c, c, 0,
            s.DurationMs, bits, 0, 0);
    }

    /// <summary>Periodic-type parameters (square/sine/triangle/sawtooth) → 606.
    /// t_fsdbuzz: the waveform PERIOD is the signal's PeriodMs (default 200ms · 5Hz; the
    /// FSD-charge voice raises the frequency to a 40ms buzz). DirectionX/DirectionY ride
    /// the wire so an axis-x periodic (e.g. Hardpoints sine) actually engages the X motor
    /// (the AB6 needs a valid lateral angle — see EffectiveXDirection in the engine).
    /// t_hyperspaceLissajous: the PHASE (Signal.Phase, SDK units 0..36000) rides too, so
    /// the sway's fast axis is phase-offset from the slow axis to trace the sideways-8.</summary>
    private FfbPeriodic PeriodicCmd(Signal s, int block, int m, int bits)
    {
        long period = s.PeriodMs > 0 ? s.PeriodMs : DefaultPeriodMs;
        return new FfbPeriodic(block, m, 0, s.Phase, period, s.DurationMs, bits,
            s.DirectionX, s.DirectionY);
    }

    private FfbCommand OperationCmd(Signal s, int operation)
        => new FfbCommand(FfbCommandIds.Operation,
                          new FfbEffectOperation(s.EffectBlock, operation).ToArguments());

    // ------------------------------------------------------------- lookups

    /// <summary>SDK effect-type code (Command Guide §3) for a harness EffectType.</summary>
    public static int TypeCodeOf(string effectType) => effectType switch
    {
        "constant"  => 1,
        "ramp"      => 2,
        "square"    => 3,
        "sine"      => 4,
        "triangle"  => 5,
        "sawtooth_up"    => 6,
        "sawtooth_down"  => 7,
        "spring"    => 8,
        "damper"    => 9,
        "inertia"   => 10,
        "friction"  => 11,
        _           => 0,   // None
    };

    /// <summary>Which parameter command id a send uses (SDD §4.5).</summary>
    public static int ParamCommandIdFor(string effectType) => effectType switch
    {
        "constant"                => FfbCommandIds.Constant,   // 604
        "ramp"                    => FfbCommandIds.Ramp,       // 605
        "envelope"                => FfbCommandIds.Envelope,   // 608
        "damper" or "spring" or "inertia" or "friction" => FfbCommandIds.Condition, // 607
        _                         => FfbCommandIds.Periodic,   // 606 square/sine/triangle/saw
    };
}