// t_scoopseq (2026-10-16): the cargo-scoop deploy/retract feel is a MULTI-PHASE
// timeline the operator approved in the harness, NOT a single effect. Each phase
// must carry its own direction corners (deploy FORWARD dirY 0 / retract BACKWARD
// dirY 18000) so the push direction survives from the effect spec to the engine
// Signal and then to the wire (DirectionX/DirectionY + the DirectionEnable bit,
// via SignalToCommand on the Sdk side).
//
// Flag 9 = CargoScoop. deploy (ON) -> ScoopDeploySpec (3 phases, all FORWARD=0);
// retract (OFF) -> ScoopRetractSpec (2 phases, all BACKWARD=18000). The engine
// plays the phases back-to-back on ONE block via FireScoopSequence: phase 0 fires
// immediately, then TickScoopTimeline (driven here by an injected ScriptedClock)
// supersedes each subsequent phase after the previous one's duration — no per-phase
// reopen, and a rapid deploy<->retract toggle cancels the in-flight timeline (gate)
// so gestures never stack.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class ScoopPhaseSequenceTests : System.IDisposable
{
    private readonly double _t0;
    private double _now;
    private readonly List<Signal> _signals = new();
    private readonly EffectEngine _engine;

    public ScoopPhaseSequenceTests()
    {
        EffectTuning.ClearRecordedDefaults();
        _now = 100.0;                 // start at a non-zero monotonic base
        _t0 = _now;
        _engine = new EffectEngine(clock: () => _now, scoopCadence: TimeSpan.Zero);
        _engine.Subscribe(_signals.Add);
    }

    public void Dispose() => EffectTuning.ClearRecordedDefaults();

    private List<Signal> Sends() => _signals.Where(s => s.Operation == "send").ToList();

    // ---- approved defaults -------------------------------------------------

    [Fact]
    public void ScoopDeploySpec_Carries_Forward_Direction_And_3_Phases()
    {
        var deploy = EffectTuning.ScoopDeploySpec();
        var phases = EffectTuning.ScoopDeployPhases();
        Assert.Equal(3, phases.Count);
        Assert.Equal(0, deploy.DirectionY);            // FORWARD
        Assert.Equal(EffectTuning.CargoScoopDirectionX, deploy.DirectionX);
        Assert.Equal("y", deploy.Axis);
        Assert.Equal(3, deploy.Phases!.Count);
        foreach (var p in deploy.Phases)
            Assert.Equal(EffectTuning.CargoScoopDeployDirectionY, p.DirectionY);
    }

    [Fact]
    public void ScoopRetractSpec_Carries_Backward_Direction_And_2_Phases_No_Thunk()
    {
        var retract = EffectTuning.ScoopRetractSpec();
        var phases = EffectTuning.ScoopRetractPhases();
        Assert.Equal(2, phases.Count);                 // NO thunk
        Assert.Equal(EffectTuning.CargoScoopRetractDirectionY, retract.DirectionY); // 18000 BACKWARD
        Assert.Equal(EffectTuning.CargoScoopDirectionX, retract.DirectionX);
        Assert.Equal("y", retract.Axis);
        Assert.Equal(2, retract.Phases!.Count);
        foreach (var p in retract.Phases)
            Assert.Equal(EffectTuning.CargoScoopRetractDirectionY, p.DirectionY);
    }

    [Fact]
    public void Deploy_Approved_Phase_Values_Match_The_Recipe()
    {
        var phases = EffectTuning.ScoopDeployPhases();
        // phase1 square 0.30 / 70ms
        Assert.Equal("square", phases[0].EffectType);
        Assert.Equal(0.30, phases[0].Magnitude, 3);
        Assert.Equal(70, phases[0].DurationMs);
        // phase2 triangle 0.14 / 2000ms @150ms
        Assert.Equal("triangle", phases[1].EffectType);
        Assert.Equal(0.14, phases[1].Magnitude, 3);
        Assert.Equal(2000, phases[1].DurationMs);
        Assert.Equal(150, phases[1].PeriodMs);
        // phase3 square 0.65 / 50ms (the thunk)
        Assert.Equal("square", phases[2].EffectType);
        Assert.Equal(0.65, phases[2].Magnitude, 3);
        Assert.Equal(50, phases[2].DurationMs);
    }

    [Fact]
    public void Retract_Approved_Phase_Values_Match_The_Recipe()
    {
        var phases = EffectTuning.ScoopRetractPhases();
        Assert.Equal(2, phases.Count);
        Assert.Equal("square", phases[0].EffectType);
        Assert.Equal(0.30, phases[0].Magnitude, 3);
        Assert.Equal(70, phases[0].DurationMs);
        Assert.Equal("triangle", phases[1].EffectType);
        Assert.Equal(0.14, phases[1].Magnitude, 3);
        Assert.Equal(2000, phases[1].DurationMs);
        Assert.Equal(150, phases[1].PeriodMs);
    }

    // ---- engine plays the timeline back-to-back ---------------------------

    [Fact]
    public void Deploy_Flag9_Plays_All_3_Phases_With_Direction_On_Each_Send()
    {
        _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: _t0);

        // Phase 0 fires immediately (square), then phase 1 at +70ms, phase 2 at +2070ms.
        var sendsPhase0 = Sends();
        Assert.Single(sendsPhase0);
        Assert.Equal("square", sendsPhase0[0].EffectType);
        Assert.Equal(606, sendsPhase0[0].CommandId);       // square is periodic -> 606

        _now = _t0 + 0.071; _engine.TickScoopTimeline();   // phase1 (triangle) now due
        var sends = Sends();
        Assert.Equal(2, sends.Count);
        Assert.Equal("triangle", sends[1].EffectType);
        Assert.Equal(606, sends[1].CommandId);             // periodic wire id
        Assert.Equal(150, sends[1].PeriodMs);
        Assert.Equal(0, sends[1].DirectionY);              // deploy FORWARD

        _now = _t0 + 2.10; _engine.TickScoopTimeline();    // ~2.07s in: phase2 (thunk) due
        sends = Sends();
        Assert.Equal(3, sends.Count);
        Assert.Equal("square", sends[2].EffectType);
        Assert.Equal(0.65, sends[2].Magnitude, 3);
        Assert.Equal(606, sends[2].CommandId);
        Assert.Equal(0, sends[2].DirectionY);              // still FORWARD
    }

    [Fact]
    public void Deploy_Flag9_All_3_Phases_Reach_Wire_In_Order_Then_Release()
    {
        // t_scoopseq runtime regression (operator-verified bug): the deployed build played
        // ONLY phase 0 (the click) and stopped — the timeline never advanced phases 1/2.
        // Regression: starting from a deploy flag transition, ALL 3 phases reach the wire
        // in order with correct durations (click -> move -> thunk), then the terminal
        // release frees the block. Driven through the real seam (HandleFlagTransition ->
        // FireScoopSequence -> TickScoopTimeline), exactly like the runtime cadence timer.
        _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: _t0);

        // Phase 0 (square 0.30/70ms) fires immediately on engage.
        Assert.Equal("square", Sends().Single().EffectType);
        Assert.Equal(70, Sends().Single().DurationMs);

        // Step exactly past each phase boundary: phase 1 (triangle) at +70ms, phase 2
        // (thunk square) at +2070ms. Each must actually appear (not stall on phase 0).
        _now = _t0 + 0.071; _engine.TickScoopTimeline();
        var sends = Sends();
        Assert.Equal(2, sends.Count);                     // the move phase MUST fire
        Assert.Equal("triangle", sends[1].EffectType);
        Assert.Equal(2000, sends[1].DurationMs);
        Assert.Equal(150, sends[1].PeriodMs);

        _now = _t0 + 2.10; _engine.TickScoopTimeline();
        sends = Sends();
        Assert.Equal(3, sends.Count);                     // the thunk MUST fire
        Assert.Equal("square", sends[2].EffectType);
        Assert.Equal(50, sends[2].DurationMs);
        Assert.Equal(0.65, sends[2].Magnitude, 3);

        // All phases ran on ONE sub-block (continuity of the gesture).
        int expectedBlock = _signals.First(s => s.EffectName == "CargoScoop").EffectBlock;
        Assert.All(sends, s => Assert.Equal(expectedBlock, s.EffectBlock));

        // Terminal release after the LAST phase's own duration (thunk 50ms -> complete at
        // ~2120ms) frees the block.
        _now = _t0 + 2.16; _engine.TickScoopTimeline();
        var release = _signals.SingleOrDefault(s => s.Operation == "release"
                                                    && s.EffectName == "CargoScoop");
        Assert.NotNull(release);
        Assert.Equal(expectedBlock, release!.EffectBlock);
        // Timeline state cleared: a later tick is a silent no-op (no resurrected phase).
        _now = _t0 + 3.0; _engine.TickScoopTimeline();
        Assert.Equal(3, Sends().Count);
    }

    [Fact]
    public void Retract_Flag9_Plays_2_Phases_All_Backward_Then_Stops()
    {
        _engine.HandleFlagTransition("CargoScoop", on: false, observedAt: _t0);

        Assert.Single(Sends());
        Assert.Equal("square", Sends()[0].EffectType);
        Assert.Equal(EffectTuning.CargoScoopRetractDirectionY, Sends()[0].DirectionY); // 18000

        _now = _t0 + 0.071; _engine.TickScoopTimeline();   // triangle now due
        var sends = Sends();
        Assert.Equal(2, sends.Count);
        Assert.Equal("triangle", sends[1].EffectType);
        Assert.Equal(EffectTuning.CargoScoopRetractDirectionY, sends[1].DirectionY); // 18000
        Assert.Equal(150, sends[1].PeriodMs);

        // No third phase: timeline complete.
        _now = _t0 + 2.5; _engine.TickScoopTimeline();
        Assert.Equal(2, Sends().Count);
    }

    // ---- gate: a rapid toggle cancels the in-flight timeline ---------------

    [Fact]
    public void Rapid_Deploy_Then_Retract_Toggle_Does_Not_Stack_Scoop_Timelines()
    {
        _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: _t0);   // deploy starts
        _engine.TickScoopTimeline();                                             // (phase0 already emitted)
        int countAfterDeploy = Sends().Count;

        // A retract comes in before the deploy's triangle has finished: the deploy
        // timeline is cancelled (gate), retract starts fresh on its own block.
        _engine.HandleFlagTransition("CargoScoop", on: false, observedAt: _t0 + 0.05);
        var sends = Sends();
        // The retract's own phase0 send is the LAST one; no deploy phases 1/2 yet.
        Assert.Equal(countAfterDeploy + 1, sends.Count);
        Assert.Equal("square", sends[^1].EffectType);
        Assert.Equal(EffectTuning.CargoScoopRetractDirectionY, sends[^1].DirectionY);

        // Advance well past where the cancelled deploy's phase2 would have landed:
        // only the retract's own 2 phases appear, never a resurrected deploy thunk.
        _now = _t0 + 2.5; _engine.TickScoopTimeline();
        sends = Sends();
        Assert.Equal(countAfterDeploy + 2, sends.Count);
        Assert.Equal("triangle", sends[^1].EffectType);
    }

    // ---- recorded overlay can edit the sequence (operator re-tune path) ----

    [Fact]
    public void Recorded_Overlay_Sequence_Can_Override_The_Whole_Timeline()
    {
        var tmp = System.IO.Path.GetTempFileName();
        try
        {
            // The operator re-tunes the deploy in-game and saves a NEW full sequence.
            var retuned = new[]
            {
                new ScoopPhase("square", 0.55, 90, WaveformPeriod.DefaultPeriodMs, "y", DirectionY: 9000),
                new ScoopPhase("triangle", 0.22, 1400, 120, "y", DirectionY: 9000),
            };
            EffectTuning.RecordDefaultScoopSequence("CargoScoopDeploy", retuned);
            EffectTuning.Overlay.Save(tmp);
            EffectTuning.ClearRecordedDefaults();
            EffectTuning.Overlay.LoadFrom(tmp);

            var deploy = EffectTuning.ScoopDeploySpec();
            Assert.Equal(2, deploy.Phases!.Count);         // overrode the 3-phase default
            Assert.Equal(0.55, deploy.Phases[0].Magnitude, 3);
            Assert.Equal(90, deploy.Phases[0].DurationMs);
            Assert.Equal(9000, deploy.Phases[0].DirectionY);
            Assert.Equal(120, deploy.Phases[1].PeriodMs);
            Assert.Equal(0.22, deploy.Phases[1].Magnitude, 3);
        }
        finally { EffectTuning.ClearRecordedDefaults(); System.IO.File.Delete(tmp); }
    }

    [Fact]
    public void Legacy_Single_Voice_Overlay_Does_Not_Clobber_Compiled_Multi_Phase_Deploy()
    {
        // t_sotgap (2026-10-16, operator-verified bug): a stale recorded-defaults.json
        // overlay carried a LEGACY SINGLE-phase CargoScoopDeploy (e.g. pre--seq
        // "ramp 0.7/500" with NO Phases list) and, because overlay-wins, silently
        // replaced the COMPILED multi-phase click->move->thunk sequence on load. That
        // single-phase shape is now treated as OBSOLETE: a multi-phase compiled default is
        // authoritative over it, so the approved 3-phase timeline wins until the overlay
        // is explicitly written as a multi-phase sequence (ffb-save --seq).
        var tmp = System.IO.Path.GetTempFileName();
        try
        {
            // The operator's stale pre--seq single voice (no Phases list).
            EffectTuning.RecordDefault("CargoScoopDeploy", "ramp", 0.7, 500, "y");
            EffectTuning.Overlay.Save(tmp);
            EffectTuning.ClearRecordedDefaults();
            EffectTuning.Overlay.LoadFrom(tmp);

            var deploy = EffectTuning.ScoopDeploySpec();
            Assert.NotNull(deploy.Phases);
            // The COMPILED 3-phase deploy wins; the stale single-phase record is ignored.
            Assert.Equal(3, deploy.Phases!.Count);
            Assert.Equal("square", deploy.Phases[0].EffectType);
        }
        finally { EffectTuning.ClearRecordedDefaults(); System.IO.File.Delete(tmp); }
    }

    [Fact]
    public void Explicit_Multi_Phase_Overlay_Overrides_Compiled_Deploy()
    {
        // A FULL multi-phase overlay (ffb-save --seq) is authoritative and replaces the
        // compiled 3-phase deploy (the operator's intended re-tune path).
        var tmp = System.IO.Path.GetTempFileName();
        try
        {
            EffectTuning.RecordDefaultScoopSequence("CargoScoopDeploy", new[]
            {
                new ScoopPhase("square", 0.55, 90, WaveformPeriod.DefaultPeriodMs, "y", DirectionY: 0),
                new ScoopPhase("triangle", 0.22, 1400, 120, "y", DirectionY: 0),
            });
            EffectTuning.Overlay.Save(tmp);
            EffectTuning.ClearRecordedDefaults();
            EffectTuning.Overlay.LoadFrom(tmp);

            var deploy = EffectTuning.ScoopDeploySpec();
            Assert.NotNull(deploy.Phases);
            Assert.Equal(2, deploy.Phases!.Count);         // the recorded 2-phase wins
            Assert.Equal(0.55, deploy.Phases[0].Magnitude, 3);
        }
        finally { EffectTuning.ClearRecordedDefaults(); System.IO.File.Delete(tmp); }
    }

    // ---- GENERALIZED timeline (t_scoopseq, any effect) --------------------

    [Fact]
    public void Any_Effect_Can_Carry_An_Overlay_Phase_Timeline_No_Rebuild()
    {
        // The operator tunes HARDEPOINTS as a 5-phase deploy timeline and adds it to
        // the overlay; the generic ForFlag path must surface it for BOTH sides —
        // deploy as recorded, retract derived via reverse+invert (no explicit record).
        var tmp = System.IO.Path.GetTempFileName();
        try
        {
            var hardpointsDeploy = new[]
            {
                new ScoopPhase("ramp", 0.30, 900, WaveformPeriod.DefaultPeriodMs, "y", DirectionY: 0),
                new ScoopPhase("triangle", 0.18, 1200, 180, "y", DirectionY: 0),
                new ScoopPhase("square", 0.55, 60, WaveformPeriod.DefaultPeriodMs, "y", DirectionY: 0),
                new ScoopPhase("constant", 0.10, 400, WaveformPeriod.DefaultPeriodMs, "y", DirectionY: 0),
                new ScoopPhase("sine", 0.25, 700, 220, "y", DirectionY: 0),
            };
            EffectTuning.RecordDefaultScoopSequence("HardpointsDeploy", hardpointsDeploy);
            EffectTuning.Overlay.Save(tmp);
            EffectTuning.ClearRecordedDefaults();
            EffectTuning.Overlay.LoadFrom(tmp);

            var deploy = EffectMap.ForFlag(6, on: true);
            Assert.NotNull(deploy);
            Assert.Equal(5, deploy!.Phases!.Count);
            Assert.Equal("ramp", deploy.Phases[0].EffectType);
            Assert.Equal(0.30, deploy.Phases[0].Magnitude, 3);
            Assert.Equal(900, deploy.Phases[0].DurationMs);

            // Retract (OFF) has no explicit record → reverse+invert of the deploy:
            // phase order flipped and directions inverted (forward 0 -> backward 18000).
            var retract = EffectMap.ForFlag(6, on: false);
            Assert.NotNull(retract);
            Assert.Equal(5, retract!.Phases!.Count);
            Assert.Equal("sine", retract.Phases[0].EffectType);            // was deploy[4]
            Assert.Equal("ramp", retract.Phases[4].EffectType);            // was deploy[0]
            Assert.Equal(18000, retract.Phases[0].DirectionY);             // flipped
            Assert.Equal(18000, retract.Phases[4].DirectionY);
        }
        finally { EffectTuning.ClearRecordedDefaults(); System.IO.File.Delete(tmp); }
    }

    [Fact]
    public void Hardpoints_Compiled_Deploy_Phases_Match_Approved_List_And_Retract_ReverseInverts()
    {
        // t_hardseq (operator approved): bit6 (Hardpoints) deploy = the 5-phase list
        // (ramp 0.20/500 hatch pump -> triangle 0.11/3900/140 mechanism vibrate ->
        // square 0.45/40 sharp click -> 0.0/280 dwell -> constant 0.20/100 soft bump),
        // axis y, dirY=0. Retract is DERIVED (reverse order + invert dirY=18000), not a
        // separately-recorded timeline.
        EffectTuning.ClearRecordedDefaults();
        var deploy = EffectMap.ForFlag(6, on: true);
        Assert.NotNull(deploy);
        Assert.Equal(5, deploy!.Phases!.Count);
        // phase order + feel types
        Assert.Equal(new[] { "ramp", "triangle", "square", "constant", "constant" },
                     deploy.Phases.Select(p => p.EffectType));
        // magnitudes / durations / period
        Assert.Equal(0.20, deploy.Phases[0].Magnitude, 3);
        Assert.Equal(500, deploy.Phases[0].DurationMs);
        Assert.Equal(0.11, deploy.Phases[1].Magnitude, 3);
        Assert.Equal(3900, deploy.Phases[1].DurationMs);
        Assert.Equal(140, deploy.Phases[1].PeriodMs);
        Assert.Equal(0.45, deploy.Phases[2].Magnitude, 3);
        Assert.Equal(40, deploy.Phases[2].DurationMs);
        Assert.Equal(0.0, deploy.Phases[3].Magnitude, 3);
        Assert.Equal(280, deploy.Phases[3].DurationMs);
        Assert.Equal(0.20, deploy.Phases[4].Magnitude, 3);
        Assert.Equal(100, deploy.Phases[4].DurationMs);
        // axis y, deploy dirY=0 FORWARD, no lateral corner
        Assert.All(deploy.Phases, p => Assert.Equal("y", p.Axis));
        Assert.All(deploy.Phases, p => Assert.Equal(0, p.DirectionY));
        Assert.All(deploy.Phases, p => Assert.Equal(0, p.DirectionX));

        // Retract/withdraw derives via ReverseInvert on the deploy (NOT a separate record).
        var retract = EffectMap.ForFlag(6, on: false);
        Assert.NotNull(retract);
        Assert.Equal(5, retract!.Phases!.Count);
        Assert.Equal(new[] { "constant", "constant", "square", "triangle", "ramp" },
                     retract.Phases.Select(p => p.EffectType));   // order reversed
        Assert.All(retract.Phases, p => Assert.Equal(18000, p.DirectionY));  // dir inverted
    }

    [Fact]
    public void ReverseInvert_Flips_Phase_Order_And_Compass_Directions()
    {
        var deploy = new[]
        {
            new ScoopPhase("square", 0.30, 70, 200, "y", DirectionX: 0, DirectionY: 0),
            new ScoopPhase("triangle", 0.14, 2000, 150, "y", DirectionX: 9000, DirectionY: 0),
            new ScoopPhase("square", 0.65, 50, 200, "y", DirectionX: 0, DirectionY: 18000),
        };
        var inverted = EffectTuning.ReverseInvert(deploy);
        Assert.Equal(3, inverted.Count);
        // order reversed
        Assert.Equal("square", inverted[0].EffectType);      // deploy[2]
        Assert.Equal("square", inverted[2].EffectType);      // deploy[0]
        // directions compass-flipped: 0<->18000, 9000<->27000
        Assert.Equal(18000, inverted[2].DirectionY);         // deploy[0].0 flipped
        Assert.Equal(27000, inverted[1].DirectionX);         // deploy[1].9000 flipped
        Assert.Equal(0, inverted[0].DirectionY);             // deploy[2].18000 flipped
    }

    [Fact]
    public void Explicit_Withdraw_Record_Beats_The_Derived_Reverse()
    {
        var tmp = System.IO.Path.GetTempFileName();
        try
        {
            var deploy = new[] { new ScoopPhase("ramp", 0.4, 500, 200, "y", DirectionY: 0) };
            var retract = new[] { new ScoopPhase("sine", 0.7, 800, 150, "y", DirectionY: 18000) };
            EffectTuning.RecordDefaultScoopSequence("GearDeploy", deploy);
            EffectTuning.RecordDefaultScoopSequence("GearRetract", retract);
            EffectTuning.Overlay.Save(tmp);
            EffectTuning.ClearRecordedDefaults();
            EffectTuning.Overlay.LoadFrom(tmp);

            var gearRetract = EffectMap.ForFlag(2, on: false);
            Assert.NotNull(gearRetract);
            var single = Assert.Single(gearRetract!.Phases!);
            Assert.Equal("sine", single.EffectType);   // explicit record wins
            Assert.Equal(18000, single.DirectionY);
        }
        finally { EffectTuning.ClearRecordedDefaults(); System.IO.File.Delete(tmp); }
    }
}

/// <summary>Focus: directional corner survives on the wire round-trip for a single
/// scoop phase (register/send/start carry the same DirectionY + DirectionEnable path
/// as the pre-existing single-spec direction coder).</summary>
public class ScoopPhaseWireDirectionTests : System.IDisposable
{
    public ScoopPhaseWireDirectionTests() => EffectTuning.ClearRecordedDefaults();
    public void Dispose() => EffectTuning.ClearRecordedDefaults();

    [Fact]
    public void Single_Scoop_Phase_Signal_Carries_DirectionY_To_The_Wire()
    {
        // A phase built through the engine's emitter carries its DirectionY; the wire
        // layer (SignalToCommand, Sdk) already turns that + DirectionEnable into bytes.
        var engine = new EffectEngine(scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.HandleFlagTransition("CargoScoop", on: false, observedAt: 0.0);

        // Retract default: send carries 18000 (backward) — proves the engine threads
        // the phase's DirectionY onto the send signal.
        var send = signals.First(s => s.Operation == "send");
        Assert.Equal(EffectTuning.CargoScoopRetractDirectionY, send.DirectionY);
        Assert.Equal(0, send.DirectionX);
    }
}