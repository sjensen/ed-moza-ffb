// Tests for the SDD §5 mapping (journal + flag → effect) and the engine.

using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Tests;

public class EffectMapTests
{
    [Fact]
    public void FSDJump_Maps_To_Front_End_Kick()
    {
        // t_27ed2bd6 (2026-10-19): FSDJump is the END-kick (arrival surge) — DECOUPLED from
        // the hyperspace ENTRY. 0->0.85/Y/dir(0,0)=FRONT/800ms, matching the entry's 800ms
        // ramp build and 0.85 intensity, but pushing FORWARD (was REAR under v3.2).
        var spec = EffectMap.ForJournalEvent("FSDJump");
        Assert.NotNull(spec);
        Assert.Equal("ramp", spec!.EffectType);
        Assert.Equal(0.85, spec.Magnitude);
        Assert.Equal(800, spec.DurationMs);
        Assert.Equal("y", spec.Axis);
        Assert.Equal(0, spec.DirectionY);   // FRONT (arrival surge pushes forward)
        Assert.Equal(0, spec.DirectionX);
        Assert.False(spec.Continuous);
    }

    [Fact]
    public void StartJump_Maps_To_Continuous_Sine_ChargeBuzz()
    {
        // t_90bac8f4: StartJump engages the MOZA StartJump charge buzz (periodic
        // sine held through the charge, released at FSDJump / FsdCharging:OFF).
        var spec = EffectMap.ForJournalEvent("StartJump");
        Assert.NotNull(spec);
        Assert.Equal("sine", spec!.EffectType);
        Assert.Equal(0.13, spec.Magnitude);   // t_sot_20261016 tuned buzz
        Assert.Equal("both", spec.Axis);
        Assert.True(spec.Continuous);
        Assert.Equal(0, spec.DurationMs);   // duration-0 marks a continuous voice
    }

    [Fact]
    public void FSDCharge_Maps_To_Continuous_Sine_ChargeBuzz()
    {
        // Journal FSDCharge is the explicit charge-buzz tuning cause (an FSDCharge
        // override tunes the recipe voice's magnitude/type/axis).
        var spec = EffectMap.ForJournalEvent("FSDCharge");
        Assert.NotNull(spec);
        Assert.Equal("sine", spec!.EffectType);
        Assert.Equal(0.13, spec.Magnitude);   // t_sot_20261016 tuned buzz
        Assert.True(spec.Continuous);
    }

    [Fact]
    public void OverheatingFlag_Is_Buzz_Cadence_Spec()
    {
        // t_overheat_warn: the Overheating flag (bit 20) now carries the repeating
        // two-layer BUZZ spec (square 0.10 / 120ms @ period 6); the engine's
        // cadence seam re-fires it with accelerating gaps. Not a single continuous.
        var spec = EffectMap.ForFlag(20, on: true);
        Assert.NotNull(spec);
        Assert.Equal("square", spec!.EffectType);
        Assert.Equal(EffectTuning.OverheatBuzzMagnitude, spec.Magnitude);
        Assert.Equal(EffectTuning.OverheatWarningBuzzMs, spec.DurationMs);
        Assert.Equal(EffectTuning.OverheatBuzzPeriodMs, spec.PeriodMs);
        Assert.Equal("both", spec.Axis);
    }

    [Fact]
    public void SupercruiseFlag_Is_Continuous_Sine_Hum()
    {
        // t_sc_hum: Supercruise (bit 4) is now the low sustained travel hum —
        // continuous sine 0.02 on BOTH axes at period 12 (~83Hz), no ramp.
        var spec = EffectMap.ForFlag(4, on: true);
        Assert.NotNull(spec);
        Assert.Equal("sine", spec!.EffectType);
        Assert.Equal(EffectTuning.SupercruiseMagnitude, spec.Magnitude);
        Assert.Equal(EffectTuning.SupercruisePeriodMs, spec.PeriodMs);
        Assert.Equal("both", spec.Axis);
        Assert.True(spec.Continuous);
    }

    [Fact]
    public void FsdChargingFlag_Is_Continuous_Sine_ChargeBuzz()
    {
        // t_90bac8f4: the FSD-charge feedback is the MOZA StartJump charge buzz —
        // a continuous PERIODIC sine (the old approximation was a one-shot 5000ms
        // ramp). Periodic renders on the AB6 (hardware-validated 2026-10-14); the
        // flag ON engages the buzz and the flag OFF releases it (journal-lag WATCH
        // 2026-10-15: Status.json keeps updating when the journal write path stalls).
        var spec = EffectMap.ForFlag(17, on: true);
        Assert.NotNull(spec);
        Assert.Equal("sine", spec!.EffectType);
        Assert.True(spec.Continuous);
        Assert.Equal(0, spec.DurationMs);
    }

    [Fact]
    public void Unmapped_Event_Returns_Null()
    {
        Assert.Null(EffectMap.ForJournalEvent("Music"));
        Assert.Null(EffectMap.ForFlag(99, on: true));
    }

    [Fact]
    public void Every_Mapped_Spec_Has_Magnitude_In_Unit_Interval()
    {
        foreach (var name in EffectMap.MappedJournalEvents())
        {
            var spec = EffectMap.ForJournalEvent(name)!;
            Assert.InRange(spec.Magnitude, 0.0, 1.0);   // FR-39 normalized
            Assert.InRange(spec.DurationMs, 0, 65535);  // uint16 (SDD §4.8)
        }
        foreach (var bit in EffectMap.MappedFlagBits())
        {
            foreach (bool on in new[] { true, false })
            {
                var spec = EffectMap.ForFlag(bit, on);
                if (spec is not null)
                    Assert.InRange(spec.Magnitude, 0.0, 1.0);
            }
        }
    }

    [Fact]
    public void EffectType_Code_And_SendCommand_Are_Documented()
    {
        Assert.Equal(2, EffectMap.ForJournalEvent("FSDJump")!.TypeCode);  // ramp=2 (entry surge kick, v3.1)
        Assert.Equal(605, EffectMap.ForJournalEvent("FSDJump")!.SendCommandId);
        Assert.Equal(4, EffectMap.ForJournalEvent("StartJump")!.TypeCode); // sine=4 (charge buzz)
        Assert.Equal(606, EffectMap.ForJournalEvent("StartJump")!.SendCommandId);
        Assert.Equal(10, EffectMap.ForFlag(16, true)!.TypeCode);          // inertia=10 (mass-locked)
        Assert.Equal(607, EffectMap.ForFlag(16, true)!.SendCommandId);
    }
}

public class EffectEngineTests
{
    [Fact]
    public void OneShot_Emits_Register_Send_Start()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var primary = engine.HandleJournalEvent("HullDamage", observedAt: 1000.0);

        Assert.NotNull(primary);
        Assert.Equal(3, signals.Count);
        Assert.Equal(new[] { "register", "send", "start" },
            signals.Select(s => s.Operation));
        Assert.All(signals, s => Assert.Equal(1, s.EffectBlock));
        // latency measured from observed -> now
    }

    [Fact]
    public void Continuous_Starts_Then_Releases_On_Off()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        // MassLocked is a genuine CONTINUOUS flag (true inertia) — a clean proxy for
        // the continuous engage/release contract. (Overheating became a repeating
        // cadence and no longer exercises this generic path.)
        var start = engine.HandleFlagTransition("MassLocked", on: true, observedAt: 0.0);
        Assert.NotNull(start);
        Assert.Equal("start", start!.Operation);
        Assert.True(engine.ActiveBlocks().ContainsKey("MassLocked"));

        var off = engine.HandleFlagTransition("MassLocked", on: false, observedAt: 0.5);
        Assert.NotNull(off);
        Assert.Equal("release", off!.Operation);
        Assert.Equal(start.EffectBlock, off.EffectBlock);   // same block released
        Assert.Empty(engine.ActiveBlocks());
    }

    [Fact]
    public void Off_Without_Held_Effect_Is_Dropped()
    {
        var engine = new EffectEngine();
        var signal = engine.HandleFlagTransition("MassLocked", on: false, observedAt: 0.0);
        Assert.Null(signal);
        Assert.Equal(1, engine.DroppedNoEffect);
        Assert.Equal(1, engine.TotalCauses);
    }

    [Fact]
    public void Continuous_ReSends_On_KeepAlive_Even_When_Magnitude_Steady()
    {
        // t_8cc9b93a / t_1d7927b1: the AB6 drops a duration>0 constant once it
        // expires, and it never loops — so a perfectly steady continuous force
        // (identical magnitude, no 2% movement) MUST still be re-sent on a fixed
        // keep-alive clock or it would droop to zero mid-input. Also, every
        // continuous send MUST carry a real (non-zero) duration so the base renders
        // it at all (duration=0 renders nothing on this base).
        var clockSec = 0.0;
        var engine = new EffectEngine(() => clockSec);
        var sends = new List<Signal>();
        engine.Subscribe(s => { if (s.Operation == "send") sends.Add(s); });

        var spec = new EffectSpec("__mem_surge", "constant", 0.0, 0, "y", Continuous: true);
        // Engage at t=0.
        var start = engine.UpdateContinuous(spec, 0.30, "motion", "transl:Surge", 0.0);
        Assert.NotNull(start);
        Assert.Single(sends);
        Assert.True(sends[^1].DurationMs > 0, $"send must carry a real duration, got {sends[^1].DurationMs}");

        // Hold the SAME magnitude; advance only keep-alive (well past 400ms, well
        // inside the 60s window) — the engine must re-send even though magnitude is flat.
        clockSec = 1.0;   // 1s since engage > keep-alive(0.4s), < duration(60s)
        var ka = engine.UpdateContinuous(spec, 0.30, "motion", "transl:Surge", 1.0);
        Assert.NotNull(ka);
        Assert.Equal("send", ka!.Operation);
        Assert.Equal(2, sends.Count);
        Assert.True(sends[^1].DurationMs > 0, "keep-alive send must also carry a real duration");

        // A sub-keep-alive advance with no magnitude change must NOT duplicate-send.
        clockSec = 1.2;
        Assert.Null(engine.UpdateContinuous(spec, 0.30, "motion", "transl:Surge", 1.2));
        Assert.Equal(2, sends.Count);

        // And the effect must not have re-started (no thrashing block reallocation).
        Assert.Equal(start!.EffectBlock, ka.EffectBlock);
    }

    [Fact]
    public void EffectBlocks_Allocate_Sequentially_And_Wrap()
    {
        var engine = new EffectEngine();
        var blocks = new List<int>();
        for (int i = 0; i < 5; i++)
        {
            var sig = engine.HandleJournalEvent("HullDamage", observedAt: 0.0);
            blocks.Add(sig!.EffectBlock);
        }
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, blocks);
    }

    [Fact]
    public void Latency_Is_Recorded_From_Observed_To_Signal()
    {
        // Use a deterministic clock.
        var clock = new TestClock();
        var engine = new EffectEngine(clock.Invoke);
        clock.Now = 10.0;   // signal time
        engine.HandleFlagTransition("MassLocked", on: true, observedAt: 10.0 - 0.032);
        var s = engine.Latency.Summary();
        Assert.Equal(32.0, s.P50!.Value, precision: 3);   // 32ms simulated delay
    }

    private sealed class TestClock
    {
        public double Now = 0.0;
        public double Invoke() => Now;
    }
}