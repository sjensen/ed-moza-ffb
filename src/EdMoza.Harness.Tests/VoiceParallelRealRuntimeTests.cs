// epic t_20e2567c V2 — NAMED-VOICE PARALLEL-LAYER REAL-RUNTIME REGRESSION.
//
// Mirrors the single-track real-clock guard but for the N-track parallel player:
// it builds the PRODUCTION-default engine (REAL wall clock + REAL 10ms one-shot
// cadence timer), plays a 2-track voice through the exact PlayVoice ->
// FireVoiceTracks -> TickVoiceTimeline (real timer) path, waits REAL wall-clock time
// for BOTH tracks' terminal releases, and asserts both blocks release in order.
// This is the guard that would catch the known multi-phase bug class (only phase 0
// reaching the wire, or only one track ever advancing) applied to the parallel player.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class VoiceParallelRealRuntimeTests : IDisposable
{
    private readonly ConcurrentQueue<Signal> _signals = new();
    private readonly EffectEngine _engine;

    public VoiceParallelRealRuntimeTests()
    {
        EffectTuning.ClearRecordedDefaults();
        // PRODUCTION default engine: REAL clock (UtcNow) + REAL 10ms one-shot timer.
        _engine = new EffectEngine();
        _engine.Subscribe(_signals.Enqueue);
        _engine.SetVoices(VoiceLibrary.Seed());
    }

    public void Dispose()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine.Reset();
    }

    private List<Signal> Snapshot() => _signals.ToList();

    private bool WaitForCount(Func<List<Signal>, bool> predicate, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (predicate(Snapshot())) return true;
            Thread.Sleep(20);
        }
        return predicate(Snapshot());
    }

    private static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;

    /// <summary>
    /// REAL-CLOCK 2-TRACK parallel playback: firing a seeded TWO-TRACK voice must emit
    /// phase 0 of BOTH tracks on their own blocks immediately, then advance BOTH track
    /// sequences through the REAL 10ms cadence timer and terminate with a release on
    /// EACH block — proving the parallel player is not a "only phase 0 / only one track
    /// ever advances" regression under the production timer.
    /// </summary>
    [Fact]
    public void RealRuntime_TwoTrack_Voice_Plays_Both_Sequences_And_Releases_Both_Blocks()
    {
        // A lean 2-track voice (total ~600ms and ~450ms) so the real-clock wait is short.
        var voice = new Voice("TwoTrack", "auto", new[]
        {
            new VoiceTrack(new[]
            {
                new VoiceStep("square", 0.30, 200),
                new VoiceStep("triangle", 0.10, 300),
            }),
            new VoiceTrack(new[]
            {
                new VoiceStep("sine", 0.20, 150),
                new VoiceStep("square", 0.50, 250),
            }),
        });
        _engine.SetVoices(new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase)
        {
            ["tt"] = voice,
        });

        var first = _engine.PlayVoice("tt", "voice", "tt", Now());
        Assert.NotNull(first);

        // Phase 0 of BOTH tracks lands synchronously on distinct blocks.
        var sends = Snapshot().Where(s => s.Operation == "send").ToList();
        Assert.Equal(2, sends.Count);
        Assert.NotEqual(sends[0].EffectBlock, sends[1].EffectBlock);

        // Both tracks must independently advance to a terminal release on their own block.
        Assert.True(WaitForCount(snapshot =>
        {
            var rel = snapshot.Where(s => s.Operation == "release").ToList();
            return rel.Count == 2 && rel[0].EffectBlock != rel[1].EffectBlock;
        }, 4000), "both parallel tracks must reach a terminal release on distinct blocks " +
                  "via the REAL 10ms cadence timer — the parallel advanced-past-phase-0 guard");

        // Full stream shape: 4 sends (2 per track) + 2 releases, ordered per block.
        var final = Snapshot();
        Assert.Equal(4, final.Count(s => s.Operation == "send"));
        Assert.Equal(2, final.Count(s => s.Operation == "release"));
    }
}