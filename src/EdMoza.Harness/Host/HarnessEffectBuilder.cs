// M3-UI-WIRING: how the UI's effect config becomes EffectSpecs the engine can
// consume. Pure and deterministic so it is unit-tested in the harness project.
// The UI calls this when building EngineRuntimeConfig from its Config.

using System;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Host;

/// <summary>
/// Translates the enabled entries of the UI effect catalog into
/// <see cref="EffectSpec"/> overrides for the engine. Type/axis are the UI's
/// enum names; the engine expects lowercase underscore forms.
/// </summary>
public static class HarnessEffectBuilder
{
    /// <summary>The 11 UI effect-type enum names → engine spec type string.</summary>
    public static string NormalizeType(string uiType)
    {
        return (uiType ?? "").Trim() switch
        {
            "" => "constant",
            "sawtoothUp" => "sawtooth_up",
            "sawtoothDown" => "sawtooth_down",
            "sawtooth_up" => "sawtooth_up",
            "sawtooth_down" => "sawtooth_down",
            _ => (uiType ?? "constant").Trim().ToLowerInvariant(),
        };
    }

    /// <summary>The UI's axis enum name → engine axis string ("x"|"y"|"both").</summary>
    public static string NormalizeAxis(string uiAxis)
        => (uiAxis ?? "").Trim().ToLowerInvariant() switch
        {
            "" => "both",
            var a => a,
        };

    /// <summary>
    /// Build a single override spec from a UI effect row. Continuous is true for
    /// a zero-duration (loop) effect, mirroring the default EffectMap convention.
    /// <paramref name="frequencyHz"/> (t_84d726f1 / ffb-fire): when &gt; 0 it becomes
    /// the periodic PERIOD on the wire via SignalToCommand.FrequencyToPeriodMs
    /// (0 = no override → the recipe/legacy default period). A caller that already
    /// resolved a concrete period can pass it as <paramref name="periodMsOverride"/>
    /// directly.
    /// </summary>
    public static EffectSpec? Build(string id, bool enabled, string type,
        double mag, int durationMs, string axis, double frequencyHz = 0,
        int periodMsOverride = 0, int directionX = 0, int directionY = 0)
    {
        if (string.IsNullOrWhiteSpace(id) || !enabled) return null;
        int period = periodMsOverride > 0
            ? periodMsOverride
            : frequencyHz > 0
                ? (int)WaveformPeriod.FrequencyToPeriodMs(frequencyHz)
                : 200;
        return new EffectSpec(
            id.Trim(),
            NormalizeType(type),
            Math.Clamp(mag, 0.0, 1.0),
            Math.Max(0, durationMs),
            NormalizeAxis(axis),
            Continuous: durationMs == 0,
            PeriodMs: period,
            DirectionX: directionX,
            DirectionY: directionY);
    }
}