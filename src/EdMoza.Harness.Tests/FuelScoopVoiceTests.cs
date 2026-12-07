// t_0e334aa7 (2026-10-19): the FUEL-SCOOP hum — the Scooping Status flag (bit 11,
// ScoopingFuel) ON engages a HELD low hum that is sustained for the WHOLE scoop,
// not a one-shot. Operator-LOCKED feel (2026-10-19, live on stick):
//   sine, MAG 0.05, period 125ms (~8Hz), axis BOTH, held until the flag clears.
// These tests lock the emitted shape, the real-duration wire contract (the base
// DROPS a duration-0 periodic — the old StartContinuous path sent 0 and reached
// NOTHING), the keep-alive sustain, and the recorded "FuelScoop" overlay retune
// (ffb-save --voice FuelScoop ... → recorded-defaults.json).

using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class FuelScoopVoiceTests : IDisposable
{
    private const double T0 = 100.0;

    public void Dispose()
    {
        // A test that records a FuelScoop overlay must not contaminate the next.
        EffectTuning.ClearRecordedDefaults();
    }

    private static (EffectEngine engine, List<Signal> signals) Rig(double t0 = T0)
    {
        var engine = new EffectEngine(() => t0, fuelScoopSweepInterval: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals);
    }

    /// <summary>The single parameter-send the engage puts on the wire for the hum.</summary>
    private static Signal Sent(List<Signal> signals)
        => signals.First(s => s.Operation == "send" && s.EffectName == "Scooping");

    [Fact]
    public void Scooping_On_Emits_Continuous_Held_Low_Hum_005_Both_125ms()
    {
        var (engine, signals) = Rig();

        var result = engine.HandleFlagTransition("Scooping", on: true, observedAt: T0);

        Assert.NotNull(result);
        Assert.Equal("start", result!.Operation);
        var send = Sent(signals);
        // The operator-LOCKED scoop hum: a HELD sine 0.05 at ~8Hz on BOTH axes.
        Assert.Equal("Scooping", send.EffectName);
        Assert.Equal("sine", send.EffectType);
        Assert.Equal(0.05, send.Magnitude);
        Assert.Equal("both", send.Axis);
        Assert.Equal(125, send.PeriodMs);      // ~8Hz hum
        Assert.Equal("Scooping:ON", send.SourceName);
        // THE FIX (t_0e334aa7): a continuous send MUST carry a real duration or the
        // AB6 base DROPS it (the old StartContinuous path sent 0 and reached nothing).
        Assert.Equal(60000, send.DurationMs);
        // Held — the engine keeps the block engaged until the flag clears.
        Assert.True(engine.ActiveBlocks().ContainsKey("Scooping"));
    }

    [Fact]
    public void Scooping_Cleared_Releases_The_Held_Block()
    {
        var (engine, signals) = Rig();
        engine.HandleFlagTransition("Scooping", on: true, observedAt: T0);
        signals.Clear();

        var result = engine.HandleFlagTransition("Scooping", on: false, observedAt: T0 + 0.6);

        Assert.Equal("release", result!.Operation);
        Assert.Equal("Scooping:OFF", result!.SourceName);
        Assert.Empty(engine.ActiveBlocks());
    }

    [Fact]
    public void Scooping_Hum_Sustains_Via_KeepAlive_ReSend()
    {
        // The base never loops an effect, so the held hum must be re-sent (keep-alive)
        // or it droops to zero mid-scoop. The sweep driver re-emits the SAME recipe.
        double now = T0;
        var engine = new EffectEngine(() => now, fuelScoopSweepInterval: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.HandleFlagTransition("Scooping", on: true, observedAt: T0);
        signals.Clear();
        int causesBefore = engine.TotalCauses;

        now = T0 + 0.4;                 // past the 400ms keep-alive window
        engine.TickFuelScoopSweep();    // deterministic manual keep-alive tick

        var re = signals.FirstOrDefault(s => s.Operation == "send" && s.EffectName == "Scooping");
        Assert.NotNull(re);
        Assert.Equal("sine", re!.EffectType);
        Assert.Equal(0.05, re.Magnitude);
        Assert.Equal(125, re.PeriodMs);
        Assert.Equal(60000, re.DurationMs);   // still a real-duration hold
        // A keep-alive refresh is NOT a new cause (it just refreshes the base).
        Assert.Equal(causesBefore, engine.TotalCauses);
        Assert.True(engine.ActiveBlocks().ContainsKey("Scooping"),
            "the hum must stay engaged after a keep-alive re-send");
    }

    [Fact]
    public void Scooping_Hum_Honors_Recorded_FuelScoop_Overlay()
    {
        // ffb-save --voice FuelScoop --type sine --mag 0.05 --duration 0 --axis both
        // --frequency 8  →  recorded-defaults.json "FuelScoop" entry. The engine's
        // scoop recipe MUST honor it (config override, no rebuild) — previously this
        // overlay was recorded but never consumed (the "missing FuelScoop section").
        EffectTuning.RecordDefault("FuelScoop", "sine", 0.05, 0, "both", 8.0); // 8Hz = 125ms

        var (engine, signals) = Rig();
        engine.HandleFlagTransition("Scooping", on: true, observedAt: T0);

        var send = Sent(signals);
        Assert.Equal("sine", send.EffectType);
        Assert.Equal(0.05, send.Magnitude);
        Assert.Equal(125, send.PeriodMs);
        Assert.Equal("both", send.Axis);
        Assert.Equal(60000, send.DurationMs);
    }

    [Fact]
    public void Scooping_Silent_When_Not_Scooping()
    {
        // No flag transition → no force (and a different flag does not engage the hum).
        var (engine, signals) = Rig();
        engine.HandleFlagTransition("Gear", on: true, observedAt: T0);
        Assert.DoesNotContain(signals, s => s.EffectName == "Scooping");
        Assert.Empty(engine.ActiveBlocks());
    }
}