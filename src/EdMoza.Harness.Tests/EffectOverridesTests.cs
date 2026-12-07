// M3-UI-WIRING: the engine must run off the SAME config the UI edits, not the
// baked-in EffectMap. These tests cover JSON-driven effect overrides keyed by
// the logical effect name (the UI Config effect id), so a configured effect
// can replace a default's magnitude/type/duration/axis at runtime.

using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Tests;

public class EffectOverridesTests
{
    // ---- helpers ---------------------------------------------------------
    private static (EffectEngine engine, List<Signal> signals) Rig()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals);
    }

    private static Signal SendSignal(IReadOnlyList<Signal> signals)
        => signals.First(s => s.Operation == "send");

    private static Signal CaptureSend(Action<EffectEngine> fire)
    {
        var (engine, signals) = Rig();
        fire(engine);
        return SendSignal(signals);
    }

    // ---- tests -----------------------------------------------------------
    [Fact]
    public void Journal_Override_Replaces_Default_Spec()
    {
        // v3.6: uses HullDamage (a synchronous one-shot) as the override vehicle; FSDJump's
        // default kick is now 3s-deferred, which would hide the immediate override emit.
        var (engine, signals) = Rig();
        // Override HullDamage: flip to a hard constant, which proves we use the override.
        engine.SetEffectOverrides(new[]
        {
            new EffectSpec("HullDamage", "constant", 0.9, 100, "y"),
        });

        var primary = engine.HandleJournalEvent("HullDamage", observedAt: 0.0);
        var send = SendSignal(signals);

        Assert.NotNull(primary);
        Assert.Equal("constant", send.EffectType);
        Assert.Equal(0.9, send.Magnitude);
        Assert.Equal(100, send.DurationMs);
        Assert.Equal("y", send.Axis);
    }

    [Fact]
    public void Unoverridden_Event_Keeps_Default_Map()
    {
        // t_27ed2bd6: FSDJump's default END kick fires IMMEDIATELY (no 5s delay — the delay
        // belongs to the hyperspace ENTRY only) as a FRONT 800ms ramp, so a plain fire shows
        // the default ramp shape on the wire without needing a manual tick.
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetEffectOverrides(new[] { new EffectSpec("CustomPing", "square", 0.75, 250, "x") });

        engine.HandleJournalEvent("FSDJump", observedAt: 0.0);
        var send = SendSignal(signals);
        Assert.Equal("ramp", send.EffectType);   // FSDJump = RAMP (entry surge kick shape)
        Assert.Equal(0.85, send.Magnitude);
        Assert.Equal(800, send.DurationMs);      // t_27ed2bd6: matching 800ms ramp build
        Assert.Equal("y", send.Axis);
        Assert.Equal(0, send.DirectionY);        // FRONT (arrival surge pushes forward)
        Assert.Equal(0, send.DirectionX);
    }

    [Fact]
    public void Flag_Override_Replaces_Default_By_Logical_Name()
    {
        // MassLocked is continuous inertia by default; override to continuous damper.
        var send = CaptureSend(e =>
        {
            e.SetEffectOverrides(new[]
            {
                new EffectSpec("MassLocked", "damper", 0.3, 0, "both", Continuous: true),
            });
            e.HandleFlagTransition("MassLocked", on: true, observedAt: 0.0);
        });
        Assert.Equal("damper", send.EffectType);
        Assert.Equal(0.3, send.Magnitude);
        Assert.Equal(0, send.DurationMs);
    }

    [Fact]
    public void Override_With_No_Default_Mapping_Still_Applies_For_Journal()
    {
        var (engine, signals) = Rig();
        // A brand-new effect the UI adds that the default map does not have.
        engine.SetEffectOverrides(new[] { new EffectSpec("CustomPing", "constant", 0.5, 120, "x") });

        var primary = engine.HandleJournalEvent("CustomPing", observedAt: 0.0);
        Assert.NotNull(primary);
        Assert.Equal("CustomPing", primary!.EffectName);
        var send = SendSignal(signals);
        Assert.Equal("constant", send.EffectType);
        Assert.Equal(0.5, send.Magnitude);
    }

    [Fact]
    public void Reset_Keeps_Overrides_But_Clears_Counters()
    {
        // v3.6: uses FuelScoop (a synchronous one-shot) as the override vehicle; FSDJump's
        // kick is now 3s-deferred, which would hide the immediate post-reset override emit.
        var (engine, signals) = Rig();
        engine.SetEffectOverrides(new[] { new EffectSpec("FuelScoop", "square", 0.9, 200, "y") });
        engine.HandleJournalEvent("FuelScoop", observedAt: 0.0);
        Assert.Equal(1, engine.TotalCauses);

        engine.Reset();

        Assert.Equal(0, engine.TotalCauses);
        signals.Clear();
        engine.HandleJournalEvent("FuelScoop", observedAt: 0.0);
        var send = SendSignal(signals);
        Assert.Equal("square", send.EffectType);   // override survives reset (config source)
    }
}