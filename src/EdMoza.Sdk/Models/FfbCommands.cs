// Command payloads for the MOZA `MainCtrl_Ffb*` family (ids 603–610).
//
// Each record mirrors the SDK request struct field order documented in
// Flight_Base_Force_Feedback_Command_Guide.md §5 and the generated header
// `device_as.generated.hpp`. `ToArguments()` produces the ordered scalar
// list (each with its signedness) that the adapter packs into a
// MOZA_VT_LIST before a Moza_DeviceCommandSend[Sync] call.
//
// Field names match Command Guide §5 (§4.5 of the SDD) verbatim.

using System.Collections.Generic;

namespace EdMoza.Sdk.Models;

/// <summary>Command id constants used by the write path (SDD §4.5).</summary>
public static class FfbCommandIds
{
    public const int NewEffect    = 603; // MainCtrl_FfbNewEffect
    public const int Constant     = 604; // MainCtrl_FfbConstant
    public const int Ramp         = 605; // MainCtrl_FfbRamp
    public const int Periodic     = 606; // MainCtrl_FfbPeriodic
    public const int Condition    = 607; // MainCtrl_FfbCondition
    public const int Envelope     = 608; // MainCtrl_FfbEnvelope
    public const int Operation    = 609; // MainCtrl_FfbEffectOperation
    public const int Control      = 610; // MainCtrl_FfbControl
}

/// <summary>Signedness of a packed scalar, so packers emit INT vs UINT.</summary>
public enum ScalarKind { Int, UInt }

/// <summary>One scalar argument in SDK argument order.</summary>
/// <param name="Value">Numeric value (UNSIGNED fields carry their natural value).</param>
/// <param name="Kind">Signed or unsigned — matches the SDK field type.</param>
public sealed record FfbArgument(long Value, ScalarKind Kind)
{
    public static FfbArgument I(long v)  => new(v, ScalarKind.Int);
    public static FfbArgument U(long v)  => new(v, ScalarKind.UInt);
}

/// <summary>The full SDK map: baffle a payload for the 603–610 family to ordered arguments.</summary>
public sealed record FfbNewEffect(int Type, int? Index)
{
    public IReadOnlyList<FfbArgument> ToArguments()
    {
        var list = new List<FfbArgument> { FfbArgument.I(Type) };
        if (Index is not null)
        {
            int idx = (int)Index;
            list.Add(FfbArgument.I(idx));
        }
        return list;
    }
}

/// <summary>Constant force — MainCtrl_FfbConstant / 604.
/// <para>
/// The SDK reflect model declares <c>constant.enableAxis</c> as a nested
/// struct of three <c>int</c> fields — <c>field0 = X</c>, <c>field1 = Y</c>,
/// <c>field2 = DirectionEnable</c> — which the offline variant sends as three
/// separate scalars in argument order. <see cref="EnableAxis"/> carries the
/// packed bits (bit0=X, bit1=Y, bit2=DirectionEnable) exactly as
/// <c>Mapping.AxisBits.Packed</c> produces them; it is decomposed here so the
/// wire payload matches the struct field order.</para></summary>
public sealed record FfbConstant(
    int EffectBlockIndex, int Magnitude, int Duration,
    int EnableAxis, int DirectionX, int DirectionY)
{
    public IReadOnlyList<FfbArgument> ToArguments() => new[]
    {
        FfbArgument.U(EffectBlockIndex),
        FfbArgument.I(Magnitude),      // int16
        FfbArgument.U(Duration),
        // enableAxis in MainCtrl_FfbConstant is a NESTED 3-field struct
        // (field0=X, field1=Y, field2=DirectionEnable) — unlike Ramp/Periodic/
        // Condition which use a single uint8 enableAxis byte. Verified against
        // the generated header MainCtrlFfbConstantRequestEnableAxis. The base
        // rejects (timeout) a single packed value, so it MUST be decomposed.
        FfbArgument.I(EnableAxis & 1),             // enableAxis.field0 = X
        FfbArgument.I((EnableAxis >> 1) & 1),      // enableAxis.field1 = Y
        FfbArgument.I((EnableAxis >> 2) & 1),      // enableAxis.field2 = DirectionEnable
        FfbArgument.U(DirectionX),
        FfbArgument.U(DirectionY),
    };
}

/// <summary>Ramp — MainCtrl_FfbRamp / 605.</summary>
public sealed record FfbRamp(
    int EffectBlockIndex, int StartLevel, int EndLevel, int Duration,
    int EnableAxis, int DirectionX, int DirectionY)
{
    public IReadOnlyList<FfbArgument> ToArguments() => new[]
    {
        FfbArgument.U(EffectBlockIndex),
        FfbArgument.U(StartLevel),
        FfbArgument.U(EndLevel),
        FfbArgument.U(Duration),
        FfbArgument.U(EnableAxis),
        FfbArgument.U(DirectionX),
        FfbArgument.U(DirectionY),
    };
}

/// <summary>Periodic — MainCtrl_FfbPeriodic / 606 (square/sine/triangle/sawtooth).</summary>
public sealed record FfbPeriodic(
    int EffectBlockIndex, int Magnitude, int Offset, int Phase,
    long Period, int Duration, int EnableAxis, int DirectionX, int DirectionY)
{
    public IReadOnlyList<FfbArgument> ToArguments() => new[]
    {
        FfbArgument.U(EffectBlockIndex),
        FfbArgument.I(Magnitude),      // int16
        FfbArgument.I(Offset),         // int16
        FfbArgument.U(Phase),
        FfbArgument.U(Period),         // uint32
        FfbArgument.U(Duration),
        FfbArgument.U(EnableAxis),
        FfbArgument.U(DirectionX),
        FfbArgument.U(DirectionY),
    };
}

/// <summary>Condition — MainCtrl_FfbCondition / 607 (spring/damper/inertia/friction).</summary>
public sealed record FfbCondition(
    int EffectBlockIndex, int ParameterBlockOffset, int CenterPointOffset,
    int PositiveCoefficient, int NegativeCoefficient,
    int PositiveSaturation, int NegativeSaturation, int DeadBand,
    int Duration, int EnableAxis, int DirectionX, int DirectionY)
{
    public IReadOnlyList<FfbArgument> ToArguments() => new[]
    {
        FfbArgument.U(EffectBlockIndex),
        FfbArgument.U(ParameterBlockOffset),
        FfbArgument.I(CenterPointOffset),
        FfbArgument.I(PositiveCoefficient),
        FfbArgument.I(NegativeCoefficient),
        FfbArgument.U(PositiveSaturation),
        FfbArgument.U(NegativeSaturation),
        FfbArgument.U(DeadBand),
        FfbArgument.U(Duration),
        FfbArgument.U(EnableAxis),
        FfbArgument.U(DirectionX),
        FfbArgument.U(DirectionY),
    };
}

/// <summary>Envelope — MainCtrl_FfbEnvelope / 608.</summary>
public sealed record FfbEnvelope(
    int EffectBlockIndex, int AttackLevel, int FadeLevel,
    long AttackTime, long FadeTime)
{
    public IReadOnlyList<FfbArgument> ToArguments() => new[]
    {
        FfbArgument.U(EffectBlockIndex),
        FfbArgument.U(AttackLevel),
        FfbArgument.U(FadeLevel),
        FfbArgument.U(AttackTime),     // uint32
        FfbArgument.U(FadeTime),       // uint32
    };
}

/// <summary>Single-effect lifecycle op — MainCtrl_FfbEffectOperation / 609.</summary>
public static class FfbOperation
{
    public const int Stop  = 0;
    public const int Start = 1;
    public const int Free  = 2;
}

public sealed record FfbEffectOperation(int EffectBlockIndex, int Operation)
{
    public IReadOnlyList<FfbArgument> ToArguments() => new[]
    {
        FfbArgument.U(EffectBlockIndex),
        FfbArgument.U(Operation),
    };
}

/// <summary>Global control — MainCtrl_FfbControl / 610.</summary>
public static class FfbControlCode
{
    public const int StopCalculation  = 0; // stop calculation, preserve state
    public const int StartCalculation = 1; // start calculation, preserve state
    public const int ResetFreeAll     = 2; // reset and free all effects
    public const int StopAll          = 3; // stop all effects
}

public sealed record FfbControl(int Control)
{
    public IReadOnlyList<FfbArgument> ToArguments() => new[] { FfbArgument.I(Control) };
}

/// <summary>An executable SDK command: a command id + its packed argument list.</summary>
public sealed record FfbCommand(int CommandId, IReadOnlyList<FfbArgument> Arguments)
{
    /// <summary>Human-readable command name for logs (Command Guide §2).</summary>
    public string CommandName => CommandId switch
    {
        603 => "MainCtrl_FfbNewEffect",
        604 => "MainCtrl_FfbConstant",
        605 => "MainCtrl_FfbRamp",
        606 => "MainCtrl_FfbPeriodic",
        607 => "MainCtrl_FfbCondition",
        608 => "MainCtrl_FfbEnvelope",
        609 => "MainCtrl_FfbEffectOperation",
        610 => "MainCtrl_FfbControl",
        _ => $"MainCtrl_Ffb?({CommandId})",
    };

    /// <summary>Numeric ids for EXACT SDK order in a single line (tests/logs).</summary>
    public IReadOnlyList<long> Ints() => Arguments.Select(x => x.Value).ToList();
}