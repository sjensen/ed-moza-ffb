// t_stuckforce (2026-10-26, operator-confirmed): held continuous effects did NOT
// release on their OFF edges / jump arrivals. FSD charge started block#17 then
// re-engaged block#43 with ZERO release signals; Overheating released to block#0
// while the buzz ran on block#57; both jumped completions ignored the release.
// These tests lock in the guarantee: a physical stop (release op) is emitted on
// EVERY OFF edge / jump arrival, regardless of suppression state or which route
// engaged the effect, and it targets the block the effect actually engaged.

using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Tests;

public class StuckForceReleaseTests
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

    private static Signal StartOf(IReadOnlyList<Signal> signals, string name)
        => signals.Last(s => s.EffectName == name && s.Operation == "start");

    // ---- FSD jump arrival must ALWAYS release the held charge even when the
    // FSDJump recipe itself is overlap-suppressed (MOZA fires the jump natively).

    private static readonly double SwayEntrySec = EffectTuning.FsdEntryKickDelayMs / 1000.0;

    [Fact]
    public void Suppressed_Hyperspace_FSDJump_Still_Releases_Charge_And_Sway()
    {
        // The operator session: charge engaged block#17, FSDJump fired, and the
        // charge stayed on the stick until process restart. Here FSDJump is in the
        // suppression set (MOZA-native jump) — the release must STILL reach the base.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Hyperspace"));
        // t_hyperspace_sway_defer: land the deferred tunnel sway so both axes are engaged
        // (with the entry jolt) before the suppressed arrival tests their release.
        now += SwayEntrySec;
        engine.TickDelayedOneShots();
        int chargeBlock = engine.ActiveBlocks()[ChargeName];
        int turbXBlock = engine.ActiveBlocks()[TurbulenceXName];
        int turbYBlock = engine.ActiveBlocks()[TurbulenceYName];
        signals.Clear();

        engine.SetSuppressedEffects(new[] { "FSDJump" });
        var primary = engine.HandleJournalEvent("FSDJump", observedAt: 5.0);

        Assert.Null(primary);                              // suppressed: no kick recipe
        var releases = signals.Where(s => s.Operation == "release").ToList();
        Assert.Contains(releases, r => r.EffectName == ChargeName && r.EffectBlock == chargeBlock);
        Assert.Contains(releases, r => r.EffectName == TurbulenceXName && r.EffectBlock == turbXBlock);
        Assert.Contains(releases, r => r.EffectName == TurbulenceYName && r.EffectBlock == turbYBlock);
        // Nothing stuck: the physical blocks were stopped.
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Key == ChargeName);
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Key == TurbulenceXName);
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Key == TurbulenceYName);
    }

    [Fact]
    public void Suppressed_Supercruise_FSDJump_Still_Releases_Charge()
    {
        // Supercruise FSDJump is the spurious/no-kick arrival; its charge must
        // still release on arrival even when the FSDJump event is suppressed.
        var (engine, signals) = Rig();
        engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Supercruise"));
        int chargeBlock = engine.ActiveBlocks()[ChargeName];
        signals.Clear();

        engine.SetSuppressedEffects(new[] { "FSDJump" });
        var primary = engine.HandleJournalEvent("FSDJump", observedAt: 5.0, extra: Jump("Supercruise"));

        Assert.Null(primary);
        Assert.Contains(signals, s => s.Operation == "release" && s.EffectName == ChargeName
            && s.EffectBlock == chargeBlock);
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Key == ChargeName);
    }

    [Fact]
    public void FSDJump_Charge_Engage_Arrival_Release_Lifecycle_Emits_Physical_Stop()
    {
        // Minimal acceptance lifecycle: engage charge -> jump arrival -> release.
        // The release op must carry the SAME block the charge engaged on.
        var (engine, signals) = Rig();

        engine.HandleJournalEvent("StartJump", observedAt: 0.0);
        int chargeBlock = engine.ActiveBlocks()[ChargeName];
        signals.Clear();

        var primary = engine.HandleJournalEvent("FSDJump", observedAt: 5.0);

        Assert.NotNull(primary);   // unsuppressed: end-kick also fires
        Assert.Contains(signals, s => s.Operation == "release" && s.EffectName == ChargeName
            && s.EffectBlock == chargeBlock);
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Key == ChargeName);
    }

    // ---- Stale-ledger releases: even when _active lost the registration (the
    // base still holds the block), the OFF edge emits a stop on the last block.

    [Fact]
    public void FsdCharging_OFF_After_Suppression_Toggle_Still_Releases_Same_Block()
    {
        // Engage while NOT suppressed (take-over config), then suppression flips on
        // before the OFF edge — the release must still stop the charge block.
        var (engine, signals) = Rig();
        var on = engine.HandleFlagTransition("FsdCharging", on: true, observedAt: 0.0);
        int chargeBlock = on!.EffectBlock;
        signals.Clear();

        engine.SetSuppressedEffects(new[] { "FsdCharging" });
        var off = engine.HandleFlagTransition("FsdCharging", on: false, observedAt: 5.0);

        Assert.NotNull(off);
        Assert.Equal("release", off!.Operation);
        Assert.Equal(chargeBlock, off.EffectBlock);
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Key == ChargeName);
    }

    [Fact]
    public void Release_After_Reset_Emits_Physical_Stop_For_Held_Charge()
    {
        // Run-boundary Reset dropped the ledger without a release in the operator
        // session (next charge got a NEW block while the old block kept forcing).
        // The engine must emit the stop BEFORE clearing so the base returns to
        // silence instead of stranding the force.
        var (engine, signals) = Rig();
        engine.HandleFlagTransition("FsdCharging", on: true, observedAt: 0.0);
        int chargeBlock = engine.ActiveBlocks()[ChargeName];
        signals.Clear();

        engine.Reset();

        Assert.Contains(signals, s => s.Operation == "release" && s.EffectName == ChargeName
            && s.EffectBlock == chargeBlock);
        Assert.Empty(engine.ActiveBlocks());
    }

    // ---- Overheating: the OFF edge must release the block the buzz ACTUALLY
    // engaged (operator: release went to block#0 while the buzz played block#57).

    [Fact]
    public void Overheat_OFF_Releases_The_Real_Buzz_Block_Not_Zero()
    {
        double now = 0.0;
        var engine = new EffectEngine(() => now, overheatCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        engine.HandleFlagTransition("Overheating", on: true, observedAt: 0.0);
        var buzzStart = StartOf(signals, "Overheating");
        Assert.True(buzzStart.EffectBlock > 0, "buzz must engage a real block");
        signals.Clear();

        var off = engine.HandleFlagTransition("Overheating", on: false, observedAt: 1.0);

        Assert.NotNull(off);
        Assert.Equal("release", off!.Operation);
        Assert.Equal(buzzStart.EffectBlock, off.EffectBlock);   // NOT block#0
    }

    [Fact]
    public void Overheat_OFF_Under_Suppression_Still_Releases_Real_Buzz_Block()
    {
        // Engage while NOT suppressed (buzz on a real block), flip suppression on,
        // then the OFF edge — the release must still target the real buzz block.
        double now = 0.0;
        var engine = new EffectEngine(() => now, overheatCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        engine.HandleFlagTransition("Overheating", on: true, observedAt: 0.0);
        var buzzStart = StartOf(signals, "Overheating");
        signals.Clear();

        engine.SetSuppressedEffects(new[] { "Overheating" });
        var off = engine.HandleFlagTransition("Overheating", on: false, observedAt: 1.0);

        Assert.NotNull(off);
        Assert.Equal("release", off!.Operation);
        Assert.Equal(buzzStart.EffectBlock, off.EffectBlock);
    }

    // ---- Sibling seams keep the same guarantee (stale ledger still stops).

    [Fact]
    public void Suppressed_Shields_OFF_Still_Emits_Release_On_Same_Block()
    {
        var (engine, signals) = Rig();
        var on = engine.HandleFlagTransition("Shields", on: true, observedAt: 0.0);
        Assert.NotNull(on);
        int block = on!.EffectBlock;
        signals.Clear();

        engine.SetSuppressedEffects(new[] { "Shields" });
        var off = engine.HandleFlagTransition("Shields", on: false, observedAt: 5.0);

        Assert.NotNull(off);
        Assert.Equal("release", off!.Operation);
        Assert.Equal(block, off.EffectBlock);
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Key == "Shields");
    }

    // ---- t_dupengage: a duplicate ON edge must NOT allocate a second block.
    // The 609 stop op is per-block and only the newest registration is tracked, so
    // the first block would keep forcing on the base (log 23:53:01.029/.080:
    // Supercruise engaged block#27 then block#29 51ms later, block#27 orphaned).

    [Fact]
    public void Duplicate_ON_Edge_Reuses_Held_Block_Not_Allocates_New()
    {
        var (engine, signals) = Rig();
        var first = engine.HandleFlagTransition("Supercruise", on: true, observedAt: 0.0);
        Assert.NotNull(first);
        int block = first!.EffectBlock;
        signals.Clear();

        // Second ON edge 51ms later (status re-poll / journal+status double route).
        var second = engine.HandleFlagTransition("Supercruise", on: true, observedAt: 0.051);

        Assert.NotNull(second);
        Assert.Equal(block, second!.EffectBlock);   // same physical block, no orphan
        Assert.Equal(block, engine.ActiveBlocks()["Supercruise"]);
        // Every start emitted for the flag carries that one block — nothing else
        // was ever registered on the base.
        Assert.DoesNotContain(signals,
            s => s.Operation == "start" && s.EffectBlock != block);
        Assert.DoesNotContain(signals,
            s => s.EffectName == "Supercruise" && s.EffectBlock != block);
    }

    [Fact]
    public void Duplicate_ON_Then_OFF_Releases_Once_On_The_Engaged_Block()
    {
        var (engine, signals) = Rig();
        var first = engine.HandleFlagTransition("Supercruise", on: true, observedAt: 0.0);
        int block = first!.EffectBlock;
        engine.HandleFlagTransition("Supercruise", on: true, observedAt: 0.051);
        signals.Clear();

        var off = engine.HandleFlagTransition("Supercruise", on: false, observedAt: 1.0);

        Assert.NotNull(off);
        Assert.Equal("release", off!.Operation);
        Assert.Equal(block, off.EffectBlock);
        Assert.Equal(1, signals.Count(s => s.Operation == "release"));
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Key == "Supercruise");
    }

    [Fact]
    public void Duplicate_ON_Does_Not_Starve_Subsequent_Blocks()
    {
        // After the dup-engage release, a fresh engage must still allocate a
        // (possibly wrapped) block and run a full register/send/start lifecycle.
        var (engine, signals) = Rig();
        engine.HandleFlagTransition("Supercruise", on: true, observedAt: 0.0);
        engine.HandleFlagTransition("Supercruise", on: true, observedAt: 0.051);
        engine.HandleFlagTransition("Supercruise", on: false, observedAt: 1.0);
        signals.Clear();

        var re = engine.HandleFlagTransition("Supercruise", on: true, observedAt: 2.0);

        Assert.NotNull(re);
        Assert.Contains(signals, s => s.Operation == "register" && s.EffectBlock == re!.EffectBlock);
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectBlock == re!.EffectBlock);
        Assert.Contains(signals, s => s.Operation == "start" && s.EffectBlock == re!.EffectBlock);
    }
}
