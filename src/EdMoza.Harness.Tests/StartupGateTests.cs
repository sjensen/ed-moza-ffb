// t_startgate (2026-10-16, operator engine-start wiggle): the FIRST engine start
// must never fire a force until the memory source has delivered a short run of valid,
// stable samples, and all FFB state must be reset/zeroed before the first frame. Plus
// the continuous-state-machine deadband that stops a sub-floor ~0.00 magnitude from
// churning fresh blocks. Driven headlessly — no game, no stick.
//
// Root cause recall: a fresh process-memory attach returned a stale/garbage first surge
// read (0.65→1.00 in ~200ms on a stationary stick); conditioning it immediately engaged
// a spurious thrust force, kicking off the self-sustaining wiggle that only a Stop→Start
// cleared. These tests pin the two gates that break that loop:
//   (A) MemoryBridge.ArmFirstFrameGate() holds the motion/thrust path SILENT (clean zero
//       baseline) until StartupWarmupSamples valid samples have been consumed, and
//   (B) EffectEngine.UpdateContinuous requires mag >= EngageFloor to (re)engage, so a
//       sub-floor scrap never spins a fresh block.

using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

/// <summary>
/// Headless acceptance for the first-engine-start + zero-on-attach + engage-deadband fixes.
/// </summary>
public class StartupGateTests
{
    private static MemoryRuntimeConfig Config(bool translationArmed = true)
        => new(
            true, "EliteDangerous64", "wagnard-xml", "", 30,
            MemoryForceConfig.Defaults(),
            SurvivorBases: null,
            Atmosphere: AtmosphereForceConfig.Off(),
            Translation: translationArmed ? MotionTranslationConfig.Defaults() : null);

    private static int Starts(IEnumerable<Signal> sigs)
        => sigs.Count(s => s.EffectName.StartsWith("__mem_thrust") && s.Operation == "start");

    [Fact]
    public void First_Engine_Start_Suppresses_Force_Through_The_Warmup_Window()
    {
        // A fresh attach delivers a high, would-be garbage surge from sample 0. The
        // first-frame gate (armed via Start/ArmFirstFrameGate) must keep the motion
        // path SILENT until the source has produced a run of valid samples, so a stale
        // first read can never kick off the engine-start wiggle.
        var engine = new EffectEngine(() => 100.0);
        var sigs = new List<Signal>();
        engine.Subscribe(s => sigs.Add(s));
        var samples = new List<MemorySample>();
        for (int i = 0; i < 40; i++)
            samples.Add(TranslationFixtures.Sample(i * 0.016, surge: 0.8, sway: 0.0));
        var src = new ReplayMotionSource(samples);
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, log, src, Config(true), () => clock.Next());
        bridge.ArmFirstFrameGate();   // deterministic stand-in for Start()'s background loop

        // The dev/blocked-out warmup window (all samples deferred): no thrust start,
        // LastForce stays silent.
        for (int warm = 0; warm < MemoryBridge.StartupWarmupSamples - 1; warm++)
        {
            bridge.Tick();
            Assert.True(bridge.LastForce.IsSilent,
                $"force fired during warmup tick {warm} — a stale first sample must not engage");
        }
        Assert.Equal(0, Starts(sigs));

        // Once the source has proven stable, a real surge engages the thrust voice
        // (the first trusted frame rebuilds the envelope from its zero baseline).
        for (int i = 0; i < 6; i++) bridge.Tick();
        Assert.True(Starts(sigs) >= 1,
            "thrust voice must engage after the warmup window when real G is present");
        Assert.True(sigs.Any(s => s.EffectName.StartsWith("__mem_thrust") && s.Magnitude > 0),
            "a real post-warmup force magnitude must reach the engine");
        bridge.Dispose();
    }

    [Fact]
    public void ArmFirstFrameGate_Rezeros_Smoothing_And_Refuses_To_Carry_Force()
    {
        // A Stop→Start restart must leave no stale envelope/low-pass residue: after a
        // strong force has built up, re-arming the gate (fresh Start) drops the built
        // smoothing state so the very next frame is silence, never a spurious carry-over.
        var engine = new EffectEngine(() => 100.0);
        var sigs = new List<Signal>();
        engine.Subscribe(s => sigs.Add(s));
        var samples = new List<MemorySample>();
        for (int i = 0; i < 30; i++) samples.Add(TranslationFixtures.Sample(i * 0.016, surge: 1.2));
        var src = new ReplayMotionSource(samples);
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, log, src, Config(true), () => clock.Next());
        bridge.ArmFirstFrameGate();
        for (int i = 0; i < 16; i++) bridge.Tick();          // build a strong envelope/force
        Assert.True(bridge.LastForce.Magnitude > 0.0,        // for sanity, force built up
            "sanity: the voice must have built a real force before the restart");

        bridge.ArmFirstFrameGate();                          // restart = clean zero-on-attach
        bridge.Tick();                                       // first frame of the fresh start
        Assert.True(bridge.LastForce.IsSilent,
            "re-armed Start must re-zero the envelope, not carry the prior force into the first frame");
        bridge.Dispose();
    }

    [Fact]
    public void ArmFirstFrameGate_During_Warmup_Does_Not_Contaminate_The_Envelope()
    {
        // While the gate is latched, the translator must not ingest the would-be garbage
        // sample into its envelope; a restarted engine facing silence must read silence.
        var engine = new EffectEngine(() => 100.0);
        var sigs = new List<Signal>();
        engine.Subscribe(s => sigs.Add(s));
        // High garbage ONLY in the deferred warmup window (indices 0..8 are all
        // deferred by the gate), then silence for the whole post-gate rest.
        var samples = new List<MemorySample>();
        for (int i = 0; i < 9; i++) samples.Add(TranslationFixtures.Sample(i * 0.016, surge: 1.5));
        for (int i = 9; i < 30; i++) samples.Add(TranslationFixtures.Sample(i * 0.016, surge: 0.0));
        var src = new ReplayMotionSource(samples);
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, log, src, Config(true), () => clock.Next());
        bridge.ArmFirstFrameGate();

        // The warmup (indices 0..8 all deferred by the gate; index 9 is the first
        // trusted frame and is silence): the garbage is NOT fed to the envelope, so
        // when the gate lifts and the source reads silence, the stick must stay silent —
        // no leftover force primed against the garbage, no spurious engage.
        for (int i = 0; i < MemoryBridge.StartupWarmupSamples; i++) bridge.Tick();
        for (int i = 0; i < 8; i++)
        {
            bridge.Tick();
            Assert.False(bridge.LastForce.Engaged,
                $"a stationary stick must not hold force after garbage warmup (tick {i})");
            Assert.False(sigs.Any(s => s.EffectName.StartsWith("__mem_thrust") && s.Magnitude > 0),
                "no non-zero force may reach the engine while the source reads zero");
        }
        Assert.Equal(0, Starts(sigs));
        Assert.Empty(engine.ActiveBlocks());
        bridge.Dispose();
    }

    [Fact]
    public void Continuous_SubFloor_Magnitude_Does_Not_Churn_Fresh_Blocks()
    {
        // t_startgate (B): a sub-floor magnitude scrap (~0.00) must NOT spin a fresh
        // block each frame. Engage requires mag >= EngageFloor (0.001); once released a
        // sub-floor scrap stays silent until a real force arrives — no release→start→send
        // churn at the ~0.00 case.
        var engine = new EffectEngine(() => 50.0);
        var sigs = new List<Signal>();
        engine.Subscribe(s => sigs.Add(s));

        double t = 0.0;
        // Sub-floor scrap repeated -> never allocates a block, never emits a signal.
        for (int i = 0; i < 20; i++)
        {
            engine.HandleTranslationForce("__mem_thrust_x", "constant", 0.0005, "x", "thrust", t += 0.016);
            Assert.Empty(engine.ActiveBlocks());
        }
        Assert.Empty(sigs);

        // A real magnitude engages exactly one block.
        var start = engine.HandleTranslationForce("__mem_thrust_x", "constant", 0.05, "x", "thrust", t += 0.016);
        Assert.NotNull(start);
        int starsAtEngage = Starts(sigs);
        Assert.Single(engine.ActiveBlocks());
        Assert.Equal(1, starsAtEngage);

        // Released on a genuine silent input; a subsequent sub-floor scrap must NOT
        // re-engage (no churn / no fresh blocks).
        engine.HandleTranslationForce("__mem_thrust_x", "constant", 0.0, "x", "thrust", t += 0.016);
        Assert.Empty(engine.ActiveBlocks());
        for (int i = 0; i < 20; i++)
            engine.HandleTranslationForce("__mem_thrust_x", "constant", 0.0005, "x", "thrust", t += 0.016);
        Assert.Equal(starsAtEngage, Starts(sigs));   // no additional engages
        Assert.Empty(engine.ActiveBlocks());
    }

    [Fact]
    public void AxisX_OneShot_Send_Defaults_To_Valid_Lateral_Direction()
    {
        // t_xdirdefault (Shields-no-feel): Shields is an axis-x voice. The AB6 only
        // engages the X motor when a valid lateral DirectionX (9000 left / 27000 right)
        // rides the wire; a 0 renders nothing on X. The engine must default any axis-x
        // send with no explicit direction to 9000 so every axis-x effect fires on the X
        // motor — without touching effects (the thrust voice) that pass their own.
        // (edmoza-gui-v3: Shields is now the operator-approved decel SINE chirp; the
        // direction-default seam still governs its axis-x sends.)
        var engine = new EffectEngine(() => 100.0);
        var sigs = new List<Signal>();
        engine.Subscribe(s => sigs.Add(s));

        engine.HandleFlagTransition("Shields", on: true, observedAt: 0.0);
        var send = sigs.Single(s => s.Operation == "send" && s.EffectName == "Shields");
        Assert.Equal("x", send.Axis);
        Assert.Equal("sine", send.EffectType);
        Assert.Equal(9000, send.DirectionX);   // valid lateral angle (push LEFT) auto-applied
        Assert.Equal(0, send.DirectionY);
    }
}