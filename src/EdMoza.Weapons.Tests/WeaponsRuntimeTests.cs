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

    [Fact]
    public void CaptureParity_MatchesCliSimulateCommandCount()
    {
        // The CLI reports `commands 108` / `sink traffic: 108 entries` for the burst-laser capture
        // with the shipped map and a burst-carrying fit (verified by running
        //   dotnet run --project src/EdMoza.Weapons -- simulate \
        //     --capture evidence/tap-capture-20261219/tap-burst-laser.log \
        //     --map data/cue-map-20261219.json
        // before this test was written - the number is real, never guessed).
        // 108 -> 84 when the cross-id collapse landed: one shot can be reported by two different ids
        // ~16 ms apart on the same object (measured on pulse), and that is one shot, not two.
        const int expectedCommands = 84;

        var capture = TestRepo.CapturePath();
        if (!File.Exists(capture))
            throw new FileNotFoundException(
                $"tap capture not found at '{capture}'. Copy evidence/tap-capture-20261219/tap-burst-laser.log " +
                "from the main repo (or set EDMOZA_TAP_CAPTURE) so the runtime can be checked against the same " +
                "recorded session the CLI parity number was measured on.");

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
        runtime.Step(); // one drain pass over the whole capture (StartAtTail=false)

        Assert.Equal(expectedCommands, runtime.CommandCount);
        Assert.Equal(expectedCommands, sink.Entries.Count);
        Assert.All(sink.Entries, e => Assert.Equal("play", e.Action));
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
        runtime.Step();
        Assert.Equal(1, Plays(sink, "weapon_beam_medium")); // the old hull's beam fires

        // Mid-session ship swap: a NEWER Loadout for a different hull (plasma-only krait).
        TestRepo.WriteJournal(Path.Combine(sandbox, "journal"), "Journal.2026-12-19T130000.01.log",
            TestRepo.KraitPlasmaLoadout, DateTime.UtcNow);
        runtime.Step();

        Assert.Equal("krait_mkii", runtime.Ship);                          // fit reloaded
        Assert.Equal(1, Stops(sink, "weapon_beam_medium"));                // previous hull's voice stopped

        // The old hull's weapon must not fire again; the new hull's must.
        TestRepo.WriteTapLog(tap, new[]
        {
            TestRepo.TapLine(2, 2000, 201, 1, TapEvent.KindStart), // beam - krait carries none
            TestRepo.TapLine(3, 2100, 301, 1),                     // plasma - krait carries it
        });
        runtime.Step();

        Assert.Equal(1, Plays(sink, "weapon_beam_medium"));   // still just the pre-swap play
        Assert.Equal(1, Plays(sink, "weapon_plasma_medium")); // the new hull's family fires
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
