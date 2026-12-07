// epic t_20e2567c V2 — the ENGINE N-TRACK PARALLEL-LAYER VOICE PLAYER (deterministic seam).
//
// V1's player resolves a 1-track named voice through the existing single-block
// FireScoopSequence. This V2 card generalizes to N PARALLEL TRACKS, each on its OWN
// SDK block, coordinated by ONE cadence timer (TickVoiceTimeline) + ONE gate so a
// re-fire CANCELLS every track of the previous voice (no stacking). Parallel tracks
// ARE the "on top of each other" / layered case, and this generalizes the existing
// 2-voice hyperspace Lissajous (each axis on its own block tracing the sideways-8).
//
// The played force honors MasterGain (Scaled) and the per-axis EffectiveXDirection
// fallback exactly like every other voice, because the N-track player reuses the SAME
// EmitScoopPhase primitive the single-track path uses. Everything is asserted on the
// force-delivering wire payload (ForceTuple EXCLUDES the effect-name/source LABELS,
// which are not part of the physical force). The real-clock regression that proves the
// N-track player advances under the REAL 10ms timer lives in
// VoiceParallelRealRuntimeTests; these tests drive the same seam deterministically.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class VoiceParallelLayerTests
{
    private sealed class FakeClock
    {
        public double Now = 1000.0;
        public Func<double> Get() => () => Now;
    }

    /// <summary>Drive the deterministic seam for <paramref name="maxSteps"/> 10ms steps so
    /// the whole multi-track timeline (all phases + all terminal releases) lands.</summary>
    private static (EffectEngine engine, List<Signal> signals, FakeClock clock)
        RunTimeline(Action<EffectEngine> setup, int maxSteps = 3000)
    {
        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        setup(engine);
        for (int i = 0; i < maxSteps; i++)
        {
            clock.Now += 0.010;
            engine.TickVoiceTimeline();
        }
        return (engine, signals, clock);
    }

    /// <summary>A 2-track voice; each track is a 2-phase finite sequence
    /// (square m1/d1ms, then triangle m2/d2ms).</summary>
    private static Voice TwoTrack(params (double m1, int d1, double m2, int d2)[] tracks)
    {
        var list = tracks.Select(t => new VoiceTrack(new[]
        {
            new VoiceStep("square", t.m1, t.d1),
            new VoiceStep("triangle", t.m2, t.d2),
        })).ToList();
        return new Voice("Two Track", "auto", list);
    }

    // ---- Layered = tracks on DISTINCT blocks, playing together -------------------

    [Fact]
    public void HyperspaceSway_Plays_Two_Tracks_On_Distinct_Blocks_And_Holds_Until_Cancelled()
    {
        // The seeded Hyperspace Sway is the 2-track Lissajous: X at f (lateral-inward
        // corner 9000), Y at 2f (forward corner 0). V2 must play it as TWO layered
        // tracks, EACH on its OWN block, and because each track is a continuous
        // (dur 0) primitive, the figure HOLDS until the voice is cancelled (re-fire) —
        // this is exactly the "no stacking / gate cancels all tracks" continuous case.
        EffectTuning.ClearRecordedDefaults();
        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetVoices(VoiceLibrary.Seed());

        var first = engine.PlayVoice(VoiceLibrary.Ids.HyperspaceSway,
            "voice", VoiceLibrary.Ids.HyperspaceSway, clock.Now);
        Assert.NotNull(first);
        Assert.Equal("start", first!.Operation);

        // Both tracks fire phase 0 synchronously, each on its OWN block.
        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Equal(2, sends.Count);
        Assert.NotEqual(sends[0].EffectBlock, sends[1].EffectBlock);   // distinct blocks (layered)
        var x = sends.Single(s => s.Axis == "x");
        var y = sends.Single(s => s.Axis == "y");
        Assert.Equal("sine", x.EffectType);
        Assert.Equal("sine", y.EffectType);
        // X lateral-inward (9000), Y longitudinal-forward (18000 -> uses DirY 0 in 0..36000 scale here).
        Assert.Equal(9000, x.DirectionX);
        Assert.Equal(0, y.DirectionY);
        // Values come from the SAME sway config the source engine builds the Lissajous from.
        var cfg = EffectTuning.ResolveSpaceTurbulenceSway();
        Assert.Equal(cfg.MagnitudeFor("x"), x.Magnitude, 3);
        Assert.Equal(cfg.PeriodFor("x"), x.PeriodMs);
        Assert.Equal(cfg.PhaseFor("x"), x.Phase);
        Assert.Equal(cfg.PhaseFor("y"), y.Phase);

        // Continuous tracks HOLD: advancing time does NOT auto-release them.
        clock.Now += 5.0;
        engine.TickVoiceTimeline();
        Assert.DoesNotContain(signals, s => s.Operation == "release");
    }

    [Fact]
    public void HyperspaceSway_Nonzero_Overlay_Phase_Rides_The_Fast_Axis_On_The_Wire()
    {
        // A persisted `ffb-save --sway` overlay with a fast-axis phase offset must reach
        // the wire on the DOUBLED (fast) axis exactly like the source Lissajous — proving
        // the V2 player does not drop the phase that makes the figure a true sideways-8
        // (the ≥1-track path already carried it; the parallel path must too).
        EffectTuning.ClearRecordedDefaults();
        EffectTuning.RecordSpaceTurbulenceSway(new SpaceTurbulenceSwayConfig(
            Enabled: true, MagnitudeX: 0.22, MagnitudeY: 0.22, BasePeriodMs: 1800,
            FrequencyRatio: 2.0, DoubledAxis: "y", PhaseUnits: 9000));

        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetVoices(VoiceLibrary.Seed());   // SwayVoice reads the applied overlay

        engine.PlayVoice(VoiceLibrary.Ids.HyperspaceSway,
            "voice", VoiceLibrary.Ids.HyperspaceSway, clock.Now);
        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Equal(2, sends.Count);
        var x = sends.Single(s => s.Axis == "x");
        var y = sends.Single(s => s.Axis == "y");   // fast (doubled) axis when DoubledAxis=y
        Assert.Equal(9000, y.Phase);
        Assert.Equal(0, x.Phase);                   // the slow axis stays phase 0
    }

    [Fact]
    public void ReFire_Cancels_All_Tracks_Of_The_Previous_Voice_No_Stacking()
    {
        EffectTuning.ClearRecordedDefaults();
        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetVoices(new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase)
        {
            ["ga"] = TwoTrack((0.30, 200, 0.10, 300), (0.20, 250, 0.40, 250)),
            ["gb"] = TwoTrack((0.50, 100, 0.25, 200), (0.15, 300, 0.30, 150)),
        });

        var fa = engine.PlayVoice("ga", "voice", "ga", clock.Now);
        Assert.NotNull(fa);
        var aSends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Equal(2, aSends.Count);
        var aBlocks = aSends.Select(s => s.EffectBlock).ToHashSet();
        int refireAt = signals.Count;

        // Advance a little: ga's phase 1 is due at ~200ms, so nothing new fires yet.
        clock.Now += 0.100;
        engine.TickVoiceTimeline();

        // The GATE: re-firing cancels ALL ga tracks (releases its blocks) then starts gb.
        var fb = engine.PlayVoice("gb", "voice", "gb", clock.Now);
        Assert.NotNull(fb);
        var bBlocks = signals.Skip(refireAt).Where(s => s.Operation == "send")
            .Select(s => s.EffectBlock).ToHashSet();
        Assert.Equal(2, bBlocks.Count);
        Assert.True(bBlocks.All(b => !aBlocks.Contains(b)), "new voice must allocate fresh blocks");

        // Every cancelled track's block is released to silence.
        var releases = signals.Where(s => s.Operation == "release").ToList();
        foreach (var blk in aBlocks) Assert.Contains(releases, s => s.EffectBlock == blk);

        // Run the timeline well past ga's remaining phases: NO ga send may appear after
        // the refire — the previous voice is fully cancelled, so nothing stacks on top.
        clock.Now += 2.0;
        engine.TickVoiceTimeline();
        var sendsAfterRefire = signals.Skip(refireAt).Where(s => s.Operation == "send").ToList();
        Assert.True(sendsAfterRefire.All(s => !aBlocks.Contains(s.EffectBlock)),
            $"no stacking: the cancelled voice must not keep sending (got blocks {string.Join(",", sendsAfterRefire.Select(s => s.EffectBlock.ToString()))})");
    }

    // ---- Finite N-track: full sequences on distinct blocks, per-track releases ----

    [Fact]
    public void Finite_TwoTrack_Play_Full_Sequences_On_Distinct_Blocks_And_Release_Each()
    {
        EffectTuning.ClearRecordedDefaults();
        var voice = new Voice("Finite", "auto", new[]
        {
            new VoiceTrack(new[]
            {
                new VoiceStep("square", 0.30, 200),
                new VoiceStep("triangle", 0.10, 300),
            }),
            new VoiceTrack(new[]
            {
                new VoiceStep("sine", 0.20, 150),
                new VoiceStep("square", 0.50, 350),
                new VoiceStep("constant", 0.0, 100),   // PAUSE on this track
            }),
        });

        var (_, signals, _) = RunTimeline(e =>
        {
            e.SetVoices(new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase) { ["finite"] = voice });
            e.PlayVoice("finite", "voice", "finite", 1000.0);
        });

        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Equal(5, sends.Count);   // 2 + 3

        var byBlock = sends.GroupBy(s => s.EffectBlock).ToList();
        Assert.Equal(2, byBlock.Count);   // two tracks, two distinct blocks
        Assert.Equal(new[] { 2, 3 }, byBlock.Select(g => g.Count()).OrderBy(c => c).ToArray());
        var blockA = byBlock.Single(g => g.Count() == 2).Key;   // 2-phase track
        var blockB = byBlock.Single(g => g.Count() == 3).Key;   // 3-state track (incl pause)
        Assert.NotEqual(blockA, blockB);

        // Per-block ordering and the pause landing silently on ITS OWN block.
        var aSends = sends.Where(s => s.EffectBlock == blockA).ToList();
        var bSends = sends.Where(s => s.EffectBlock == blockB).ToList();
        Assert.Equal("square", aSends[0].EffectType);
        Assert.Equal("triangle", aSends[1].EffectType);
        Assert.True(signals.IndexOf(aSends[0]) < signals.IndexOf(aSends[1]),
            "track A steps must be strictly ordered");
        Assert.Equal("sine", bSends[0].EffectType);
        Assert.Equal("square", bSends[1].EffectType);
        Assert.Equal("constant", bSends[2].EffectType);   // the PAUSE is this track's 3rd step
        Assert.Equal(0.0, bSends[2].Magnitude, 3);
        Assert.Equal(100, bSends[2].DurationMs);

        // Each track terminates with a release on ITS OWN block (two releases total).
        var releases = signals.Where(s => s.Operation == "release").ToList();
        Assert.Equal(2, releases.Count);
        Assert.Contains(releases, s => s.EffectBlock == blockA);
        Assert.Contains(releases, s => s.EffectBlock == blockB);
        Assert.NotEqual(releases.First(r => r.EffectBlock == blockA).EffectBlock,
            releases.First(r => r.EffectBlock == blockB).EffectBlock);
    }

    // ---- Honours MasterGain + the EffectiveXDirection fallback -------------------

    [Fact]
    public void MasterGain_Scales_All_Parallel_Track_Phase_Magnitudes()
    {
        EffectTuning.ClearRecordedDefaults();
        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.MasterGain = 0.5;
        var voice = new Voice("Gain", "auto", new[]
        {
            new VoiceTrack(new[] { new VoiceStep("square", 0.30, 100) }),
            new VoiceTrack(new[] { new VoiceStep("sine", 0.60, 150) }),
        });
        engine.SetVoices(new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase) { ["gain"] = voice });

        engine.PlayVoice("gain", "voice", "gain", clock.Now);
        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Equal(2, sends.Count);
        Assert.Contains(sends, s => s.EffectType == "square" && Math.Abs(s.Magnitude - 0.15) < 1e-6);
        Assert.Contains(sends, s => s.EffectType == "sine" && Math.Abs(s.Magnitude - 0.30) < 1e-6);
    }

    [Fact]
    public void EffectiveXDirection_Fallback_Applies_Valid_Lateral_Angle_To_X_Or_Both_Track()
    {
        // A layered track on axis "both" that supplies no explicit lateral corner
        // (dirX 0) must reach the wire with the engine's EffectiveXDirection fallback
        // (9000, a valid lateral angle) — exactly like today's continuous voices.
        EffectTuning.ClearRecordedDefaults();
        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var voice = new Voice("XDir", "auto", new[]
        {
            new VoiceTrack(new[] { new VoiceStep("constant", 0.30, 200, Axis: "both") }),
            new VoiceTrack(new[] { new VoiceStep("constant", 0.30, 200, Axis: "y") }),
        });
        engine.SetVoices(new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase) { ["xdir"] = voice });

        engine.PlayVoice("xdir", "voice", "xdir", clock.Now);
        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Equal(2, sends.Count);
        var both = sends.Single(s => s.Axis == "both");
        Assert.Equal(9000, both.DirectionX);   // EffectiveXDirection fallback
        var y = sends.Single(s => s.Axis == "y");
        Assert.Equal(0, y.DirectionX);         // pure-Y keeps 0
    }

    // ---- Guardrail: per-voice block cap (~8) guards block exhaustion ------------

    [Fact]
    public void Voice_With_More_Than_Eight_Tracks_Is_Refused_Not_Fired()
    {
        EffectTuning.ClearRecordedDefaults();
        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var tracks = Enumerable.Range(0, 9)
            .Select(i => new VoiceTrack(new[] { new VoiceStep("constant", 0.10, 100) }))
            .ToList();
        var voice = new Voice("Too Many", "auto", tracks);
        engine.SetVoices(new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase) { ["toomany"] = voice });

        Assert.Null(engine.PlayVoice("toomany", "voice", "toomany", clock.Now));
        Assert.Empty(signals);   // nothing reached the wire
    }
}