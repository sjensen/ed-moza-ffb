// t_84d726f1 / ffb-fire — FrequencyHz -> periodic period conversion.
// The operator needs to separate a tight hardware buzz (FSD charge ~30-60 Hz)
// from a broad low-frequency sway (<20 Hz) from an under-tuned wiggle. A FREQUENCY
// knob maps to the waveform PERIOD (606) the base plays; the conversion lives in
// WaveformPeriod (Harness) and is delegated by SignalToCommand so the live engine,
// the ffb-fire CLI, and the Configure Test button all share ONE formula.

using EdMoza.Sdk.Write;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Sdk.Tests;

public class SignalToCommandFrequencyTests
{
    [Theory]
    // The happy mapping: period(ms) = 1000 / frequency(Hz), rounded.
    [InlineData(40, 25)]     // FSD-charge class buzz
    [InlineData(50, 20)]
    [InlineData(60, 17)]
    [InlineData(25, 40)]
    [InlineData(1.5, 667)]   // broad low-frequency sway
    [InlineData(0.5, 2000)]
    // Non-positive frequency == "no override" -> the legacy default period, so an
    // effect config / ffb-fire run WITHOUT a frequency behaves exactly as before.
    [InlineData(0, 200)]
    [InlineData(-5, 200)]
    public void FrequencyToPeriodMs_maps_hz_to_ms(double hz, long expectedMs)
    {
        Assert.Equal(expectedMs, SignalToCommand.FrequencyToPeriodMs(hz));
    }

    [Theory]
    // Clamp to a sane wire range: >=1ms (freq <= 1000) and <=60s (freq >= 0.0167).
    [InlineData(2000, 1)]
    [InlineData(1000, 1)]
    [InlineData(0.01, 60000)]
    public void FrequencyToPeriodMs_clamps_the_wire_range(double hz, long expectedMs)
    {
        Assert.Equal(expectedMs, SignalToCommand.FrequencyToPeriodMs(hz));
    }

    [Fact]
    public void Zero_frequency_uses_the_legacy_default_period()
    {
        Assert.Equal(SignalToCommand.DefaultPeriodMs, SignalToCommand.FrequencyToPeriodMs(0));
    }

    [Fact]
    public void A_sine_spec_carries_its_frequency_through_the_signal()
    {
        // The 606 Periodic builder consumes the signal's period; a sine with a
        // 40 Hz frequency resolves to a short buzz period, not the flat default.
        var sig = new Signal(
            EmittedAtSec: 0, Operation: "send", EffectName: "Buzz", EffectType: "sine",
            Magnitude: 0.5, DurationMs: 500, Axis: "both", EffectBlock: 3,
            CommandId: 606, SourceKind: "journal", SourceName: "Overheating",
            LatencyMs: 0, PeriodMs: (int)SignalToCommand.FrequencyToPeriodMs(40));
        Assert.True(sig.PeriodMs > 0 && sig.PeriodMs < 200);   // a buzz, not a default swell
    }
}