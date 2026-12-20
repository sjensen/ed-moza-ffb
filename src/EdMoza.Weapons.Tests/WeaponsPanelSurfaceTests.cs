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
        Assert.Equal(1, runtime.CommandCount);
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