// t_shieldseam (2026-10-16, operator 'good'): the SHIELDS-UP voice — OFF→ON on
// the Shields Status flag fires a FAST→SLOW DECELERATING slight buzz, replacing
// the old single constant 0.30/100ms/x. The voice is a continuous sine 0.06 on X
// whose PERIOD is swept by elapsed time since engage (the same decel-frequency
// mechanism the FSD-cooldown buzz uses): ~6ms (~170Hz) at t0 decaying to ~25ms
// (~40Hz) over ~500ms, then held until the flag clears. These tests lock the
// emitted shape and the swept-period ramp.

using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Tests;

public class ShieldsDecelTests
{
    private static (EffectEngine engine, List<Signal> signals) Rig(double t0 = 100.0)
    {
        var engine = new EffectEngine(() => t0, shieldsSweepInterval: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals);
    }

    [Fact]
    public void Shields_On_Emits_Decel_Sine_006_X_FastToSlow_Over_500ms()
    {
        var (engine, signals) = Rig();

        var result = engine.HandleFlagTransition("Shields", on: true, observedAt: 100.0);

        Assert.NotNull(result);
        Assert.Equal("start", result!.Operation);
        var send = signals.First(s => s.Operation == "send" && s.EffectName == "Shields");
        // The operator-locked shape: sine, 0.06, X axis, with the FAST start period.
        Assert.Equal("sine", send.EffectType);
        Assert.Equal(0.06, send.Magnitude);
        Assert.Equal("x", send.Axis);
        Assert.Equal(EffectTuning.ShieldsStartPeriodMs, send.PeriodMs);
    }

    [Fact]
    public void Shields_Period_Decelerates_From_Fast_To_Slow_Over_Window()
    {
        var (engine, _) = Rig();
        engine.HandleFlagTransition("Shields", on: true, observedAt: 100.0);

        // Fast at t0 (~170Hz), sweeping to slow at the end of the ~500ms window (~40Hz).
        Assert.Equal(EffectTuning.ShieldsStartPeriodMs, engine.ShieldsPeriodAt(100.0));
        Assert.True(engine.ShieldsPeriodAt(100.0 + EffectTuning.ShieldsSweepSec) >=
            EffectTuning.ShieldsSettlePeriodMs, "at the window end the period must reach the slow settle");

        // Monotonic widen: each successive sample's period is >= the prior.
        int prev = engine.ShieldsPeriodAt(100.0);
        for (double dt = 0.05; dt <= 0.6; dt += 0.05)
        {
            int period = engine.ShieldsPeriodAt(100.0 + dt);
            Assert.True(period >= prev, $"period must not shrink over the decel (dt={dt:F2}: {period} < {prev})");
            prev = period;
        }
    }

    [Fact]
    public void Shields_Cleared_Releases_The_Continuous_Block()
    {
        var (engine, signals) = Rig();
        engine.HandleFlagTransition("Shields", on: true, observedAt: 100.0);
        signals.Clear();

        var result = engine.HandleFlagTransition("Shields", on: false, observedAt: 100.6);

        Assert.Equal("release", result!.Operation);
        Assert.Empty(engine.ActiveBlocks());
    }

    [Fact]
    public void Shields_Decel_Sweep_Reemits_With_Widened_Period()
    {
        // The background sweep driver must re-send the held voice with the sweeping
        // (widening) period so the buzz actually decelerates live. Use an ADVANCING
        // clock: after the engage, time moves on, and a later tick re-emits with a
        // larger period than the fast start.
        double now = 100.0;
        var engine = new EffectEngine(() => now, shieldsSweepInterval: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.HandleFlagTransition("Shields", on: true, observedAt: 100.0);
        Assert.Equal(EffectTuning.ShieldsStartPeriodMs, engine.ShieldsPeriodAt(100.0));
        signals.Clear();

        now = 100.3;                 // 300ms into the ~500ms decel window
        engine.TickShieldsSweep();   // deterministic manual tick

        int swept = engine.ShieldsPeriodAt(now);
        Assert.True(swept > EffectTuning.ShieldsStartPeriodMs, $"period must have widened by 300ms (got {swept}ms)");
        var re = signals.FirstOrDefault(s => s.Operation == "send" && s.EffectName == "Shields");
        Assert.NotNull(re);
        Assert.Equal("sine", re!.EffectType);
        Assert.Equal("x", re.Axis);
        Assert.Equal(swept, re.PeriodMs);
    }
}