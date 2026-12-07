// t_fsdkickdelay (v3.6, operator 2026-10-17) then t_27ed2bd6 (2026-10-19, operator FINAL
// at the stick). The hyperspace-ENTRY jolt and the FSDJump end-kick are now DECOUPLED:
//   ENTRY (StartJump·Hyperspace): StartDelayMs = 5000 (was 3000) — 800ms ramp build,
//     0.85, Y, REAR (dirY 18000).
//   EXIT  (FSDJump end kick)    : NO added delay — fires AT FSDJump (was 3000). 800ms
//     ramp build, 0.85, Y, FRONT (dirY 0). Same intensity as the entry.
// These tests lock the guarded, deterministic StartDelayMs seam (the runtime cadence is
// the same scoop-timeline pattern; here we drive TickDelayedOneShots with a fake clock
// and no background timer, exactly like the scoop seam tests).

using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Tests;

public class FsdKickStartDelayTests
{
    private const double EntryDelaySec = EffectTuning.FsdEntryKickDelayMs / 1000.0;   // 5.0s

    // Build a deterministic engine: fake clock + a captured `now` we advance + no
    // background delay timer (driven via TickDelayedOneShots).
    private static (EffectEngine engine, List<Signal> signals) Rig()
    {
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return new(engine, signals);
    }

    [Fact]
    public void DefaultSpec_StartDelayMs_0_Fires_Synchronously()
    {
        // (a) A spec with StartDelayMs=0 (the default) emits register+send+start the
        // instant it fires — the pre-existing behavior, byte-for-byte unchanged.
        var (engine, signals) = Rig();
        engine.SetEffectOverrides(new[] { new EffectSpec("FuelScoop", "constant", 0.25, 150, "y") });

        var sig = engine.HandleJournalEvent("FuelScoop", observedAt: 0.0);

        Assert.NotNull(sig);
        Assert.Equal("start", sig!.Operation);
        Assert.Equal(3, signals.Count);   // register + send + start immediately
        Assert.All(signals, s => Assert.Equal("FuelScoop", s.EffectName));
    }

    [Fact]
    public void DelayedSpec_DoesNot_Emit_At_T0_And_Lands_Only_After_Delay()
    {
        // (b) A spec with StartDelayMs>0 emits NOTHING at t=0, nothing mid-delay, and
        // lands the full register+send+start only after the delay elapses.
        var engine = new EffectEngine(() => 0.0, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetEffectOverrides(new[] { new EffectSpec("FuelScoop", "constant", 0.25, 150, "y", StartDelayMs: 3000) });

        double now = 0.0;
        var e2 = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var s2 = new List<Signal>();
        e2.Subscribe(s2.Add);
        e2.SetEffectOverrides(new[] { new EffectSpec("FuelScoop", "constant", 0.25, 150, "y", StartDelayMs: 3000) });

        var sig = e2.HandleJournalEvent("FuelScoop", observedAt: 0.0);
        Assert.Null(sig);
        Assert.Empty(s2);

        now = 2.0;
        e2.TickDelayedOneShots();
        Assert.Empty(s2);

        now = 3.0;
        e2.TickDelayedOneShots();
        Assert.Equal(3, s2.Count);       // register + send + start
        var send = s2.First(s => s.Operation == "send");
        Assert.Equal("FuelScoop", send.EffectName);
        Assert.Equal("constant", send.EffectType);
        Assert.Equal(0.25, send.Magnitude);

        s2.Clear();
        now = 10.0;
        e2.TickDelayedOneShots();
        Assert.Empty(s2);
    }

    [Fact]
    public void DelayedSpec_Lands_At_Exact_Landfall_Time()
    {
        // (b-cont) The deferred emit runs at the LANDFALL clock, not the schedule time.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetEffectOverrides(new[] { new EffectSpec("FuelScoop", "constant", 0.25, 150, "y", StartDelayMs: 3000) });
        engine.HandleJournalEvent("FuelScoop", observedAt: 0.0);

        now = 3.0;
        engine.TickDelayedOneShots();
        Assert.NotEmpty(signals);
        Assert.True(signals.All(s => Math.Abs(s.EmittedAtSec - 3.0) < 0.0001),
            "the deferred emit must carry the LANDFALL clock, not the schedule time");
    }

    [Fact]
    public void Entry_Resolves_5000ms_Delay_Exit_Resolves_No_Delay()
    {
        // (c) The hyperspace-ENTRY jolt resolves StartDelayMs = FsdEntryKickDelayMs (5000);
        // the FSDJump END kick resolves 0 — it fires AT FSDJump with no added delay.
        // Everything else resolves 0 (no delay).
        var engine = new EffectEngine(() => 0.0, oneShotDelayCadence: TimeSpan.Zero);

        Assert.Equal(5000, EffectTuning.FsdEntryKickDelayMs);
        Assert.Equal(0, EffectTuning.FsdEndKickDelayMs);
        Assert.Equal(5000, engine.HyperspaceEntryRecipe().StartDelayMs);
        Assert.Equal(0, EffectMap.ForJournalEvent("FSDJump")!.StartDelayMs);

        // Other one-shot voices resolve 0 (no delay): supercruise entry/exit kicks,
        // combat, docking, launch, touchdown.
        Assert.Equal(0, EffectMap.ForJournalEvent("SupercruiseEntry")!.StartDelayMs);
        Assert.Equal(0, EffectMap.ForJournalEvent("SupercruiseExit")!.StartDelayMs);
        Assert.Equal(0, EffectMap.ForJournalEvent("HullDamage")!.StartDelayMs);
        Assert.Equal(0, EffectMap.ForJournalEvent("Touchdown")!.StartDelayMs);
        Assert.Equal(0, EffectMap.ForJournalEvent("Docked")!.StartDelayMs);
        Assert.Equal(0, EffectMap.ForJournalEvent("LaunchDrone")!.StartDelayMs);
        Assert.Equal(0, EffectMap.ForJournalEvent("FuelScoop")!.StartDelayMs);
        // Flag-trigger one-shots (gear / hardpoints / cargo scoop) resolve 0.
        Assert.Equal(0, EffectMap.ForFlag(2, on: true)!.StartDelayMs);    // gear deploy
        Assert.Equal(0, EffectMap.ForFlag(6, on: true)!.StartDelayMs);    // hardpoints
        Assert.Equal(0, EffectMap.ForFlag(9, on: true)!.StartDelayMs);    // cargo scoop deploy
    }

    [Fact]
    public void FSDJump_Exit_Kick_Is_Front_And_Same_Intensity_As_Entry()
    {
        // (c2) The FSDJump END kick keeps the same 0.85 intensity and 800ms ramp build as
        // the entry, but fires FRONT (dirY 0) rather than the entry's rear (18000).
        var entry = EffectTuning.FsdEntryKickDurationMs;
        var exit = EffectMap.ForJournalEvent("FSDJump")!;

        Assert.Equal(800, entry);                     // entry ramp build is 800ms
        Assert.Equal("ramp", exit.EffectType);
        Assert.Equal(0.85, exit.Magnitude);           // same intensity as entry
        Assert.Equal(entry, exit.DurationMs);         // same 800ms ramp build
        Assert.Equal("y", exit.Axis);
        Assert.Equal(0, exit.DirectionY);             // FRONT (arrival surge pushes forward)
        Assert.Equal(0, exit.DirectionX);
        Assert.False(exit.Continuous);
    }

    [Fact]
    public void ReFired_Delayed_Kick_Before_Delay_Cancels_Prior_No_Double_Fire()
    {
        // (d) A re-fired delayed kick while a prior one is still pending CANCELS the prior
        // pending fire — exactly one emit lands, never a double-fire.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetEffectOverrides(new[] { new EffectSpec("FuelScoop", "constant", 0.25, 150, "y", StartDelayMs: 3000) });

        engine.HandleJournalEvent("FuelScoop", observedAt: 0.0);
        now = 1.0;
        engine.HandleJournalEvent("FuelScoop", observedAt: 1.0);
        Assert.Empty(signals);

        now = 4.0;
        engine.TickDelayedOneShots();
        Assert.Equal(3, signals.Count);
        Assert.Single(signals.Where(s => s.Operation == "start"));

        signals.Clear();
        now = 6.0;
        engine.TickDelayedOneShots();
        Assert.Empty(signals);
    }

    [Fact]
    public void Reset_Cancels_Pending_Delayed_Fire()
    {
        // A held-back delayed kick is dropped by Reset (t_fsdkickdelay hygiene) so a hard
        // engine stop never fires a stale bump on the next start.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetEffectOverrides(new[] { new EffectSpec("FuelScoop", "constant", 0.25, 150, "y", StartDelayMs: 3000) });
        engine.HandleJournalEvent("FuelScoop", observedAt: 0.0);

        engine.Reset();
        now = 5.0;
        engine.TickDelayedOneShots();
        Assert.Empty(signals);
    }

    [Fact]
    public void Hyperspace_StartJump_Deferred_Charge_Immediate_Sway_And_Entry_Land_Together()
    {
        // t_hyperspace_sway_defer (2026-10-27): the hyperspace tunnel sway is NOW deferred
        // exactly like the entry jolt — BOTH land at witchspace entry (~FsdEntryKickDelayMs
        // after StartJump). ONLY the charge buzz fires immediately (it IS the spool feel).
        // The 5s defer must never leak to the charge.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var extra = new Dictionary<string, object> { ["JumpType"] = "Hyperspace" };

        engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: extra);

        // Only the charge(3) fires immediately; the sway + entry jolt are silent at t=0.
        Assert.Equal(3, signals.Count);
        Assert.All(signals, s => Assert.Equal("__fsd_charge", s.EffectName));
        Assert.DoesNotContain(signals, s => s.EffectName == "__hyperspace_entry");
        Assert.DoesNotContain(signals, s => s.EffectName == "__space_turbulence_x");
        Assert.DoesNotContain(signals, s => s.EffectName == "__space_turbulence_y");

        now = 5.0;
        engine.TickDelayedOneShots();   // land BOTH the entry jolt and the tunnel sway
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == "__hyperspace_entry");
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == "__space_turbulence_x");
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == "__space_turbulence_y");
        // charge(3) + sway X(3) + sway Y(3) + entry(3) = 12 signals at landfall.
        Assert.Equal(12, signals.Count);
    }

    [Fact]
    public void FSDJump_Exit_Kick_Fires_Immediately_Release_Stays_Immediate()
    {
        // t_27ed2bd6: the FSDJump END-kick ('FSD bump') fires AT FSDJump — NO added delay —
        // while the held charge RELEASE stays immediate too. Nothing is held back.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        engine.HandleFlagTransition("FsdCharging", on: true, observedAt: 0.0);
        signals.Clear();
        engine.HandleJournalEvent("FSDJump", observedAt: 0.0);

        // The FSDJump cause immediately releases the charge AND fires the kick (register+send).
        Assert.Contains(signals, s => s.Operation == "release");
        Assert.Contains(signals, s => s.Operation == "register" && s.EffectName == "FSDJump");
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == "FSDJump");

        // Nothing left pending: no delayed landfall later.
        signals.Clear();
        now = 10.0;
        engine.TickDelayedOneShots();
        Assert.DoesNotContain(signals, s => s.Operation == "send" && s.EffectName == "FSDJump");
    }
}