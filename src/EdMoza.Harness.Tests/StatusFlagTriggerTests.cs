// t_b3e5a391: the STATUS FLAG TRIGGERS section — per-flag voices bound to a
// Status.json flag transition edge (Set / Cleared / Both), configured in the
// Configure UI and folded into the engine via ConfigMapper →
// EngineRuntimeConfig.StatusFlagTriggers → SetStatusFlagTriggers. In
// HandleFlagTransition a flag that IS in the configured trigger set is OWNED by
// that section: on its bound edge it emits the configured voice and preempts the
// generic override/EffectMap fallback; on a non-matching edge it fires nothing
// (and releases a held continuous block). The MOZA-overlap suppression gate still
// applies. Flags not in the set are untouched — today's shipped behavior remains.

using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Tests;

public class StatusFlagTriggerTests
{
    private static (EffectEngine engine, List<Signal> signals) Rig()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals);
    }

    private static void Configure(EffectEngine engine, string flag, EffectSpec spec, StatusFlagEdge edge)
        => engine.SetStatusFlagTriggers(new[] { new StatusFlagTriggerSpec(flag, spec, edge) });

    private static Signal Send(List<Signal> signals)
        => signals.First(s => s.Operation == "send");

    // ---- Set edge ---------------------------------------------------------
    [Fact]
    public void Set_Edge_On_Fires_Tuned_Voice_And_Preempts_Default()
    {
        var (engine, signals) = Rig();
        Configure(engine, "SrvDriveAssist",
            new EffectSpec("SrvDriveAssist", "square", 0.7, 300, "y"), StatusFlagEdge.Set);

        var result = engine.HandleFlagTransition("SrvDriveAssist", on: true, observedAt: 0.0);

        Assert.NotNull(result);
        Assert.Equal("start", result!.Operation);
        var send = Send(signals);
        Assert.Equal("square", send.EffectType);   // the configured voice, not the map default
        Assert.Equal(0.7, send.Magnitude);
        Assert.Equal(300, send.DurationMs);
        Assert.Equal("y", send.Axis);
    }

    [Fact]
    public void Set_Edge_On_Cleared_Does_Not_Fire()
    {
        var (engine, signals) = Rig();
        Configure(engine, "SrvDriveAssist",
            new EffectSpec("SrvDriveAssist", "square", 0.7, 300, "y"), StatusFlagEdge.Set);

        engine.HandleFlagTransition("SrvDriveAssist", on: true, observedAt: 0.0);
        signals.Clear();

        var cleared = engine.HandleFlagTransition("SrvDriveAssist", on: false, observedAt: 1.0);

        Assert.Null(cleared);
        Assert.Empty(signals);
        Assert.Equal(1, engine.DroppedNoEffect);
    }

    // ---- Cleared edge -------------------------------------------------------
    [Fact]
    public void Cleared_Edge_Fires_On_Off_Not_On_Set()
    {
        var (engine, signals) = Rig();
        Configure(engine, "SrvDriveAssist",
            new EffectSpec("SrvDriveAssist", "constant", 0.5, 150, "x"), StatusFlagEdge.Cleared);

        var on = engine.HandleFlagTransition("SrvDriveAssist", on: true, observedAt: 0.0);
        Assert.Null(on);                 // rising edge not bound
        Assert.Empty(signals);
        Assert.Equal(1, engine.DroppedNoEffect);

        var off = engine.HandleFlagTransition("SrvDriveAssist", on: false, observedAt: 1.0);
        Assert.NotNull(off);
        Assert.Equal("start", off!.Operation);
        Assert.Equal("constant", Send(signals).EffectType);
    }

    // ---- Both edge ----------------------------------------------------------
    [Fact]
    public void Both_Edge_Fires_On_Any_Transition()
    {
        var (engine, signals) = Rig();
        Configure(engine, "SrvDriveAssist",
            new EffectSpec("SrvDriveAssist", "sine", 0.4, 200, "both"), StatusFlagEdge.Both);

        var on = engine.HandleFlagTransition("SrvDriveAssist", on: true, observedAt: 0.0);
        Assert.Equal("start", on!.Operation);
        signals.Clear();
        var off = engine.HandleFlagTransition("SrvDriveAssist", on: false, observedAt: 1.0);
        Assert.Equal("start", off!.Operation);              // falling edge bound too
        Assert.Equal("sine", Send(signals).EffectType);
    }

    // ---- Continuous voice: engage on Set, release on Cleared (Both) ----------
    [Fact]
    public void Continuous_Trigger_Engages_On_Set_And_Releases_On_Off()
    {
        var (engine, signals) = Rig();
        var spec = new EffectSpec("SrvDriveAssist", "sine", 0.4, 0, "both", Continuous: true);
        Configure(engine, "SrvDriveAssist", spec, StatusFlagEdge.Both);

        var on = engine.HandleFlagTransition("SrvDriveAssist", on: true, observedAt: 0.0);
        Assert.Equal("start", on!.Operation);
        Assert.True(engine.ActiveBlocks().ContainsKey("SrvDriveAssist"));

        var off = engine.HandleFlagTransition("SrvDriveAssist", on: false, observedAt: 5.0);
        Assert.Equal("release", off!.Operation);
        Assert.Empty(engine.ActiveBlocks());
    }

    // ---- Edge-mismatch on a held continuous voice releases the block ---------
    [Fact]
    public void Set_Only_Continuous_Still_Releases_On_Off()
    {
        // Edge=Set means OFF is NOT a configured edge — the voice must not re-fire,
        // but a held continuous block from a prior engage MUST be released so a
        // stuck force cannot persist on the stick.
        var (engine, signals) = Rig();
        Configure(engine, "SrvDriveAssist",
            new EffectSpec("SrvDriveAssist", "sine", 0.4, 0, "both", Continuous: true), StatusFlagEdge.Set);

        engine.HandleFlagTransition("SrvDriveAssist", on: true, observedAt: 0.0);
        Assert.True(engine.ActiveBlocks().ContainsKey("SrvDriveAssist"));

        var off = engine.HandleFlagTransition("SrvDriveAssist", on: false, observedAt: 5.0);
        Assert.Equal("release", off!.Operation);   // released, not re-fired
        Assert.Empty(engine.ActiveBlocks());
    }

    // ---- MOZA-overlap suppression still gating owned flags ------------------
    [Fact]
    public void Suppressed_Flag_Trigger_Remains_Suppressed()
    {
        // Overheating is covered natively by MOZA's "Overheat Warning" event and is
        // suppressed by default. Even after the operator binds it as a Status Flag
        // trigger, the fire-point gate must still drop it (the toggle in the MOZA
        // events section is what removes it from suppression).
        var (engine, signals) = Rig();
        engine.SetSuppressedEffects(new[] { "Overheating" });
        Configure(engine, "Overheating",
            new EffectSpec("Overheating", "square", 0.10, 120, "both"), StatusFlagEdge.Both);

        var result = engine.HandleFlagTransition("Overheating", on: true, observedAt: 0.0);

        Assert.Null(result);
        Assert.Empty(signals);
        Assert.Equal(1, engine.DroppedNoEffect);
    }

    [Fact]
    public void Suppressed_Trigger_Still_Releases_Held_Continuous_On_Off()
    {
        // Mirrors the generic path: a held continuous block must not stick even when
        // the cause is suppressed and the OFF edge would otherwise be a no-fire.
        var (engine, signals) = Rig();
        Configure(engine, "Overheating",
            new EffectSpec("Overheating", "square", 0.10, 0, "both", Continuous: true), StatusFlagEdge.Both);
        // Engage while NOT suppressed, then suppress before the OFF arrives.
        engine.HandleFlagTransition("Overheating", on: true, observedAt: 0.0);
        Assert.True(engine.ActiveBlocks().ContainsKey("Overheating"));
        engine.SetSuppressedEffects(new[] { "Overheating" });
        signals.Clear();

        var off = engine.HandleFlagTransition("Overheating", on: false, observedAt: 5.0);

        Assert.Equal("release", off!.Operation);
        Assert.Empty(engine.ActiveBlocks());
    }

    // ---- Unconfigured flags keep today's behavior ----------------------------
    [Fact]
    public void Unconfigured_Flag_Keeps_Existing_Default()
    {
        var (engine, signals) = Rig();

        var result = engine.HandleFlagTransition("Gear", on: true, observedAt: 0.0);

        // Gear's shipped default recipe still fires: the multi-phase forward travel
        // (t_gearseq3: mechanism travel ~4.5s @~6Hz, FORWARD + constant lock thunk), emitted
        // as a one-shot register + send + start on engage. Assert the compiled default.
        Assert.NotNull(result);
        var send = Send(signals);
        Assert.Equal("triangle", send.EffectType);
        Assert.Equal(0.11, send.Magnitude);
        Assert.Equal(4500, send.DurationMs);
    }

    [Fact]
    public void Configuring_One_Flag_Does_Not_Affect_Another()
    {
        var (engine, signals) = Rig();
        Configure(engine, "SrvDriveAssist",
            new EffectSpec("SrvDriveAssist", "square", 0.7, 300, "y"), StatusFlagEdge.Set);

        var gear = engine.HandleFlagTransition("Gear", on: true, observedAt: 0.0);

        Assert.NotNull(gear);                       // Gear not owned by the section…
        Assert.Equal("triangle", Send(signals).EffectType); // …uses its map default (t_gearseq)
    }

    // ---- edmoza-gui-v3: DISABLED triggers never occupy the owned-flag set ----------

    [Fact]
    public void Disabled_Trigger_Does_Not_Own_Flag_Dedicated_Voice_Fires()
    {
        // A DISABLED legacy Overheating / GlideMode entry must NOT occupy the
        // owned-flag set — otherwise the tuned dedicated voice block (guarded by
        // `!ContainsKey(flag)`) is bypassed and heat-warning / glide never fire by
        // default. SetStatusFlagTriggers now skips !Enabled at the engine seam.
        var (engine, signals) = Rig();
        engine.SetStatusFlagTriggers(new[]
        {
            new StatusFlagTriggerSpec("Overheating",
                new EffectSpec("Overheating", "square", 0.10, 120, "both"), StatusFlagEdge.Both,
                Enabled: false),
            new StatusFlagTriggerSpec("GlideMode",
                new EffectSpec("GlideMode", "sine", 0.3, 300, "both"), StatusFlagEdge.Both,
                Enabled: false),
        });

        // Overheating is NOT owned -> the dedicated heat-warning voice fires (a signal
        // without the drop — suppressed would null it too, so assert on the signal shape).
        var heat = engine.HandleFlagTransition("Overheating", on: true, observedAt: 0.0);
        Assert.NotNull(heat);
        Assert.Equal("start", heat!.Operation);
        var send = Send(signals);
        Assert.Equal("Overheating", send.EffectName);

        signals.Clear();

        // GlideMode is NOT owned -> the dedicated glide-infinity voice fires.
        var glide = engine.HandleFlagTransition("GlideMode", on: true, observedAt: 1.0);
        Assert.NotNull(glide);
        Assert.Equal("start", glide!.Operation);
    }

    [Fact]
    public void Disabled_Trigger_Does_Not_Preempt_MassLock_Inertia_Voice()
    {
        // v3.1 regression (operator: mass-lock never fired on v2 — which still had the
        // disabled-trigger bug). A DISABLED 'MassLocked' statusFlagTriggers entry must NOT
        // occupy the owned-flag set, so the dedicated MassLocked flag block (EffectMap[16]
        // = EffectTuning.MassLockedInertiaType 'inertia', 0.35, both, continuous) fires on
        // bit-16 ON — same disabled-preemption guarantee as OverheatWarning/GlideMode.
        var (engine, signals) = Rig();
        engine.SetStatusFlagTriggers(new[]
        {
            new StatusFlagTriggerSpec("MassLocked",
                new EffectSpec("MassLocked", "square", 0.7, 300, "y"), StatusFlagEdge.Both,
                Enabled: false),
        });

        // MassLocked is NOT owned -> the dedicated inertia voice fires.
        var result = engine.HandleFlagTransition("MassLocked", on: true, observedAt: 0.0);
        Assert.NotNull(result);
        Assert.Equal("start", result!.Operation);

        var send = Send(signals);
        Assert.Equal(EffectTuning.MassLockedInertiaType, send.EffectType);   // inertia
        Assert.Equal(EffectTuning.MassLockedInertiaMagnitude, send.Magnitude); // 0.35
        Assert.Equal(EffectTuning.MassLockedInertiaAxis, send.Axis);          // both
        Assert.True(send.DurationMs == 0, "mass-lock inertia is a CONTINUOUS voice (docked-null gate releases it)");

        // And it must actually be held (StartContinuous), not a dropped one-shot.
        Assert.True(engine.ActiveBlocks().ContainsKey("MassLocked"));
    }

    [Fact]
    public void Enabled_Trigger_Owns_Flag_And_Preempts_Dedicated_Voice()
    {
        // A genuinely ENABLED spark owner still occupies the set (enabled behavior
        // unchanged): the configured voice fires on its bound edge, not the dedicated one.
        var (engine, signals) = Rig();
        engine.SetStatusFlagTriggers(new[]
        {
            new StatusFlagTriggerSpec("Overheating",
                new EffectSpec("Overheating", "square", 0.10, 120, "both"), StatusFlagEdge.Both,
                Enabled: true),
        });

        var result = engine.HandleFlagTransition("Overheating", on: true, observedAt: 0.0);
        Assert.NotNull(result);
        Assert.Equal("start", result!.Operation);
        var send = Send(signals);
        Assert.Equal(0.10, send.Magnitude);   // the bound voice, not the dedicated heat cadence
    }

    // ---- Registry completeness -----------------------------------------------
    [Fact]
    public void Registry_Covers_Full_32bit_Flags_And_Flags2()
    {
        // t_b3e5a391: the Configure UI seeds a row per enumerated flag. Lock that
        // every tracked bit round-trips through the canonical name maps and that
        // AllNames carries both fields (so the loader diffs and the UI seed agree).
        foreach (var (bit, _) in FlagBits.Registry)
            Assert.Equal(bit, FlagBits.NameToBit(FlagBits.BitToName(bit)!));
        foreach (var (_, name) in FlagBits.Registry2)
            Assert.DoesNotContain(FlagBits.Registry, r => r.Name == name); // global uniqueness
        Assert.Equal(
            FlagBits.Registry.Count + FlagBits.Registry2.Count,
            FlagBits.AllNames.Distinct().Count());
        // The 32-bit Flags field expands every registered bit to true at that bit.
        foreach (var (bit, name) in FlagBits.Registry)
            Assert.True(FlagBits.Expand(1L << bit)[name]);
    }
}