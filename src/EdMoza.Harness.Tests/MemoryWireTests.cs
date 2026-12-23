// M3-MEM-WIRE: harness-side tests for the memory-motion wire — the journal-driven
// vehicle lock, the haptic-conditioning stage, the continuous engine path, the
// sample-source seam, and the ticker bridge. All run headless (no game, no stick,
// no Windows attach): the memory stack is exercised via a scripted source + clock.

using System.Collections.Generic;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

/// <summary>Shared sample builder for the seven canonical channels.</summary>
public class MemoryWireFixtures
{
    public static MemorySample Sample(double t, double surge, double speed = 0.0, double roll = 0.0)
        => new MemorySample(t, VehicleMode.Ship, speed, surge, 0.0, 0.0, roll, 0.0, 0.0);

    // v3.4: an SRV-mode sample (same shape as Ship but the pointer set is the SRV's).
    public static MemorySample SrvSample(double t, double surge, double speed = 0.0, double roll = 0.0)
        => new MemorySample(t, VehicleMode.Srv, speed, surge, 0.0, 0.0, roll, 0.0, 0.0);
}

/// <summary>Journal-driven Ship/SRV lock (PRD §2, §8 + research §4.2).</summary>
public class VehicleModeTrackerTests
{
    [Fact]
    public void Default_Is_Ship()
    {
        Assert.Equal(VehicleMode.Ship, new VehicleModeTracker().Current);
    }

    [Fact]
    public void LaunchSRV_Tracks_SRV()
    {
        var t = new VehicleModeTracker();
        t.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, t.Current);
    }

    [Fact]
    public void Embark_SrvTrue_Tracks_SRV_Without_LaunchSRV()
    {
        // Re-boarding an ALREADY DEPLOYED SRV emits Embark SRV=true and NO LaunchSRV.
        // Before this was handled the tracker stayed on Ship, the SRV read used the
        // ship pointer set and every motion channel read NaN (2026-12-22 live bug:
        // Embark SRV=true at 03:42 and 03:44, no LaunchSRV anywhere in that file).
        var t = new VehicleModeTracker();
        t.HandleEvent("LoadGame");
        Assert.Equal(VehicleMode.Ship, t.Current);
        t.HandleEvent("Embark", srv: true);
        Assert.Equal(VehicleMode.Srv, t.Current);
    }

    [Fact]
    public void Embark_SrvFalse_Returns_To_Ship()
    {
        var t = new VehicleModeTracker();
        t.HandleEvent("Embark", srv: true);
        Assert.Equal(VehicleMode.Srv, t.Current);
        t.HandleEvent("Embark", srv: false);
        Assert.Equal(VehicleMode.Ship, t.Current);
    }

    [Fact]
    public void Embark_Without_SrvFlag_Leaves_Mode_Unchanged()
    {
        var t = new VehicleModeTracker();
        t.HandleEvent("Embark", srv: true);
        t.HandleEvent("Embark");           // no flag: proves nothing, must not flip
        Assert.Equal(VehicleMode.Srv, t.Current);
    }

    [Fact]
    public void Docked_Returns_To_Ship()
    {
        var t = new VehicleModeTracker();
        t.HandleEvent("LaunchSRV");
        t.HandleEvent("Docked");
        Assert.Equal(VehicleMode.Ship, t.Current);
    }

    [Fact]
    public void DockSRV_Returns_To_Ship()
    {
        // t_6f00a5e7: recalling + boarding the SRV (DockSRV) is journal evidence the
        // operator is back in the ship, so ship-class events are live again after it.
        var t = new VehicleModeTracker();
        t.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, t.Current);
        t.HandleEvent("DockSRV");
        Assert.Equal(VehicleMode.Ship, t.Current);
    }

    [Fact]
    public void Unrelated_Event_Leaves_Mode_Unchanged()
    {
        var t = new VehicleModeTracker();
        t.HandleEvent("Undocked");   // still Ship from the start
        Assert.Equal(VehicleMode.Ship, t.Current);
        t.HandleEvent("LaunchSRV");
        t.HandleEvent("DockingRequested");
        Assert.Equal(VehicleMode.Srv, t.Current);   // only explicit journal evidence flips it
    }

    [Fact]
    public void Null_Event_Is_Ignored()
    {
        var t = new VehicleModeTracker();
        t.HandleEvent(null);
        t.HandleEvent("");
        Assert.Equal(VehicleMode.Ship, t.Current);
    }

    // t_5122906f (chief 2026-09-28 empirical evidence, dismissed-ship-during-SRV):
    // The ship being dismissed while the operator stays in the SRV emits ship-class
    // events (Liftoff/Touchdown with PlayerControlled:false, SAASignalsFound scanner
    // noise) WHILE the operator is still in the SRV. The mode indicator must stay SRV
    // through that whole window; only EXPLICIT vehicle evidence flips it (LaunchSRV ->
    // SRV; Docked/LoadGame/Loadout/StartUp -> Ship). Do NOT treat any Liftoff/GearUp/
    // GearDown/Touchdown/Atmosphere event as a vehicle change.
    [Fact]
    public void Dismissed_Ship_Events_Do_Not_Flip_The_SRV_Mode()
    {
        var t = new VehicleModeTracker();
        Assert.Equal(VehicleMode.Ship, t.Current);

        // 21:13:35 operator enters SRV.
        t.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, t.Current);

        // Ship dismissed + takes off while operator STILL in SRV (PlayerControlled:false).
        t.HandleEvent("Liftoff");
        Assert.Equal(VehicleMode.Srv, t.Current);   // Liftoff (ship-class) must not leave SRV
        t.HandleEvent("SAASignalsFound");
        Assert.Equal(VehicleMode.Srv, t.Current);   // scanner noise must not leave SRV
        t.HandleEvent("Touchdown");
        Assert.Equal(VehicleMode.Srv, t.Current);   // Touchdown (ship-class) must not leave SRV

        // Ship lands elsewhere; operator still in the SRV. Mode unchanged.
        t.HandleEvent("GearDown");
        t.HandleEvent("GearUp");
        Assert.Equal(VehicleMode.Srv, t.Current);   // gear events must not leave SRV

        // Only explicit reboard evidence returns to Ship.
        t.HandleEvent("Docked");
        Assert.Equal(VehicleMode.Ship, t.Current);
    }
}

/// <summary>The haptic stage: raw motion -> BOUNDED stick force (PRD §4b #3).</summary>
public class HapticConditionerTests
{
    [Fact]
    public void Below_Threshold_Is_Silent()
    {
        // Defaults: threshold 0.15 G — idle drift must not engage the stick.
        var c = new HapticConditioner(MemoryForceConfig.Defaults());
        var f = c.Step(MemoryWireFixtures.Sample(1.0, 0.05), 1.0);
        Assert.True(f.IsSilent);
        Assert.False(f.Engaged);
        Assert.Equal(0.0, f.Magnitude);
        Assert.Equal("both", f.Axis);
    }

    [Fact]
    public void NaN_Channel_Is_Silent()
    {
        // A sanity-gated / stale read (NaN) must read as "no signal", never garbage.
        var c = new HapticConditioner(MemoryForceConfig.Defaults());
        var f = c.Step(MemoryWireFixtures.Sample(1.0, 0.0 / 0.0), 1.0);
        Assert.True(f.IsSilent);
    }

    [Fact]
    public void No_Signal_Is_Silent()
    {
        var c = new HapticConditioner(MemoryForceConfig.Defaults());
        var f = c.Step(null, 1.0);
        Assert.True(f.IsSilent);
    }

    [Fact]
    public void Sustained_Force_Engages_And_Stays_Bounded()
    {
        var cfg = MemoryForceConfig.Defaults();   // scale .35, max .65
        var c = new HapticConditioner(cfg);
        var clock = new StepClock(0.016);
        ConditionedForce f = c.Step(MemoryWireFixtures.Sample(1.0, 1.0), clock.Next());
        for (int i = 0; i < 20; i++)
            f = c.Step(MemoryWireFixtures.Sample(1.0, 1.0), clock.Next());
        Assert.True(f.Engaged);
        Assert.True(f.Magnitude > 0.0);
        Assert.True(f.Magnitude <= cfg.MaxForce + 1e-9);   // never exceeds the cap
    }

    [Fact]
    public void Never_Exceeds_Max_Force_On_Extreme_Input()
    {
        // Raw 10 G with a large scale: the cap must still hold.
        var cfg = new MemoryForceConfig(true, "Surge", "both", 0.0, 5.0, 0.8, 1.0, 50, 100);
        var c = new HapticConditioner(cfg);
        var clock = new StepClock(0.016);
        ConditionedForce f = c.Step(MemoryWireFixtures.Sample(1.0, 10.0), clock.Next());
        for (int i = 0; i < 40; i++)
            f = c.Step(MemoryWireFixtures.Sample(1.0, 10.0), clock.Next());
        Assert.True(f.Magnitude <= 0.8 + 1e-9);
    }

    [Fact]
    public void Quiet_Channel_Decays_To_Silence()
    {
        var cfg = new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 50, 60);
        var c = new HapticConditioner(cfg);
        var clock = new StepClock(0.016);
        ConditionedForce f = c.Step(MemoryWireFixtures.Sample(1.0, 1.0), clock.Next());
        for (int i = 0; i < 20; i++)
            f = c.Step(MemoryWireFixtures.Sample(1.0, 1.0), clock.Next());
        Assert.True(f.Engaged);
        for (int i = 0; i < 30; i++)
            f = c.Step(MemoryWireFixtures.Sample(1.0, 0.0), clock.Next());   // motion gone
        Assert.True(f.IsSilent);
    }

    [Fact]
    public void Reset_Clears_Envelope_State()
    {
        var cfg = new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 50, 60);
        var c = new HapticConditioner(cfg);
        var clock = new StepClock(0.016);
        for (int i = 0; i < 20; i++)
            c.Step(MemoryWireFixtures.Sample(1.0, 1.0), clock.Next());
        c.Reset();
        var f = c.Step(MemoryWireFixtures.Sample(1.0, 0.8), clock.Next());
        Assert.True(f.Magnitude < 0.8);   // fresh envelope ramps again, not at full
    }
}

/// <summary>The continuous memory-motion path on the engine.</summary>
public class EffectEngineMotionTests
{
    private static EffectEngine Engine() => new EffectEngine(() => 100.0);

    [Fact]
    public void Engage_Emits_Register_And_Start()
    {
        var e = Engine();
        var sigs = new List<Signal>();
        e.Subscribe(s => sigs.Add(s));
        var start = e.HandleMotionForce(0.5, "y", "Surge", 100.0);
        Assert.NotNull(start);
        Assert.Equal("start", start!.Operation);
        Assert.Equal("motion", start.SourceKind);
        Assert.Equal("y", start.Axis);
        Assert.Contains(sigs, s => s.Operation == "register");
        Assert.Contains(sigs, s => s.SourceName == "mem:Surge");
        Assert.Equal(3, e.TotalSignals);   // register + send + start
    }

    [Fact]
    public void Steady_Magnitude_Does_Not_Spam()
    {
        var e = Engine();
        e.HandleMotionForce(0.5, "both", "Surge", 100.0);   // engage
        var again = e.HandleMotionForce(0.5, "both", "Surge", 100.0);
        Assert.Null(again);   // < 2% change -> no bus traffic
    }

    [Fact]
    public void Magnitude_Step_Pushes_Send_Update()
    {
        var e = Engine();
        e.HandleMotionForce(0.5, "both", "Surge", 100.0);
        var send = e.HandleMotionForce(0.9, "both", "Surge", 100.0);
        Assert.NotNull(send);
        Assert.Equal("send", send!.Operation);
    }

    [Fact]
    public void Release_Emits_Release_Then_Goes_Quiet()
    {
        var e = Engine();
        e.HandleMotionForce(0.5, "both", "Surge", 100.0);
        var rel = e.HandleMotionForce(0.0, "both", "Surge", 100.0);
        Assert.NotNull(rel);
        Assert.Equal("release", rel!.Operation);
        Assert.Equal(0.0, rel.Magnitude);
        var drop = e.HandleMotionForce(0.0, "both", "Surge", 100.0);
        Assert.Null(drop);   // nothing held -> dropped, not fabricated
    }

    [Fact]
    public void Magnitude_Is_Clamped_To_Unit_Interval()
    {
        var e = Engine();
        var start = e.HandleMotionForce(2.0, "both", "Surge", 100.0);
        Assert.True(start!.Magnitude <= 1.0);
        Assert.True(start.Magnitude >= 0.0);

        // Non-positive input clamps to silence: never a fabricated / negative signal.
        var e2 = Engine();
        var neg = e2.HandleMotionForce(-1.0, "both", "Surge", 100.0);
        Assert.Null(neg);
        Assert.Equal(0, e2.TotalSignals);
    }
}

/// <summary>The zero-hardware sample source (PRD §6 captured samples).</summary>
public class ReplayMotionSourceTests
{
    [Fact]
    public void Replays_In_Order_Then_Exhausts()
    {
        var src = new ReplayMotionSource(new[]
        {
            MemoryWireFixtures.Sample(0.0, 0.1),
            MemoryWireFixtures.Sample(1.0, 0.2),
            MemoryWireFixtures.Sample(2.0, 0.3),
        });
        Assert.NotNull(src.Sample(0.0));
        Assert.NotNull(src.Sample(1.0));
        Assert.NotNull(src.Sample(2.0));
        Assert.Null(src.Sample(3.0));   // ran dry -> no signal
        Assert.Equal(3, src.Emitted);
    }
}

/// <summary>The ticker bridge: source -> condition -> engine (M3-MEM-WIRE).</summary>
public class MemoryBridgeTests
{
    [Fact]
    public void Tick_Wires_Sample_Through_To_Engine()
    {
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120));
        var engine = new EffectEngine(() => 100.0);
        var samples = new List<MemorySample>();
        for (int i = 0; i < 20; i++) samples.Add(MemoryWireFixtures.Sample((double)i, 1.0));
        var src = new ReplayMotionSource(samples);
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, log, src, cfg, () => clock.Next());

        for (int i = 0; i < 8; i++) bridge.Tick();

        Assert.True(engine.TotalSignals >= 2, "engage must emit register+start");
        Assert.True(bridge.Signals >= 2);
        Assert.True(bridge.LastForce.Magnitude > 0.0);
        Assert.False(bridge.Running);   // never Start()ed in this test
        bridge.Dispose();
    }

    [Fact]
    public void Exhausted_Source_Degrades_To_No_Signal_Not_Garbage()
    {
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            MemoryForceConfig.Defaults());
        var engine = new EffectEngine(() => 100.0);
        var src = new ReplayMotionSource(new[] { MemoryWireFixtures.Sample(0.0, 1.0) });
        var log = new EventLog();
        var bridge = new MemoryBridge(engine, log, src, cfg, () => 1.0);

        bridge.Tick();   // one sample, then dry
        bridge.Tick();
        bridge.Tick();

        Assert.Equal("no-signal", bridge.State);
        Assert.True(bridge.LastForce.IsSilent);
    }

    // ------------------------------------------------ v3.4 SRV surge scale (t_srv_surge)
    // The bridge must apply the SRV surge scale to the Y/surge gain ONLY when the
    // sample is VehicleMode.Srv; Ship stays full, and the X/sway axis is untouched
    // under every mode (the operator's hard rule — sway X already feels good).
    [Fact]
    public void SrvSurge_Scale_Applies_To_Srv_Y_And_Not_Ship()
    {
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust(srvSurgeScale: 0.25));

        // SRV surge is downscaled by ~0.25; Ship surge stays full.
        double ship = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();   // isolate (not strictly needed, but clean)
        double srv = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: true);

        Assert.True(ship > 0.0, "Ship surge must drive a non-zero Y thrust");
        Assert.True(srv > 0.0, "SRV surge must still drive a (softer) Y thrust");
        Assert.True(srv < ship, $"SRV Y={srv:F4} must be softer than Ship Y={ship:F4}");
        double ratio = srv / ship;
        // ~0.25 scale (allow envelope settling tolerance).
        Assert.InRange(ratio, 0.12, 0.40);
    }

    [Fact]
    public void SrvSurge_Scale_Does_Not_Touch_X_Sway_Under_Any_Mode()
    {
        // The operator's explicit rule: the SRV scale damps the Y/surge axis ONLY;
        // the X/sway magnitude must be identical for Ship and SRV on the same sway.
        // Drive a pure-sway sample (no surge) and confirm X is the same both modes.
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust(
                srvSurgeScale: 0.1 /* aggressive, must not leak to X */,
                srvSwayScale: 1.0 /* isolate: pin the sibling scale so X/sway drift is not from the new 0.6 default */));

        double shipX = DriveSwayX(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double srvX = DriveSwayX(cfg, () => FlightRegime.NormalSpace, srv: true);

        Assert.True(shipX > 0.0, "Ship sway must drive a non-zero X thrust");
        Assert.True(srvX > 0.0, "SRV sway must still drive a non-zero X thrust");
        // X/sway is NEVER scaled by the SRV surge scale — identical within tolerance.
        Assert.Equal(shipX, srvX, 3);
    }

    [Fact]
    public void SrvSurge_Scale_Default_0_6_Damps_Srv_Y_Out_Of_The_Box()
    {
        // v3.4.2: the shipped COMPILED default SRV surge scale is 0.6 (not 1.0), so an
        // SRV surge draws a softer Y thrust than a Ship surge WITHOUT any knob move —
        // the out-of-the-box SRV feel is dampened (still fully GUI-tuneable live).
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust());   // defaults srvSurgeScale 0.6

        double ship = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double srv = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: true);

        Assert.True(ship > 0.0 && srv > 0.0);
        Assert.True(srv < ship, $"default 0.6 SRV surge Y={srv:F4} must be softer than Ship Y={ship:F4}");
        Assert.InRange(srv / ship, 0.40, 0.80);   // ~0.6 scale (envelope settling tolerance)
    }

    // --------------------------------------- v3.4.1 SRV sway scale (t_srv_sway)
    // The lateral mirror of the SRV surge scale: the SRV sway scale damps the X/sway
    // gain ONLY when the sample is VehicleMode.Srv; Ship stays full, and the Y/surge
    // axis is untouched under every mode. The two SRV scales are fully independent —
    // surge->Y by SrvSurgeScale, sway->X by SrvSwayScale.
    [Fact]
    public void SrvSway_Scale_Applies_To_Srv_X_And_Not_Ship()
    {
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust(srvSwayScale: 0.25));

        // SRV sway is downscaled by ~0.25; Ship sway stays full.
        double ship = DriveSwayX(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double srv = DriveSwayX(cfg, () => FlightRegime.NormalSpace, srv: true);

        Assert.True(ship > 0.0, "Ship sway must drive a non-zero X thrust");
        Assert.True(srv > 0.0, "SRV sway must still drive a (softer) X thrust");
        Assert.True(srv < ship, $"SRV X={srv:F4} must be softer than Ship X={ship:F4}");
        double ratio = srv / ship;
        // ~0.25 scale (allow envelope settling tolerance).
        Assert.InRange(ratio, 0.12, 0.40);
    }

    [Fact]
    public void SrvSway_Scale_Does_Not_Touch_Y_Surge_Under_Any_Mode()
    {
        // The mirror rule: the SRV sway scale damps the X/sway axis ONLY; the Y/surge
        // magnitude must be identical for Ship and SRV on the same surge. Drive a
        // pure-surge sample (no sway) and confirm Y is the same both modes.
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust(
                srvSwayScale: 0.1 /* aggressive, must not leak to Y */,
                srvSurgeScale: 1.0 /* isolate: pin the sibling scale so Y/surge drift is not from the new 0.6 default */));

        double shipY = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double srvY = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: true);

        Assert.True(shipY > 0.0, "Ship surge must drive a non-zero Y thrust");
        Assert.True(srvY > 0.0, "SRV surge must still drive a non-zero Y thrust");
        // Y/surge is NEVER scaled by the SRV sway scale — identical within tolerance.
        Assert.Equal(shipY, srvY, 3);
    }

    [Fact]
    public void SrvSway_Scale_Default_0_6_Damps_Srv_X_Out_Of_The_Box()
    {
        // v3.4.2: the shipped COMPILED default SRV sway scale is 0.6 (not 1.0), so an
        // SRV sway draws a softer X thrust than a Ship sway WITHOUT any knob move —
        // the out-of-the-box SRV feel is dampened on X too (fully GUI-tuneable live).
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust());   // defaults srvSwayScale 0.6

        double ship = DriveSwayX(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double srv = DriveSwayX(cfg, () => FlightRegime.NormalSpace, srv: true);

        Assert.True(ship > 0.0 && srv > 0.0);
        Assert.True(srv < ship, $"default 0.6 SRV sway X={srv:F4} must be softer than Ship X={ship:F4}");
        Assert.InRange(srv / ship, 0.40, 0.80);   // ~0.6 scale (envelope settling tolerance)
    }

    [Fact]
    public void SrvSurge_And_SrvSway_Scales_Are_Independently_Applied()
    {
        // Both SRV scales set below 1.0: the Y/surge output is damped by srvSurgeScale
        // and the X/sway output by srvSwayScale, each on its OWN axis, both in SRV mode.
        // This is the exact deploy shape — the two knobs must not cross-contaminate.
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust(srvSurgeScale: 0.25, srvSwayScale: 0.4));

        // A mixed sample drives both axes; compare each axis's SRV-to-Ship ratio.
        double shipY = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double srvSurgeOnly = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: true);
        double yRatio = srvSurgeOnly / shipY;

        double shipX = DriveSwayX(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double srvSwayOnly = DriveSwayX(cfg, () => FlightRegime.NormalSpace, srv: true);
        double xRatio = srvSwayOnly / shipX;

        // Y damps to ~0.25, X to ~0.4 — each scale lands on its own axis independently.
        Assert.InRange(yRatio, 0.12, 0.40);
        Assert.InRange(xRatio, 0.22, 0.55);
        Assert.True(xRatio > yRatio, $"X ratio {xRatio:F3} must be > Y ratio {yRatio:F3} (0.4 > 0.25)");
    }

    // ------------------------------------ v3.6 FSD/supercruise thrust scale
    // (operator: 'expose the thrust-vector GAIN for FSD in the UI'). The GUI
    // "FSD Thrust Scale" knob lands in MotionTranslationConfig.FsdThrustScale, which the
    // bridge reads to scale the surge->Y pull ONLY in the in-system Supercruise regime.
    // NormalSpace and an SRV surge must be untouched, and the X/sway axis is untouched.
    [Fact]
    public void FsdThrust_Scale_Applies_To_Supercruise_Not_NormalSpace()
    {
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust(fsdThrustScale: 0.25));

        double normal = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double supercruise = DriveSurgeY(cfg, () => FlightRegime.Supercruise, srv: false);

        Assert.True(normal > 0.0, "NormalSpace surge must drive a non-zero Y thrust");
        Assert.True(supercruise > 0.0, "Supercruise surge must still drive a (softer) Y thrust");
        // Supercruise surge is downscaled by ~0.25; NormalSpace stays full.
        Assert.True(supercruise < normal, $"Supercruise Y={supercruise:F4} must be softer than NormalSpace Y={normal:F4}");
        Assert.InRange(supercruise / normal, 0.12, 0.40);
    }

    [Fact]
    public void FsdThrust_Scale_Does_Not_Damp_Srv_Surge()
    {
        // An aggressive FSD scale (0.1) must NOT leak into the SRV surge path — the SRV
        // surge rides SrvSurgeScale (pinned to 1.0 here to isolate), and NormalSpace
        // (the only regime an SRV is ever in) is never FSD-gated.
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust(fsdThrustScale: 0.1, srvSurgeScale: 1.0));

        double shipY = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double srvY = DriveSurgeY(cfg, () => FlightRegime.NormalSpace, srv: true);

        Assert.True(shipY > 0.0 && srvY > 0.0);
        Assert.Equal(shipY, srvY, 3);   // FSD scale must not touch the SRV surge path
    }

    [Fact]
    public void FsdThrust_Scale_Does_Not_Touch_X_Sway()
    {
        // The FSD/supercruise scale gates the surge->Y pull ONLY — the X/sway magnitude
        // must be identical in NormalSpace and Supercruise on the same sway.
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust(fsdThrustScale: 0.1));

        double normalX = DriveSwayX(cfg, () => FlightRegime.NormalSpace, srv: false);
        EffectTuning.ClearRecordedDefaults();
        double scX = DriveSwayX(cfg, () => FlightRegime.Supercruise, srv: false);

        Assert.True(normalX > 0.0 && scX > 0.0);
        Assert.Equal(normalX, scX, 3);   // X/sway never scaled by the FSD thrust scale
    }

    private static double DriveSurgeY(MemoryRuntimeConfig cfg, Func<FlightRegime> regime, bool srv)
    {
        var engine = new EffectEngine(() => 100.0);
        var step = 0.016;
        double now = 0.0;
        var samples = new List<MemorySample>();
        for (var i = 0; i < 40; i++)
            samples.Add(srv ? MemoryWireFixtures.SrvSample((double)i, 0.5) : MemoryWireFixtures.Sample((double)i, 0.5));
        var src = new ReplayMotionSource(samples);
        var bridge = new MemoryBridge(engine, new EventLog(), src, cfg, () => now, gameState: regime);
        for (var i = 0; i < 30; i++) { bridge.Tick(); now += step; }
        var y = bridge.LastTranslation?.Voices.FirstOrDefault(v => v.EffectName == "__mem_thrust_y");
        bridge.Dispose();
        return y?.Magnitude ?? 0.0;
    }

    private static double DriveSwayX(MemoryRuntimeConfig cfg, Func<FlightRegime> regime, bool srv)
    {
        // A pure-sway sample: surge 0, sway is the rich lateral axis.
        var engine = new EffectEngine(() => 100.0);
        var step = 0.016;
        double now = 0.0;
        var samples = new List<MemorySample>();
        for (var i = 0; i < 40; i++)
            samples.Add(new MemorySample((double)i, srv ? VehicleMode.Srv : VehicleMode.Ship,
                0.0, 0.0, Sway: 0.5, 0.0, 0.0, 0.0, 0.0));
        var src = new ReplayMotionSource(samples);
        var bridge = new MemoryBridge(engine, new EventLog(), src, cfg, () => now, gameState: regime);
        for (var i = 0; i < 30; i++) { bridge.Tick(); now += step; }
        var x = bridge.LastTranslation?.Voices.FirstOrDefault(v => v.EffectName == "__mem_thrust_x");
        bridge.Dispose();
        return x?.Magnitude ?? 0.0;
    }
}

/// <summary>A monotonic advancing clock for deterministic envelope tests.</summary>
public sealed class StepClock
{
    private readonly double _step;
    private double _t;

    public StepClock(double stepSec)
    {
        _t = 0.0;
        _step = stepSec;
    }

    public double Next()
    {
        double v = _t;
        _t += _step;
        return v;
    }
}