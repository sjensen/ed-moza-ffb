// v3.4.3 (2026-10-17) — CARGO-COLLECT voice on the MaterialCollected journal event.
// ED emits MaterialCollected on EVERY cargo canister / material scoop pickup; prior
// builds had NO voice wired (grep MaterialCollected -> zero hits in v3.4.2), so the
// operator got the scoop-deploy click but no collection feel. This suite locks in the
// FINAL LOCKED operator-tuned 4-phase gesture:
//   phase1 square   0.25 /   60ms   (THUNK — dirY 18000 BACK)
//   phase2 constant 0.00 /  500ms   (PAUSE, silent gap)
//   phase3 triangle 0.08 / 2400ms @30ms (~33Hz high-freq smooth hydraulic stroke, dirY 0 FORWARD)
//   phase4 square   0.18 /   40ms   (END CLICK)
// TOTAL = 3.0s (60+500+2400+40 = 3000ms), Y axis, played as ONE continuous timeline on
// ONE block. Each phase carries its OWN DirectionY (mirrors what the operator felt).
//
// Acceptance locked here:
//   (a) MaterialCollected fires the EXACT ordered 4-phase timeline with the exact
//       magnitudes/durations/period/per-phase directions.
//   (b) It plays on ONE block as a sequence (never separate bumps).
//   (c) A stale single-phase recorded-overlay record does NOT clobber the multi-phase
//       default (the t_sotgap rule).
//   (d) It is NOT suppressed in SRV mode (not a ship-class lifecycle event -> fires for
//       whatever vehicle scoops).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class MaterialCollectedVoiceTests : IDisposable
{
    private readonly ConcurrentQueue<Signal> _signals = new();
    private readonly EffectEngine _engine;

    public MaterialCollectedVoiceTests()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine = new EffectEngine();
        _engine.Subscribe(_signals.Enqueue);
    }

    public void Dispose()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine.Reset();
    }

    private List<Signal> Snapshot() => _signals.ToList();

    private static List<Signal> Sends(IEnumerable<Signal> all)
        => all.Where(s => s.Operation == "send").ToList();

    /// <summary>Same monotonic epoch base the engine uses (UtcNow.Ticks / 1e7).</summary>
    private static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;

    // (a) The map + phases hold the exact locked recipe, in order, with per-phase dirs.
    [Fact]
    public void MaterialCollected_Is_Mapped_To_The_Exact_4Phase_Timeline()
    {
        var spec = EffectMap.ForJournalEvent("MaterialCollected");
        Assert.NotNull(spec);
        Assert.NotNull(spec!.Phases);
        Assert.Equal(4, spec.Phases.Count);
        Assert.Equal("MaterialCollected", spec.Name);

        var p = spec.Phases;
        // phase1 THUNK: square 0.25 / 60ms, dirY 18000 BACK
        Assert.Equal("square", p[0].EffectType);
        Assert.Equal(0.25, p[0].Magnitude, 3);
        Assert.Equal(60, p[0].DurationMs);
        Assert.Equal("y", p[0].Axis);
        Assert.Equal(EffectTuning.MaterialCollectedPhase1DirectionY, p[0].DirectionY); // 18000 BACK
        Assert.NotEqual(0, p[0].DirectionY);   // thunk specifically pulls BACK
        // phase2 PAUSE: constant 0.0 / 500ms
        Assert.Equal("constant", p[1].EffectType);
        Assert.Equal(0.0, p[1].Magnitude, 3);
        Assert.Equal(500, p[1].DurationMs);
        // phase3 MOVE: triangle 0.08 / 2400ms @30ms (~33Hz), dirY 0 FORWARD
        Assert.Equal("triangle", p[2].EffectType);
        Assert.Equal(0.08, p[2].Magnitude, 3);
        Assert.Equal(2400, p[2].DurationMs);
        Assert.Equal(30, p[2].PeriodMs);
        Assert.Equal("y", p[2].Axis);
        Assert.Equal(EffectTuning.MaterialCollectedPhase3DirectionY, p[2].DirectionY); // 0 FORWARD
        // phase4 END CLICK: square 0.18 / 40ms
        Assert.Equal("square", p[3].EffectType);
        Assert.Equal(0.18, p[3].Magnitude, 3);
        Assert.Equal(40, p[3].DurationMs);
        Assert.Equal("y", p[3].Axis);

        // Total = 3.0s exactly (60+500+2400+40 = 3000ms).
        Assert.Equal(60 + 500 + 2400 + 40, spec.Phases.Sum(x => x.DurationMs)); // 3000
    }

    // (a) + (b): the real 10ms cadence timer (PRODUCTION default engine) must play the
    // full 4-phase timeline in order and terminate, all on ONE block — never separate bumps.
    [Fact]
    public void RealRuntime_MaterialCollected_All4Phases_OneBlock_And_Release()
    {
        _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        var phase0 = Sends(Snapshot()).FirstOrDefault();
        Assert.NotNull(phase0);
        Assert.Equal("square", phase0!.EffectType);
        Assert.Equal(0.25, phase0.Magnitude, 3);
        Assert.Equal(60, phase0.DurationMs);
        Assert.Equal(EffectTuning.MaterialCollectedPhase1DirectionY, phase0.DirectionY); // 18000 BACK

        // Wait REAL wall-clock time for the terminal release (~3.0s sequence; timeout slack).
        Assert.True(WaitForEffectRelease("MaterialCollected", 4500),
            "the real 10ms cadence timer must advance and terminate the MaterialCollected timeline; " +
            "a timeline stuck at phase0 is the playback bug to catch");

        var sends = Sends(Snapshot());
        Assert.True(sends.Count >= 4, $"expected >=4 sends, got {sends.Count}");

        Assert.Equal("square", sends[0].EffectType);    // THUNK
        Assert.Equal(0.25, sends[0].Magnitude, 3);
        Assert.Equal(60, sends[0].DurationMs);
        Assert.Equal(EffectTuning.MaterialCollectedPhase1DirectionY, sends[0].DirectionY);
        Assert.Equal("constant", sends[1].EffectType);  // PAUSE (0.0 / 500ms)
        Assert.Equal(0.0, sends[1].Magnitude, 3);
        Assert.Equal(500, sends[1].DurationMs);
        Assert.Equal("triangle", sends[2].EffectType);  // MOVE
        Assert.Equal(0.08, sends[2].Magnitude, 3);
        Assert.Equal(2400, sends[2].DurationMs);
        Assert.Equal(30, sends[2].PeriodMs);
        Assert.Equal(EffectTuning.MaterialCollectedPhase3DirectionY, sends[2].DirectionY); // 0 FORWARD
        Assert.Equal("square", sends[3].EffectType);    // END CLICK
        Assert.Equal(0.18, sends[3].Magnitude, 3);
        Assert.Equal(40, sends[3].DurationMs);

        // (b) ONE block for the whole sequence, and the terminal release frees it.
        Assert.Equal(phase0.EffectBlock, sends[1].EffectBlock);
        Assert.Equal(phase0.EffectBlock, sends[2].EffectBlock);
        Assert.Equal(phase0.EffectBlock, sends[3].EffectBlock);
        var release = Snapshot().FirstOrDefault(s => s.Operation == "release" && s.EffectName == "MaterialCollected");
        Assert.NotNull(release);
        Assert.Equal(phase0.EffectBlock, release!.EffectBlock);

        Assert.True(phase0.EmittedAtSec <= sends[1].EmittedAtSec);
        Assert.True(sends[1].EmittedAtSec <= sends[2].EmittedAtSec);
        Assert.True(sends[2].EmittedAtSec <= sends[3].EmittedAtSec);
    }

    // (c) t_sotgap: a stale SINGLE-PHASE recorded overlay (pre--seq) must NOT clobber the
    // compiled MULTI-PHASE default.
    [Fact]
    public void StaleSinglePhase_Overlay_Does_Not_Clobber_The_MultiPhase_Timeline()
    {
        EffectTuning.RecordDefault("MaterialCollected", "square", 0.50, 90, "y"); // stale single-phase

        var spec = EffectMap.ForJournalEvent("MaterialCollected");
        Assert.NotNull(spec);
        Assert.NotNull(spec!.Phases);
        Assert.Equal(4, spec.Phases.Count);   // compiled multi-phase authoritative
        Assert.Equal(0.25, spec.Phases[0].Magnitude, 3);   // phase1 still the approved THUNK
    }

    // (c) engine-side: the same stale single-voice OVERRIDE (what a stale config.json row /
    // ConfigMapper would emit for a default-catalog row) must NOT collapse the timeline at
    // the fire point (EffectEngine.ResolveEffectiveSpec guards override-without-phases vs
    // default-with-phases).
    [Fact]
    public void StaleSingleVoice_ConfigOverride_Does_Not_Collapse_The_MultiPhase_Timeline()
    {
        _engine.SetEffectOverrides(new[]
        {
            new EffectSpec("MaterialCollected", "square", 0.25, 60, "y",
                Continuous: false, PeriodMs: WaveformPeriod.DefaultPeriodMs),
        });

        _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        Assert.True(WaitForEffectRelease("MaterialCollected", 4500),
            "a stale single-voice config override must NOT collapse the compiled multi-phase " +
            "MaterialCollected timeline");
        var sends = Sends(Snapshot());
        Assert.True(sends.Count >= 4, $"expected the full 4-phase timeline, got {sends.Count}");
        Assert.Equal("square", sends[0].EffectType);
        Assert.Equal("constant", sends[1].EffectType);
        Assert.Equal("triangle", sends[2].EffectType);
        Assert.Equal("square", sends[3].EffectType);
    }

    // (d) SRV mode must NOT suppress MaterialCollected — it is NOT a ship-class lifecycle
    // event, so it fires for whatever vehicle scoops (ship OR SRV).
    [Fact]
    public void MaterialCollected_Fires_In_SRV_Mode()
    {
        // Confirmed lookup contract: MaterialCollected is NOT in the ship-class set.
        Assert.False(EffectMap.IsShipClassJournalEvent("MaterialCollected"));

        // Engine gated on a real VehicleModeTracker flipped to SRV.
        var clock = new TestClock();
        var tracker = new VehicleModeTracker();
        var engine = new EffectEngine(clock.Invoke, () => tracker.Current);
        tracker.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, tracker.Current);

        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        var result = engine.HandleJournalEvent("MaterialCollected", observedAt: clock.Now);

        Assert.NotNull(result);                      // must NOT be suppressed
        Assert.Contains(signals, s => s.SourceName == "MaterialCollected");
        Assert.Equal(0, engine.DroppedNoEffect);
    }

    private sealed class TestClock
    {
        public double Now = 100.0;
        public double Invoke() => Now;
    }

    private bool WaitForEffectRelease(string effectName, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Snapshot().Any(s => s.Operation == "release" && s.EffectName == effectName))
                return true;
            Thread.Sleep(20);
        }
        return false;
    }
}