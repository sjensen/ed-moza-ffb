// t_6f00a5e7 — DEFECT: the FFB event engine must not fire ship-class journal
// effects while the operator is in an SRV. Ship-class lifecycle events
// (Liftoff/Touchdown/Docked/Undocked/gear/SC) are emitted by the journal for
// the SHIP / dismissed ship, not the SRV the operator is driving — firing a
// Liftoff ramp + Touchdown thump for the dismissed ship's motion is a phantom
// force on the wrong vehicle. The engine gates journal->effect on the SAME
// VehicleModeTracker the memory path samples with (a Func<VehicleMode> passed
// in at construction), and never on a telemetry-derived heuristic.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

public class SrvJournalGateTests
{
    private sealed class TestClock
    {
        public double Now = 100.0;
        public double Invoke() => Now;
    }

    // Build an engine gated on a real VehicleModeTracker (the seam HarnessHost
    // uses: the same tracker the memory source samples with).
    private static (EffectEngine engine, VehicleModeTracker tracker, List<Signal> signals, TestClock clock)
        NewEngine(TestClock? clock = null)
    {
        var c = clock ?? new TestClock();
        var tracker = new VehicleModeTracker();
        var engine = new EffectEngine(c.Invoke, () => tracker.Current);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, tracker, signals, c);
    }

    public static readonly string[] ShipClassEvents =
    {
        "Liftoff", "Touchdown", "Docked", "Undocked", "SupercruiseEntry",
        "SupercruiseExit", "StartJump", "FSDJump", "DockingGranted", "FuelScoop",
    };

    // AC1: in SRV, every ship-class event produces NO FFB signal.
    [Theory]
    [MemberData(nameof(ShipClassEventsMember))]
    public void ShipClass_Event_In_SRV_Produces_No_FFB(string eventName)
    {
        var (engine, tracker, signals, _) = NewEngine();
        tracker.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, tracker.Current);

        var result = engine.HandleJournalEvent(eventName, observedAt: 100.0);

        Assert.Null(result);                       // must NOT FireOneShot
        Assert.Empty(signals);                     // no register/send/start at all
        Assert.Equal(1, engine.DroppedNoEffect);
    }

    public static IEnumerable<object[]> ShipClassEventsMember()
        => ShipClassEvents.Select(e => new object[] { e });

    // AC2: in SRV, SRV-class events/flag transitions STILL fire their effect.
    [Fact]
    public void SrvClass_Events_Still_Fire_In_SRV()
    {
        var (engine, tracker, signals, _) = NewEngine();
        tracker.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, tracker.Current);

        var launch = engine.HandleJournalEvent("LaunchSRV", observedAt: 100.0);
        Assert.NotNull(launch);
        var dock = engine.HandleJournalEvent("DockSRV", observedAt: 100.0);
        Assert.NotNull(dock);

        Assert.Contains(signals, s => s.SourceName == "LaunchSRV");
        Assert.Contains(signals, s => s.SourceName == "DockSRV");
        Assert.Equal(0, engine.DroppedNoEffect);
    }

    // AC2b: SRV Status-flag transitions are NOT ship-class and are untouched by the
    // journal gate. SrvHandbrake/SrvUsingTurretView/SrvTurretRetracted/SrvDriveAssist
    // have hook-only default effects, so an override must fire unaffected while in
    // SRV — proving the mode gate does not spill onto the Status flag path.
    [Fact]
    public void Srv_Status_Flags_Fire_In_SRV_When_Overridden()
    {
        var (engine, tracker, signals, _) = NewEngine();
        tracker.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, tracker.Current);

        engine.SetEffectOverrides(new[]
        {
            new EffectSpec("SrvHandbrake", "constant", 0.30, 120, "y"),
            new EffectSpec("SrvUsingTurretView", "square", 0.35, 120, "x"),
        });

        signals.Clear();
        var on = engine.HandleFlagTransition("SrvHandbrake", on: true, observedAt: 100.0);
        Assert.NotNull(on);
        Assert.Equal(0, engine.DroppedNoEffect);
        var turret = engine.HandleFlagTransition("SrvUsingTurretView", on: true, observedAt: 100.0);
        Assert.NotNull(turret);
        Assert.Contains(signals, s => s.SourceName == "SrvHandbrake:ON");
        Assert.Contains(signals, s => s.SourceName == "SrvUsingTurretView:ON");
    }

    // AC3: in SHIP mode, ship-class events behave exactly as today (no regression).
    [Fact]
    public void ShipClass_Events_Fire_Normally_In_Ship_Mode()
    {
        var (engine, tracker, signals, _) = NewEngine();
        Assert.Equal(VehicleMode.Ship, tracker.Current);

        var result = engine.HandleJournalEvent("Liftoff", observedAt: 100.0);

        Assert.NotNull(result);
        Assert.Equal(3, signals.Count);   // register + send + start, unchanged
        Assert.Equal(0, engine.DroppedNoEffect);
    }

    // AC4: firing a ship-class event right after DockSRV (= back in ship) fires
    // normally; right after LaunchSRV it is suppressed.
    [Fact]
    public void Mode_Transition_Gates_ShipClass_Events()
    {
        var (engine, tracker, signals, _) = NewEngine();

        // Back in the ship (DockSRV returns the operator to Ship mode).
        tracker.HandleEvent("DockSRV");
        Assert.Equal(VehicleMode.Ship, tracker.Current);
        signals.Clear();
        var afterDock = engine.HandleJournalEvent("Touchdown", observedAt: 100.0);
        Assert.NotNull(afterDock);                 // fires in ship mode
        Assert.NotEmpty(signals);

        // In the SRV (LaunchSRV deploys the SRV and mode flips to Srv).
        tracker.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, tracker.Current);
        signals.Clear();
        var afterLaunch = engine.HandleJournalEvent("Touchdown", observedAt: 100.0);
        Assert.Null(afterLaunch);                  // suppressed in SRV
        Assert.Empty(signals);
    }

    // AC5: Regression — the dismissed-ship journal fixture.
    //   LaunchSRV (fires) -> dismissed-ship Liftoff/Touchdown (0 FFB) -> DockSRV (fires)
    //   -> afterwards a ship-class event fires normally again.
    [Fact]
    public void DismissedShip_Journal_Fixture_Suppresses_ShipClass_Only()
    {
        var (engine, tracker, signals, clock) = NewEngine();
        clock.Now = 1000.0;

        // Operator deploys the SRV (LaunchSRV fires normally — it IS the SRV event).
        tracker.HandleEvent("LaunchSRV");
        var launch = engine.HandleJournalEvent("LaunchSRV", observedAt: 1000.0);
        Assert.NotNull(launch);
        int afterLaunch = signals.Count;
        Assert.True(afterLaunch > 0);

        // While still in the SRV, the DISMISSED ship's journal events arrive.
        // They must produce ZERO FFB (phantom force).
        tracker.HandleEvent("Liftoff");            // journal emits it, PlayerControlled:false
        var liftoff = engine.HandleJournalEvent("Liftoff", observedAt: 1001.0);
        Assert.Null(liftoff);
        Assert.Equal(afterLaunch, signals.Count);  // no new signals from the dismissed ship

        tracker.HandleEvent("Touchdown");
        var touchdown = engine.HandleJournalEvent("Touchdown", observedAt: 1002.0);
        Assert.Null(touchdown);
        Assert.Equal(afterLaunch, signals.Count);

        // SAASignalsFound is unrelated (no mapped effect) — tolerantly dropped too.
        Assert.Null(engine.HandleJournalEvent("SAASignalsFound", observedAt: 1003.0));
        Assert.Equal(afterLaunch, signals.Count);

        // Operator recalls + docks the SRV -> back in the ship (DockSRV fires, and
        // ship-class events are live again afterward).
        tracker.HandleEvent("DockSRV");
        Assert.Equal(VehicleMode.Ship, tracker.Current);
        var dock = engine.HandleJournalEvent("DockSRV", observedAt: 1004.0);
        Assert.NotNull(dock);
        Assert.True(signals.Count > afterLaunch);

        var postDockLiftoff = engine.HandleJournalEvent("Liftoff", observedAt: 1005.0);
        Assert.NotNull(postDockLiftoff);           // ship-class fires again after DockSRV
    }
}