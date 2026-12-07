// t_85278799: suppression of overlapping recipes is the DEFAULT at the ENGINE fire
// point (not just by removing specs from ConfigMapper.ToRuntime), because
// HandleJournalEvent resolves `OverrideFor(cause) ?? EffectMap.ForJournalEvent(cause)`
// — a MOZA-covered cause would otherwise still fire the hardcoded default recipe via
// the EffectMap fallback and double up with MOZA's native firing. These tests lock in
// the gate: a cause in the suppression set never emits a signal, whether it has an
// override, a default map recipe, or nothing at all.

using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Tests;

public class EffectSuppressionTests
{
    // ---- helpers ---------------------------------------------------------
    private static (EffectEngine engine, List<Signal> signals) Rig()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals);
    }

    // ---- tests -----------------------------------------------------------
    [Fact]
    public void Suppressed_Journal_Event_With_Default_Map_Does_Not_Fire()
    {
        // THE acceptance-(c) regression: FSDJump has a hardcoded default recipe in
        // EffectMap, so the `?? EffectMap.ForJournalEvent` fallback WOULD fire it if
        // suppression only filtered the configured list. The fire-point gate must
        // drop it before any recipe lookup.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "FSDJump" });

        var primary = engine.HandleJournalEvent("FSDJump", observedAt: 0.0);

        Assert.Null(primary);
        Assert.Empty(signals);                 // nothing hit the sink
        Assert.Equal(1, engine.DroppedNoEffect);
        Assert.Equal(1, engine.TotalCauses);
    }

    [Fact]
    public void Suppressed_Journal_Event_With_Override_Still_Fails_To_Fire()
    {
        // Even an explicit UI override must not rescue a suppressed cause — the gate
        // sits BEFORE OverrideFor, so MOZA-native still wins on purpose.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "FSDJump" });
        engine.SetEffectOverrides(new[] { new EffectSpec("FSDJump", "constant", 0.9, 100, "y") });

        var primary = engine.HandleJournalEvent("FSDJump", observedAt: 0.0);

        Assert.Null(primary);
        Assert.Empty(signals);
        Assert.Equal(1, engine.DroppedNoEffect);
    }

    [Fact]
    public void Suppressed_Flag_Transition_Does_Not_Fire()
    {
        // Overheating is a continuous status-flag effect (default sine 0.45): because the
        // MOZA "Overheat Warning" toggle is NOT taken over (suppressed by default), our
        // continuous recipe must not engage.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "Overheating" });

        var primary = engine.HandleFlagTransition("Overheating", on: true, observedAt: 0.0);

        Assert.Null(primary);
        Assert.Empty(signals);
        Assert.Equal(1, engine.DroppedNoEffect);
    }

    [Fact]
    public void Non_Suppressed_Event_Still_Fires_From_Default_Map()
    {
        // The set drops only the listed causes — everything else keeps working.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "FSDJump" });

        var primary = engine.HandleJournalEvent("HullDamage", observedAt: 0.0);

        Assert.NotNull(primary);                       // HullDamage is NOT suppressed
        Assert.Contains(signals, s => s.Operation == "send");
        Assert.Equal(0, engine.DroppedNoEffect);
    }

    [Fact]
    public void Suppression_List_Is_Case_Insensitive()
    {
        // Cause names come from the UI config with mixed casing; matching is ordinal-ignore-case,
        // mirroring OverrideFor.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "fsdjump" });

        var primary = engine.HandleJournalEvent("FSDJump", observedAt: 0.0);

        Assert.Null(primary);
        Assert.Empty(signals);
    }

    [Fact]
    public void Clearing_Suppression_Restores_Firing()
    {
        // Clear the set at the engine seam: SetSuppressedEffects(null) removes every
        // suppressed cause directly on the engine, so the cause must fire again
        // immediately. (A fresh config with all toggles OFF actually passes the FULL
        // overlap set via ConfigMapper — only this engine-seam call empties it.)
        // NOTE (v3.6): FSDJump's default kick is now 3s-DEFERRED, so the restore check
        // here uses HullDamage (a default-map one-shot that fires synchronously) to keep
        // the suppression-clear semantics clean.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "HullDamage" });
        Assert.Null(engine.HandleJournalEvent("HullDamage", observedAt: 0.0));

        engine.SetSuppressedEffects(null);   // config with everything off

        var primary = engine.HandleJournalEvent("HullDamage", observedAt: 0.0);
        Assert.NotNull(primary);
        Assert.Contains(signals, s => s.Operation == "send");
    }

    [Fact]
    public void Reset_Keeps_Suppression_Set_But_Clears_Counters()
    {
        // The suppression set is config state (like the overrides) and must survive
        // Reset, which only clears counters/active blocks.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "FSDJump" });
        engine.HandleJournalEvent("FSDJump", observedAt: 0.0);
        Assert.Equal(1, engine.DroppedNoEffect);

        engine.Reset();

        Assert.Equal(0, engine.DroppedNoEffect);
        signals.Clear();
        Assert.Null(engine.HandleJournalEvent("FSDJump", observedAt: 0.0));   // still suppressed
        Assert.Equal(1, engine.DroppedNoEffect);
    }

    [Fact]
    public void Suppressed_FsdCharging_Flag_Does_Not_Engage_Charge_Voice()
    {
        // Merge regression (t_85278799 x t_90bac8f4): FsdCharging overlaps the MOZA
        // "FSD Startup" event and is in the default suppressed set, so by default
        // (toggle OFF) the status-flag path must NOT engage our charge voice — MOZA
        // fires FSD charge natively. The FsdCharging special-case branch is gated on
        // IsSuppressed too, exactly like the generic continuous path.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "FsdCharging" });   // default (all toggles OFF)

        var primary = engine.HandleFlagTransition("FsdCharging", on: true, observedAt: 0.0);

        Assert.Null(primary);
        Assert.Empty(signals);                       // no register/send/start for the charge
        Assert.Equal(1, engine.DroppedNoEffect);
        Assert.Empty(engine.ActiveBlocks());
    }

    [Fact]
    public void Taking_Over_FsdCharging_Flag_ReEngages_Charge_Voice()
    {
        // Toggle ON (take-over) removes FsdCharging from the suppressed set, so the
        // FsdCharging flag routes normally again and engages our charge voice.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "FsdCharging" });
        var dropped = engine.HandleFlagTransition("FsdCharging", on: true, observedAt: 0.0);
        Assert.Null(dropped);
        signals.Clear();

        engine.SetSuppressedEffects(null);           // take the event over (nothing suppressed)

        var primary = engine.HandleFlagTransition("FsdCharging", on: true, observedAt: 1.0);
        Assert.NotNull(primary);
        Assert.Equal("start", primary!.Operation);
        Assert.Contains(signals, s => s.Operation == "send");
        Assert.True(engine.ActiveBlocks().ContainsKey("__fsd_charge"));
    }

    [Fact]
    public void Suppressed_Hardpoints_Deploy_Does_Not_Fire()
    {
        // t_c2cc76f5 Bug1(c): with all MOZA toggles OFF (default) and MOZA native running,
        // deploying hardpoints must emit NO our-voice — the device would otherwise get our
        // Hardpoints shake REPEATEDLY ON TOP of MOZA's native hardpoint vibe (runaway).
        // Hardpoints is a discrete status flag; suppress it and the ON/OFF transitions must
        // produce no signal and no start.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "Hardpoints" });   // default (all toggles OFF)

        var on = engine.HandleFlagTransition("Hardpoints", on: true, observedAt: 0.0);
        var off = engine.HandleFlagTransition("Hardpoints", on: false, observedAt: 1.0);

        Assert.Null(on);
        Assert.Null(off);
        Assert.Empty(signals);                       // no register/send/start
        Assert.Empty(engine.ActiveBlocks());
        Assert.Equal(2, engine.DroppedNoEffect);
    }

    [Fact]
    public void Taking_Over_Hardpoints_ReFires_Deploy()
    {
        // Toggle ON (take-over) removes Hardpoints from the suppressed set, so the deploy
        // transition routes normally again and fires our recipe.
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "Hardpoints" });
        var dropped = engine.HandleFlagTransition("Hardpoints", on: true, observedAt: 0.0);
        Assert.Null(dropped);
        signals.Clear();

        engine.SetSuppressedEffects(null);           // take Hardpoint Deployment over

        var fired = engine.HandleFlagTransition("Hardpoints", on: true, observedAt: 0.0);
        Assert.NotNull(fired);
        Assert.Contains(signals, s => s.Operation == "send");
    }

    [Fact]
    public void Suppressed_Flag_OFF_Still_Releases_A_Held_Continuous_Block()
    {
        // t_85278799 stuck-force regression: if the operator enables the MOZA toggle
        // LIVE while our continuous effect is already engaged, the next OFF transition
        // must release the held block — gating it would leave a constant force stuck
        // on the stick until engine reset/restart.
        var (engine, signals) = Rig();

        // 1) MassLocked NOT suppressed: ON engages our continuous recipe (held).
        var engage = engine.HandleFlagTransition("MassLocked", on: true, observedAt: 0.0);
        Assert.NotNull(engage);
        Assert.Contains(signals, s => s.Operation == "start");
        Assert.Contains(engine.ActiveBlocks(), kv => kv.Key == "MassLocked");

        // 2) Operator suppresses MassLocked live.
        engine.SetSuppressedEffects(new[] { "MassLocked" });

        // 3) The OFF transition arrives while suppressed: it must RELEASE, not drop.
        signals.Clear();
        var release = engine.HandleFlagTransition("MassLocked", on: false, observedAt: 0.0);

        Assert.NotNull(release);
        Assert.Equal("release", release!.Operation);
        Assert.DoesNotContain(engine.ActiveBlocks(), kv => kv.Key == "MassLocked");
        Assert.Contains(signals, s => s.Operation == "release");
    }
}
