// t_scoopseq REAL-RUNTIME regression (2026-10-16): the pre-existing scoop-sequence
// tests construct EffectEngine with scoopCadence: TimeSpan.Zero — which DISABLES the
// real System.Threading.Timer — and drive the internal TickScoopTimeline seam manually
// via an injected scripted clock. They prove the phase math but never exercise the
// PRODUCTION engine: `new EffectEngine()` default-constructs with a REAL wall clock
// (() => Now = UtcNow.Ticks/1e7) and a REAL 10ms ONE-SHOT self-rescheduling timer
// (ArmScoopTimer). The deployed GUI build stalled at phase 0 (the click) — only the
// 70ms square came out, no triangle move, no thunk, no release — because the real
// runtime cadence driver was silently failing. This test is THE guard that catches it:
// it builds the production-default engine, fires a CargoScoop:ON cause through the exact
// HandleFlagTransition -> FireScoopSequence -> (real 10ms timer) TickScoopTimeline path,
// waits REAL wall-clock time (no fake clock), and asserts ALL 3 deploy phases + the
// terminal release reach the wire in order. It FAILS on the pre-fix code (the repro)
// and PASSES on the fixed code.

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

public class CargoScoopRealRuntimeSequenceTests : IDisposable
{
    // Bounded thread-safe sink: the engine's Emit can fire from the real timer's
    // callback thread, so the collection must tolerate concurrent Adds.
    private readonly ConcurrentQueue<Signal> _signals = new();
    private readonly EffectEngine _engine;
    private readonly ManualResetEventSlim _wall;

    public CargoScoopRealRuntimeSequenceTests()
    {
        EffectTuning.ClearRecordedDefaults();
        // PRODUCTION default engine: REAL clock (UtcNow) + REAL 10ms one-shot timer.
        _engine = new EffectEngine();
        _engine.Subscribe(_signals.Enqueue);
        _wall = new ManualResetEventSlim(false);
    }

    public void Dispose()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine.Reset();
    }

    private List<Signal> Snapshot() => _signals.ToList();

    private static List<Signal> Sends(IEnumerable<Signal> all)
        => all.Where(s => s.Operation == "send").ToList();

    /// <summary>
    /// Poll the sink in REAL wall-clock time until the timeline's terminal release
    /// for CargoScoop has arrived, or the timeout elapses. This is the real-clock
    /// wait the prior tests skipped (they used a fake clock + manual Tick).
    /// </summary>
    private bool WaitForEffectRelease(string effectName, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Snapshot().Any(s => s.Operation == "release" && s.EffectName == effectName))
                return true;
            // Real idle, not a busy spin: let the background timer advance.
            Thread.Sleep(20);
        }
        return false;
    }

    [Fact]
    public void RealRuntime_Deploy_All3Phases_And_Release_Reach_Wire_In_Order()
    {
        // Fire a CargoScoop:ON (deploy) through the same cause path the deployed
        // engine uses. The compiled default is the approved 3-phase timeline.
        _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: CargoScoopRealRuntimeSequenceTests.Now());

        // Phase 0 fires synchronously (square 0.30 / 70ms).
        var phase0 = Sends(Snapshot()).FirstOrDefault();
        Assert.NotNull(phase0);
        Assert.Equal("square", phase0!.EffectType);
        Assert.Equal(0.30, phase0.Magnitude, 3);
        Assert.Equal(70, phase0.DurationMs);

        // The REAL 10ms one-shot timer must then advance the timeline to the triangle
        // move (~+70ms), the square thunk (~+2070ms), and finally the terminal release
        // (~+2120ms). Wait REAL wall-clock time for the release — the production path.
        // (~2.2s sequence; 2.5s timeout gives slack for timer jitter on loaded CI.)
        Assert.True(WaitForEffectRelease("CargoScoop", 2500),
            "the real 10ms cadence timer must advance and terminate the scoop timeline; " +
            "the deployed build stalled at phase 0 — this is the regression");

        var all = Snapshot();
        var sends = Sends(all);

        // All 3 deploy phases must have reached the wire as send ops, in phase order.
        Assert.True(sends.Count >= 3, $"expected >=3 sends, got {sends.Count}");
        Assert.Equal("square", sends[0].EffectType);    // click  (0.30 / 70ms)
        Assert.Equal("triangle", sends[1].EffectType);  // move   (0.14 / 2000ms @150ms)
        Assert.Equal("square", sends[2].EffectType);    // thunk  (0.65 / 50ms)
        Assert.Equal(0.14, sends[1].Magnitude, 3);
        Assert.Equal(2000, sends[1].DurationMs);
        Assert.Equal(150, sends[1].PeriodMs);
        Assert.Equal(0.65, sends[2].Magnitude, 3);
        Assert.Equal(50, sends[2].DurationMs);

        // All phases on ONE block (continuity of the gesture).
        Assert.Equal(phase0.EffectBlock, sends[1].EffectBlock);
        Assert.Equal(phase0.EffectBlock, sends[2].EffectBlock);

        // Terminal release frees the same block.
        var release = all.First(s => s.Operation == "release" && s.EffectName == "CargoScoop");
        Assert.Equal(phase0.EffectBlock, release.EffectBlock);

        // Ordering: register/send/start of move & thunk precede the terminal release.
        Assert.True(phase0.EmittedAtSec <= sends[1].EmittedAtSec);
        Assert.True(sends[1].EmittedAtSec <= sends[2].EmittedAtSec);
        Assert.True(sends[2].EmittedAtSec <= release.EmittedAtSec);
    }

    [Fact]
    public void RealRuntime_SingleVoiceConfigOverride_Does_Not_Collapse_The_MultiPhase_Timeline()
    {
        // t_configoverride (2026-10-16, operationally-verified root cause): the DEPLOYED
        // gui/config.json carried a LEGACY SINGLE-VOICE CargoScoop row (square 0.30 / 70ms).
        // ConfigMapper built it into a non-phased EffectSpec and the engine's OverrideFor()
        // let it WIN over the compiled multi-phase default (EffectTuning.ScoopDeploySpec /
        // EffectMap.ForFlag(9)) — so the deployed build played ONLY phase 0 (the click:
        // bridge.log showed one 'square mag=0.30 70ms op=start' per toggle and NOTHING after).
        // Same t_sotgap class as the recorded-defaults overlay, one layer up: a stale
        // single-voice CONFIG override must not collapse a compiled multi-phase timeline.
        // This regresses the REAL deployed runtime: production engine + real 10ms timer +
        // the exact single-voice override ConfigMapper emits for a default-catalog CargoScoop
        // row. MUST fire all 3 phases + release; FAILS on the pre-fix code.
        _engine.Reset();
        EffectTuning.ClearRecordedDefaults();

        // Exactly what ConfigMapper.ToRuntime -> HarnessEffectBuilder.Build produces for the
        // default catalog CargoScoop row (single voice, NO phases).
        var configOverride = new EffectSpec(
            "CargoScoop", "square", 0.30, 70, "y", Continuous: false,
            PeriodMs: WaveformPeriod.DefaultPeriodMs);
        _engine.SetEffectOverrides(new[] { configOverride });

        _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: CargoScoopRealRuntimeSequenceTests.Now());

        // A compiled multi-phase default is authoritative over a stale single-voice override:
        // the 3-phase click->move->thunk timeline must STILL advance via the real timer,
        // ending in the terminal release.
        Assert.True(WaitForEffectRelease("CargoScoop", 2500),
            "a stale single-voice config override must NOT collapse the compiled multi-phase " +
            "scoop timeline; it still stalls at phase 0 (the deployed defect)");

        var sends = Sends(Snapshot());
        Assert.True(sends.Count >= 3, $"expected the full 3-phase timeline, got {sends.Count} sends");
        Assert.Equal("square", sends[0].EffectType);
        Assert.Equal("triangle", sends[1].EffectType);
        Assert.Equal(0.14, sends[1].Magnitude, 3);
        Assert.Equal(2000, sends[1].DurationMs);
        Assert.Equal(150, sends[1].PeriodMs);
        Assert.Equal("square", sends[2].EffectType);
        Assert.Equal(0.65, sends[2].Magnitude, 3);
    }

    [Fact]
    public void RealRuntime_Retract_2Phases_No_Thunk_Reach_Wire()
    {
        // CargoScoop:OFF = retract = 2 phases (square click + triangle move, NO thunk),
        // direction BACKWARD (dirY 18000), again through the real-timer path.
        _engine.HandleFlagTransition("CargoScoop", on: false, observedAt: CargoScoopRealRuntimeSequenceTests.Now());

        var phase0 = Sends(Snapshot()).FirstOrDefault();
        Assert.NotNull(phase0);
        Assert.Equal(0.30, phase0!.Magnitude, 3);
        Assert.Equal(EffectTuning.CargoScoopRetractDirectionY, phase0.DirectionY); // 18000 backward

        // Wait for the triangle move's arrival (comes ~+70ms; final duration 2000ms,
        // sequence ~2.07s — wait generously for the full 2-phase timeline to settle).
        var sw = Stopwatch.StartNew();
        List<Signal> sends = Sends(Snapshot());
        while (sends.Count < 2 && sw.ElapsedMilliseconds < 2500)
        {
            Thread.Sleep(20);
            sends = Sends(Snapshot());
        }

        Assert.Equal(2, sends.Count);
        Assert.Equal("triangle", sends[1].EffectType);
        Assert.Equal(2000, sends[1].DurationMs);
        Assert.Equal(150, sends[1].PeriodMs);
        Assert.Equal(EffectTuning.CargoScoopRetractDirectionY, sends[1].DirectionY);
        Assert.Equal(sends[0].EffectBlock, sends[1].EffectBlock);
    }

    // ---- t_gearseq3 (operator FINAL 2026-10-17, v3.3): landing gear ---------

    [Fact]
    public void Gear_Deploy_Is_The_Approved_Forward_Travel_Plus_Lock_Thunk()
    {
        // t_gearseq3: gear deploy = mechanism travel (triangle 0.11 / 4500ms @165ms ~6Hz)
        // ending in an END-STOP LOCK THUNK (constant 0.32 / 60ms). Both phases FORWARD
        // (dirY 0), on the single-Y pivot. Total ~4.56s.
        var deploy = EffectMap.ForFlag(2, on: true);
        Assert.NotNull(deploy);
        Assert.NotNull(deploy!.Phases);
        Assert.Equal(2, deploy.Phases.Count);              // travel + lock thunk
        var p = deploy.Phases[0];
        Assert.Equal("triangle", p.EffectType);
        Assert.Equal(0.11, p.Magnitude, 3);
        Assert.Equal(4500, p.DurationMs);
        Assert.Equal(165, p.PeriodMs);
        Assert.Equal("y", p.Axis);
        Assert.Equal(EffectTuning.GearDeployDirectionY, p.DirectionY);   // 0 FORWARD
        // The LOCK THUNK is CONSTANT (604 unidirectional) — never square (603 bidirectional).
        var thunk = deploy.Phases[1];
        Assert.Equal("constant", thunk.EffectType);
        Assert.Equal(0.32, thunk.Magnitude, 3);
        Assert.Equal(60, thunk.DurationMs);
        Assert.Equal(EffectTuning.GearThunkDirectionY, thunk.DirectionY);  // 0 FORWARD
    }

    [Fact]
    public void Gear_Retract_Is_Same_Forward_Timeline_No_Direction_Flip()
    {
        // t_gearseq3 (v3.3): gear retract is the SAME forward timeline as deploy (both-
        // ways-forward). NOT the old ReverseInvert 18000 BACKWARD flip.
        var retract = EffectMap.ForFlag(2, on: false);
        Assert.NotNull(retract);
        Assert.NotNull(retract!.Phases);
        Assert.Equal(2, retract.Phases.Count);
        var retractPhase = retract.Phases[0];
        Assert.Equal("triangle", retractPhase.EffectType);
        Assert.Equal(4500, retractPhase.DurationMs);
        Assert.Equal(EffectTuning.GearDeployDirectionY, retractPhase.DirectionY); // 0 FORWARD (NO flip)
        var thunk = retract.Phases[1];
        Assert.Equal("constant", thunk.EffectType);
        Assert.Equal(0.32, thunk.Magnitude, 3);
        Assert.Equal(60, thunk.DurationMs);
        Assert.Equal(EffectTuning.GearThunkDirectionY, thunk.DirectionY);   // 0 FORWARD
    }

    [Fact]
    public void RealRuntime_Gear_Deploy_Reaches_Wire_As_Phased_Sequence()
    {
        // t_gearseq3: gear deploy through the REAL timer path must play as the phased spec
        // (travel + lock thunk, forward) — not collapse to a single flat sine, and a stale
        // single-voice config override must not collapse it either (the t_configoverride fix).
        _engine.Reset();
        _engine.SetEffectOverrides(new[]
        {
            // Stale single-voice Gear config row (what ConfigMapper emits for the default
            // catalog) — must NOT collapse the compiled multi-phase timeline.
            new EffectSpec("Gear", "sine", 0.18, 2000, "y", Continuous: false,
                PeriodMs: WaveformPeriod.DefaultPeriodMs),
        });

        _engine.HandleFlagTransition("Gear", on: true, observedAt: CargoScoopRealRuntimeSequenceTests.Now());

        // Compiled gear default (via EffectMap.ForFlag(2)) is the 2-phase forward timeline
        // (4500ms triangle travel + 60ms constant thunk = ~4.56s); it must advance through
        // the real timer and end with the terminal release. Wait past ~4.6s + release slack.
        Assert.True(WaitForEffectRelease("Gear", 6500),
            "a stale single-voice gear override must not collapse the compiled gear timeline");

        var sends = Sends(Snapshot()).Where(s => s.EffectName == "Gear").ToList();
        Assert.Equal(2, sends.Count);                   // travel + lock thunk
        Assert.Equal("triangle", sends[0].EffectType);
        Assert.Equal(4500, sends[0].DurationMs);
        Assert.Equal(165, sends[0].PeriodMs);
        Assert.Equal(EffectTuning.GearDeployDirectionY, sends[0].DirectionY);   // forward
        Assert.Equal("constant", sends[1].EffectType);   // LOCK THUNK is constant, never square
        Assert.Equal(0.32, sends[1].Magnitude, 3);
        Assert.Equal(60, sends[1].DurationMs);
        Assert.Equal(EffectTuning.GearThunkDirectionY, sends[1].DirectionY);    // forward
        Assert.Equal(sends[0].EffectBlock, sends[1].EffectBlock);  // one continuous gesture
        var release = Snapshot().FirstOrDefault(s => s.Operation == "release" && s.EffectName == "Gear");
        Assert.NotNull(release);
    }

    /// <summary>Same monotonic epoch base the engine uses (UtcNow.Ticks / 1e7).</summary>
    private static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;
}