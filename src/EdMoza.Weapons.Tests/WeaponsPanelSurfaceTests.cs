using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// W15 (t_e07ce1c5) tests for the read-only surface the weapons panel reads: the status
/// snapshot (ACTIVE/OFF + reason, path, voice count, fit, staleness), the live counters, the
/// reset, and the voice-audition path that ships a family's voice through the SAME
/// scheduler/sink/engine a real shot uses.
/// </summary>
public class WeaponsPanelSurfaceTests
{
    private static WeaponsRuntimeOptions Options(string sandbox, string cueMapName = "cue-map.json")
        => new()
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, cueMapName),
            StartAtTail = false,
            ManualStep = true,
        };

    private static WeaponsRuntime Start(WeaponsRuntimeOptions options, EffectEngine engine,
        RecordingSink sink, List<string> log)
        => Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(options, engine, sink, log.Add));

    private static int Plays(RecordingSink sink, string voice)
        => sink.Entries.Count(e => e.Action == "play" && e.Voice == voice);

    private static int Stops(RecordingSink sink, string voice)
        => sink.Entries.Count(e => e.Action == "stop" && e.Voice == voice);

    [Fact]
    public void ActiveSnapshot_ReportsLiveState_NotConfigGuesses()
    {
        var sandbox = TestRepo.Sandbox("snap-active",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log",
            tapLines: new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        var snap = runtime.SnapshotStatus();
        Assert.True(snap.Active);
        Assert.Null(snap.OffReason);
        Assert.Contains("cue-map.json", snap.CueMapPath);
        Assert.True(snap.VoiceCount >= 3, $"voice count {snap.VoiceCount}");
        Assert.Equal("anaconda", snap.Ship);
        Assert.Contains("\"DAUNTLESS\"", snap.FitSummary);
        Assert.Contains("3 hardpoints", snap.FitSummary);
        Assert.NotNull(snap.TapLog);
        Assert.Null(snap.LastEventUtc); // no haptic traffic yet

        // A real drained tap event marks the stream as alive.
        runtime.Step();
        snap = runtime.SnapshotStatus();
        Assert.NotNull(snap.LastEventUtc);
        Assert.Equal(1, snap.ShotsSeen);
        Assert.Equal(1, snap.CommandsEmitted);
    }

    [Fact]
    public void InertRuntime_ReportsOff_WithCueMapUnreadableReason()
    {
        var sandbox = TestRepo.Sandbox("snap-inert",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapLines: new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        var options = Options(sandbox, cueMapName: "no-such-map.json");
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        Assert.True(runtime.Inert);
        var snap = runtime.SnapshotStatus();
        Assert.False(snap.Active);
        Assert.Equal("cue map unreadable", snap.OffReason);
        Assert.Equal(0, snap.ShotsSeen);
        Assert.Equal(0, snap.CommandsEmitted);
    }

    [Fact]
    public void DisabledRuntime_StatusSnapshot_IsEmptyAndSafe()
    {
        var sandbox = TestRepo.Sandbox("snap-disabled");
        var options = new WeaponsRuntimeOptions
        {
            Enabled = false,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            StartAtTail = false,
            ManualStep = true,
        };
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();

        var runtime = WeaponsRuntime.TryStart(options, engine, sink, log.Add);
        Assert.Null(runtime); // disabled: nothing to read, and the UI falls back to its OFF reasons
    }

    [Fact]
    public void Counters_PopulateFromLivePipeline_AndResetZeroesThem()
    {
        var sandbox = TestRepo.Sandbox("snap-counters",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 101, 1),
                TestRepo.TapLine(2, 1010, 101, 1),
                TestRepo.TapLine(3, 1020, 101, 1),
            });

        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        runtime.Step();
        var snap = runtime.SnapshotStatus();
        Assert.Equal(3, snap.ShotsSeen);
        Assert.Equal(3, snap.CommandsEmitted);
        Assert.Equal(3, snap.Started);

        runtime.ResetCounters();
        snap = runtime.SnapshotStatus();
        Assert.Equal(0, snap.ShotsSeen);
        Assert.Equal(0, snap.CommandsEmitted);
        Assert.Equal(0, snap.Started);
        Assert.True(snap.Active); // resetting counters must not touch the state
    }

    [Fact]
    public void Families_ExposeDistinctCueFamiliesInMapOrder()
    {
        var sandbox = TestRepo.Sandbox("snap-families",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        Assert.Contains("pulse", runtime.Families);
        Assert.Contains("beam", runtime.Families);
        Assert.Contains("plasma", runtime.Families);
        // each family appears once
        Assert.Equal(runtime.Families.Count, runtime.Families.Distinct().Count());
    }

    [Fact]
    public void Audition_ImpulseFamily_PlaysThroughScheduler_SamePathAsShot()
    {
        var sandbox = TestRepo.Sandbox("audition-pulse",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        var voice = runtime.Audition("pulse");

        Assert.Equal("weapon_pulse_medium", voice);
        Assert.Equal(1, Plays(sink, "weapon_pulse_medium"));
        // An audition is a manual play, not a live shot: it must NOT count as a command emitted
        // and must NOT mark the tap stream alive (finding #4).
        Assert.Equal(0, runtime.CommandCount);
        Assert.Equal(1, runtime.AuditionCount);
        Assert.Contains(log, l => l.Contains("audition", StringComparison.Ordinal));
    }

    [Fact]
    public void Audition_ContinuousFamily_PlaysThenReleasesAfterHold()
    {
        var sandbox = TestRepo.Sandbox("audition-beam",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        var voice = runtime.Audition("beam");

        Assert.Equal("weapon_beam_medium", voice);
        Assert.Equal(1, Plays(sink, "weapon_beam_medium"));

        // The held beam is released shortly after the audition (async release; give it time).
        WaitFor(() => Stops(sink, "weapon_beam_medium") >= 1, TimeSpan.FromSeconds(2));
        // After release the scheduler must not consider it running.
        Assert.False(runtime.Scheduler!.IsRunning("weapon_beam_medium"));
    }

    [Fact]
    public void Audition_UnknownFamily_ReturnsNull_NoTraffic()
    {
        var sandbox = TestRepo.Sandbox("audition-unknown",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        var voice = runtime.Audition("rail"); // not in the synthetic map
        Assert.Null(voice);
        Assert.Empty(sink.Entries);
        Assert.Equal(0, runtime.CommandCount);
        Assert.Equal(0, runtime.AuditionCount);
    }

    [Fact]
    public void Audition_ContinuousFamily_WhileLiveRunning_RestrikesInsteadOfSilentlyRefreshing()
    {
        // No loadout: the mount binder is absent, so a real beam tap plays the SAME voice id the
        // audition uses (weapon_beam_medium). A Test press is a deliberate operator action, so it
        // must be FELT: the old path let the scheduler swallow it as a refresh and nothing played.
        var sandbox = TestRepo.Sandbox("audition-collision",
            tapName: "tap.log",
            tapLines: new[] { TestRepo.TapLine(1, 1000, 201, 1) });   // beam cue (continuous start)
        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        runtime.Step();   // REAL beam start: one play, voice held in the scheduler
        Assert.Equal(1, Plays(sink, "weapon_beam_medium"));
        Assert.True(runtime.Scheduler!.IsRunning("weapon_beam_medium"));

        // Audition the SAME continuous voice while it is live-firing: it must re-strike, not vanish.
        Assert.Equal("weapon_beam_medium", runtime.Audition("beam"));
        Assert.Equal(2, Plays(sink, "weapon_beam_medium"));
        Assert.Equal(1, Stops(sink, "weapon_beam_medium"));   // the held instance was released
        Assert.True(runtime.Scheduler.IsRunning("weapon_beam_medium"));   // the new instance is live
        Assert.Contains(log, l => l.Contains("re-struck", StringComparison.Ordinal));
    }

    [Fact]
    public void Audition_PicksRepresentativeCue_PreferencesTheFireCueThenTheStrongest()
    {
        const string repCues = """
        {
          "cues": [
            {"event_id": 11, "family": "rail",        "size": "medium", "voice": "weapon_rail_charge_1",    "kind": "post", "magnitude": 0.3,  "continuous": false, "timeout_ms": 0},
            {"event_id": 12, "family": "rail",        "size": "medium", "voice": "weapon_rail_fire",        "kind": "post", "magnitude": 0.7,  "continuous": false, "timeout_ms": 0},
            {"event_id": 21, "family": "multicannon", "size": "large",  "voice": "weapon_multicannon_large","kind": "post", "magnitude": 0.7,  "continuous": false, "timeout_ms": 0},
            {"event_id": 22, "family": "multicannon", "size": "huge",   "voice": "weapon_multicannon_huge", "kind": "post", "magnitude": 0.85, "continuous": false, "timeout_ms": 0},
            {"event_id": 31, "family": "burst",       "size": "small",  "voice": "weapon_burst_small",      "kind": "post", "magnitude": 0.35, "continuous": false, "timeout_ms": 0},
            {"event_id": 32, "family": "burst",       "size": "medium", "voice": "weapon_burst_medium",     "kind": "post", "magnitude": 0.55, "continuous": false, "timeout_ms": 0}
          ],
          "ignored": []
        }
        """;
        var sandbox = TestRepo.Sandbox("audition-representative", cueMap: repCues);
        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        // rail: the DISCHARGE cue wins over the first-in-map staged charge cue.
        Assert.Equal("weapon_rail_fire", runtime.Audition("rail"));
        Assert.Equal(1, Plays(sink, "weapon_rail_fire"));
        Assert.Equal(0, Plays(sink, "weapon_rail_charge_1"));

        // multicannon: the strongest single shot (huge, 0.85) over the first map cue (large, 0.7).
        Assert.Equal("weapon_multicannon_huge", runtime.Audition("multicannon"));
        Assert.Equal(1, Plays(sink, "weapon_multicannon_huge"));

        // burst: the strongest single shot (medium, 0.55) over the first map cue (small, 0.35).
        Assert.Equal("weapon_burst_medium", runtime.Audition("burst"));
        Assert.Equal(1, Plays(sink, "weapon_burst_medium"));
        Assert.Equal(0, Plays(sink, "weapon_burst_small"));
    }

    [Fact]
    public void Audition_Alone_StaysOutOfLiveIndicators()
    {
        var sandbox = TestRepo.Sandbox("audition-stale-clean",
            tapName: "tap.log");   // an existing but EMPTY tap log: a stream with no events
        var options = Options(sandbox);
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        runtime.Audition("pulse");
        runtime.Audition("beam");

        var snap = runtime.SnapshotStatus();
        // Auditions must NOT mark the stream alive, count as shots, or inflate commands.
        Assert.Null(snap.LastEventUtc);
        Assert.Equal(0, snap.ShotsSeen);
        Assert.Equal(0, snap.CommandsEmitted);
        Assert.Equal(2, snap.Auditions);
    }

    [Fact]
    public void Audition_InertRuntime_ReturnsNull_NoTraffic()
    {
        var sandbox = TestRepo.Sandbox("audition-inert",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var options = Options(sandbox, cueMapName: "no-such-map.json");
        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(options, engine, sink, log);

        Assert.True(runtime.Inert);
        Assert.Null(runtime.Audition("pulse"));
        Assert.Empty(sink.Entries);
    }

    // ---- deterministic, observable audition outcomes (fix for "sometimes works") -------------

    [Fact]
    public void TryAudition_StoppedRuntime_ReturnsAReasonInsteadOfSilence()
    {
        var sandbox = TestRepo.Sandbox("audition-stopped",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox), TestRepo.NewEngine(), sink, new List<string>());
        runtime.Stop();

        var outcome = runtime.TryAudition("pulse", "medium");

        Assert.False(outcome.Played);
        Assert.Null(outcome.Voice);
        Assert.Contains("stopped", outcome.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public void TryAudition_UnknownFamily_NamesTheFamilyAndPlaysNothing()
    {
        var sandbox = TestRepo.Sandbox("audition-no-family",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox), TestRepo.NewEngine(), sink, new List<string>());

        var outcome = runtime.TryAudition("not_a_family", "medium");

        Assert.False(outcome.Played);
        Assert.Contains("not_a_family", outcome.Message);
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public void TryAudition_PlaysAndNamesTheVoice()
    {
        var sandbox = TestRepo.Sandbox("audition-named",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox), TestRepo.NewEngine(), sink, new List<string>());

        var outcome = runtime.TryAudition("pulse", "medium");

        Assert.True(outcome.Played);
        Assert.Equal("weapon_pulse_medium", outcome.Voice);
        Assert.Contains("played weapon_pulse_medium", outcome.Message);
        Assert.Equal(1, Plays(sink, "weapon_pulse_medium"));
    }

    [Fact]
    public void TryAudition_AfterALongQuiet_StampsTheCurrentClock_NotTheStaleTapTick()
    {
        // Root cause of the "sometimes works" presses: the audition was stamped with the last tap
        // event's game tick. After >600 ms of quiet that stamp was already past the scheduler's
        // silence expiry, so the next idle tick stopped the audition — nothing felt.
        var sandbox = TestRepo.Sandbox("audition-clock",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log",
            tapLines: new[] { TestRepo.TapLine(1, 1000, 101, 1) });
        var sink = new RecordingSink();
        using var runtime = Start(Options(sandbox), TestRepo.NewEngine(), sink, new List<string>());
        runtime.Step();                       // last tap tick = 1000
        Thread.Sleep(800);                    // then the stream goes quiet, well past the 600 ms expiry

        var outcome = runtime.TryAudition("pulse", "medium");

        Assert.True(outcome.Played, outcome.Message);
        var play = sink.Entries.Last(e => e.Action == "play" && e.Voice == "weapon_pulse_medium");
        Assert.True(play.AtMs >= 1600,
            $"audition stamped {play.AtMs} ms; it must use the current clock, not the stale tap tick 1000");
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