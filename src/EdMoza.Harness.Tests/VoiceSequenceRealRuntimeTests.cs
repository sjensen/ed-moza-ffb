// epic t_20e2567c V1 — NAMED-VOICE REAL-RUNTIME REGRESSION.
//
// Mirrors CargoScoopRealRuntimeSequenceTests: it builds the PRODUCTION-default
// engine (REAL wall clock via UtcNow + REAL 10ms one-shot cadence timer), plays a
// 1-track NAMED SEED VOICE through the exact PlayVoice -> FireScoopSequence ->
// (real timer) TickScoopTimeline path, waits REAL wall-clock time for the terminal
// release, and asserts ALL phases + the release reach the wire in order. This is
// the guard that catches the known multi-phase bug class (only phase 0 reaches the
// wire when the real timer is used) applied to the named-voice player, AND it proves
// the seed voice's force stream is byte-identical to the current source-built voice
// it snapshots (migration rule §0.2/§3.6).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class VoiceSequenceRealRuntimeTests : IDisposable
{
    private readonly ConcurrentQueue<Signal> _signals = new();
    private readonly EffectEngine _engine;

    public VoiceSequenceRealRuntimeTests()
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

    private static IEnumerable<object> ForceTuple(Signal s) => new object[]
    {
        s.Operation, s.EffectType, s.Magnitude, s.DurationMs, s.Axis, s.EffectBlock,
        s.CommandId, s.DirectionX, s.DirectionY, s.PeriodMs, s.Phase,
    };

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

    private static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;

    private static void AssertForceEqual(List<Signal> src, List<Signal> named, string id)
    {
        var a = src.Select(ForceTuple).ToArray();
        var b = named.Select(ForceTuple).ToArray();
        Assert.True(a.Length == b.Length,
            $"voice '{id}': source {a.Length} signals vs named {b.Length}");
        for (int i = 0; i < a.Length; i++)
        {
            Assert.True(ForceEquals(a[i].ToArray(), b[i].ToArray()),
                $"voice '{id}' signal[{i}] src={string.Join(",", a[i])} named={string.Join(",", b[i])}");
        }
    }

    private static bool ForceEquals(object[] x, object[] y)
    {
        for (int i = 0; i < x.Length; i++)
        {
            if (x[i] is double xd && y[i] is double yd)
            {
                if (!xd.Equals(yd)) return false;
            }
            else if (!Equals(x[i], y[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// REAL-CLOCK byte-for-byte MIGRATION: playing the seeded cargo_scoop_down voice
    /// must emit the SAME register/send/start force stream (all 3 phases + terminal
    /// release, in order, one block) as firing CargoScoop:ON the source-built way.
    /// </summary>
    [Fact]
    public void RealRuntime_CargoScoopDown_Seed_Matches_Source_Build() 
    {
        // Source-built path through the real timer.
        _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: Now());
        Assert.True(WaitForEffectRelease("CargoScoop", 2500),
            "source-built CargoScoop:ON must reach its terminal release");
        var src = Snapshot();
        Assert.Equal(3, src.Count(s => s.Operation == "send"));

        // Same engine, reset, then the NAMED SEED voice through the real timer.
        _engine.Reset();
        _signals.Clear();
        var first = _engine.PlayVoice(VoiceLibrary.Ids.CargoScoopDown,
            "voice", VoiceLibrary.Ids.CargoScoopDown, Now());
        Assert.NotNull(first);
        Assert.True(WaitForEffectRelease(VoiceLibrary.Ids.CargoScoopDown, 2500),
            "the named seed voice must advance through the REAL 10ms cadence timer and "
            + "terminate — this is the multi-phase stalled-at-phase-0 regression guard");

        var named = Snapshot();
        Assert.Equal(3, named.Count(s => s.Operation == "send"));

        // Byte-for-byte force stream equality (same phases, order, block, primitives).
        AssertForceEqual(src, named, VoiceLibrary.Ids.CargoScoopDown);
    }

    /// <summary>
    /// REAL-CLOCK PAUSE + MIGRATION: playing the seeded cargo_collect voice (a 4-phase
    /// timeline whose phase 2 is a mag:0 PAUSE) must reach the wire as the SAME phases
    /// (+release) as the source MaterialCollected event — proving the pause step plays
    /// through the real timer identically, and the seed is byte-identical to source.
    /// </summary>
    [Fact]
    public void RealRuntime_CargoCollect_Seed_Pause_Matches_Source_Build()
    {
        _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());
        Assert.True(WaitForEffectRelease("MaterialCollected", 4200),
            "source MaterialCollected (~3.0s timeline) must reach its terminal release");
        var src = Snapshot();
        Assert.Equal(4, src.Count(s => s.Operation == "send"));

        _engine.Reset();
        _signals.Clear();
        var first = _engine.PlayVoice(VoiceLibrary.Ids.CargoCollect,
            "voice", VoiceLibrary.Ids.CargoCollect, Now());
        Assert.NotNull(first);
        Assert.True(WaitForEffectRelease(VoiceLibrary.Ids.CargoCollect, 4200),
            "the named cargo_collect seed (with its mag:0 PAUSE) must complete via the real timer");

        var named = Snapshot();
        Assert.Equal(4, named.Count(s => s.Operation == "send"));
        // The PAUSE phase (index 1) is a silent constant 0.0 / 500ms that reached the wire.
        var namedSends = named.Where(s => s.Operation == "send").ToList();
        Assert.Equal("constant", namedSends[1].EffectType);
        Assert.Equal(0.0, namedSends[1].Magnitude, 3);
        Assert.Equal(500, namedSends[1].DurationMs);

        AssertForceEqual(src, named, VoiceLibrary.Ids.CargoCollect);
    }
}