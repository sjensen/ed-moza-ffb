// t_90bac8f4: the MOZA-native FSD-charge recipe voice (periodic electricity/rotor
// buzz during charge, replicated from docs/live-test-observations.md) + the jump
// ramp kick at FSDJump, plus the scope-added gear (landing-gear limit stop) and hardpoint-deploy
// one-shot pulses. The charge voice is keyed to journal StartJump/FSDCharge AND the
// Status flag FsdCharging (bit17) — the journal file was observed stalling on disk
// (2026-10-15 10:44:12) while Status.json kept updating, so the flag transition is
// the reliable engage/release path; the kick (FSDJump) is journal-keyed and inherits
// journal flush latency (documented WATCH item).

using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

public class FsdChargeVoiceTests
{
    private const string ChargeName = "__fsd_charge";

    private static (EffectEngine engine, List<Signal> signals) Rig()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals);
    }

    private static Signal Send(IReadOnlyList<Signal> signals)
        => signals.First(s => s.Operation == "send");

    [Fact]
    public void StartJump_Engages_Continuous_Periodic_ChargeBuzz()
    {
        var (engine, signals) = Rig();

        var start = engine.HandleJournalEvent("StartJump", observedAt: 0.0);

        Assert.NotNull(start);
        Assert.Equal("start", start!.Operation);
        Assert.Equal(3, signals.Count);   // register + send + start
        var send = Send(signals);
        Assert.Equal(ChargeName, send.EffectName);
        Assert.Equal("sine", send.EffectType);   // periodic electricity/rotor buzz
        Assert.Equal(0.13, send.Magnitude);        // t_fsdbuzz subtle buzz, < 0.20
        Assert.Equal(50, send.PeriodMs);            // t_fsdchargesweep: starts at 20Hz (50ms), accelerating
        Assert.Equal("both", send.Axis);
        Assert.Equal(60000, send.DurationMs);    // continuous 60s hold, released by FSDJump/OFF
        Assert.Equal(606, send.CommandId);       // periodic parameter send
        Assert.True(engine.ActiveBlocks().ContainsKey(ChargeName));
    }

    [Fact]
    public void FSDCharge_Journal_Engages_ChargeBuzz()
    {
        var (engine, signals) = Rig();

        engine.HandleJournalEvent("FSDCharge", observedAt: 0.0);
        var send = Send(signals);

        Assert.Equal(ChargeName, send.EffectName);
        Assert.Equal("sine", send.EffectType);
        Assert.True(engine.ActiveBlocks().ContainsKey(ChargeName));
    }

    [Fact]
    public void FsdCharging_Flag_On_Engages_And_Off_Releases_Same_Block()
    {
        var (engine, signals) = Rig();

        var on = engine.HandleFlagTransition("FsdCharging", on: true, observedAt: 0.0);
        Assert.NotNull(on);
        Assert.Equal("start", on!.Operation);
        Assert.Equal(ChargeName, Send(signals).EffectName);
        Assert.True(engine.ActiveBlocks().ContainsKey(ChargeName));

        var off = engine.HandleFlagTransition("FsdCharging", on: false, observedAt: 5.0);
        Assert.NotNull(off);
        Assert.Equal("release", off!.Operation);
        Assert.Equal(on.EffectBlock, off.EffectBlock);   // same block released
        Assert.Empty(engine.ActiveBlocks());
    }

    [Fact]
    public void FSDJump_Releases_Charge_And_Fires_End_Kick()
    {
        // t_27ed2bd6 (operator 2026-10-19): the FSDJump cause immediately releases the held
        // charge AND fires the END-kick at FSDJump — NO added delay (the 5s is the ENTRY's).
        // Driven deterministically via the fake clock + TickDelayedOneShots seam.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.HandleJournalEvent("StartJump", observedAt: 0.0);
        int chargeBlock = engine.ActiveBlocks()[ChargeName];
        signals.Clear();

        engine.HandleJournalEvent("FSDJump", observedAt: 5.0);

        // release (same block) is immediate, and so is the END kick — both at t=5s.
        Assert.Equal("release", signals[0].Operation);
        Assert.Equal(chargeBlock, signals[0].EffectBlock);
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == "FSDJump");
        Assert.Empty(engine.ActiveBlocks());   // charge released, kick already landed

        var send = signals.Where(s => s.Operation == "send").Last();
        Assert.Equal("ramp", send.EffectType);     // v3.2 soft->hard RAMP build
        Assert.Equal(0.85, send.Magnitude);
        Assert.Equal(800, send.DurationMs);
        Assert.Equal(0, send.DirectionY);          // FRONT (arrival surge)
        Assert.Equal(605, send.CommandId);         // ramp parameter send (605)
    }

    [Fact]
    public void FSDJump_End_Kick_Is_Ramp_0_85_Y_Dir0_800()
    {
        // t_27ed2bd6 acceptance (2026-10-19): FSDJump END kick = RAMP 0->0.85 / Y /
        // dir(0,0)=FRONT / 800ms — DECOUPLED from the hyperspace ENTRY (rear/5000ms),
        // and fires AT FSDJump with NO added delay. The engine encodes a ramp send as
        // start=0,end=magnitude on command 605 (UNIDIRECTIONAL — never square 604, which
        // is bidirectional).
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.HandleJournalEvent("FSDJump", observedAt: 0.0);
        var send = signals.First(s => s.Operation == "send");
        Assert.Equal("ramp", send.EffectType);
        Assert.Equal(0.85, send.Magnitude);     // end value; ramp builds 0->0.85
        Assert.Equal(800, send.DurationMs);
        Assert.Equal("y", send.Axis);
        Assert.Equal(0, send.DirectionY);       // FRONT (arrival surge pushes forward)
        Assert.Equal(0, send.DirectionX);
        Assert.Equal(605, send.CommandId);      // ramp=605
    }

    [Fact]
    public void FSDJump_Without_Charge_Still_Fires_End_Kick()
    {
        // t_27ed2bd6 (2026-10-19): the bare FSDJump END kick fires IMMEDIATELY at FSDJump
        // (no added delay); register+send+start land right away — NO pending landfall.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        engine.HandleJournalEvent("FSDJump", observedAt: 0.0);
        Assert.Equal(3, signals.Count);                 // register+send+start now
        Assert.DoesNotContain(signals, s => s.Operation == "release");
        Assert.Equal("ramp", signals.First(s => s.Operation == "send").EffectType);
        // nothing left pending — no later landfall
        signals.Clear();
        now += 10.0;
        engine.TickDelayedOneShots();
        Assert.Empty(signals);
    }

    [Fact]
    public void Journal_And_Flag_Both_Engage_On_Single_Block()
    {
        // Journal StartJump AND Status FsdCharging:ON may both arrive around the
        // same charge; the voice must engage ONCE on one block, no double-allocation.
        var (engine, signals) = Rig();

        engine.HandleJournalEvent("StartJump", observedAt: 0.0);
        signals.Clear();
        var second = engine.HandleFlagTransition("FsdCharging", on: true, observedAt: 0.1);

        Assert.Null(second);                             // no re-register, no duplicate
        Assert.Single(engine.ActiveBlocks());
        Assert.Equal(ChargeName, engine.ActiveBlocks().Keys.Single());
        Assert.Empty(signals);                           // steady re-engage emits nothing
    }

    [Fact]
    public void FSDCharge_Override_Tunes_Charge_Voice()
    {
        var (engine, signals) = Rig();
        engine.SetEffectOverrides(new[] { new EffectSpec("FSDCharge", "square", 0.7, 0, "y", Continuous: true) });

        engine.HandleJournalEvent("StartJump", observedAt: 0.0);
        var send = Send(signals);

        Assert.Equal(ChargeName, send.EffectName);   // still the recipe voice…
        Assert.Equal("square", send.EffectType);     // …but tuned via the FSDCharge knob
        Assert.Equal(0.7, send.Magnitude);
        Assert.Equal("y", send.Axis);
    }

    [Fact]
    public void StartJump_Suppressed_While_In_SRV()
    {
        var engine = new EffectEngine(modeProvider: () => VehicleMode.Srv);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        var result = engine.HandleJournalEvent("StartJump", observedAt: 0.0);

        Assert.Null(result);
        Assert.Empty(signals);
        Assert.Equal(1, engine.DroppedNoEffect);
        Assert.Empty(engine.ActiveBlocks());
    }

    [Fact]
    public void FSDJump_Respects_Override_For_End_Kick()
    {
        // t_27ed2bd6 (2026-10-19): the FSDJump END kick fires IMMEDIATELY — no added delay —
        // EVEN when overridden (only the hyperspace ENTRY carries the 5s). Driven
        // deterministically via the fake clock seam.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetEffectOverrides(new[] { new EffectSpec("FSDJump", "square", 0.9, 200, "y") });

        engine.HandleJournalEvent("FSDJump", observedAt: 0.0);
        var send = signals.First(s => s.Operation == "send");
        Assert.Equal("square", send.EffectType);
        Assert.Equal(0.9, send.Magnitude);
        Assert.Equal(200, send.DurationMs);
    }
}

public class GearAndHardpointPulseTests
{
    private static (EffectEngine engine, List<Signal> signals) Rig()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals);
    }

    [Fact]
    public void Gear_Deploy_And_Retract_Are_Multi_Phase_Forward_Travel_Lock_Thunk()
    {
        // t_gearseq3 (v3.3, operator FINAL): gear deploy = mechanism travel (triangle
        // 0.11 / 4500ms @165ms ~6Hz) ending in an END-STOP LOCK THUNK (constant 0.32 /
        // 60ms, 604 UNIDIRECTIONAL). Retract is the SAME forward timeline (both-ways-
        // forward) — NOT the old ReverseInvert 18000 BACKWARD flip. Status bit2 trigger.
        var (engine, signals) = Rig();

        var start = engine.HandleFlagTransition("Gear", on: true, observedAt: 0.0);

        Assert.NotNull(start);
        Assert.Equal(3, signals.Count);   // register+send+start, first phase of the timeline
        var send = signals.First(s => s.Operation == "send");
        Assert.Equal("triangle", send.EffectType);      // mechanism travel
        Assert.Equal(0.11, send.Magnitude);
        Assert.Equal(4500, send.DurationMs);            // ~4.5s gear travel
        Assert.Equal(165, send.PeriodMs);               // ~6Hz
        Assert.Equal("y", send.Axis);
        Assert.Equal(EffectTuning.GearDeployDirectionY, send.DirectionY);   // 0 FORWARD
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Value == send.EffectBlock);
        // gear retract (bit2 OFF) fires the SAME forward timeline — NOT reverse+inverted.
        var off = EffectMap.ForFlag(2, on: false);
        Assert.NotNull(off);
        var offPhases = off!.Phases!;
        Assert.NotEmpty(offPhases);
        Assert.Equal("triangle", offPhases[0].EffectType);
        Assert.Equal(4500, offPhases[0].DurationMs);
        Assert.Equal(EffectTuning.GearDeployDirectionY, offPhases[0].DirectionY);  // 0 FORWARD (NO flip)
        // The second (LOCK THUNK) phase is CONSTANT (604 unidirectional) — never square.
        Assert.Equal("constant", offPhases[1].EffectType);
        Assert.Equal(EffectTuning.GearThunkDirectionY, offPhases[1].DirectionY);   // 0 FORWARD
        Assert.Equal(0.32, offPhases[1].Magnitude, 3);
        Assert.Equal(60, offPhases[1].DurationMs);
    }

    [Fact]
    public void Hardpoint_Deploy_And_Retract_Are_Multi_Phase_Sequences()
    {
        // t_hardseq (2026-10-16): hardpoints deploy/retract are the approved MULTI-PHASE
        // feel, NOT a single vibration+thunk. Deploy (bit6 ON) = the 5-phase sequence on
        // Y; retract (bit6 OFF) = reverse+invert derived variant on Y (18000). NO
        // weapon-fire recoil (fired-verify 2026-10-15). Driven by Status.json flag bit6.
        var (engine, signals) = Rig();

        var deploy = engine.HandleFlagTransition("Hardpoints", on: true, observedAt: 0.0);
        Assert.NotNull(deploy);
        var deploySpec = EffectMap.ForFlag(6, on: true);
        Assert.Equal(5, deploySpec!.Phases!.Count);
        var dSend = signals.First(s => s.Operation == "send");
        Assert.Equal("ramp", dSend.EffectType);       // hatch-pump ramp opens the feel
        Assert.Equal(500, dSend.DurationMs);
        Assert.Equal("y", dSend.Axis);                // single-Y (approved), dirY 0 FORWARD
        Assert.Equal(0, dSend.DirectionY);

        signals.Clear();
        var retract = engine.HandleFlagTransition("Hardpoints", on: false, observedAt: 1.0);
        Assert.NotNull(retract);
        var retractSpec = EffectMap.ForFlag(6, on: false);
        Assert.Equal(5, retractSpec!.Phases!.Count);
        var rSend = signals.First(s => s.Operation == "send");
        Assert.Equal("constant", rSend.EffectType);   // reverse of the known bump
        Assert.Equal("y", rSend.Axis);
        Assert.Equal(18000, rSend.DirectionY);        // derived reverse+invert BACKWARD
    }
}

[Collection("SwayCollection")]
public class SpaceTurbulenceVoiceTests
{
    private const string ChargeName = "__fsd_charge";
    private const string TurbulenceXName = "__space_turbulence_x";
    private const string TurbulenceYName = "__space_turbulence_y";

    private static (EffectEngine engine, List<Signal> signals) Rig()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals);
    }

    private static IReadOnlyDictionary<string, object> Jump(string type)
        => new Dictionary<string, object> { ["JumpType"] = type };

    [Fact]
    public void Hyperspace_StartJump_Fires_Entry_Jolt_Then_Two_Voice_Figure8_Sway()
    {
        // t_90bac8f4 + t_hyperspace + t_hyperspaceLissajous (2026-10-16): StartJump
        // (Hyperspace) fires the charge buzz, a brief one-shot hyperspace-ENTRY jolt, and
        // the tunnel sway — TWO independent periodic voices (X at f, Y at 2f) tracing a
        // sideways-8 on TWO blocks. v3.6 (t_fsdkickdelay): the ENTRY jolt is DEFERRED
        // 3000ms (operator 'wait 3 sec then fire') — the charge + sway stay immediate, the
        // entry ramp lands after the delay. Driven deterministically via the fake clock.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        var start = engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Hyperspace"));

        Assert.NotNull(start);
        // t_hyperspace_sway_defer (2026-10-27): ONLY the charge buzz fires immediately
        // (3 signals) — the tunnel sway AND the entry jolt are BOTH deferred to witchspace
        // entry ~FsdEntryKickDelayMs later.
        Assert.Equal(3, signals.Count);
        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Single(sends);
        Assert.DoesNotContain(signals, s => s.EffectName == "__hyperspace_entry");
        Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceXName);
        Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceYName);

        // Charge buzz (t_fsdbuzz): low amplitude, high-frequency, symmetrical.
        var charge = sends.Single(s => s.EffectName == ChargeName);
        Assert.Equal("sine", charge.EffectType);
        Assert.Equal(0.13, charge.Magnitude);
        Assert.Equal(50, charge.PeriodMs);   // t_fsdchargesweep: starts at 20Hz (50ms), accelerating

        // Land the DEFERRED entry jolt AND tunnel sway together at the ~5s witchspace
        // entry (t_hyperspace_sway_defer). The sideways-8 sway is TWO voice sends on TWO
        // blocks — X (lateral) and Y (longitudinal).
        now += EffectTuning.FsdEntryKickDelayMs / 1000.0;
        engine.TickDelayedOneShots();
        var allSends = signals.Where(s => s.Operation == "send").ToList();
        var turbX = TurbulenceSendX(allSends);
        var turbY = TurbulenceSendY(allSends);
        // (a) BOTH axes present, each on its own block (whole figure, no diagonal).
        Assert.Equal("sine", turbX.EffectType);
        Assert.Equal("sine", turbY.EffectType);
        Assert.Equal("x", turbX.Axis);
        Assert.Equal("y", turbY.Axis);
        Assert.NotEqual(turbX.EffectBlock, turbY.EffectBlock);
        // (b) correct per-axis directions: X lateral inward (9000), Y forward (0).
        Assert.Equal(9000, turbX.DirectionX);
        Assert.Equal(0, turbY.DirectionY);
        // (c) operator feel candidates (~0.22 magnitude, ~1800ms slow-axis period).
        Assert.Equal(EffectTuning.SpaceTurbulenceMagnitude, turbX.Magnitude);
        Assert.Equal(EffectTuning.SpaceTurbulenceMagnitude, turbY.Magnitude);
        Assert.Equal(EffectTuning.SpaceTurbulencePeriodMs, turbX.PeriodMs);   // X at f
        Assert.Equal(EffectTuning.SpaceTurbulencePeriodMs / 2, turbY.PeriodMs); // Y at 2f
        // (d) both continuous, held through the tunnel.
        Assert.Equal(60000, turbX.DurationMs);
        Assert.Equal(60000, turbY.DurationMs);
        Assert.True(engine.ActiveBlocks().ContainsKey(ChargeName));
        Assert.True(engine.ActiveBlocks().ContainsKey(TurbulenceXName));
        Assert.True(engine.ActiveBlocks().ContainsKey(TurbulenceYName));
        Assert.NotEqual(engine.ActiveBlocks()[ChargeName], engine.ActiveBlocks()[TurbulenceXName]);

        // The hyperspace ENTRY jolt landed WITH the sway (t_hyperspace_sway_defer):
        // RAMP 0->0.85/Y/dir(0,18000)=REAR/800. t_27ed2bd6 (2026-10-19): entry delay 5000ms
        // (was 3000), ramp build 800ms (was 600) — REAR push preserved.
        var entry = allSends.Single(s => s.EffectName == "__hyperspace_entry");
        Assert.Equal("ramp", entry.EffectType);
        Assert.Equal(0.85, entry.Magnitude);
        Assert.Equal(800, entry.DurationMs);
        Assert.Equal("y", entry.Axis);
        Assert.Equal(0, entry.DirectionX);   // centered
        Assert.Equal(18000, entry.DirectionY);   // REAR (soft->hard push to the rear)
    }

    [Fact]
    public void SupercruiseEntry_Fires_Shared_Firm_Y_Kick()
    {
        // t_fsdentryexit + operator FINAL v3.2 (2026-10-17): FSD ENTRY should feel the SAME
        // whether hyperspace or supercruise ('entering FSD should do the same').
        // SupercruiseEntry (in-system/low-wake) fires the RAMP 0->0.85/Y/dir(0,18000)=REAR/
        // 600ms kick, standing alone (no ∞-sway in supercruise). Replaced the v3.1
        // 0.65/800.
        var (engine, signals) = Rig();

        var start = engine.HandleJournalEvent("SupercruiseEntry", observedAt: 0.0);

        Assert.NotNull(start);
        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Single(sends);   // just the kick — no sway, no charge
        var kick = sends[0];
        Assert.Equal(EffectTuning.FsdEntryKickType, kick.EffectType);
        Assert.Equal(EffectTuning.FsdEntryKickMagnitude, kick.Magnitude);
        Assert.Equal(EffectTuning.FsdEntryKickDurationMs, kick.DurationMs);
        Assert.Equal(EffectTuning.FsdEntryKickAxis, kick.Axis);
        Assert.Equal(18000, kick.DirectionY);   // REAR (soft->hard push to the rear)
        Assert.Equal(0, kick.DirectionX);
        Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceXName));
        Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceYName));
    }

    [Fact]
    public void SupercruiseExit_Fires_Opposite_Direction_Kick()
    {
        // t_fsdentryexit + operator FINAL v3.2 (2026-10-17): FSD EXIT (SupercruiseExit drop-out)
        // fires the OPPOSITE-direction kick — RAMP 0->0.85/Y/dir(0,0)=FRONT/600ms (do the
        // opposite dir for exit). Replaced the v3.1 0.65/800.
        var (engine, signals) = Rig();

        var start = engine.HandleJournalEvent("SupercruiseExit", observedAt: 0.0);

        Assert.NotNull(start);
        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Single(sends);   // just the exit kick
        var kick = sends[0];
        Assert.Equal(EffectTuning.FsdExitKickType, kick.EffectType);
        Assert.Equal(EffectTuning.FsdExitKickMagnitude, kick.Magnitude);
        Assert.Equal(EffectTuning.FsdExitKickDurationMs, kick.DurationMs);
        Assert.Equal(EffectTuning.FsdExitKickAxis, kick.Axis);
        Assert.Equal(0, kick.DirectionY);   // opposite dir (FRONT)
        Assert.Equal(0, kick.DirectionX);
    }

    private static Signal TurbulenceSendX(IReadOnlyList<Signal> sends)
        => sends.Single(s => s.EffectName == TurbulenceXName);

    private static Signal TurbulenceSendY(IReadOnlyList<Signal> sends)
        => sends.Single(s => s.EffectName == TurbulenceYName);

    [Fact]
    public void Supercruise_StartJump_Does_Not_Engage_Turbulence()
    {
        // Supercruise vs Hyperspace are NOT identical — the turbulence sway is
        // hyperspace-only. A supercruise start engages ONLY the charge buzz.
        var (engine, signals) = Rig();

        engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Supercruise"));

        Assert.Equal(3, signals.Count);   // charge only
        Assert.All(signals, s => Assert.Equal(ChargeName, s.EffectName));
        Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceXName);
        Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceYName);
        Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceXName));
        Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceYName));
    }

    [Fact]
    public void StartJump_Without_JumpType_Does_Not_Engage_Turbulence()
    {
        // LiveBridge only forwards JumpType when the journal line carries it.
        var (engine, signals) = Rig();

        engine.HandleJournalEvent("StartJump", observedAt: 0.0);

        Assert.Equal(3, signals.Count);   // charge only
        Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceXName);
        Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceYName);
    }

    [Fact]
    public void FSDJump_Releases_Both_Turbulence_Voices_And_Fires_End_Kick()
    {
        // t_hyperspaceLissajous: on tunnel exit (FSDJump) BOTH sway voices release
        // together — the figure releases whole, no single-axis force left stuck — then the
        // FSDJump END kick fires. t_27ed2bd6 (2026-10-19): the END kick fires AT FSDJump
        // (NO added delay, FRONT dirY 0) — the RELEASES and the kick land together.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Hyperspace"));
        // t_hyperspace_sway_defer: land the deferred tunnel sway so both axes are engaged
        // (with the entry jolt) before the FSDJump arrival tests their release.
        now += EffectTuning.FsdEntryKickDelayMs / 1000.0;
        engine.TickDelayedOneShots();
        int turbXBlock = engine.ActiveBlocks()[TurbulenceXName];
        int turbYBlock = engine.ActiveBlocks()[TurbulenceYName];
        signals.Clear();

        var kick = engine.HandleJournalEvent("FSDJump", observedAt: 5.0);
        Assert.NotNull(kick);   // t_27ed2bd6: the end-kick fires at FSDJump — primary returned

        // BOTH voice releases (charge + turbulence X + turbulence Y) and the END kick land.
        var releases = signals.Where(s => s.Operation == "release").ToList();
        Assert.Contains(releases, r => r.EffectName == TurbulenceXName && r.EffectBlock == turbXBlock);
        Assert.Contains(releases, r => r.EffectName == TurbulenceYName && r.EffectBlock == turbYBlock);
        Assert.Contains(releases, r => r.EffectName == ChargeName);
        // No voice left stuck: both turbulence axes released, charge released.
        Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceXName));
        Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceYName));
        Assert.False(engine.ActiveBlocks().ContainsKey(ChargeName));

        // The END kick fired immediately — FRONT 800ms ramp, no pending END-kick landfall.
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectType == "ramp" && s.Magnitude == 0.85 && s.DirectionY == 0 && s.EffectName == "FSDJump");
    }

    [Fact]
    public void FsdCooldown_Buzz_Decelerates_Then_Holds_Until_Release()
    {
        // t_fsdcooldown: a light hum that starts FAST and winds SLOWER over the cooldown,
        // anchored to ELAPSED time since the flag turned ON (the cooldown duration is
        // variable — no fixed ramp), held until the flag clears. Deterministic: the sweep
        // timer is disabled (interval 0) and driven manually via the internal tick seam.
        double now = 0.0;
        var engine = new EffectEngine(() => now, fsdCooldownSweepInterval: System.TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        engine.HandleFlagTransition("FsdCooldown", on: true, observedAt: 0.0);
        var send = signals.Single(s => s.Operation == "send" && s.EffectName == "FsdCooldown");
        Assert.Equal("sine", send.EffectType);
        Assert.Equal(0.04, send.Magnitude);      // tuned 2026-10-16: 0.09->0.055->0.04
        Assert.Equal("x", send.Axis);
        Assert.Equal(9000, send.DirectionX);      // t_xdirdefault: X renders
        Assert.Equal(60000, send.DurationMs);     // continuous keep-alive hold window (released on flag OFF)
        Assert.Equal(30, send.PeriodMs);          // fast buzz at t0

        // Decelerates: at elapsed 1s the period climbs toward the slow settle.
        now = 1.0;
        engine.TickFsdCooldownSweep();
        int p1 = signals.Where(s => s.Operation == "send" && s.EffectName == "FsdCooldown").Last().PeriodMs;
        Assert.True(p1 > 30, $"period must start decelerating immediately (got {p1}ms)");

        // Hold: past the ~3.5s reference window the period settles and stays put.
        now = 4.0;
        engine.TickFsdCooldownSweep();
        int settle = signals.Where(s => s.Operation == "send" && s.EffectName == "FsdCooldown").Last().PeriodMs;
        Assert.Equal(90, settle);                 // tuned 2026-10-16: settle 200->90 (no rock)
        now = 10.0;
        engine.TickFsdCooldownSweep();
        int later = signals.Where(s => s.Operation == "send" && s.EffectName == "FsdCooldown").Last().PeriodMs;
        Assert.Equal(90, later);                  // holds the slow hum while still set

        // The sweep never re-registers a new block — the voice stays on ONE block.
        Assert.Single(engine.ActiveBlocks().Where(kv => kv.Key == "FsdCooldown"));

        // Flag clears -> release to silence.
        engine.HandleFlagTransition("FsdCooldown", on: false, observedAt: now);
        Assert.False(engine.ActiveBlocks().ContainsKey("FsdCooldown"));
    }

    [Fact]
    public void FsdCharge_Buzz_Accelerates_Smoothly_Then_Holds_Until_Release()
    {
        // t_fsdchargesweep: the charge voice builds smoothly 20Hz->60Hz (period 50ms ->
        // 17ms) over the ~5s charge window, then HOLDS at 60Hz until the charge clears.
        // SMOOTH (continuous interpolation, not stepped) and anchored to ELAPSED time
        // since the charge turned ON. Deterministic: sweep timer disabled (interval 0),
        // driven manually via the internal tick seam (same pattern as the cooldown).
        double now = 0.0;
        var engine = new EffectEngine(() => now, fsdChargeSweepInterval: System.TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        engine.HandleFlagTransition("FsdCharging", on: true, observedAt: 0.0);
        var charge = signals.Single(s => s.Operation == "send" && s.EffectName == "__fsd_charge");
        Assert.Equal("sine", charge.EffectType);
        Assert.Equal(0.13, charge.Magnitude);      // t_fsdbuzz subtle buzz, under 0.20
        Assert.Equal("both", charge.Axis);         // symmetric on both axes
        Assert.Equal(60000, charge.DurationMs);    // continuous hold, released on flag OFF
        Assert.Equal(50, charge.PeriodMs);         // start = 20Hz (accel build begins here)

        int causesAtEngage = engine.TotalCauses;

        // SMOOTH ACCELERATION: across the 5s window the period ramps DOWN continuously.
        List<int> seen = new();
        for (int step = 1; step <= 6; step++)   // sample at 1s..6s
        {
            now = step;
            engine.TickFsdChargeSweep();
            seen.Add(signals.Where(s => s.Operation == "send" && s.EffectName == "__fsd_charge")
                            .Last().PeriodMs);
        }
        // Monotone decrease (never steps back UP) and strictly finer than the coarse 40ms
        // that the old static recipe would produce — the sweep intermediate value proves
        // it is smoothing through the window, not stuck at the start period.
        Assert.Equal(seen.OrderByDescending(x => x), seen);
        Assert.True(seen[0] is > 17 and < 50, $"must start mid-build (got {seen[0]}ms)");
        Assert.True(seen[^1] is >= 17 and < 50, $"must approach the 60Hz hold by ~5s (got {seen[^1]}ms)");

        // HOLDS at 60Hz once spooled: past the ~5s reference window the period settles.
        now = 8.0;
        engine.TickFsdChargeSweep();
        int settled = signals.Where(s => s.Operation == "send" && s.EffectName == "__fsd_charge")
                             .Last().PeriodMs;
        Assert.Equal(17, settled);                // 60Hz hold while still charging
        now = 12.0;
        engine.TickFsdChargeSweep();
        Assert.Equal(17, signals.Where(s => s.Operation == "send" && s.EffectName == "__fsd_charge")
                                .Last().PeriodMs);

        // Sweep re-sends are NOT new causes: TotalCauses must not have grown across all
        // the manual sweep ticks above (the "&&" barrier — a real charge cause is ONE).
        Assert.Equal(causesAtEngage, engine.TotalCauses);

        // Never re-registered a new block: the voice stays on ONE block.
        Assert.Single(engine.ActiveBlocks().Where(kv => kv.Key == "__fsd_charge"));

        // Charge completes -> release to silence.
        engine.HandleFlagTransition("FsdCharging", on: false, observedAt: now);
        Assert.False(engine.ActiveBlocks().ContainsKey("__fsd_charge"));
    }
}
