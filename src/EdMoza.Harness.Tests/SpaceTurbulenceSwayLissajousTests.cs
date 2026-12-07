// t_hyperspaceLissajous (2026-10-16): the hyperspace / space-turbulence tunnel sway
// must trace a SIDEWAYS-8 (infinity) Lissajous on the stick, not the rigid diagonal
// a single in-phase 'both' sine produced. The engine spawns TWO continuous periodic
// voices on TWO blocks — X at frequency f (DirX 9000, lateral inward) and Y at
// frequency 2f (DirY 0, fwd) — with a 2:1 frequency ratio, so the base composites
// them into the ∞ figure. These tests pin the shape:
//   (a) BOTH an X-direction voice and a Y-direction voice are emitted together,
//   (b) they hold the 2:1 frequency relationship (Y period = X period / 2),
//   (c) the per-axis directions are correct (X dirX 9000, Y dirY 0 forward),
//   (d) a flag-clear release frees BOTH voices (no stuck single-axis force),
//   (e) the doubled-axis, ratio, phase and magnitudes are configurable via the
//       EffectTuning sway overlay (ffb-save --sway) with no rebuild.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

// Serialize the sway-tuning tests: they mutate the static EffectTuning.Overlay.Sway
// (recorded defaults are process-global), so they must not run concurrently with each
// other or with the reworked SpaceTurbulenceVoiceTests. One non-parallel collection.
[CollectionDefinition("SwayCollection", DisableParallelization = true)]
public class SwayCollectionDefinition { }

[Collection("SwayCollection")]
public class SpaceTurbulenceSwayLissajousTests
{
    private const string TurbulenceXName = "__space_turbulence_x";
    private const string TurbulenceYName = "__space_turbulence_y";

    // t_hyperspace_sway_defer (2026-10-27): the tunnel sway now engages at witchspace
    // entry, ~FsdEntryKickDelayMs after StartJump — NOT instantly. The fake-clock Rig
    // drives the deferred-fire seam deterministically: call land() after StartJump to
    // advance past the defer and land the sway (and entry kick).
    private const double SwayEntryDelaySec = EffectTuning.FsdEntryKickDelayMs / 1000.0;

    private static (EffectEngine engine, List<Signal> signals, Action land) Rig()
    {
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals, () => { now += SwayEntryDelaySec; engine.TickDelayedOneShots(); });
    }

    private static IReadOnlyDictionary<string, object> HyperspaceJump()
        => new Dictionary<string, object> { ["JumpType"] = "Hyperspace" };

    private static Signal SendX(IReadOnlyList<Signal> s) => s.Single(x => x.EffectName == TurbulenceXName && x.Operation == "send");
    private static Signal SendY(IReadOnlyList<Signal> s) => s.Single(x => x.EffectName == TurbulenceYName && x.Operation == "send");

    // ---------------------------------------------------------------- (a)+(b)+(c)

    [Fact]
    public void Hyperspace_Sway_Emits_Both_X_And_Y_Voices_With_2to1_Frequency()
    {
        EffectTuning.ClearRecordedDefaults();
        try
        {
            var (engine, signals, land) = Rig();
            engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: HyperspaceJump());
            land();   // t_hyperspace_sway_defer: land the deferred tunnel sway at entry

            var x = SendX(signals);
            var y = SendY(signals);

            // (a) BOTH an X-direction voice and a Y-direction voice.
            Assert.Equal("x", x.Axis);
            Assert.Equal("y", y.Axis);
            Assert.NotEqual(x.EffectBlock, y.EffectBlock);   // one block per axis (whole figure)
            Assert.True(x.DirectionX != 0, "X voice must carry a valid lateral direction");
            Assert.True(y.DirectionY == 0, "Y voice must be the forward (dirY 0) longitudinal");

            // (b) 2:1 frequency relationship: Y period = X period / 2 (Y at 2x).
            Assert.Equal(EffectTuning.SpaceTurbulencePeriodMs, x.PeriodMs);          // X at f
            Assert.Equal(x.PeriodMs / 2, y.PeriodMs);                                // Y at 2f

            // (c) per-axis direction corners land on the wire.
            Assert.Equal(9000, x.DirectionX);
            Assert.Equal(0, y.DirectionY);

            // Both continuous, held through the tunnel, ~ operator feel candidates.
            Assert.Equal(EffectTuning.SpaceTurbulenceMagnitude, x.Magnitude);
            Assert.Equal(EffectTuning.SpaceTurbulenceMagnitude, y.Magnitude);
            Assert.Equal(60000, x.DurationMs);
            Assert.Equal(60000, y.DurationMs);
        }
        finally { EffectTuning.ClearRecordedDefaults(); }
    }

    // ---------------------------------------------------------------- (d) release

    [Fact]
    public void Flag_Clear_Releases_Both_Sway_Voices_Together()
    {
        EffectTuning.ClearRecordedDefaults();
        try
        {
            var (engine, signals, land) = Rig();
            engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: HyperspaceJump());
            land();   // t_hyperspace_sway_defer: land the deferred tunnel sway at entry
            var xBlock = engine.ActiveBlocks()[TurbulenceXName];
            var yBlock = engine.ActiveBlocks()[TurbulenceYName];
            signals.Clear();

            // Tunnel exit: FSDJump releases the sway AND fires the ramp kick.
            engine.HandleJournalEvent("FSDJump", observedAt: 5.0);

            var releases = signals.Where(s => s.Operation == "release").ToList();
            Assert.Contains(releases, r => r.EffectName == TurbulenceXName && r.EffectBlock == xBlock);
            Assert.Contains(releases, r => r.EffectName == TurbulenceYName && r.EffectBlock == yBlock);
            // No stuck force: BOTH axes released.
            Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceXName));
            Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceYName));
        }
        finally { EffectTuning.ClearRecordedDefaults(); }
    }

    // ---------------------------------------------------------------- (e) config

    [Fact]
    public void Doubled_Axis_Is_Configurable_To_X_Without_Rebuild()
    {
        EffectTuning.ClearRecordedDefaults();
        try
        {
            // Flip which axis runs at 2x: DoubledAxis "x" => X at 2f, Y at f (vertical 8).
            EffectTuning.RecordSpaceTurbulenceSway(new SpaceTurbulenceSwayConfig(
                Enabled: true, MagnitudeX: 0.25, MagnitudeY: 0.20,
                BasePeriodMs: 2000, FrequencyRatio: 3.0,
                DoubledAxis: SpaceTurbulenceSwayConfig.DoubledX, PhaseUnits: 4500));

            var (engine, signals, land) = Rig();
            engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: HyperspaceJump());
            land();   // t_hyperspace_sway_defer: land the deferred tunnel sway at entry

            var x = SendX(signals);
            var y = SendY(signals);

            // Doubled axis = X => X runs at 2x (period = base/ratio), Y at the base.
            Assert.Equal((int)System.Math.Round(2000.0 / 3.0), x.PeriodMs);   // X at 3x
            Assert.Equal(2000, y.PeriodMs);                                    // Y at f
            // Phase offset rides the FAST (doubled) axis only.
            Assert.Equal(4500, x.Phase);
            Assert.Equal(0, y.Phase);
            // Per-axis magnitudes applied.
            Assert.Equal(0.25, x.Magnitude);
            Assert.Equal(0.20, y.Magnitude);
        }
        finally { EffectTuning.ClearRecordedDefaults(); }
    }

    [Fact]
    public void Recorded_Sway_Overlay_Wins_Over_Compiled_Defaults_And_Resolves()
    {
        EffectTuning.ClearRecordedDefaults();
        try
        {
            EffectTuning.RecordSpaceTurbulenceSway(new SpaceTurbulenceSwayConfig(
                Enabled: true, MagnitudeX: 0.30, MagnitudeY: 0.30,
                BasePeriodMs: 2400, FrequencyRatio: 2.0,
                DoubledAxis: SpaceTurbulenceSwayConfig.DoubledY, PhaseUnits: 900));

            var sway = EffectTuning.ResolveSpaceTurbulenceSway();
            Assert.Equal(0.30, sway.MagnitudeX);
            Assert.Equal(2400, sway.BasePeriodMs);
            Assert.Equal(900, sway.PhaseUnits);
            Assert.True(sway.ConfiguresDoubledX == false, "DoubledY is the default (sideways-8)");

            // The engine honors the recorded ratio: Y period = base/2, phase 900 on Y.
            var (engine, signals, land) = Rig();
            engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: HyperspaceJump());
            land();   // t_hyperspace_sway_defer: land the deferred tunnel sway at entry
            Assert.Equal(2400, SendX(signals).PeriodMs);
            Assert.Equal(1200, SendY(signals).PeriodMs);
            Assert.Equal(900, SendY(signals).Phase);
        }
        finally { EffectTuning.ClearRecordedDefaults(); }
    }

    [Fact]
    public void Sway_Phase_Rides_The_Wire_On_The_Periodic_Payload()
    {
        EffectTuning.ClearRecordedDefaults();
        try
        {
            var (engine, signals, land) = Rig();
            engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: HyperspaceJump());
            land();   // t_hyperspace_sway_defer: land the deferred tunnel sway at entry
            var y = SendY(signals);
            Assert.Equal(0, y.Phase);   // natural 8 by default (fast axis phase 0)
        }
        finally { EffectTuning.ClearRecordedDefaults(); }
    }
}