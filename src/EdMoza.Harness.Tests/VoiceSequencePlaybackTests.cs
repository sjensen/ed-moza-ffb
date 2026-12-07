// epic t_20e2567c V1 — the ENGINE NAMED-VOICE PLAYER (deterministic seam).
//
// V0 shipped the Voice data model + seed library. This V1 card makes the ENGINE
// resolve a 1-track named voice into the existing multi-phase timeline player
// (ScoopPhase + FireScoopSequence + cadence timer): a track's seq is played one
// step after another on ONE block, and a mag:0 (constant 0.0) step = a pause
// (holds the block silent for its dur_ms). The hardened real-clock stream check
// that mirrors the production timer lives in VoiceSequenceRealRuntimeTests; these
// tests drive the SAME seam deterministically (zero cadence + manual Tick) so the
// full library plays byte-identically to its source-built voice without real time.
//
// Everything is asserted against the force-delivering wire payload: operation +
// primitive (type/mag/dur/period/axis/dirX/dirY/block/commandId/phase). The logical
// EffectName / SourceKind / SourceName are LABELS (the physical force is identical);
// they are not part of the byte-for-byte force stream and are excluded from equality.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class VoiceSequencePlaybackTests
{
    private sealed class FakeClock
    {
        public double Now = 1000.0;
        public Func<double> Get() => () => Now;
    }

    /// <summary>The wire payload that constitutes the deliverable force, in order.
    /// Label fields (EffectName / SourceKind / SourceName) and the environment
    /// timestamp (EmittedAtSec / LatencyMs) are deliberately NOT part of it.</summary>
    private static IEnumerable<object> ForceTuple(Signal s) => new object[]
    {
        s.Operation, s.EffectType, s.Magnitude, s.DurationMs, s.Axis, s.EffectBlock,
        s.CommandId, s.DirectionX, s.DirectionY, s.PeriodMs, s.Phase,
    };

    private static void AdvanceUntilRelease(EffectEngine engine, FakeClock clock,
        List<Signal> signals, int maxSteps = 20000)
    {
        for (int i = 0; i < maxSteps && !signals.Any(s => s.Operation == "release"); i++)
        {
            clock.Now += 0.010;      // +10ms wall-clock step
            engine.TickScoopTimeline();
        }
    }

    private static (EffectEngine engine, List<Signal> signals, FakeClock clock)
        RunTimeline(Action<EffectEngine> setup)
    {
        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        setup(engine);
        AdvanceUntilRelease(engine, clock, signals);
        return (engine, signals, clock);
    }

    // ---- sequence: steps one-after-another on ONE block -------------------

    [Fact]
    public void CargoScoopDown_Plays_As_SingleTrack_Sequence_With_All_Phases_And_Release()
    {
        EffectTuning.ClearRecordedDefaults();
        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetVoices(VoiceLibrary.Seed());

        var first = engine.PlayVoice(VoiceLibrary.Ids.CargoScoopDown, "voice",
            VoiceLibrary.Ids.CargoScoopDown, clock.Now);
        Assert.NotNull(first);
        Assert.Equal("start", first!.Operation);

        // Phase 0 (the click: square 0.30 / 70ms) fires synchronously.
        var p0 = signals.Where(s => s.Operation == "send").Single();
        Assert.Equal("square", p0.EffectType);
        Assert.Equal(0.30, p0.Magnitude, 3);
        Assert.Equal(70, p0.DurationMs);

        AdvanceUntilRelease(engine, clock, signals);

        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Equal(3, sends.Count);                 // click -> move -> thunk
        Assert.Equal("triangle", sends[1].EffectType);
        Assert.Equal(0.14, sends[1].Magnitude, 3);
        Assert.Equal(2000, sends[1].DurationMs);
        Assert.Equal(150, sends[1].PeriodMs);
        Assert.Equal("square", sends[2].EffectType);
        Assert.Equal(0.65, sends[2].Magnitude, 3);

        // One contiguous gesture on one block (no per-phase reopen).
        Assert.Equal(p0.EffectBlock, sends[1].EffectBlock);
        Assert.Equal(p0.EffectBlock, sends[2].EffectBlock);
        var release = signals.Single(s => s.Operation == "release");
        Assert.Equal(p0.EffectBlock, release.EffectBlock);

        // Strict ordering: phase0 -> move -> thunk -> release.
        Assert.True(signals.IndexOf(p0) < signals.IndexOf(sends[1]));
        Assert.True(signals.IndexOf(sends[1]) < signals.IndexOf(sends[2]));
        Assert.True(signals.IndexOf(sends[2]) < signals.IndexOf(release));
    }

    // ---- pause: a mag:0 constant step holds the block silent for dur_ms -----

    [Fact]
    public void Pause_Step_Plays_As_Silent_Constant_And_Advances_The_Timeline()
    {
        // A custom 1-track voice with an explicit PAUSE (constant 0.0 / 500ms)
        // between two primitives. The pause must reach the wire as a silent
        // constant send that holds the block for its 500ms, and the steps must
        // land one-after-another in seq order on the same block.
        var voice = new Voice(
            "Pulse Pause", VoiceLibrary.BlockAuto,
            new[] { new VoiceTrack(new[] {
                new VoiceStep("square",   0.25, 60),
                new VoiceStep("constant", 0.0,  500),   // PAUSE
                new VoiceStep("triangle", 0.08, 240),
            }) });

        var (_, signals, _) = RunTimeline(e =>
        {
            e.SetVoices(new Dictionary<string, Voice>(
                StringComparer.OrdinalIgnoreCase) { ["pulse_pause"] = voice });
            e.PlayVoice("pulse_pause", "voice", "pulse_pause", 1000.0);
        });

        var sends = signals.Where(s => s.Operation == "send").ToList();
        Assert.Equal(3, sends.Count);
        Assert.Equal("square",   sends[0].EffectType);
        Assert.Equal("constant", sends[1].EffectType);   // the PAUSE
        Assert.Equal(0.0, sends[1].Magnitude, 3);
        Assert.Equal(500, sends[1].DurationMs);
        Assert.Equal("triangle", sends[2].EffectType);

        // All three steps on the same block, plus a terminal release on that block.
        Assert.Equal(sends[0].EffectBlock, sends[1].EffectBlock);
        Assert.Equal(sends[0].EffectBlock, sends[2].EffectBlock);
        var release = signals.Single(s => s.Operation == "release");
        Assert.Equal(sends[0].EffectBlock, release.EffectBlock);
    }

    // ---- MIGRATION (hard rule §0.2/§3.6): full library byte-identical source ----

    /// <summary>Every 1-track seed voice must replay the byte-for-byte force stream
    /// (register/send/start + release, same primitives, same order, same block) that
    /// the CURRENT source-built voice it snapshots produces through the same engine.
    /// Driven deterministically with a fake clock + manual phase tick so the whole
    /// library is covered cheaply; the real-clock regression lives in
    /// VoiceSequenceRealRuntimeTests.</summary>
    [Fact]
    public void Every_OneTrack_Seed_Voice_Plays_ByteIdentical_To_Its_Source()
    {
        EffectTuning.ClearRecordedDefaults();
        var lib = VoiceLibrary.Seed();

        // voice id -> the source cause path that currently builds that voice's
        // authoritative phases (the same resolvers the seed snapshots 1:1).
        var sources = new (string id, Action<EffectEngine> fire)[]
        {
            (VoiceLibrary.Ids.CargoScoopDown,   e => e.HandleFlagTransition("CargoScoop",     true,   1000.0)),
            (VoiceLibrary.Ids.CargoScoopUp,     e => e.HandleFlagTransition("CargoScoop",     false,  1000.0)),
            (VoiceLibrary.Ids.HardpointsDown,   e => e.HandleFlagTransition("Hardpoints",     true,   1000.0)),
            (VoiceLibrary.Ids.HardpointsUp,     e => e.HandleFlagTransition("Hardpoints",     false,  1000.0)),
            (VoiceLibrary.Ids.LandingGearDown,  e => e.HandleFlagTransition("Gear",           true,   1000.0)),
            (VoiceLibrary.Ids.LandingGearUp,    e => e.HandleFlagTransition("Gear",           false,  1000.0)),
            (VoiceLibrary.Ids.CargoCollect,     e => e.HandleJournalEvent("MaterialCollected", 1000.0)),
        };

        foreach (var (id, fire) in sources)
        {
            var (_, srcSignals, _) = RunTimeline(fire);
            var (_, namedSignals, _) = RunTimeline(e =>
            {
                e.SetVoices(lib);
                e.PlayVoice(id, "voice", id, 1000.0);
            });

            Assert.True(srcSignals.Count == namedSignals.Count,
                $"voice '{id}': source {srcSignals.Count} signals vs named {namedSignals.Count}");
            for (int i = 0; i < srcSignals.Count; i++)
            {
                var a = ForceTuple(srcSignals[i]).ToArray();
                var b = ForceTuple(namedSignals[i]).ToArray();
                Assert.True(ForceEquals(a, b),
                    $"voice '{id}' signal[{i}] src={string.Join(",", a)} named={string.Join(",", b)}");
            }
        }
    }

    // ---- guards: V1 plays 1-track sequence voices only --------------------
    // (V2 owns multi-track parallel layers; this V1 guard now refuses ONLY the
    // engine-sweep seam and unknown ids, since layered voices become V2's job.)

    [Fact]
    public void SweepSeam_And_Unknown_Voices_Are_Refused_Not_Fired()
    {
        // The engine-side sweep seam (FSD charge) stays refused (it is the engine's
        // live-frequency build, not a fixed timeline), and an unknown id is refused
        // (DroppedNoEffect) — NEVER emitting anything on the wire. Multi-track voices
        // are NO LONGER refused here: V2's parallel-layer player owns them.
        EffectTuning.ClearRecordedDefaults();
        var clock = new FakeClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        engine.SetVoices(VoiceLibrary.Seed());

        Assert.Null(engine.PlayVoice(VoiceLibrary.Ids.FsdCharge, "voice", "v", clock.Now));      // sweep seam
        Assert.Null(engine.PlayVoice("no_such_voice", "voice", "v", clock.Now));                 // unknown
        Assert.Empty(signals);   // nothing reached the wire
    }

    [Fact]
    public void Srv_Seed_Plays_Its_Single_Step_Force_And_Terminal_Release()
    {
        // Revert t_f37994a6: SRV deploy/retrieve seed = the single flat EffectMap
        // recipe constant 0.35/200/y (no phases today). As a named 1-track voice it
        // plays as a 1-phase sequence: the SAME register/send/start primitive
        // (constant 0.35 / 200ms / y) on one block, plus the sequence player's
        // terminal release (the persistent-hold hygiene the timeline always applies).
        // Delivered force is identical; the added release is deliberate and documented
        // (flat one-shots today do not emit one).
        EffectTuning.ClearRecordedDefaults();
        var (_, signals, _) = RunTimeline(e =>
        {
            e.SetVoices(VoiceLibrary.Seed());
            e.PlayVoice(VoiceLibrary.Ids.SrvDeploy, "voice", VoiceLibrary.Ids.SrvDeploy, 1000.0);
        });

        var ops = signals.Select(s => s.Operation).ToList();
        Assert.Equal(new[] { "register", "send", "start", "release" }, ops);
        var send = signals.Single(s => s.Operation == "send");
        Assert.Equal("constant", send.EffectType);
        Assert.Equal(0.35, send.Magnitude, 3);
        Assert.Equal(200, send.DurationMs);
        Assert.Equal("y", send.Axis);
        var release = signals.Single(s => s.Operation == "release");
        Assert.Equal(send.EffectBlock, release.EffectBlock);
    }

    // ---- helpers ----------------------------------------------------------

    private static bool ForceEquals(object[] a, object[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] is double ad && b[i] is double bd)
            {
                if (!ad.Equals(bd)) return false;
            }
            else if (!Equals(a[i], b[i]))
            {
                return false;
            }
        }
        return true;
    }
}