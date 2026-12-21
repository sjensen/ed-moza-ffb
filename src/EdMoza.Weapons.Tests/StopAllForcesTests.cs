// W18 (t_4e2c3eaa): STOP ALL FORCES — the always-visible panic control required by R2 §R2.5.
// One press must (a) release EVERY voice the scheduler is holding (continuous beam, pending
// impulse, and the zero-force sweep of every installed voice) and (b) emit FfbControl(StopAll)
// on the base through the host-supplied control sink. Both facts are reported by the runtime;
// a press that could not reach the base must say so instead of looking successful.

using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

public class StopAllForcesTests
{
    private static WeaponsRuntimeOptions Options(string sandbox, string cueMapName = "cue-map.json")
        => new()
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, cueMapName),
            StartAtTail = false, // read the whole synthetic capture
            ManualStep = true,   // the test drives the drain
        };

    private static WeaponsRuntime Start(string sandbox, RecordingSink sink, List<string> log,
        string cueMapName = "cue-map.json")
        => Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(
            Options(sandbox, cueMapName), TestRepo.NewEngine(), sink, log.Add));

    /// <summary>Synthetic map + anaconda fit + a beam (continuous) and a pulse (impulse) shot.</summary>
    private static string LiveSandbox()
        => TestRepo.Sandbox(
            "stop-all",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 201, 1), // beam start -> continuous voice held
                TestRepo.TapLine(2, 1010, 101, 2), // pulse post -> impulse voice
            });

    [Fact]
    public void StopAllForces_ReleasesEveryHeldVoice_AndEmitsFfbControlStopAll()
    {
        var sandbox = LiveSandbox();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Start(sandbox, sink, log);

        runtime.Step(); // drain the synthetic capture: beam held, pulse in flight
        Assert.NotNull(runtime.Scheduler);
        Assert.True(runtime.Scheduler!.HeldVoices >= 1, "the fixture must leave a voice held");
        Assert.True(runtime.Scheduler!.PendingImpulses >= 1, "the fixture must leave an impulse pending");

        int controlCalls = 0;
        runtime.StopAllControl = () => { controlCalls++; return true; };

        var result = runtime.StopAllForces();

        // (a) Every held voice was released through the sink, with the stop-all reason.
        Assert.True(result.VoicesReleased >= 2,
            $"expected the beam AND the pending impulse released, got {result.VoicesReleased}");
        Assert.Contains(sink.Entries,
            e => e.Action == "stop" && e.Voice == "weapon_beam_large" && e.Reason == "stop-all");
        Assert.Contains(sink.Entries,
            e => e.Action == "stop" && e.Voice == "weapon_pulse_medium" && e.Reason == "stop-all");

        // Nothing is left holding force.
        Assert.Equal(0, runtime.Scheduler!.HeldVoices);
        Assert.Equal(0, runtime.Scheduler!.PendingImpulses);

        // (b) FfbControl(StopAll) was emitted exactly once.
        Assert.Equal(1, controlCalls);
        Assert.True(result.ControlSent);

        // The runtime reports what it actually did (no optimistic default).
        var readout = runtime.Diagnostics().StopAll;
        Assert.NotNull(readout);
        Assert.Equal(1, readout!.PressCount);
        Assert.Equal(result.VoicesReleased, readout.LastVoicesReleased);
        Assert.True(readout.LastControlSent);
        Assert.Contains("FfbControl(StopAll) sent", readout.Text);
    }

    [Fact]
    public void StopAllForces_WithoutAControlSink_ReportsControlNotSent()
    {
        var sandbox = LiveSandbox();
        var sink = new RecordingSink();
        using var runtime = Start(sandbox, sink, new List<string>());
        runtime.Step();

        // No host wired the base control path: the voices still release, but the press must NOT
        // claim it reached the hardware.
        var result = runtime.StopAllForces();
        Assert.False(result.ControlSent);
        Assert.True(result.VoicesReleased >= 1);

        var readout = runtime.Diagnostics().StopAll;
        Assert.NotNull(readout);
        Assert.False(readout!.LastControlSent);
        Assert.Contains("NOT sent", readout.Text);
    }

    [Fact]
    public void StopAllForces_ThrowingControlSink_IsSurvivable_AndReportedAsNotSent()
    {
        var sandbox = LiveSandbox();
        var sink = new RecordingSink();
        using var runtime = Start(sandbox, sink, new List<string>());
        runtime.Step();

        runtime.StopAllControl = () => throw new InvalidOperationException("native send failed");

        var result = runtime.StopAllForces(); // must never throw out of the panic path

        Assert.False(result.ControlSent);
        Assert.Equal(0, runtime.Scheduler!.HeldVoices);
        var readout = runtime.Diagnostics().StopAll;
        Assert.NotNull(readout);
        Assert.False(readout!.LastControlSent);
    }

    [Fact]
    public void StopAllForces_OnAnInertRuntime_IsSafeAndReportsNothingReleased()
    {
        // Missing cue map name => the runtime stays inert (no weapons runtime). The panic control
        // must still be callable and must not claim it released voices it never owned.
        var sandbox = LiveSandbox();
        using var runtime = Start(sandbox, new RecordingSink(), new List<string>(), cueMapName: "nope.json");
        Assert.True(runtime.Inert);

        var result = runtime.StopAllForces();

        Assert.Equal(0, result.VoicesReleased);
        Assert.False(result.ControlSent);
        var readout = runtime.Diagnostics().StopAll;
        Assert.NotNull(readout);
        Assert.Equal(0, readout!.LastVoicesReleased);
    }

    [Fact]
    public void Diagnostics_BeforeAnyPress_ReportsStopAllNeverRequested()
    {
        var sandbox = LiveSandbox();
        using var runtime = Start(sandbox, new RecordingSink(), new List<string>());

        var readout = runtime.Diagnostics().StopAll;
        Assert.NotNull(readout);
        Assert.Equal(0, readout!.PressCount);
        Assert.False(readout.LastControlSent);
        Assert.Contains("never", readout.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StopAllForces_CanBePressedRepeatedly_AndCountsEveryPress()
    {
        var sandbox = LiveSandbox();
        var sink = new RecordingSink();
        using var runtime = Start(sandbox, sink, new List<string>());
        runtime.Step();
        int controls = 0;
        runtime.StopAllControl = () => { controls++; return true; };

        runtime.StopAllForces();
        runtime.StopAllForces();

        Assert.Equal(2, controls);
        Assert.Equal(2, runtime.Diagnostics().StopAll!.PressCount);
    }

    // ---- the scheduler half of the contract, isolated ---------------------------------------

    [Fact]
    public void Scheduler_FlushAll_StopsRunningVoicesAndPendingImpulses()
    {
        var sink = new RecordingSink();
        var sched = new HapticScheduler(sink);

        sched.Submit(new HapticCommand(100, "weapon_beam_medium", 0.4, 10, 0, "continuous", 0, "test"));
        sched.Submit(new HapticCommand(110, "weapon_pulse_medium", 0.5, 10, 80, "post", 0, "test"));
        Assert.Equal(1, sched.HeldVoices);
        Assert.Equal(1, sched.PendingImpulses);

        int released = sched.FlushAll(120, "stop-all");

        Assert.Equal(2, released);
        Assert.Equal(0, sched.HeldVoices);
        Assert.Equal(0, sched.PendingImpulses);
        Assert.Contains(sink.Entries,
            e => e.Action == "stop" && e.Voice == "weapon_beam_medium" && e.Reason == "stop-all");
        Assert.Contains(sink.Entries,
            e => e.Action == "stop" && e.Voice == "weapon_pulse_medium" && e.Reason == "stop-all");
    }

    [Fact]
    public void Scheduler_FlushAll_OnAnIdleScheduler_ReleasesNothing()
    {
        var sched = new HapticScheduler(new RecordingSink());
        Assert.Equal(0, sched.FlushAll(100, "stop-all"));
    }

    // ---- W18 review round 1: the panic press races the <=10 ms reactor ----------------------
    //
    // HapticScheduler is mutated by the reactor task (Submit/Tick every <=10 ms) while the panic
    // press calls FlushAll from the UI thread. Before the gate was added, FlushAll enumerated
    // _impulses while Tick's RemoveAll rewrote it, threw InvalidOperationException, and the press
    // still reported a release — i.e. a stop could be lost with force left on the stick.

    [Fact]
    public async Task Scheduler_FlushAll_IsSerialised_Against_Concurrent_Submit_And_Tick()
    {
        var sink = new ConcurrentRecordingSink();
        var scheduler = new HapticScheduler(sink);
        const int seedVoices = 4;
        for (int i = 0; i < seedVoices; i++)
        {
            var voice = $"weapon_seed_{i}";
            scheduler.Submit(new HapticCommand(100 + i, voice, 0.5, 10, 80,
                i % 2 == 0 ? "continuous" : "post", 0, "seed"));
        }

        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();

        var producer = Task.Run(() =>
        {
            long t = 100;
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    t += 10;
                    for (int i = 0; i < 6; i++)
                        scheduler.Submit(new HapticCommand(t + i, $"weapon_hot_{i}", 0.5, 10, 80,
                            i % 3 == 0 ? "continuous" : "post", 0, "hot"));
                    scheduler.Tick(t);
                }
            }
            catch (Exception e) { failures.Enqueue(e); }
        });

        try
        {
            while (!stop.IsCancellationRequested)
                scheduler.FlushAll(200, "stop-all");
        }
        catch (Exception e) { failures.Enqueue(e); }

        await producer;
        Assert.Empty(failures);

        // The final press must leave nothing behind, and no voice that was ever played may be
        // missing its stop (that is what "a stop was lost" means on the rig).
        scheduler.FlushAll(300, "stop-all");
        Assert.Equal(0, scheduler.HeldVoices);
        Assert.Equal(0, scheduler.PendingImpulses);
        Assert.Empty(sink.Played.Except(sink.Stopped));
    }

    [Fact]
    public void StopAllForces_While_The_Reactor_Steps_ReleasesEverything_AndNeverFailsTheFlush()
    {
        // Live reactor (ManualStep=false) drives Step/Tick every <=10 ms against the same
        // HapticScheduler the panic press flushes. The press must never throw, never log a
        // scheduler-flush failure, and must leave nothing held.
        var sandbox = LiveSandbox();
        var sink = new ConcurrentRecordingSink();
        var logLines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            StartAtTail = false,
            ManualStep = false,
        };

        using var runtime = Assert.IsType<WeaponsRuntime>(
            WeaponsRuntime.TryStart(options, TestRepo.NewEngine(), sink, m => logLines.Enqueue(m)));

        // Wait for the reactor to drain the capture and leave a beam held.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && (runtime.Scheduler?.HeldVoices ?? 0) == 0)
            Thread.Sleep(10);
        Assert.True(runtime.Scheduler!.HeldVoices >= 1, "the reactor must have started a held voice");

        int presses = 0;
        for (int i = 0; i < 300; i++)
        {
            var result = runtime.StopAllForces(); // must never throw out of the panic path
            if (result.VoicesReleased >= 0) presses++;
        }

        Assert.Equal(300, presses);
        Assert.DoesNotContain(logLines, l => l.Contains("flush failed", StringComparison.OrdinalIgnoreCase));

        // A final press with the reactor still stepping must leave nothing holding force.
        runtime.StopAllForces();
        Assert.Equal(0, runtime.Scheduler!.HeldVoices);
        Assert.Equal(0, runtime.Scheduler!.PendingImpulses);
    }

    /// <summary>Thread-safe RecordingSink: the reactor plays/stops while the test presses stop-all.</summary>
    private sealed class ConcurrentRecordingSink : IHapticSink
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _played = new();
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _stopped = new();

        public IReadOnlyCollection<string> Played => _played.Distinct().ToArray();
        public IReadOnlyCollection<string> Stopped => _stopped.Distinct().ToArray();

        public void Play(in HapticCommand command) => _played.Enqueue(command.Voice);

        public void Stop(string voice, long atMs, string reason) => _stopped.Enqueue(voice);
    }
}
