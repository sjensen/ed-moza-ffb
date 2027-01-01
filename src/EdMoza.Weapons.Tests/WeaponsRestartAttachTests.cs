// t_e6bccf5e: the app is restarted far more often than the game during tuning, so "attach to an
// ALREADY-RUNNING Elite" is the common path, not an edge. The field failure is total silence:
// tap.log keeps growing (the tap lives in the game process) while weapons-fires.log,
// weapons-clock.log, engine-trace.log and haptic-played.log all stop dead, and nothing is logged
// as unmapped either.
//
// These tests reproduce that state and prove recovery:
//   * the runtime attached at a moment it could not arm is a RETRY state, not a latch - the next
//     live event after the arm succeeds is consumed without restarting the app;
//   * attaching at the end of the log never latches the reader past a half-written line;
//   * a tail that parses to nothing says so instead of advancing in silence;
//   * the heartbeat keeps ticking while un-armed, so "alive but not attached" is visible on disk;
//   * the attach verdict (offset, length, cue map, fit, live ring identity) is written to a file.

using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

public class WeaponsRestartAttachTests
{
    private static WeaponsRuntimeOptions Options(
        string sandbox,
        bool startAtTail = true,
        bool manualStep = true,
        double armRetrySec = 0)
        => new()
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            StartAtTail = startAtTail,
            ManualStep = manualStep,
            ArmRetrySec = armRetrySec,
            TailCheckSec = 0,   // cross-check on every drain: the detector is testable, not live-only
            // Keep every diagnostics file in the sandbox: a test may not write into the operator's
            // %LOCALAPPDATA%\EDMozaTap.
            ClockLogPath = Path.Combine(sandbox, "weapons-clock.log"),
            RuntimeLogPath = Path.Combine(sandbox, "weapons-runtime.log"),
        };

    private static int Plays(RecordingSink sink, string voice)
        => sink.Entries.Count(e => e.Action == "play" && e.Voice == voice);

    private static void Append(string path, string text)
    {
        // A REAL append: the tap opens its log with fopen(path, "a") and never truncates, so a
        // restart test must never rewrite the file (that would exercise the truncation branch).
        File.AppendAllText(path, text, new System.Text.UTF8Encoding(false));
    }

    [Fact]
    public void RestartWhileGameRunning_FirstArmFails_ReattachesOnTheNextLiveEvent_NoAppRestart()
    {
        var sandbox = TestRepo.Sandbox("restart-reattach",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var tap = Path.Combine(sandbox, "tap.log");

        // The game is already running and has been firing: 600 events of history are on disk.
        var history = Enumerable.Range(1, 600)
            .Select(i => TestRepo.TapLine((ulong)i, 1000 + i, 101, 1))
            .ToArray();
        TestRepo.WriteTapLog(tap, history);

        // The app restarts at a moment the cue map cannot be read (the field shape: a launch whose
        // working directory does not resolve "data/cue-map-...json"). Nothing may crash.
        var map = Path.Combine(sandbox, "cue-map.json");
        var mapBackup = map + ".bak";
        File.Copy(map, mapBackup);
        File.Delete(map);

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(Options(sandbox), engine, sink, log.Add));

        Assert.True(runtime.Inert);
        Assert.Empty(sink.Entries);

        // The refusal is a durable, named line - not silence. (The GUI used to be the only sink and
        // it is an in-memory collection, so this reason died with the process.)
        Assert.Contains(log, l => l.Contains("NOT ATTACHED") && l.Contains("cue map"));

        // The operator fixes the install. The next drain re-arms: the arm itself is the recovery, no
        // app restart and no game restart.
        File.Copy(mapBackup, map, overwrite: true);
        runtime.Step();
        Assert.False(runtime.Inert);

        // The shots that landed while the runtime was un-armed are NOT replayed as fresh hits (the
        // re-arm starts at the live end of the log - the same boot protection as a first start), but
        // the very next fire after the attach is classified and played.
        Assert.Empty(sink.Entries);
        Append(tap, TestRepo.TapLine(601, 500_000, 101, 1) + "\n");
        runtime.Step();

        Assert.Single(sink.Entries);
        Assert.Equal(1, Plays(sink, "weapon_pulse_medium"));

        // And the recovery itself is on disk, with the verdict that makes the next field report
        // answerable.
        Assert.Contains(log, l => l.StartsWith("weapons: ATTACHED"));
        var durable = File.ReadAllText(Path.Combine(sandbox, "weapons-runtime.log"));
        Assert.Contains("NOT ATTACHED", durable);
        Assert.Contains("ATTACHED tap", durable);
    }

    [Fact]
    public void RestartAtTail_DoesNotLatchPastAHalfWrittenLine()
    {
        var sandbox = TestRepo.Sandbox("restart-midline",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var tap = Path.Combine(sandbox, "tap.log");

        // Three complete historical events, then the line the tap is writing RIGHT NOW (no newline).
        TestRepo.WriteTapLog(tap, new[]
        {
            TestRepo.TapLine(1, 1000, 101, 1),
            TestRepo.TapLine(2, 1010, 101, 1),
            TestRepo.TapLine(3, 1020, 101, 1),
        });
        Append(tap, TestRepo.TapLine(4, 500_000, 101, 1)); // in flight: not finished yet

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(Options(sandbox), engine, sink, log.Add));

        runtime.Step();
        Assert.Empty(sink.Entries); // half a line is not an event yet

        // The tap finishes that line and fires once more.
        Append(tap, "\n" + TestRepo.TapLine(5, 500_100, 101, 1) + "\n");
        runtime.Step();

        // The in-flight event is read (not silently skipped) and the next one with it; the three
        // historical events before the watermark are still never replayed.
        Assert.Equal(2, sink.Entries.Count(e => e.Action == "play"));
        Assert.Equal(2, runtime.CommandCount);
    }

    [Fact]
    public void UnparsableTail_IsReportedOnce_AndDoesNotStallTheLiveTail()
    {
        var sandbox = TestRepo.Sandbox("unparsable-tail",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var tap = Path.Combine(sandbox, "tap.log");
        TestRepo.WriteTapLog(tap, new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(Options(sandbox), engine, sink, log.Add));

        // A tap.log from another build: complete lines, none of which parse into an event.
        Append(tap, "ev seq=99 tick=not-a-number id=\n");
        runtime.Step();
        Assert.Empty(sink.Entries);

        var warnings = log.Where(l => l.Contains("parse to no tap event")).ToList();
        Assert.Single(warnings);
        Assert.Contains("another build", warnings[0]);

        // The pipeline is not stalled: the next real event still lands, and the warning is not
        // repeated for every poll.
        Append(tap, TestRepo.TapLine(2, 600_000, 101, 1) + "\n");
        runtime.Step();
        Assert.Equal(1, Plays(sink, "weapon_pulse_medium"));
        Assert.Single(log.Where(l => l.Contains("parse to no tap event")));
    }

    [Fact]
    public void InertRuntime_StillBeatsTheClock_SoDetachedIsNotMistakenForAppClosed()
    {
        var sandbox = TestRepo.Sandbox("inert-heartbeat",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        TestRepo.WriteTapLog(Path.Combine(sandbox, "tap.log"),
            new[] { TestRepo.TapLine(1, 1000, 101, 1) });

        var map = Path.Combine(sandbox, "cue-map.json");
        File.Delete(map);

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Assert.IsType<WeaponsRuntime>(
            WeaponsRuntime.TryStart(Options(sandbox, manualStep: false), engine, sink, log.Add));

        Assert.True(runtime.Inert);

        // The live reactor keeps running while un-armed and writes the heartbeat: a heartbeat with
        // no fires is the signature of "running, not attached", which used to look like "app closed"
        // because every weapons file went silent together.
        var clock = Path.Combine(sandbox, "weapons-clock.log");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && (!File.Exists(clock) || new FileInfo(clock).Length == 0))
            Thread.Sleep(50);

        Assert.True(File.Exists(clock), "the inert runtime never wrote its clock heartbeat");
        Assert.Contains("clock tick=", File.ReadAllText(clock));
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public void AttachVerdict_RecordsOffsetLengthAndTheLiveRingIdentity()
    {
        var sandbox = TestRepo.Sandbox("attach-verdict",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var tap = Path.Combine(sandbox, "tap.log");
        TestRepo.WriteTapLog(tap, new[]
        {
            TestRepo.TapLine(1, 1000, 101, 1),
            TestRepo.TapLine(2, 1010, 101, 1),
        });
        var length = new FileInfo(tap).Length;
        TestRepo.WriteTapRing(Path.Combine(sandbox, "tap.bin"), heartbeatUtc: DateTime.UtcNow);

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(Options(sandbox), engine, sink, log.Add));

        var verdict = Assert.Single(log.Where(l => l.StartsWith("weapons: ATTACHED")));
        Assert.Contains($"len={length}", verdict);
        Assert.Contains($"offset={length}", verdict);   // tail attach: at the end of the log
        Assert.Contains("from=tail", verdict);
        Assert.Contains("cueMap", verdict);
        Assert.Contains("voices=", verdict);
        Assert.Contains("ring=pid=4242(dead)", verdict); // the fixture names a dead pid: reported, not trusted
        Assert.True(File.Exists(Path.Combine(sandbox, "weapons-runtime.log")));
    }

    [Fact]
    public void AttachedWithNothingConsumed_IsDetected_NotSilent()
    {
        var sandbox = TestRepo.Sandbox("detached-detected",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout);
        var tap = Path.Combine(sandbox, "tap.log");
        TestRepo.WriteTapLog(tap, new[] { TestRepo.TapLine(1, 1000, 101, 1) });
        var ring = Path.Combine(sandbox, "tap.bin");
        TestRepo.WriteTapRing(ring, heartbeatUtc: DateTime.UtcNow);

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(Options(sandbox), engine, sink, log.Add));

        // The tap publishes (its ring write index climbs) but nothing arrives in the log this runtime
        // tails - the "attached, playing nothing" state. It must be named, not inferred from silence.
        SetRingWriteIndex(ring, 10);
        runtime.Step();
        SetRingWriteIndex(ring, 40);
        runtime.Step();
        SetRingWriteIndex(ring, 90);
        runtime.Step();

        var detached = log.Where(l => l.Contains("DETACHED")).ToList();
        Assert.Single(detached);
        Assert.Contains("consumed 0", detached[0]);
        Assert.Contains("published", detached[0]);

        // And it is on disk for the next restart to read.
        Assert.Contains("DETACHED", File.ReadAllText(Path.Combine(sandbox, "weapons-runtime.log")));
    }

    /// <summary>Patch the ring header's write_index in place (offset 24, u64 LE).</summary>
    private static void SetRingWriteIndex(string path, ulong index)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Span<byte> buf = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(buf, index);
        fs.Seek(24, SeekOrigin.Begin);
        fs.Write(buf);
    }

    [Fact]
    public void ShippedRelativePaths_ResolveFromTheBinaries_NotOnlyFromTheWorkingDirectory()
    {
        // The test binaries do not carry data/, and the working directory is not the repo root - so
        // this is exactly the field shape (an app launched from another directory) that used to
        // disarm the runtime silently: a file that sits BESIDE the exe must still be found.
        var probeName = "data/t_e6bccf5e-probe-" + Guid.NewGuid().ToString("N") + ".json";
        var probe = Path.Combine(AppContext.BaseDirectory, probeName);
        Directory.CreateDirectory(Path.GetDirectoryName(probe)!);
        File.WriteAllText(probe, "{}");
        try
        {
            Assert.Equal(Path.GetFullPath(probe), Path.GetFullPath(WeaponsRuntime.ResolveResourcePath(probeName, "data/none.json")));
        }
        finally
        {
            File.Delete(probe);
        }

        // An absolute path that exists is used verbatim; an absolute path that does not exist is
        // returned as given (so the refusal names it) - never silently substituted with another map.
        var absolute = Path.Combine(Path.GetTempPath(), "t_e6bccf5e-absolute-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(absolute, "{}");
        try
        {
            Assert.Equal(absolute, WeaponsRuntime.ResolveResourcePath(absolute, "data/cue-map-20261219.json"));
        }
        finally
        {
            File.Delete(absolute);
        }

        Assert.Equal("data/no-such-map.json",
            WeaponsRuntime.ResolveResourcePath("data/no-such-map.json", "data/cue-map-20261219.json"));
    }
}