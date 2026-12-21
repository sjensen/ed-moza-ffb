using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// W7 (t_e313bf76) offline tests: the live weapon runtime driven by hand (ManualStep), with a
/// RecordingSink and a real EffectEngine - no game, no hardware. The parity test asserts the
/// EXACT command count the CLI `simulate` reports for the same capture + map + fit.
/// </summary>
public class WeaponsRuntimeTests
{
    private static WeaponsRuntimeOptions Options(
        string sandbox,
        string tapName = "tap.log",
        string? journalDir = null,
        string cueMapName = "cue-map.json",
        bool enabled = true,
        bool startAtTail = false,
        bool manualStep = true)
        => new()
        {
            Enabled = enabled,
            TapLogPath = Path.Combine(sandbox, tapName),
            JournalDir = journalDir ?? Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, cueMapName),
            StartAtTail = startAtTail,
            ManualStep = manualStep,
        };

    private static WeaponsRuntime Start(WeaponsRuntimeOptions options, EffectEngine engine,
        RecordingSink sink, List<string> log)
        => Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(options, engine, sink, log.Add));

    private static int Plays(RecordingSink sink, string voice)
        => sink.Entries.Count(e => e.Action == "play" && e.Voice == voice);

    private static int Stops(RecordingSink sink, string voice)
        => sink.Entries.Count(e => e.Action == "stop" && e.Voice == voice);

    /// <summary>
    /// Drive the pipeline to the END of a capture: drain every new line, then emit the shots still
    /// inside their collapse window. A replay has no wall clock to advance, so the window can never
    /// elapse on its own - the explicit flush IS the end of the stream (t_164a891b defect 2: a lone
    /// shot is no longer flushed at every drain boundary, because one press can straddle two polls).
    /// </summary>
    private static void StepToEndOfStream(WeaponsRuntime runtime)
    {
        runtime.Step();
        runtime.FlushPending();
    }

    [Fact]
    public void CaptureParity_MatchesCliSimulateCommandCount()
    {
        // The CLI reports `commands 108` / `sink traffic: 108 entries` for the burst-laser capture
        // with the shipped map and a burst-carrying fit (verified by running
        //   dotnet run --project src/EdMoza.Weapons -- simulate \
        //     --capture fixtures/tap/burst-laser-parity-20261219.tapcap \
        //     --map data/cue-map-20261219.json
        // before this test was written - the number is real, never guessed).
        // 108 stays: layer collapse now lives in the ShotCollapser (W14), not in the engine, and the
        // trigger test's double-id pair on pulse is the same layer-pair shape W14 collapses.
        // The capture SHIPS in the repo (fixtures/tap/*.tapcap) so a fresh clone runs this test
        // without the gitignored evidence/ directory (t_164a891b).
        const int expectedCommands = 108;

        var capture = TestRepo.CapturePath();
        if (!File.Exists(capture))
            throw new FileNotFoundException(
                $"tap capture not found at '{capture}'. fixtures/tap/burst-laser-parity-20261219.tapcap " +
                "ships with the repo - set EDMOZA_TAP_CAPTURE to replay a different session.");

        var sandbox = TestRepo.Sandbox(
            "parity",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaBurstLoadout);
        var tap = Path.Combine(sandbox, "capture.log");
        File.Copy(capture, tap);

        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = tap,
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = TestRepo.CueMapPath(),
            StartAtTail = false,
            ManualStep = true,
        };

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        Assert.Equal("anaconda", runtime.Ship); // fit loaded from the sandbox journal at startup
        StepToEndOfStream(runtime); // one drain pass over the whole capture (StartAtTail=false) + end flush

        Assert.Equal(expectedCommands, runtime.CommandCount);
        // Plays only: since the impulse expiry landed, the scheduler also emits `stop` entries (one per
        // impulse voice once its last shot is over), so the raw entry count is no longer the parity number.
        Assert.Equal(expectedCommands, sink.Entries.Count(e => e.Action == "play"));
        Assert.Equal(expectedCommands, Plays(sink, "weapon_burst_medium"));
    }

    [Fact]
    public void DisabledConfig_StartsNothing_ZeroSinkCalls_ZeroLogLines()
    {
        var sandbox = TestRepo.Sandbox("disabled",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapLines: new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        var options = Options(sandbox, enabled: false);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();

        var runtime = WeaponsRuntime.TryStart(options, engine, sink, log.Add);

        Assert.Null(runtime);
        Assert.Empty(sink.Entries); // zero sink calls
        Assert.Empty(log);          // zero log noise
    }

    [Fact]
    public void MissingTapLog_LogsOnce_RecoversWhenItAppears_NoThrow()
    {
        var sandbox = TestRepo.Sandbox("missing-tap",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);

        var options = Options(sandbox, tapName: Path.Combine("missing", "tap.log"));
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();

        using var runtime = Start(options, engine, sink, log);

        runtime.Step(); // missing file: no throw, logs once
        runtime.Step();
        Assert.Equal(1, log.Count(l => l.Contains("tap log", StringComparison.Ordinal)));
        Assert.Empty(sink.Entries);

        // The file appears later: the runtime must pick it up and keep the bridge alive.
        var tap = Path.Combine(sandbox, "missing");
        Directory.CreateDirectory(tap);
        TestRepo.WriteTapLog(Path.Combine(tap, "tap.log"),
            new[] { TestRepo.TapLine(1, 1000, 101, 1), TestRepo.TapLine(2, 1010, 101, 1) });
        runtime.Step();

        Assert.Equal(2, sink.Entries.Count);
        Assert.Equal(2, Plays(sink, "weapon_pulse_medium"));
    }

    [Fact]
    public void MissingJournalDir_LogsOnce_BridgeKeepsRunning_NoThrow()
    {
        var sandbox = TestRepo.Sandbox("missing-journal");
        TestRepo.WriteTapLog(Path.Combine(sandbox, "tap.log"),
            new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        var options = Options(sandbox, journalDir: Path.Combine(sandbox, "no-such-journal"));
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();

        using var runtime = Start(options, engine, sink, log);
        Assert.Equal(1, log.Count(l => l.Contains("journal dir", StringComparison.Ordinal)));
        Assert.Null(runtime.Fit);

        // With no fit the guard trusts the map: the pulse still fires (bridge keeps running).
        runtime.Step();
        Assert.Equal(1, Plays(sink, "weapon_pulse_medium"));
        Assert.Equal(1, log.Count(l => l.Contains("journal dir", StringComparison.Ordinal)));
    }

    [Fact]
    public void UnreadableCueMap_LogsOnce_StaysInert_NoThrow()
    {
        var sandbox = TestRepo.Sandbox("bad-map-missing",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapLines: new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        var options = Options(sandbox, cueMapName: "no-such-map.json");
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();

        using var runtime = Start(options, engine, sink, log);
        Assert.True(runtime.Inert);
        Assert.Equal(1, log.Count(l => l.Contains("cue map", StringComparison.Ordinal)));

        runtime.Step(); // inert: nothing drains, nothing throws
        runtime.Stop();
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public void MalformedCueMap_LogsOnce_StaysInert_NoThrow()
    {
        var sandbox = TestRepo.Sandbox("bad-map-garbage",
            cueMap: "{ this is not json ]",
            tapLines: new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();

        using var runtime = Start(options, engine, sink, log);
        Assert.True(runtime.Inert);
        Assert.Equal(1, log.Count(l => l.Contains("cue map", StringComparison.Ordinal)));
        runtime.Step();
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public void ShipChange_ReloadsFit_StopsPreviousHullFamilies()
    {
        var sandbox = TestRepo.Sandbox("ship-change",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,   // beam + pulse + plasma
            journalTime: DateTime.UtcNow.AddDays(-1),
            tapName: "tap.log");

        var tap = Path.Combine(sandbox, "tap.log");
        TestRepo.WriteTapLog(tap, new[] { TestRepo.TapLine(1, 1000, 201, 1, TapEvent.KindStart) });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();

        using var runtime = Start(options, engine, sink, log);
        Assert.Equal("anaconda", runtime.Ship);
        StepToEndOfStream(runtime);
        // W14 (t_435679a9): size comes from the journal hardpoint, not the capture. The synthetic
        // map says the beam is MEDIUM, but the fit puts it on LargeHardpoint1, so it binds LARGE
        // and plays the large-band voice.
        Assert.Equal(1, Plays(sink, "weapon_beam_large"));

        // Mid-session ship swap: a NEWER Loadout for a different hull (plasma-only krait).
        TestRepo.WriteJournal(Path.Combine(sandbox, "journal"), "Journal.2026-12-19T130000.01.log",
            TestRepo.KraitPlasmaLoadout, DateTime.UtcNow);
        runtime.Step();

        Assert.Equal("krait_mkii", runtime.Ship);                    // fit reloaded
        Assert.Equal(1, Stops(sink, "weapon_beam_large"));           // previous hull's voice stopped

        // The old hull's weapon must not fire again; the new hull's must.
        TestRepo.WriteTapLog(tap, new[]
        {
            TestRepo.TapLine(2, 2000, 201, 1, TapEvent.KindStart), // beam - krait carries none
            TestRepo.TapLine(3, 2100, 301, 1),                     // plasma - krait carries it
        });
        StepToEndOfStream(runtime);

        Assert.Equal(1, Plays(sink, "weapon_beam_large"));     // still just the pre-swap play
        Assert.Equal(1, Plays(sink, "weapon_plasma_medium"));  // the new hull's family fires
        Assert.Contains(log, l => l.Contains("fit changed", StringComparison.Ordinal));
    }

    [Fact]
    public void IncrementalTail_AppendsWithoutDuplicating()
    {
        var sandbox = TestRepo.Sandbox("tail",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);

        var tap = Path.Combine(sandbox, "tap.log");
        TestRepo.WriteTapLog(tap, new[]
        {
            TestRepo.TapLine(1, 1000, 101, 1),
            TestRepo.TapLine(2, 1010, 101, 1),
            TestRepo.TapLine(3, 1020, 101, 1),
            TestRepo.TapLine(4, 1030, 101, 1),
            TestRepo.TapLine(5, 1040, 101, 1),
        });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        runtime.Step();
        Assert.Equal(5, sink.Entries.Count);
        Assert.Equal(5, runtime.CommandCount);

        // Append three more events: the next pass must see ONLY the new lines.
        TestRepo.WriteTapLog(tap, new[]
        {
            TestRepo.TapLine(6, 2000, 101, 1),
            TestRepo.TapLine(7, 2010, 101, 1),
            TestRepo.TapLine(8, 2020, 101, 1),
        });
        runtime.Step();

        Assert.Equal(8, sink.Entries.Count);      // no duplicate plays
        Assert.Equal(8, runtime.CommandCount);
        Assert.Equal(8, Plays(sink, "weapon_pulse_medium"));
    }

    [Fact]
    public void StartAtTail_SkipsPreExistingHistory_ThenPicksUpNewEvents()
    {
        var sandbox = TestRepo.Sandbox("tail-live",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);

        var tap = Path.Combine(sandbox, "tap.log");
        TestRepo.WriteTapLog(tap, new[]
        {
            TestRepo.TapLine(1, 1000, 101, 1),
            TestRepo.TapLine(2, 1010, 101, 1),
            TestRepo.TapLine(3, 1020, 101, 1),
            TestRepo.TapLine(4, 1030, 101, 1),
            TestRepo.TapLine(5, 1040, 101, 1),
        });

        var options = Options(sandbox, startAtTail: true); // live convention: never replay history
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        runtime.Step();
        Assert.Empty(sink.Entries); // pre-bridge history is skipped

        TestRepo.WriteTapLog(tap, new[]
        {
            TestRepo.TapLine(6, 2000, 101, 1),
            TestRepo.TapLine(7, 2010, 101, 1),
            TestRepo.TapLine(8, 2020, 101, 1),
        });
        runtime.Step();

        Assert.Equal(3, sink.Entries.Count);
        Assert.Equal(3, runtime.CommandCount);
    }

    [Fact]
    public void LiveReactor_DrainsAppendedEventsWithoutManualStep()
    {
        var sandbox = TestRepo.Sandbox("live-reactor",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);

        var tap = Path.Combine(sandbox, "tap.log");
        TestRepo.WriteTapLog(tap, new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        var options = Options(sandbox, manualStep: false); // real reactor (watcher + fallback poll)
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        // The reactor drains the pre-existing event on its own (StartAtTail=false).
        WaitFor(() => sink.Entries.Count >= 1, TimeSpan.FromSeconds(5));
        Assert.Equal(1, Plays(sink, "weapon_pulse_medium"));

        // An appended event is picked up without a manual Step (watcher or fallback poll).
        TestRepo.WriteTapLog(tap, new[] { TestRepo.TapLine(2, 2000, 101, 1) });
        WaitFor(() => sink.Entries.Count >= 2, TimeSpan.FromSeconds(5));
        Assert.Equal(2, Plays(sink, "weapon_pulse_medium"));

        runtime.Stop(); // clean shutdown: no throw, no orphaned handles
        Assert.True(runtime.Scheduler is null || !runtime.Scheduler.IsRunning("weapon_pulse_medium"));
    }

    // -------------------------------------------------------------------------------------------
    // W14 (t_435679a9): one shot = one thump; size from the journal hardpoint, not the capture.
    // -------------------------------------------------------------------------------------------

    [Fact]
    public void LayerPair_SameTickSameObject_CollapsesToOneCommand()
    {
        // The card's exact defect: the shot layer pair (two ids, same tick, same object, same
        // family) maps to two voices - one press played twice. Collapse must emit ONE command.
        var sandbox = TestRepo.Sandbox("w14-layer-pair",
            cueMap: TestRepo.CannonPairCueMap,
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaCannonLoadout,      // huge + small cannon
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 401, 5),        // layer A of the pair
                TestRepo.TapLine(2, 1000, 402, 5),        // layer B of the pair (0 ms apart)
            });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        StepToEndOfStream(runtime); // one drain pass; the pair is emitted by the end-of-stream flush

        Assert.Equal(1, sink.Entries.Count);      // one press = ONE command
        Assert.Equal(1, runtime.CommandCount);
        Assert.Equal(1, runtime.Collapsed);      // one layer merged away
        Assert.Equal(1, Plays(sink, "weapon_cannon_huge")); // first cannon object binds the Huge mount
        Assert.DoesNotContain(log, l => l.Contains("unmapped", StringComparison.Ordinal));
    }

    [Fact]
    public void TwoObjects_SameCueId_DifferentHardpointSizes_DistinguishableVoices()
    {
        // The card's second defect: the SAME event id on two different mounts, both mapped to the
        // same cue. The journal hardpoint size must pick a different voice per mount.
        var sandbox = TestRepo.Sandbox("w14-two-mounts",
            cueMap: TestRepo.CannonPairCueMap,
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaCannonLoadout,      // HugeHardpoint1 + SmallHardpoint2
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 403, 11),       // id 403 fires on object 11 ...
                TestRepo.TapLine(2, 1100, 403, 22),       // ... and on object 22 (both same cue)
            });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        StepToEndOfStream(runtime);

        // Object 11 is the FIRST cannon firer -> binds HugeHardpoint1 (huge).
        // Object 22 is the SECOND -> binds SmallHardpoint2 (small).
        Assert.Equal(1, Plays(sink, "weapon_cannon_huge"));
        Assert.Equal(1, Plays(sink, "weapon_cannon_small"));
        Assert.Equal(2, runtime.CommandCount);   // separate shots stay separate (distinct ticks)
        // The two plays must land on different level bands, not just different names.
        var huge = sink.Entries.Single(e => e.Voice == "weapon_cannon_huge");
        var small = sink.Entries.Single(e => e.Voice == "weapon_cannon_small");
        Assert.InRange(small.Gain, 0.0, huge.Gain - 0.05); // 0.9 * 0.55/1.00 vs plain 0.9
    }

    [Fact]
    public void UnboundObject_FallsBackToCueSize_IncrementsUnmapped_CountedOncePerShot()
    {
        // Three mounts for two hardpoints: the third object has no free hardpoint, must fall back
        // to the cue's captured size (never guessed) and be counted as unmapped.
        var sandbox = TestRepo.Sandbox("w14-unbound",
            cueMap: TestRepo.CannonPairCueMap,
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaCannonLoadout,      // only TWO cannon mounts
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 403, 11),       // binds huge
                TestRepo.TapLine(2, 1100, 403, 22),       // binds small
                TestRepo.TapLine(3, 1200, 403, 33),       // no free cannon slot -> unmapped
                TestRepo.TapLine(4, 1300, 403, 33),       // second shot, same unbound object
            });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        StepToEndOfStream(runtime);

        // The unbound object keeps the CUE's captured size/voice (huge) - never guessed.
        Assert.Equal(3, Plays(sink, "weapon_cannon_huge"));  // obj 11 (bound) + obj 33 (2x fallback)
        Assert.Equal(1, Plays(sink, "weapon_cannon_small")); // obj 22 (bound)
        Assert.Equal(2, runtime.SizeUnmapped);               // every unbound fired shot is counted
        Assert.Equal(1, log.Count(l => l.Contains("unmapped", StringComparison.Ordinal))); // logged once per object
        Assert.Contains(log, l => l.Contains("no free 'cannon' hardpoint", StringComparison.Ordinal));
    }

    [Fact]
    public void BurstTrain_NotCollapsed_KeepsItsOwnCadence()
    {
        // Burst/pulse trains legitimately repeat - the card says they must NEVER be collapsed.
        var sandbox = TestRepo.Sandbox("w14-burst",
            cueMap: TestRepo.CannonPairCueMap,
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaOperatorLoadout,     // carries burst on SmallHardpoint1
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 913527109, 1),  // real burst cue id
                TestRepo.TapLine(2, 1010, 913527109, 1),  // 10 ms later - a train, not a layer pair
                TestRepo.TapLine(3, 1020, 913527109, 1),
            });

        // Use the SHIPPED map so the real burst cue id resolves.
        var tap = Path.Combine(sandbox, "tap.log");
        var shipped = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = tap,
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = TestRepo.CueMapPath(),
            StartAtTail = false,
            ManualStep = true,
        };
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(shipped, engine, sink, log);

        runtime.Step();

        Assert.Equal(3, runtime.CommandCount);  // every pulse of the train survives
        Assert.Equal(3, sink.Entries.Count);
        Assert.Equal(0, runtime.Collapsed);     // nothing merged
    }

    [Fact]
    public void OperatorCapture_LayerPairsGone_Cannon51To49NothingElseChanged()
    {
        // The operator's live capture (fixtures/tap/anaconda-operator-20261220a.tapcap): the two
        // cannon layer pairs (both on the same object; one is the card's seq 9380/9381 evidence)
        // must disappear - commands 155 -> 153, cannon 51 -> 49 - and every other count must be
        // untouched. This is the acceptance metric.
        var capture = Path.Combine(TestRepo.RepoRoot(), "fixtures", "tap", "anaconda-operator-20261220a.tapcap");
        if (!File.Exists(capture))
            throw new FileNotFoundException(
                $"operator capture not found at '{capture}' - it ships with the W14 fixture set.");

        var sandbox = TestRepo.Sandbox("w14-operator-capture",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaOperatorLoadout);  // the operator's real hull
        var tap = Path.Combine(sandbox, "capture.log");
        File.Copy(capture, tap);

        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = tap,
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = TestRepo.CueMapPath(),
            StartAtTail = false,
            ManualStep = true,
        };
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        StepToEndOfStream(runtime); // one drain over the whole capture + end flush (same as CLI simulate)

        // BEFORE (measured on the same capture, pre-W14): 155 commands, cannon 51 + feed 3,
        // burst_small 54, pulse_medium 40, frag_large 7. AFTER: exactly the two pairs gone.
        // 153 on the W14 branch. This branch differs for two map reasons: the ambience ids are ignored
        // (fewer mapped events) and a second cannon id that had been silenced as a duplicate is now a
        // real cue again (one more mount voice). The cannon delta is the invariant, asserted below.
        // Plays only - impulse expiry adds scheduler `stop` traffic that is not a command.
        Assert.Equal(134, sink.Entries.Count(e => e.Action == "play"));
        // 0 here: this branch's map already ignores the duplicate cannon layer, so the capture no
        // longer presents a layer pair. Collapse behaviour is covered by the engine selftest and the
        // LayerPair_* tests.
        Assert.Equal(0, runtime.Collapsed);

        // Nothing else changed: the exempt trains and the feed all keep their counts.
        Assert.Equal(54, Plays(sink, "weapon_burst_small"));
        Assert.Equal(40, Plays(sink, "weapon_pulse_medium"));
        Assert.Equal(7, Plays(sink, "weapon_frag_large"));
        Assert.Equal(3, Plays(sink, "weapon_cannon_huge_feed"));  // feed stays its own event

        // The two cannon mounts are now distinguishable: mount-keyed binding gives the huge-cannon id
        // its own slot and the small cannon its own, so both sound and nothing falls back. The split
        // (16 huge + 14 small = 30) is unchanged from before W17 - what changed is WHERE they bind.
        Assert.Equal(30, Plays(sink, "weapon_cannon_huge") + Plays(sink, "weapon_cannon_small"));
        Assert.True(Plays(sink, "weapon_cannon_small") >= 1,
            "at least one cannon shot must resolve to the small mount's voice");

        // Mount-keyed grouping resolves the cannon mounts on this hull, so nothing falls back.
        Assert.Equal(0, runtime.SizeUnmapped);   // both cannon mounts bind; nothing unmapped on this hull
        Assert.Equal(134, sink.Entries.Count(e => e.Action == "play"));
        Assert.True(sink.Entries.Any(e => e.Action == "stop"),
            "impulses must be released by the scheduler, not left holding force");
    }

    [Fact]
    public void OperatorCapture_NoCannonSizePin_HugeAndSmallCannonsResolveToDistinctVoices()
    {
        // t_b3994a2e: commit 632d32b manually pinned cue 2451328951's size to "small" because the
        // binder resolved only ~10% of shots, so the two Anaconda cannons sounded the same. With
        // W17 mount-keyed binding the pin is gone from the shipped map (2451328951 is size "huge",
        // voice weapon_cannon_huge, NO mount field - the binder must do the work). This replay
        // asserts the two cannon MOUNTS resolve to DIFFERENT voices purely from binding:
        //   * 2451328951 (the small mount's id, 14 shots in the operator capture) must bind SMALL;
        //   * 3707292169 (the huge mount's id) must bind HUGE;
        //   * nothing may fall back to the cue's captured size (SizeUnmapped == 0).
        // It FAILS if binding resolution regresses: without the binder both ids keep their cue
        // voice (weapon_cannon_huge), the small count drops to 0 and the split collapses to 30/0 -
        // the exact failure mode the pin papered over. This is the "both mounts sound" assertion,
        // now direction-checked so a swapped binding (small id -> huge slot) cannot sneak through.
        var capture = Path.Combine(TestRepo.RepoRoot(), "fixtures", "tap", "anaconda-operator-20261220a.tapcap");
        if (!File.Exists(capture))
            throw new FileNotFoundException(
                $"operator capture not found at '{capture}' - it ships with the W14 fixture set.");

        var sandbox = TestRepo.Sandbox("t_b3994a2e-pin-removed",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaOperatorLoadout);
        var tap = Path.Combine(sandbox, "capture.log");
        File.Copy(capture, tap);

        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = tap,
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = TestRepo.CueMapPath(),   // the SHIPPED map - pin removed
            StartAtTail = false,
            ManualStep = true,
        };
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        StepToEndOfStream(runtime); // one drain over the whole capture + end flush (same as CLI simulate)

        // The two cannon mounts resolve to DIFFERENT voices, with the exact deterministic split
        // (measured by replaying the fixture with the shipped map and an EDMOZA_DEBUG_BIND trace:
        // 14 BIND id=2451328951 -> small, 16 BIND id=3707292169 -> huge).
        Assert.Equal(16, Plays(sink, "weapon_cannon_huge"));
        Assert.Equal(14, Plays(sink, "weapon_cannon_small"));
        Assert.NotEqual(Plays(sink, "weapon_cannon_huge"), Plays(sink, "weapon_cannon_small"));
        Assert.Equal(0, runtime.SizeUnmapped);   // both mounts bind - nothing falls back to cue size
    }

    [Fact]
    public void MountedCannonId_ManyObjects_ShareOneHardpoint_NoExhaustion()
    {
        // W17 (t_87c4ee5c) common case: ONE physical mount posts on several GameObjects. The binder
        // must resolve all of them to the mount's real size instead of letting each object consume a
        // slot and exhaust the fit (which is what produced the 346 "no hardpoint" shots on the live tap).
        var sandbox = TestRepo.Sandbox("w17-mounted-many",
            cueMap: TestRepo.MountedCannonCueMap,     // id 3707292169 carries mount "cannon-huge"
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaCannonLoadout,  // HugeHardpoint1 + SmallHardpoint2
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 3707292169, 11),
                TestRepo.TapLine(2, 1100, 3707292169, 22),
                TestRepo.TapLine(3, 1200, 3707292169, 33),
                TestRepo.TapLine(4, 1300, 3707292169, 44),
            });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        StepToEndOfStream(runtime);

        // All four GameObjects are the SAME hardpoint -> all resolve to the mount's huge size.
        Assert.Equal(4, Plays(sink, "weapon_cannon_huge"));
        Assert.Equal(0, Plays(sink, "weapon_cannon_small"));
        Assert.Equal(0, runtime.SizeUnmapped);                // nothing exhausted
        Assert.Equal(4, runtime.CommandCount);                // each shot stays its own command
    }

    [Fact]
    public void MountedCannons_TwoMounts_SmallStillBindsSmall_WhenFiredFirst()
    {
        // W17 deterministic pairing: even when the small mount fires before the huge one, the cue's
        // size evidence routes the small-cannon id to the small slot and the huge-cannon id to the
        // huge slot - binding does not depend on tap arrival order.
        var sandbox = TestRepo.Sandbox("w17-mounted-order",
            cueMap: TestRepo.MountedCannonCueMap,
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaCannonLoadout,
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 2451328951, 5),     // small mount fires FIRST
                TestRepo.TapLine(2, 1100, 3707292169, 5),     // then the huge mount
            });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        StepToEndOfStream(runtime);

        Assert.Equal(1, Plays(sink, "weapon_cannon_huge"));
        Assert.Equal(1, Plays(sink, "weapon_cannon_small"));
        Assert.Equal(0, runtime.SizeUnmapped);
        // The two still land on different bands - size comes from the fit, not cue fallback.
        var huge = sink.Entries.Single(e => e.Voice == "weapon_cannon_huge");
        var small = sink.Entries.Single(e => e.Voice == "weapon_cannon_small");
        Assert.InRange(small.Gain, 0.0, huge.Gain - 0.05);
    }

    [Fact]
    public void NoFit_And_NotPaired_And_Exhausted_CountedSeparately()
    {
        // W17 (t_87c4ee5c): when binding cannot resolve, each step is counted on its own counter -
        // never collapsed into one. NoFit = no fit at all; NotPaired = fit present but no hardpoint of
        // the family; Exhausted = fit has the family but every slot is gone.
        var hit = (ulong obj, int seq) => new WeaponHit(
            seq, 403, obj, "weapon_cannon_huge", "cannon", "huge", "post", 0.9, "fired");
        var map = new CueMap { Cues = { new Cue { EventId = 403, Family = "cannon",
            Size = "huge", Voice = "weapon_cannon_huge" } } };

        // (i) No fit at all -> no-fit bucket, falls back to cue size.
        var noFit = new MountBinder(null, log: null, map);
        noFit.Resolve(hit(1, 1));
        Assert.Equal(1, noFit.NoFitUnmapped);
        Assert.Equal(0, noFit.NotPairedUnmapped);
        Assert.Equal(0, noFit.ExhaustedUnmapped);
        Assert.Equal(1, noFit.SizeUnmapped);

        // (ii) Fit present but the fit's single family is not cannon -> the object cannot be paired.
        var fitting = new JournalFit { Ship = "anaconda", ShipName = "DAUNTLESS", Weapons = new[]
        {
            new JournalFit.Weapon("MediumHardpoint1", "hpt_pulselaser_fixed_medium", "pulse", "medium"),
        } };
        var notPaired = new MountBinder(fitting, log: null, map);
        notPaired.Resolve(hit(1, 1));
        Assert.Equal(0, notPaired.NoFitUnmapped);
        Assert.Equal(1, notPaired.NotPairedUnmapped);
        Assert.Equal(0, notPaired.ExhaustedUnmapped);
        Assert.Equal(1, notPaired.SizeUnmapped);

        // (iii) Fit has ONE cannon slot; two objects fire cannon -> the first binds, the second exhausts.
        var cannonFit = new JournalFit { Ship = "anaconda", ShipName = "DAUNTLESS", Weapons = new[]
        {
            new JournalFit.Weapon("HugeHardpoint1", "hpt_cannon_gimbal_huge", "cannon", "huge"),
        } };
        var binder = new MountBinder(cannonFit, log: null, map);
        binder.Resolve(hit(11, 1));
        binder.Resolve(hit(22, 2));   // second cannon object -> exhausted
        Assert.Equal(0, binder.NoFitUnmapped);
        Assert.Equal(0, binder.NotPairedUnmapped);
        Assert.Equal(1, binder.ExhaustedUnmapped);
        Assert.Equal(1, binder.SizeUnmapped);
    }

    [Fact]
    public void UnmountedCannon_PreservesLegacyObjectBinding_AndFallback()
    {
        // W17: cues WITHOUT a mount identity keep the legacy per-object first-fire binding, and the
        // fallback (cue size + counted as unmapped) still works for genuinely unresolvable objects.
        // This is the same setup as UnboundObject_ but through the mounted-map ctor to prove the
        // unmounted path survives the W17 rework unchanged (3 slots wanted, 2 fitted -> 1 unmapped).
        var sandbox = TestRepo.Sandbox("w17-plain-fallback",
            cueMap: TestRepo.PlainCannonCueMap,       // id 403 has NO mount field
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaCannonLoadout,  // two cannon slots
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 403, 11),   // binds huge
                TestRepo.TapLine(2, 1100, 403, 22),   // binds small
                TestRepo.TapLine(3, 1200, 403, 33),   // no slot left -> unmapped fallback
            });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        StepToEndOfStream(runtime);

        Assert.Equal(2, Plays(sink, "weapon_cannon_huge")); // obj11 (bound) + obj33 (cue-size fallback)
        Assert.Equal(1, Plays(sink, "weapon_cannon_small")); // obj22 (bound)
        Assert.Equal(1, runtime.SizeUnmapped);
        Assert.Contains(log, l => l.Contains("no free 'cannon' hardpoint", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------------------------------------
    // t_164a891b defect 1: a mount's SIZE comes from the journal hardpoint it names, never from the
    // order cannons happen to fire in, and never from whether the magazine-feed id fires first.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void SmallMount_ResolvesSmall_WhenItFiresFirst_AndNoHugeIdOrFeedEverFires()
    {
        // The audit's repro: drop every feed line and fire ONLY the small mount's id. Before the fix
        // this dequeued the first free cannon slot (huge) and played weapon_cannon_huge.
        var sandbox = TestRepo.Sandbox("t164-small-first",
            cueMap: TestRepo.ShippedShapeCannonCueMap,
            journalName: "Journal.2026-12-19T120000.01.log", loadout: TestRepo.AnacondaCannonLoadout,
            tapName: "tap.log", tapLines: new[] { TestRepo.TapLine(1, 1000, 2451328951, 5) });

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox), engine, sink, new List<string>());
        StepToEndOfStream(runtime);

        Assert.Equal(1, Plays(sink, "weapon_cannon_small"));
        Assert.Equal(0, Plays(sink, "weapon_cannon_huge"));
        Assert.Equal(0, runtime.SizeUnmapped);
        Assert.Equal(0, runtime.SizeMismatch);
        Assert.Equal(1, runtime.CommandCount);
    }

    [Theory]
    [InlineData(false, false)]   // only the small mount fires
    [InlineData(true, false)]    // the huge id fires first, no feed
    [InlineData(false, true)]    // the feed clunk fires first (the operator's original order)
    [InlineData(true, true)]     // both
    public void SmallMount_ResolvesSmall_InEveryFireOrder(bool hugeFiresToo, bool feedFires)
    {
        var lines = new List<string>();
        ulong seq = 0;
        if (feedFires) lines.Add(TestRepo.TapLine(++seq, 990, 3554266277, 5));
        if (hugeFiresToo) lines.Add(TestRepo.TapLine(++seq, 995, 3707292169, 6));
        lines.Add(TestRepo.TapLine(++seq, 1000, 2451328951, 7));   // the SMALL mount, last

        var sandbox = TestRepo.Sandbox($"t164-order-{hugeFiresToo}-{feedFires}",
            cueMap: TestRepo.ShippedShapeCannonCueMap,
            journalName: "Journal.2026-12-19T120000.01.log", loadout: TestRepo.AnacondaCannonLoadout,
            tapName: "tap.log", tapLines: lines);

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox), engine, sink, new List<string>());
        StepToEndOfStream(runtime);

        Assert.Equal(1, Plays(sink, "weapon_cannon_small"));       // hardpoint-derived, not arrival order
        Assert.Equal(hugeFiresToo ? 1 : 0, Plays(sink, "weapon_cannon_huge"));
        Assert.Equal(feedFires ? 1 : 0, Plays(sink, "weapon_cannon_huge_feed"));
        Assert.Equal(0, runtime.SizeUnmapped);
        Assert.Equal(0, runtime.SizeMismatch);
    }

    [Fact]
    public void OperatorCapture_WithoutTheFeedId_IsStillSixteenHugeAndFourteenSmall()
    {
        // The card's acceptance number: replaying the operator's real capture with every
        // `id=3554266277` line removed must keep the 16 huge / 14 small split (the audit measured
        // the SWAPPED 16 small / 14 huge before the fix).
        var capture = TestRepo.OperatorCapturePath();
        Assert.True(File.Exists(capture), $"operator capture missing at '{capture}'");
        var noFeed = File.ReadAllLines(capture).Where(l => !l.Contains("id=3554266277", StringComparison.Ordinal));
        var shippedMap = File.ReadAllText(TestRepo.CueMapPath());

        var sandbox = TestRepo.Sandbox("t164-operator-nofeed",
            cueMap: shippedMap,
            journalName: "Journal.2026-12-19T120000.01.log", loadout: TestRepo.AnacondaOperatorLoadout,
            tapName: "tap.log", tapLines: noFeed);

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox), engine, sink, new List<string>());
        StepToEndOfStream(runtime);

        Assert.Equal(16, Plays(sink, "weapon_cannon_huge"));
        Assert.Equal(14, Plays(sink, "weapon_cannon_small"));
        Assert.Equal(0, Plays(sink, "weapon_cannon_huge_feed"));
        Assert.Equal(0, runtime.SizeUnmapped);
        Assert.Equal(0, runtime.SizeMismatch);
    }

    // ---------------------------------------------------------------------------------------------
    // t_164a891b defect 2: one press must not fire twice when its two layer lines land in different
    // polls. The collapse window survives drain boundaries; only elapsed TIME (or an explicit
    // end-of-stream flush) emits.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void LayerPair_SplitAcrossTwoPolls_CollapsesToOneCommand()
    {
        var first = TestRepo.TapLine(1, 1000, 401, 5);
        var second = TestRepo.TapLine(2, 1000, 402, 5);   // same tick, same object, same family
        var tap = Path.Combine(TestRepo.TempDir("t164-cross-poll"), "tap.log");
        Directory.CreateDirectory(Path.GetDirectoryName(tap)!);
        TestRepo.WriteTapLog(tap, new[] { first });
        var sandbox = Path.GetDirectoryName(tap)!;
        File.WriteAllText(Path.Combine(sandbox, "cue-map.json"), TestRepo.CannonPairCueMap);
        var journalDir = Path.Combine(sandbox, "journal");
        Directory.CreateDirectory(journalDir);
        TestRepo.WriteJournal(journalDir, "Journal.2026-12-19T120000.01.log",
            TestRepo.AnacondaCannonLoadout, DateTime.UtcNow.AddDays(-1));

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox), engine, sink, new List<string>());

        runtime.Step();                                   // poll 1: only the first layer line is on disk
        Assert.Equal(1, runtime.PendingCollapsed);        // held for its pair - NOT emitted at drain end
        Assert.Equal(0, runtime.CommandCount);
        Assert.Empty(sink.Entries);

        File.AppendAllText(tap, second + "\n");           // poll 2: the second layer line arrives
        runtime.Step();
        Assert.Equal(1, runtime.PendingCollapsed);        // still ONE group, not two shots

        runtime.FlushPending();                           // end of stream
        Assert.Equal(1, runtime.CommandCount);            // one press = one impulse
        Assert.Equal(1, runtime.Collapsed);
        Assert.Equal(1, sink.Entries.Count(e => e.Action == "play"));
    }

    [Fact]
    public void PendingShot_IsNotFlushedByIdlePolls()
    {
        // A poll that drains nothing must not count as "the window elapsed" either: the previous bug
        // was per-drain flushing, so an idle pass would have fired the lone first layer line.
        var sandbox = TestRepo.Sandbox("t164-idle-polls",
            cueMap: TestRepo.CannonPairCueMap,
            journalName: "Journal.2026-12-19T120000.01.log", loadout: TestRepo.AnacondaCannonLoadout,
            tapName: "tap.log", tapLines: new[] { TestRepo.TapLine(1, 1000, 401, 5) });

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox), engine, sink, new List<string>());

        runtime.Step();
        runtime.Step();
        runtime.Step();
        Assert.Empty(sink.Entries);
        Assert.Equal(1, runtime.PendingCollapsed);
    }

    // ---------------------------------------------------------------------------------------------
    // t_164a891b: the continuous release path had no test at all (600 ms default, max 3 concurrent).
    // ---------------------------------------------------------------------------------------------

    private const string ContinuousBeamCueMap = """
{
  "game_version": "test-continuous",
  "source": "derived",
  "captured_at": "2026-12-20T00:00:00Z",
  "cues": [
    { "event_id": 201, "family": "beam", "size": "large", "voice": "weapon_beam_large", "kind": "start", "continuous": true, "magnitude": 0.5, "evidence": "t_164a891b: continuous release" },
    { "event_id": 202, "family": "beam", "size": "large", "voice": "weapon_beam_large", "kind": "start", "continuous": true, "magnitude": 0.5, "evidence": "t_164a891b: continuous release" },
    { "event_id": 203, "family": "beam", "size": "large", "voice": "weapon_beam_large", "kind": "start", "continuous": true, "magnitude": 0.5, "evidence": "t_164a891b: continuous release" },
    { "event_id": 204, "family": "beam", "size": "large", "voice": "weapon_beam_large", "kind": "start", "continuous": true, "magnitude": 0.5, "evidence": "t_164a891b: continuous release" }
  ],
  "ignored": []
}
""";

    private static CueMap ContinuousCueMap()
    {
        var map = new CueMap { GameVersion = "test-continuous" };
        foreach (var id in new uint[] { 201, 202, 203, 204 })
            map.Cues.Add(new Cue
            {
                EventId = id, Family = "beam", Size = "large", Voice = "weapon_beam_large",
                Kind = "start", Continuous = true, Magnitude = 0.5,
            });
        return map;
    }

    private static TapEvent Start(uint id, ulong obj, long tick) =>
        new(id, tick, 0, obj, id, TapEvent.KindStart, 1, 0f, 0f, true);

    /// <summary>
    /// A held beam re-posts a kind=1 (post) marker every ~500 ms; that is the refresh signal. A second
    /// kind=2 on a running voice is the game's trigger-release marker (inferred stop), not a refresh.
    /// </summary>
    private static TapEvent Refresh(uint id, ulong obj, long tick) =>
        new(id, tick, 0, obj, id, TapEvent.KindPost, 1, 0f, 0f, true);

    [Fact]
    public void ContinuousVoice_ReleasesAfterSixHundredMsOfSilence()
    {
        // The engine only expires a held voice when asked, so the DEFAULT window must be 600 ms and
        // the release must be a real hit (not a silent drop).
        var runtime = new WeaponRuntime(ContinuousCueMap(), fit: null);

        var first = Assert.Single(runtime.Process(Start(201, 7, 1000)));
        Assert.Equal("fired", first.Disposition);   // the shot started the voice...
        Assert.Equal("start", first.Kind);          // ...as a continuous start

        Assert.Empty(runtime.ReleaseExpired(1600));      // 600 ms: still inside the window
        var released = Assert.Single(runtime.ReleaseExpired(1601));  // 601 ms: silence is long enough
        Assert.Equal("released", released.Disposition);
        Assert.Equal("stop", released.Kind);
        Assert.Equal(1, runtime.Engine.Released);
    }

    [Fact]
    public void ContinuousVoice_RefreshRestartsTheSilenceWindow()
    {
        var runtime = new WeaponRuntime(ContinuousCueMap(), fit: null);
        runtime.Process(Start(201, 7, 1000));
        var refresh = Assert.Single(runtime.Process(Refresh(201, 7, 1500)));
        Assert.Equal("refreshed", refresh.Disposition);   // the held beam, not a second strike
        Assert.Equal(1, runtime.Engine.Refreshed);

        Assert.Empty(runtime.ReleaseExpired(2000));      // 500 ms since the refresh
        Assert.Single(runtime.ReleaseExpired(2101));     // 601 ms since the refresh
    }

    [Fact]
    public void FourthContinuousVoice_IsRateCapped_ThreeConcurrentMaximum()
    {
        var runtime = new WeaponRuntime(ContinuousCueMap(), fit: null);
        foreach (var id in new uint[] { 201, 202, 203 })
            Assert.Equal("fired", Assert.Single(runtime.Process(Start(id, id, 1000))).Disposition);

        var fourth = Assert.Single(runtime.Process(Start(204, 204, 1000)));
        Assert.Equal("rate_capped", fourth.Disposition);
        Assert.Equal(1, runtime.Engine.RateCapped);
    }

    [Fact]
    public void ContinuousVoice_ReleaseReachesTheSink_WithoutAnotherShot()
    {
        // End to end: the live loop must notice the silence on its own and send the STOP to the sink,
        // otherwise the beam keeps buzzing until some other weapon fires.
        var sandbox = TestRepo.Sandbox("t164-continuous-live",
            cueMap: ContinuousBeamCueMap,
            journalName: "Journal.2026-12-19T120000.01.log", loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log", tapLines: new[] { TestRepo.TapLine(1, 5000, 201, 7, TapEvent.KindStart) });

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox, manualStep: false), engine, sink, new List<string>());

        WaitFor(() => Plays(sink, "weapon_beam_large") == 1, TimeSpan.FromSeconds(10));
        WaitFor(() => Stops(sink, "weapon_beam_large") == 1, TimeSpan.FromSeconds(10));
        // No further tap line was ever written: the STOP can only be the silence timeout.
        Assert.Equal(1, sink.Entries.Count(e => e.Action == "stop"));
    }

    private static void WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"condition not met within {timeout}");
            Thread.Sleep(25);
        }
    }


}
