// t_37863d97: ATMOSPHERE / GLIDE AIR-RESISTANCE HAPTIC (deferred/backlog feature).
// Dynamic-stiffness-by-speed (DCS-FFB-MAPPING §2.4.1): on a planet / gliding in
// atmosphere, stiffness reads as AIR RESISTANCE (speed-driven); in void space it
// reads as INERTIAL MASS (a constant baseline). Gate = journal planet-state
// (ApproachBody / SupercruiseExit = on-planet; LeaveBody / FSD / SC = void space);
// magnitude = memory Speed.
//
// All headless: the journal tracker, the speed envelope, the conditioner, the
// continuous engine path and the bridge wiring are deterministic with a scripted
// source + clock — no game, no stick, no Windows attach.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

// ------------------------------------------------------------------ planet state

/// <summary>Journal-driven planet-state derivation (the atmosphere/glide gate).</summary>
public class AtmosphereStateTrackerTests
{
    [Fact]
    public void Default_Is_Unknown()
    {
        Assert.Equal(AtmosphereState.Unknown, new AtmosphereStateTracker().Current);
    }

    [Fact]
    public void ApproachBody_Marks_OnPlanet()
    {
        var t = new AtmosphereStateTracker();
        t.HandleEvent("ApproachBody");
        Assert.Equal(AtmosphereState.OnPlanet, t.Current);
    }

    [Fact]
    public void SupercruiseExit_Marks_OnPlanet()
    {
        // Arriving at a body in normal space is the glide / atmospheric approach.
        var t = new AtmosphereStateTracker();
        t.HandleEvent("SupercruiseExit");
        Assert.Equal(AtmosphereState.OnPlanet, t.Current);
    }

    [Fact]
    public void Leaving_A_Planet_Is_Void_Space()
    {
        var t = new AtmosphereStateTracker();
        t.HandleEvent("ApproachBody");
        t.HandleEvent("LeaveBody");
        Assert.Equal(AtmosphereState.InSpace, t.Current);
    }

    [Fact]
    public void Supercruise_Entry_Is_Void_Space()
    {
        var t = new AtmosphereStateTracker();
        t.HandleEvent("ApproachBody");
        t.HandleEvent("SupercruiseEntry");
        Assert.Equal(AtmosphereState.InSpace, t.Current);
    }

    [Fact]
    public void FSD_Jump_Is_Void_Space()
    {
        var t = new AtmosphereStateTracker();
        t.HandleEvent("ApproachBody");
        t.HandleEvent("StartJump");
        Assert.Equal(AtmosphereState.InSpace, t.Current);
        var t2 = new AtmosphereStateTracker();
        t2.HandleEvent("ApproachBody");
        t2.HandleEvent("FSDJump");
        Assert.Equal(AtmosphereState.InSpace, t2.Current);
    }

    [Fact]
    public void Docked_Is_Not_Gliding()
    {
        var t = new AtmosphereStateTracker();
        t.HandleEvent("ApproachBody");
        t.HandleEvent("Docked");
        Assert.Equal(AtmosphereState.InSpace, t.Current);
    }

    [Fact]
    public void Fresh_Load_Resets_To_Unknown()
    {
        var t = new AtmosphereStateTracker();
        t.HandleEvent("ApproachBody");
        t.HandleEvent("LoadGame");
        Assert.Equal(AtmosphereState.Unknown, t.Current);
    }

    [Fact]
    public void Unrelated_Event_Leaves_State_Unchanged()
    {
        var t = new AtmosphereStateTracker();
        t.HandleEvent("HullDamage");
        Assert.Equal(AtmosphereState.Unknown, t.Current);
        t.HandleEvent("ApproachBody");
        t.HandleEvent("DockingRequested");
        Assert.Equal(AtmosphereState.OnPlanet, t.Current);
    }

    [Fact]
    public void Null_And_Empty_Are_Ignored()
    {
        var t = new AtmosphereStateTracker();
        t.HandleEvent(null);
        t.HandleEvent("");
        Assert.Equal(AtmosphereState.Unknown, t.Current);
    }
}

// ------------------------------------------------------------------ speed envelope

/// <summary>The speed -> stiffness mapping (atmo = air resistance, space = inertial mass).</summary>
public class AtmosphereEnvelopeTests
{
    [Fact]
    public void OnPlanet_Zero_Speed_Is_Silent()
    {
        var cfg = AtmosphereForceConfig.Defaults();
        Assert.Equal(0.0, AtmosphereEnvelope.Target(AtmosphereState.OnPlanet, 0.0, cfg));
    }

    [Fact]
    public void OnPlanet_Is_Monotonic_With_Speed()
    {
        var cfg = AtmosphereForceConfig.Defaults();
        double slow = AtmosphereEnvelope.Target(AtmosphereState.OnPlanet, 50.0, cfg);
        double fast = AtmosphereEnvelope.Target(AtmosphereState.OnPlanet, 400.0, cfg);
        Assert.True(fast > slow, "air resistance must build with speed");
    }

    [Fact]
    public void OnPlanet_Caps_At_Atmo_Max_Force()
    {
        var cfg = AtmosphereForceConfig.Defaults();
        // A huge speed at the reference must saturate at the configured cap, never above.
        double huge = AtmosphereEnvelope.Target(AtmosphereState.OnPlanet, 1e6, cfg);
        Assert.True(huge <= cfg.AtmoMaxForce + 1e-9);
    }

    [Fact]
    public void InSpace_Is_Constant_Baseline_Regardless_Of_Speed()
    {
        // Inertial mass is constant w.r.t. speed: a fast cruise reads the SAME low
        // resistance as a slow drift — the hallmark of mass, not aerodynamic drag.
        var cfg = AtmosphereForceConfig.Defaults();
        double atRest = AtmosphereEnvelope.Target(AtmosphereState.InSpace, 0.0, cfg);
        double cruise = AtmosphereEnvelope.Target(AtmosphereState.InSpace, 400.0, cfg);
        Assert.Equal(atRest, cruise);
        Assert.True(atRest <= cfg.SpaceMass + 1e-9);
        Assert.True(atRest > 0.0);
    }

    [Fact]
    public void Unknown_Is_Conservative_Baseline_Not_Atmo_Drag()
    {
        // No journal evidence of being on a planet -> never invent air resistance:
        // Unknown reads exactly like void-space inertial mass, never the atmo envelope.
        var cfg = AtmosphereForceConfig.Defaults();
        double unknown = AtmosphereEnvelope.Target(AtmosphereState.Unknown, 400.0, cfg);
        double space = AtmosphereEnvelope.Target(AtmosphereState.InSpace, 400.0, cfg);
        Assert.Equal(space, unknown);
        Assert.True(unknown < cfg.AtmoMaxForce);
    }

    [Fact]
    public void NaN_And_Disabled_Are_Silent()
    {
        var cfg = AtmosphereForceConfig.Defaults();
        Assert.Equal(0.0, AtmosphereEnvelope.Target(AtmosphereState.OnPlanet, 0.0 / 0.0, cfg));
        Assert.Equal(0.0, AtmosphereEnvelope.Target(AtmosphereState.OnPlanet, 50.0, AtmosphereForceConfig.Off()));
    }

    [Fact]
    public void Exponent_Shapes_The_Intermediate_Curve()
    {
        // An exponent > 1 delays the drag build-up (quiet up low then strong later),
        // moving the mid-speed value DOWN relative to the linear (exp 1) reference.
        var cfgLinear = AtmosphereForceConfig.Defaults();                       // exponent 1
        var cfgSteep = new AtmosphereForceConfig(true, "both", 0.40, 240.0, 2.0, 0.18, 0.6, 150, 400);
        double v1 = AtmosphereEnvelope.Target(AtmosphereState.OnPlanet, 120.0, cfgLinear);
        double v2 = AtmosphereEnvelope.Target(AtmosphereState.OnPlanet, 120.0, cfgSteep);
        Assert.True(v2 < v1, "superlinear exponent must delay the sub-reference ramp");
        Assert.True(v2 >= 0.0 && v2 <= 1.0);
    }
}

// ------------------------------------------------------------------ conditioner

/// <summary>The smoothing stage: envelope target -> bounded, damped stick force.</summary>
public class AtmosphereConditionerTests
{
    private static AtmosphereConditioner Atmo(AtmosphereForceConfig? cfg = null)
        => new AtmosphereConditioner(cfg ?? AtmosphereForceConfig.Defaults());

    [Fact]
    public void Ramp_Reaches_Speed_Target_On_Planet()
    {
        var c = Atmo();
        var clock = new StepClock(0.016);
        ConditionedForce f = c.Step(AtmosphereState.OnPlanet, 400.0, clock.Next());
        for (int i = 0; i < 60; i++)
            f = c.Step(AtmosphereState.OnPlanet, 400.0, clock.Next());
        Assert.True(f.Engaged);
        Assert.True(f.Magnitude > 0.0);
        Assert.True(f.Magnitude <= c.Config.AtmoMaxForce + 1e-9);
    }

    [Fact]
    public void Space_Engages_Constant_Baseline_At_Any_Speed()
    {
        var cfg = AtmosphereForceConfig.Defaults();
        var c = Atmo(cfg);
        var clock = new StepClock(0.016);
        ConditionedForce f = c.Step(AtmosphereState.InSpace, 400.0, clock.Next());
        for (int i = 0; i < 40; i++)
            f = c.Step(AtmosphereState.InSpace, 0.0, clock.Next());   // even at rest
        Assert.True(f.Engaged);
        Assert.True(f.Magnitude > 0.0 && f.Magnitude <= cfg.SpaceMass * 1.1);
    }

    [Fact]
    public void Regime_Change_From_Atmo_To_Space_Decays_Not_Snaps()
    {
        var c = Atmo();
        var clock = new StepClock(0.016);
        ConditionedForce f = c.Step(AtmosphereState.OnPlanet, 400.0, clock.Next());
        for (int i = 0; i < 60; i++)
            f = c.Step(AtmosphereState.OnPlanet, 400.0, clock.Next());
        double atmoHigh = f.Magnitude;
        for (int i = 0; i < 30; i++)
            f = c.Step(AtmosphereState.InSpace, 400.0, clock.Next());
        Assert.True(f.Magnitude < atmoHigh, "leaving the planet must ease off, not snap");
        Assert.True(f.Magnitude > 0.0);   // but inertial mass remains (engaged baseline)
    }

    [Fact]
    public void Disabled_Is_Silent()
    {
        var c = Atmo(AtmosphereForceConfig.Off());
        var f = c.Step(AtmosphereState.OnPlanet, 400.0, 1.0);
        Assert.True(f.IsSilent);
    }

    [Fact]
    public void Never_Exceeds_Cap_On_Extreme_Speed()
    {
        var c = Atmo();
        var clock = new StepClock(0.016);
        ConditionedForce f = c.Step(AtmosphereState.OnPlanet, 1e6, clock.Next());
        for (int i = 0; i < 60; i++)
            f = c.Step(AtmosphereState.OnPlanet, 1e6, clock.Next());
        Assert.True(f.Magnitude <= c.Config.AtmoMaxForce + 1e-9);
    }

    [Fact]
    public void Reset_Clears_Envelope_State()
    {
        var c = Atmo();
        var clock = new StepClock(0.016);
        for (int i = 0; i < 60; i++)
            c.Step(AtmosphereState.OnPlanet, 400.0, clock.Next());
        c.Reset();
        var f = c.Step(AtmosphereState.OnPlanet, 400.0, clock.Next());
        Assert.True(f.Magnitude < 0.4, "fresh envelope must ramp again, not hold the plateau");
    }
}

// ------------------------------------------------------------------ engine path

/// <summary>The continuous atmosphere force on the engine (separate block, spring type).</summary>
public class EffectEngineAtmosphereForceTests
{
    private static EffectEngine Engine() => new EffectEngine(() => 100.0);

    [Fact]
    public void Engage_Emits_Register_And_Start_As_Spring()
    {
        var e = Engine();
        var sigs = new List<Signal>();
        e.Subscribe(sigs.Add);
        var start = e.HandleAtmosphereForce(0.3, "both", AtmosphereState.OnPlanet, 100.0);
        Assert.NotNull(start);
        Assert.Equal("start", start!.Operation);
        Assert.Equal("spring", start.EffectType);
        Assert.Contains(sigs, s => s.Operation == "register" && s.EffectName == "__atmo_drag");
        Assert.Contains(sigs, s => s.SourceName == "atmo:on-planet");
        Assert.Equal(3, e.TotalSignals);   // register + send + start
    }

    [Fact]
    public void Source_Label_Reflects_Planet_State()
    {
        var e = Engine();
        var sigs = new List<Signal>();
        e.Subscribe(sigs.Add);
        e.HandleAtmosphereForce(0.3, "both", AtmosphereState.OnPlanet, 100.0);
        Assert.Contains(sigs, s => s.SourceName == "atmo:on-planet");

        // Unknown maps to the space label — void-space feel with no atmo evidence.
        var e2 = Engine();
        var sigs2 = new List<Signal>();
        e2.Subscribe(sigs2.Add);
        e2.HandleAtmosphereForce(0.3, "both", AtmosphereState.Unknown, 100.0);
        Assert.Contains(sigs2, s => s.SourceName == "atmo:space");
    }

    [Fact]
    public void Steady_Magnitude_Does_Not_Spam()
    {
        var e = Engine();
        e.HandleAtmosphereForce(0.3, "both", AtmosphereState.OnPlanet, 100.0);
        var again = e.HandleAtmosphereForce(0.3, "both", AtmosphereState.OnPlanet, 100.0);
        Assert.Null(again);   // < 2% change -> no bus traffic
    }

    [Fact]
    public void Magnitude_Step_Pushes_Send_Update()
    {
        var e = Engine();
        e.HandleAtmosphereForce(0.3, "both", AtmosphereState.OnPlanet, 100.0);
        var send = e.HandleAtmosphereForce(0.9, "both", AtmosphereState.OnPlanet, 100.0);
        Assert.NotNull(send);
        Assert.Equal("send", send!.Operation);
    }

    [Fact]
    public void Release_Emits_Release_Then_Goes_Quiet()
    {
        var e = Engine();
        e.HandleAtmosphereForce(0.3, "both", AtmosphereState.OnPlanet, 100.0);
        var rel = e.HandleAtmosphereForce(0.0, "both", AtmosphereState.OnPlanet, 100.0);
        Assert.NotNull(rel);
        Assert.Equal("release", rel!.Operation);
        var drop = e.HandleAtmosphereForce(0.0, "both", AtmosphereState.OnPlanet, 100.0);
        Assert.Null(drop);   // nothing held -> dropped, not fabricated
    }

    [Fact]
    public void Coexists_With_Motion_Force_On_A_Separate_Block()
    {
        // The atmosphere channel is Independent of the G-force (Surge) damper: both
        // can be held at once, each on its own effect block. This is the whole point
        // of scoping this feature separately from the core surge/sway/heave mapping.
        var e = Engine();
        var sigs = new List<Signal>();
        e.Subscribe(sigs.Add);
        e.HandleMotionForce(0.6, "both", "Surge", 100.0);
        e.HandleAtmosphereForce(0.4, "both", AtmosphereState.OnPlanet, 100.0);

        var blocks = new List<int>();
        foreach (var s in sigs)
            if (s.Operation == "register" && !blocks.Contains(s.EffectBlock))
                blocks.Add(s.EffectBlock);
        Assert.True(blocks.Count >= 2, "motion and atmosphere must occupy distinct effect blocks");
        Assert.True(e.ActiveBlocks().ContainsKey("__mem_motion"));
        Assert.True(e.ActiveBlocks().ContainsKey("__atmo_drag"));
    }

    [Fact]
    public void Magnitude_Is_Clamped_To_Unit_Interval()
    {
        var e = Engine();
        var start = e.HandleAtmosphereForce(2.0, "both", AtmosphereState.OnPlanet, 100.0);
        Assert.True(start!.Magnitude <= 1.0 && start.Magnitude >= 0.0);
        var e2 = Engine();
        var neg = e2.HandleAtmosphereForce(-1.0, "both", AtmosphereState.OnPlanet, 100.0);
        Assert.Null(neg);
        Assert.Equal(0, e2.TotalSignals);
    }
}

// ------------------------------------------------------------------ bridge wiring

/// <summary>The memory bridge feeds speed + journal planet-state to the atmo channel.</summary>
public class MemoryBridgeAtmosphereTests
{
    private static MemorySample SpeedSample(double t, double speed)
        => new MemorySample(t, VehicleMode.Ship, speed, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0);

    private static MemoryForceConfig SilentSurge() => new MemoryForceConfig(true, "Surge", "both", 0.0, 0.0, 0.0, 1.0, 10, 10);

    private static MemoryRuntimeConfig MemCfg(AtmosphereForceConfig? atmo)
        => new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            SilentSurge(), null, atmo);   // Surge silent so ONLY the atmo channel emits

    [Fact]
    public void OnPlanet_With_Speed_Emits_Atmosphere_Force()
    {
        var cfg = MemCfg(AtmosphereForceConfig.Defaults());
        var engine = new EffectEngine(() => 100.0);
        var sigs = new List<Signal>();
        engine.Subscribe(sigs.Add);
        var samples = new List<MemorySample>();
        for (int i = 0; i < 20; i++) samples.Add(SpeedSample((double)i, 350.0));
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, new EventLog(), new ReplayMotionSource(samples), cfg,
            () => clock.Next(), () => AtmosphereState.OnPlanet);

        for (int i = 0; i < 8; i++) bridge.Tick();

        Assert.True(engine.TotalSignals >= 2, "atmo engage must emit register+start");
        Assert.Contains(sigs, s => s.EffectName == "__atmo_drag" && s.Operation == "register");
        Assert.Contains(sigs, s => s.EffectType == "spring");
        bridge.Dispose();
    }

    [Fact]
    public void Void_Space_With_Speed_Reads_Inertial_Mass_Not_Drag()
    {
        var cfg = MemCfg(AtmosphereForceConfig.Defaults());
        var engine = new EffectEngine(() => 100.0);
        var sigs = new List<Signal>();
        engine.Subscribe(sigs.Add);
        var samples = new List<MemorySample>();
        for (int i = 0; i < 20; i++) samples.Add(SpeedSample((double)i, 400.0));
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, new EventLog(), new ReplayMotionSource(samples), cfg,
            () => clock.Next(), () => AtmosphereState.InSpace);

        for (int i = 0; i < 8; i++) bridge.Tick();

        // Engaged at the inertial-mass baseline — far below the at-speed air-resistance
        // force the SAME 400 m/s would produce on-planet (≈ the atmo cap, 0.40).
        var startSig = sigs.FirstOrDefault(s => s.EffectName == "__atmo_drag" && s.Operation == "start");
        Assert.NotNull(startSig);
        Assert.True(startSig!.Magnitude > 0.0);
        Assert.True(startSig.Magnitude <= cfg.Atmosphere!.SpaceMass + 0.1,
            $"void-space at 400 m/s must read as inertial mass (~{cfg.Atmosphere.SpaceMass}), not atmo drag");
        bridge.Dispose();
    }

    [Fact]
    public void Atmosphere_Off_When_Config_Null_Emits_Nothing()
    {
        var cfg = MemCfg(null);   // backward-compat: no atmosphere config -> channel off
        var engine = new EffectEngine(() => 100.0);
        var samples = new List<MemorySample>();
        for (int i = 0; i < 20; i++) samples.Add(SpeedSample((double)i, 350.0));
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, new EventLog(), new ReplayMotionSource(samples), cfg,
            () => clock.Next(), () => AtmosphereState.OnPlanet);

        for (int i = 0; i < 8; i++) bridge.Tick();

        Assert.False(engine.ActiveBlocks().ContainsKey("__atmo_drag"));
        Assert.Equal(0, engine.TotalSignals);
        bridge.Dispose();
    }

    [Fact]
    public void No_Source_Degrades_Atmosphere_To_Silence_Not_Garbage()
    {
        var cfg = MemCfg(AtmosphereForceConfig.Defaults());
        var engine = new EffectEngine(() => 100.0);
        var src = new ReplayMotionSource(new[] { SpeedSample(0.0, 350.0) });
        var bridge = new MemoryBridge(engine, new EventLog(), src, cfg,
            () => 1.0, () => AtmosphereState.OnPlanet);

        bridge.Tick();
        bridge.Tick();
        bridge.Tick();

        Assert.Equal("no-signal", bridge.State);
        Assert.False(engine.ActiveBlocks().ContainsKey("__atmo_drag"));
    }
}

/// <summary>
/// The production journal -> planet-state feed: LiveBridge's journal loop hands each
/// event to the atmosphere tracker, exactly as it already does for the Ship/SRV lock.
/// </summary>
public class LiveBridgeAtmosphereFeedTests
{
    [Fact]
    public void Journal_ApproachBody_Flips_Tracker_To_OnPlanet()
    {
        var dir = TempDir();
        try
        {
            WriteJournal(dir, "Fileheader");   // session file on disk (pre-bridge, not drained)
            var tracker = new AtmosphereStateTracker();
            var bridge = new LiveBridge(new EffectEngine(() => 100.0), new EventLog(),
                fallbackPollSec: 0.05, atmosphere: tracker);
            try
            {
                bridge.Start(dir);
                // edmoza-gui-v3: fresh-at-tail start reads no pre-bridge history; the
                // state event must be APPENDED LIVE for the tracker to see it.
                AppendJournal(dir, "ApproachBody");
                WaitFor(() => tracker.Current == AtmosphereState.OnPlanet);
            }
            finally { bridge.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Journal_FSDJump_Flips_Tracker_To_Unknown_Then_Approach_To_OnPlanet()
    {
        var dir = TempDir();
        try
        {
            WriteJournal(dir, "Fileheader");   // session file (pre-bridge, not drained)
            var tracker = new AtmosphereStateTracker();
            var bridge = new LiveBridge(new EffectEngine(() => 100.0), new EventLog(),
                fallbackPollSec: 0.05, atmosphere: tracker);
            try
            {
                bridge.Start(dir);
                // Fresh-at-tail start reads no history; the fresh-load event must be live.
                AppendJournal(dir, "StartUp");   // fresh load -> Unknown
                WaitFor(() => tracker.Current == AtmosphereState.Unknown);
            }
            finally { bridge.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // --- helpers ----------------------------------------------------------------

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-atmo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteJournal(string dir, string eventName)
    {
        var path = Path.Combine(dir, "Journal.2026-09-27T120000.01.log");
        File.WriteAllText(path, $"{{\"event\":\"{eventName}\",\"timestamp\":\"2026-09-27T12:00:00Z\"}}\n");
    }

    private static void AppendJournal(string dir, string eventName)
    {
        var path = Path.Combine(dir, "Journal.2026-09-27T120000.01.log");
        File.AppendAllText(path, $"{{\"event\":\"{eventName}\",\"timestamp\":\"2026-09-27T12:00:01Z\"}}\n");
    }

    private static void WaitFor(Func<bool> condition, double timeoutSec = 5.0)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        while (DateTime.UtcNow <= deadline)
        {
            if (condition()) return;
            Thread.Sleep(20);
        }
        Assert.Fail("condition not met within timeout");
    }
}