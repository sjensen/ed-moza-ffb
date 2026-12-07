// Multi-candidate motion-struct discrimination (task t_eb9164be).
//
// The signature scan cannot pick a winner with a one-shot liveness blip: a frozen
// "Speed 1" wall flickers once and wins before the real struct is reached. Instead
// we collect EVERY structural match (MotionCandidateTracker over
// MotionPatternScanner.ScanSignalCandidates) and let the OPERATOR discriminate by
// flying a sequenced pattern. Only SPEED + the user-induced DIRECTIONAL channels are
// tracked (Surge/Sway/Heave are not directly steered):
//     straight-line cruise -> real struct holds Speed  (candidates already collected)
//     bring to stop        -> real Speed -> ~0         (Speed  +0x000)
//     pull up              -> real Pitch moves          (Pitch  +0x288)
//     roll                 -> real Roll moves           (Roll   +0x290)
//     yaw (optional)       -> real Yaw moves            (Yaw    +0x28C)
// A frozen wall never changes a channel, so it fails every phase and is never the winner.
//
// These tests mutate the shared byte buffer between ticks to simulate the operator's
// sequenced maneuvers and assert the candidate that actually responded is chosen.

using System;
using EdMoza.Harness.LiveConnect;
using EdMoza.Memory.Offsets;

namespace EdMoza.Harness.Tests;

public class MotionCandidateTrackerTests
{
    private static EdMoza.Memory.Offsets.MemoryRegion Writable(long start, long len)
        => new(start, len, writable: true);

    private static void WriteFloat(byte[] bytes, long off, float v)
    {
        var b = BitConverter.GetBytes(v);
        for (int i = 0; i < 4; i++) bytes[off + i] = b[i];
    }

    /// <summary>Write a full 7-float constellation (Speed + 6 channels) at a byte offset.
    /// Every channel is set explicitly so the struct is structurally plausible and has an
    /// above-floor signal (the scan refuses all-quiet structs).</summary>
    private static void WriteStruct(byte[] bytes, long off, float speed,
        float surge, float sway, float heave, float pitch, float yaw, float roll)
    {
        // FieldDeltas order: Surge +0x270, Sway +0x268, Heave +0x26C, Pitch +0x288, Roll +0x290, Yaw +0x28C.
        var deltas = new long[] { 0x270, 0x268, 0x26C, 0x288, 0x290, 0x28C };
        var vals = new float[] { surge, sway, heave, pitch, roll, yaw };
        WriteFloat(bytes, off, speed);
        for (int i = 0; i < deltas.Length; i++)
            WriteFloat(bytes, off + deltas[i], vals[i]);
    }

    private static EdMoza.Memory.Offsets.ScanConfig LiveConfig(long regionStart, long len)
    {
        var cfg = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500.0f, surgeRef: 0.0f);
        cfg.ReadableRegions = new List<EdMoza.Memory.Offsets.MemoryRegion> { Writable(regionStart, len) };
        cfg.LivenessProbeDelayMs = 0;   // discrimination happens via ticks, not a probe sleep
        return cfg;
    }

    [Fact]
    public void PickWinner_SelectsTheStructThatRespondsToManeuvers()
    {
        // A decoy frozen struct far from the real one. It is structurally plausible with
        // an above-floor channel (so the scan collects it) but NEVER changes.
        const long decoyOfs = 0x1000;
        // The real struct sits deep in the region, at cruise.
        const long realOfs = 4L * 1024 * 1024 + 0x44;

        const long regionLen = 8L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        var bytes = new byte[regionLen];

        // decoy: Speed=1 with a frozen surge 1.0 — structurally plausible, bit-frozen.
        WriteStruct(bytes, decoyOfs, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        // real struct at cruise: Speed 346, tiny residual accelerations (so the scan's
        // "at least one above-floor channel" gate collects it), ~no attitude.
        WriteStruct(bytes, realOfs, 346.0f, 0.05f, -0.02f, 0.03f, 0.001f, 0.0f, 0.0f);

        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));

        // Both matches are collected; the decoy is NOT silently dropped.
        Assert.True(tracker.CandidateCount >= 2, "expected both decoy + real struct as candidates");

        // Operator flies the sequenced pattern. The decoy's cells are never touched, so
        // it stays frozen across every phase.
        WriteStruct(bytes, realOfs, 346.0f, 0.05f, -0.02f, 0.03f, 0.001f, 0.0f, 0.0f);                 // cruise
        tracker.ObserveTick();
        WriteStruct(bytes, realOfs, 0.2f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);                        // full stop: Speed -> ~0
        tracker.ObserveTick();
        WriteStruct(bytes, realOfs, 150.0f, 1.0f, 0.0f, 0.0f, 22.0f, 0.0f, 0.0f);                     // pull up: Pitch moves
        tracker.ObserveTick();
        WriteStruct(bytes, realOfs, 140.0f, 1.0f, 0.0f, 0.0f, 3.0f, 0.0f, 18.0f);                     // roll: Roll moves
        tracker.ObserveTick();
        WriteStruct(bytes, realOfs, 130.0f, 1.0f, 0.0f, 0.0f, 0.0f, 4.0f, 0.5f);                      // yaw: Yaw moves
        tracker.ObserveTick();

        // The discriminating candidate is the one that responded — the real struct,
        // not the frozen 1.0 wall.
        var winner = tracker.PickWinner();
        Assert.NotNull(winner);
        Assert.Equal(memBase + realOfs, winner.Base);
    }

    [Fact]
    public void PickWinner_IsNone_WhenEveryCandidateIsFrozen()
    {
        const long regionLen = 1L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        var bytes = new byte[regionLen];
        // Two decoys, both frozen at structurally-plausible values (above-floor channel).
        WriteStruct(bytes, 0x100, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        WriteStruct(bytes, 0x20000, 2.0f, 0.9f, 0.0f, 0.25f, 0.0f, 0.0f, 0.0f);

        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));
        for (int i = 0; i < 5; i++) tracker.ObserveTick(); // no maneuver: nothing moves

        Assert.Null(tracker.PickWinner());   // no movement => no winner
    }

    [Fact]
    public void SurvivorsAfter_ReturnsOnlyBasesThatRespondedOnChannel()
    {
        const long regionLen = 4L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        var bytes = new byte[regionLen];
        // Real struct deep in the region; decoy frozen.
        const long realOfs = 2L * 1024 * 1024 + 0x40;
        const long decoyOfs = 0x100;
        WriteStruct(bytes, decoyOfs, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        WriteStruct(bytes, realOfs, 200.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);

        var view = new ByteArrayMemoryView(bytes, memBase);

        // Write NEW pitch-only values into the real struct over several ticks: pitchMax grows.
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));
        WriteStruct(bytes, realOfs, 200.0f, 1.0f, 0.0f, 0.0f, 3.0f, 0.0f, 0.0f);
        tracker.ObserveTick();
        WriteStruct(bytes, realOfs, 200.0f, 1.0f, 0.0f, 0.0f, 8.0f, 0.0f, 0.0f);
        tracker.ObserveTick();

        // Only the real struct moved pitch; the decoy never changed. Survivors = real only.
        var surv = tracker.SurvivorsAfter("pitch", threshold: 1.0);
        Assert.Contains((memBase + realOfs).ToString("X"), surv.Split(' '));
        Assert.DoesNotContain((memBase + decoyOfs).ToString("X"), surv.Split(' '));
    }

    [Fact]
    public void ObserveTick_BatchesClusteredCandidatesIntoSingleSpanRead()
    {
        const long regionLen = 4L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        var bytes = new byte[regionLen];
        // Two decoys clustered near the real struct => one tight span.
        const long realOfs = 0x2000 + 0x40;
        const long decoyA = 0x2000 + 0x100;
        const long decoyB = 0x2000 + 0x180;
        WriteStruct(bytes, realOfs, 200.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        WriteStruct(bytes, decoyA, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        WriteStruct(bytes, decoyB, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);

        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));

        // Baseline tick (establishes no-prior baseline), then change pitch on the real struct;
        // a clustered batch read must pick it up in ONE span.
        tracker.ObserveTick();
        WriteStruct(bytes, realOfs, 200.0f, 1.0f, 0.0f, 0.0f, 3.0f, 0.0f, 0.0f);
        tracker.ObserveTick();

        var surv = tracker.SurvivorsAfter("pitch", threshold: 1.0);
        Assert.Contains((memBase + realOfs).ToString("X"), surv.Split(' '));
    }

    [Fact]
    public void Report_IncludesEveryCandidateAndAWinnerOrNone()
    {
        const long regionLen = 1L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        var bytes = new byte[regionLen];
        WriteStruct(bytes, 0x100, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        WriteStruct(bytes, 0x30000, 200.0f, 1.0f, 0.0f, 0.0f, 8.0f, 1.0f, 6.0f);

        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));
        tracker.ObserveTick();   // the 200/pitch8/roll6 struct is "live" right away

        var rep = tracker.Report();
        Assert.Contains("candidate", rep);
        Assert.Contains("tracked=", rep);
        Assert.Contains("winner", rep);
    }

    [Fact]
    public void Decimation_ObservesOnlyEveryNthTick()
    {
        const long regionLen = 1L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        var bytes = new byte[regionLen];
        const long realOfs = 0x30000;
        WriteStruct(bytes, realOfs, 200.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);

        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen), observeEvery: 3);

        // observeEvery=3 => the gate reads on the 3rd, 6th ... tick: (tick % 3) == 0.
        Assert.False(tracker.ShouldObserveThisTick(), "tick 1 should skip");  // 1 % 3 != 0
        Assert.False(tracker.ShouldObserveThisTick(), "tick 2 should skip");  // 2 % 3 != 0
        Assert.True(tracker.ShouldObserveThisTick(),  "tick 3 should observe"); // 3 % 3 == 0
        Assert.False(tracker.ShouldObserveThisTick(), "tick 4 should skip");  // 4 % 3 != 0
        Assert.False(tracker.ShouldObserveThisTick(), "tick 5 should skip");  // 5 % 3 != 0
        Assert.True(tracker.ShouldObserveThisTick(),  "tick 6 should observe"); // 6 % 3 == 0
    }

    // -------------------------------------------------- t_09fec095: game-state hard reject

    /// <summary>A tracker with a frozen decoy at <paramref name="decoySpeed"/> and a real
    /// struct at <paramref name="memBase"/>+<paramref name="realOfs"/> whose speed decays
    /// toward 0 over the observed window — the "journal says stopped, real struct must
    /// decay toward 0" scenario.</summary>
    private static MotionCandidateTracker AtRestTracker(float decoySpeed,
        out long memBase, out long realOfs)
    {
        const long regionLen = 8L * 1024 * 1024;
        memBase = 0x1_0000_0000L;
        realOfs = 4L * 1024 * 1024 + 0x44;
        var bytes = new byte[regionLen];
        // decoy: frozen at decoySpeed with above-floor surge (structural match) that
        // NEVER changes — the "Speed 1" wall family that has been the false-positive.
        WriteStruct(bytes, 0x1000, decoySpeed, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        // real struct: decays toward rest (Speed ~0) as a docked ship should.
        WriteStruct(bytes, realOfs, 5.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));
        tracker.SetGameState(FlightRegime.AtRest);
        // Drive the real struct's speed down toward ~0 over several ticks.
        WriteStruct(bytes, realOfs, 2.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        tracker.ObserveTick();
        WriteStruct(bytes, realOfs, 0.4f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        tracker.ObserveTick();
        WriteStruct(bytes, realOfs, 0.1f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        tracker.ObserveTick();
        return tracker;
    }

    [Fact]
    public void PickWinner_AtRest_RejectsFrozenSpeedWallAndPicksTheStructThatDecays()
    {
        var tracker = AtRestTracker(decoySpeed: 1.0f, out long memBase, out long realOfs);

        // The frozen "Speed 1" wall contradicts the docked/at-rest journal state (Speed
        // never reaches ~0) and must be HARD-REJECTED; the struct that decayed wins.
        var winner = tracker.PickWinner();
        Assert.NotNull(winner);
        Assert.Equal(memBase + realOfs, winner.Base);
        // The frozen Speed-1 wall must be scored as contradicted by the at-rest state.
        var decoy = ResultOf(tracker, 0x1000, memBase);
        Assert.NotNull(decoy);
        if (decoy is not null)
            Assert.True(tracker.IsSpeedContradicted(FlightRegime.AtRest, decoy),
                "the Speed-1 wall must be contradicted at rest");
    }

    [Fact]
    public void PickWinner_AtRest_IsNone_WhenOnlyConstantNonZeroSpeedCandidates()
    {
        const long regionLen = 1L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        var bytes = new byte[regionLen];
        // Two decoys frozen at non-rest speeds (1.0 and 5.0) — both contradict AtRest.
        WriteStruct(bytes, 0x100, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        WriteStruct(bytes, 0x20000, 5.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));
        tracker.SetGameState(FlightRegime.AtRest);
        for (int i = 0; i < 4; i++) tracker.ObserveTick();

        Assert.Null(tracker.PickWinner());   // every candidate contradicted => no winner
    }

    [Fact]
    public void PickWinner_UnknownRegime_DoesNotRejectOnSpeed()
    {
        const long regionLen = 1L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        const long realOfs = 0x30000;
        var bytes = new byte[regionLen];
        // A candidate that responds (pitch moves) but stays at the "Speed 1" signature.
        WriteStruct(bytes, realOfs, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));
        Assert.Equal(FlightRegime.Unknown, tracker.GameState);
        tracker.ObserveTick();   // baseline: a single first read seeds and never leaves Changed set
        // Maneuver: the responder's pitch moves; Unknown regime never rejects on speed.
        WriteStruct(bytes, realOfs, 1.0f, 1.0f, 0.0f, 0.0f, 8.0f, 0.0f, 0.0f);
        tracker.ObserveTick();

        var winner = tracker.PickWinner();
        Assert.NotNull(winner);   // Unknown regime never rejects on speed (back-compat)
        Assert.Equal(memBase + realOfs, winner.Base);
    }

    [Fact]
    public void SurvivorsAfter_AtRest_ExcludesSpeedContradictedBase()
    {
        var tracker = AtRestTracker(decoySpeed: 1.0f, out long memBase, out long realOfs);

        var surv = tracker.SurvivorsAfter("speed", threshold: 1.0);
        var parts = surv.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains((memBase + realOfs).ToString("X"), parts);
        // The frozen Speed-1 wall base must NOT survive an at-rest pass.
        Assert.DoesNotContain((memBase + 0x1000).ToString("X"), parts);
    }

    [Fact]
    public void PickWinner_NormalSpace_RejectsCandidateThatNeverReachesCruise()
    {
        const long regionLen = 4L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        const long realOfs = 2L * 1024 * 1024 + 0x40;
        const long decoyOfs = 0x100;
        var bytes = new byte[regionLen];
        // decoy frozen at Speed 1 (never cruises); real struct cruising at ~346.
        WriteStruct(bytes, decoyOfs, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        WriteStruct(bytes, realOfs, 346.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));
        tracker.SetGameState(FlightRegime.NormalSpace);
        tracker.ObserveTick();   // baseline at cruise; establishes no-prior baseline
        // Maneuver: real struct responds, stays at cruise-class speed; decoy stays frozen.
        WriteStruct(bytes, realOfs, 346.0f, 1.0f, 0.0f, 0.0f, 3.0f, 0.0f, 0.0f);
        tracker.ObserveTick();

        var winner = tracker.PickWinner();
        Assert.NotNull(winner);
        Assert.Equal(memBase + realOfs, winner.Base);   // cruising struct, not the 1.0 wall
    }

    [Fact]
    public void PickWinner_Supercruise_DoesNotRejectOnSpeed()
    {
        const long regionLen = 1L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        const long realOfs = 0x30000;
        var bytes = new byte[regionLen];
        // A candidate at "Speed 1" that responds on pitch. In Supercruise the motion-struct
        // Speed "may not show cruise", so a low speed must NOT trigger a hard reject.
        WriteStruct(bytes, realOfs, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view, LiveConfig(memBase, regionLen));
        tracker.SetGameState(FlightRegime.Supercruise);
        tracker.ObserveTick();   // baseline: a single first read seeds and never leaves Changed set
        // Maneuver: pitch responds at a low "Speed 1"; Supercruise must not hard-reject it.
        WriteStruct(bytes, realOfs, 1.0f, 1.0f, 0.0f, 0.0f, 8.0f, 0.0f, 0.0f);
        tracker.ObserveTick();

        var winner = tracker.PickWinner();
        Assert.NotNull(winner);
        Assert.Equal(memBase + realOfs, winner.Base);
    }

    private static EdMoza.Harness.LiveConnect.MotionCandidateTracker.CandidateStat? ResultOf(
        EdMoza.Harness.LiveConnect.MotionCandidateTracker tracker, long offset, long memBase)
    {
        foreach (var s in tracker.Stats())
            if (s.Base == memBase + offset) return s;
        return null;
    }

    // ---- t_e1df8409: REAL-TIME <=10 candidate live readout ------------------

    [Fact]
    public void LiveReadoutTick_StreamsEachSurvivorsCurrentValues_AndMarksTheOneThatFollowedTheStick()
    {
        const long regionLen = 1L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        var bytes = new byte[regionLen];
        // The real struct at cruise (bounded speed); a bit-frozen decoy wall nearby.
        const long realOfs = 0x2000 + 0x40;
        const long decoyOfs = 0x2000 + 0x100;
        WriteStruct(bytes, realOfs, 739.2f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        WriteStruct(bytes, decoyOfs, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);

        var view = new ByteArrayMemoryView(bytes, memBase);
        var tracker = new MotionCandidateTracker(view,
            new List<long> { memBase + realOfs, memBase + decoyOfs });

        tracker.ObserveTick();   // baseline: seeds each baseline, never a change

        // The operator pulls up: the REAL struct's pitch moves; the decoy stays identical.
        WriteStruct(bytes, realOfs, 739.2f, 1.0f, 0.0f, 0.0f, 12.0f, 0.0f, 0.0f);
        tracker.ObserveTick();

        var live = tracker.LiveReadoutTick("mode=ship stuck=no");
        Assert.Contains("tracked=2", live);
        Assert.Contains("game-state:", live);
        Assert.Contains("mode=ship stuck=no", live);
        Assert.Contains("speed=", live);
        Assert.Contains("pitch=", live);
        Assert.Contains("roll=", live);
        Assert.Contains("yaw=", live);
        // Both survivors are listed, and the one whose field followed the stick is marked
        // "changed" while the untouched decoy reads "frozen" — the operator sees WHICH is real.
        Assert.Contains((memBase + realOfs).ToString("X"), live);
        Assert.Contains((memBase + decoyOfs).ToString("X"), live);
        Assert.Contains("changed", live);
        Assert.Contains("frozen", live);
    }

    [Fact]
    public void LiveReadoutTick_IsEmpty_UntilSurvivorsNarrowToTenOrFewer()
    {
        const long regionLen = 1L * 1024 * 1024;
        const long memBase = 0x1_0000_0000L;
        var bytes = new byte[regionLen];

        // Eleven bases => above the <=10 gate: no table is emitted.
        var many = new List<long>();
        for (int i = 0; i <= MotionCandidateTracker.LiveReadoutMaxCandidates; i++)
            many.Add(memBase + 0x100 + (long)i * 0x40);
        var wide = new MotionCandidateTracker(new ByteArrayMemoryView(bytes, memBase), many);
        Assert.Equal(MotionCandidateTracker.LiveReadoutMaxCandidates + 1, wide.CandidateCount);
        Assert.Equal("", wide.LiveReadoutTick("mode=ship"));

        // Exactly ten => the gate opens and a table streams.
        var bases = new List<long>();
        for (int i = 0; i < MotionCandidateTracker.LiveReadoutMaxCandidates; i++)
            bases.Add(memBase + 0x100 + (long)i * 0x40);
        var ten = new MotionCandidateTracker(new ByteArrayMemoryView(bytes, memBase), bases);
        Assert.Equal(MotionCandidateTracker.LiveReadoutMaxCandidates, ten.CandidateCount);
        Assert.Contains("tracked=10", ten.LiveReadoutTick("mode=ship"));
    }

    // ------------------------------------------------ t_4538c22b: pinned single-base read
    // The operator's forced-target probe (memscan --bases <CE-pinned Speed addr>) read '-' on
    // EVERY channel at an address CE showed live and changing — "harness and CE are NOT reading
    // the same bytes". The harness actually reads NOTHING there: the bulk batch path requires the
    // read buffer to be STRICTLY larger than one constellation (buf.Length <= _constellationBytes
    // => skip), but a single pinned base spans exactly one constellation, so its read is always
    // skipped and every channel stays NaN. This reproduces that falsifiable '-' symptom on a
    // synthetic pinned base, then pins the fix: a single base MUST be read (and a live change
    // MUST register), so the engine can reconcile against the operator's ground-truth address.

    /// <summary>Write Speed then each channel at its mode-aware delta from <paramref name="off"/>.</summary>
    private static void WriteStructAt(byte[] bytes, long off, float speed, long[] deltas,
        float surge, float sway, float heave, float pitch, float yaw, float roll)
    {
        var vals = new float[] { surge, sway, heave, pitch, roll, yaw };
        WriteFloat(bytes, off, speed);
        for (int i = 0; i < deltas.Length && i < vals.Length; i++)
            WriteFloat(bytes, off + deltas[i], vals[i]);
    }

    [Fact]
    public void ObserveTick_ReadsSinglePinnedBase_AndRegistersLiveChange()
    {
        const long memBase = 0x1_0000_0000L;
        const long pinnedOfs = 0x3000;
        // Odyssey layout (the production Live/host mode): Surge,Sway,Heave,Pitch,Roll,Yaw.
        long[] odyssey = { 0x2A0, 0x298, 0x29C, 0x2B8, 0x2C0, 0x2BC };
        var bytes = new byte[0x4000];
        WriteStructAt(bytes, pinnedOfs, 221.0f, odyssey,
            0.5f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);

        var view = new ByteArrayMemoryView(bytes, memBase);
        long pinnedBase = memBase + pinnedOfs;
        // EXACTLY ONE survivor — the CE-pinned Speed address, as the forced-target probe feeds.
        var tracker = new MotionCandidateTracker(view, new List<long> { pinnedBase },
            observeEvery: 1, layoutDeltas: odyssey);

        tracker.ObserveTick();                          // baseline (seeds, never a change)
        WriteFloat(bytes, pinnedOfs, 235.0f);           // stick moves: Speed rises
        tracker.ObserveTick();

        var stat = tracker.Stats()[0];
        Assert.Equal(pinnedBase, stat.Base);
        // Before the fix this read is ALWAYS skipped -> SpeedNow stays NaN => "speed=-".
        Assert.Equal(235.0f, stat.SpeedNow, 2);
        // A live change at the pinned base must be observed as "changed" (the struct followed
        // the stick), not "[frozen]".
        Assert.True(stat.ChangedThisTick);
    }
}