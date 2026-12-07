// ARCHITECTURE (t_277c3858): prove input ingest is EVENT-DRIVEN, not poll-bound.
// The LiveBridge reactor is driven by a FileSystemWatcher: the moment the OS
// reports a write to the ED Saved Games dir, journal + Status.json are drained
// and fed to the engine — sub-poll. The retained poll is a FIXED internal
// reliability net (FallbackPollSec), never the latency driver.
//
// To SEPARATE the two paths deterministically we widen the internal fallback
// to 30s in the event-driven tests: if ingest were poll-bound the signal could
// not fire for 30s, so firing well under that proves the watcher (not a timer)
// reacted. The fallback path is proven in its own test with the watcher disabled.

using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;

namespace EdMoza.Harness.Tests;

public class EventDrivenIngestTests
{
    private static int _dirSeq;

    /// <summary>An engine preconfigured so a journal FSDJump event fires a signal.</summary>
    private static EffectEngine JournalEngine()
    {
        var engine = new EffectEngine();
        engine.SetEffectOverrides(new[]
        {
            HarnessEffectBuilder.Build("FSDJump", enabled: true, "sine", 0.55, 400, "x")!,
        });
        return engine;
    }

    /// <summary>An engine preconfigured so a Status flag transition fires a signal.</summary>
    private static EffectEngine StatusEngine()
    {
        var engine = new EffectEngine();
        engine.SetEffectOverrides(new[]
        {
            HarnessEffectBuilder.Build("Overheating", enabled: true, "sine", 0.5, 300, "x")!,
        });
        return engine;
    }

    private static string MakeDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(),
            "edmoza-evt-" + tag + "-" + (DateTime.UtcNow.Ticks + (++_dirSeq)));
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>Let the FileSystemWatcher's background inotify watch establish (its
    /// registration is async) so the first write cannot fall into the establishment
    /// race and be missed. Small relative to the 4s latency budget asserted below.</summary>
    private static void SettleWatcher() => Thread.Sleep(500);

    private static void WriteStatus(string dir, long flags)
    {
        var p = Path.Combine(dir, LiveBridge.StatusFileName);
        File.WriteAllText(p, $"{{\"event\":\"Status\",\"Flags\":{flags}}}");
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddSeconds(1));   // freshen mtime so the fingerprint changes
    }

    private static void AppendJournal(string dir, string fileName, string line)
    {
        var p = Path.Combine(dir, fileName);
        using var sw = File.AppendText(p);
        sw.Write(line);
        sw.Flush();
    }

    private static void WaitFor(Func<bool> condition, double timeoutSec, string what)
    {
        double deadline = DateTime.UtcNow.Ticks / 10_000_000.0 + timeoutSec;
        while (!condition())
        {
            if (DateTime.UtcNow.Ticks / 10_000_000.0 > deadline)
                throw new TimeoutException("timed out waiting for " + what);
            Thread.Sleep(10);
        }
    }

    [Fact]
    public void Journal_Append_Fires_Event_Driven_Far_Before_The_FallbackPoll()
    {
        // Fallback widened to 30s: a poll-bound ingest could not produce the
        // signal for 30s. A fast reaction proves the FileSystemWatcher drove it.
        var dir = MakeDir("journal");
        try
        {
            var engine = JournalEngine();
            var bridge = new LiveBridge(engine, new EventLog(), fallbackPollSec: 30.0);
            bridge.Start(dir);
            SettleWatcher();   // FSW establishment race hedge; the fallback is 30s so only the watcher can react
            var sw = Stopwatch.StartNew();

            AppendJournal(dir, "Journal.2026-09-25T120000.01.log", "{\"event\":\"FSDJump\"}\n");
            WaitFor(() => engine.TotalSignals > 0, timeoutSec: 5.0, "the journal FSDJump signal");
            sw.Stop();

            Assert.True(engine.TotalSignals > 0, "event-driven ingest must fire the journal cause");
            Assert.True(sw.ElapsedMilliseconds < 4000,
                $"journal ingest reacted in {sw.ElapsedMilliseconds}ms; expected event-driven <~4s, "
                + "far below the 30s fallback (proves not poll-bound)");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Status_Flag_Write_Fires_Event_Driven_Far_Before_The_FallbackPoll()
    {
        // The Status path is the historic Hz-units-bug location (t_42f76766): it
        // was poll-driven at "config.StatusPollHz" misread as seconds. Now it must
        // react to a Status.json write event, independent of any poll cadence.
        var dir = MakeDir("status");
        try
        {
            var engine = StatusEngine();
            var bridge = new LiveBridge(engine, new EventLog(), fallbackPollSec: 30.0);
            bridge.Start(dir);

            // Baseline flags=0. Must be consumed by the watcher too (fallback=30s),
            // so no transition fires on it (engine stays silent).
            WriteStatus(dir, 0);
            WaitFor(() => bridge.StatusSnapshot is not null, timeoutSec: 5.0, "the status baseline read");
            Assert.Equal(0, engine.TotalSignals);

            // Flip Overheating ON and time the write -> engine reaction.
            var sw = Stopwatch.StartNew();
            WriteStatus(dir, 1L << 20);
            WaitFor(() => engine.TotalSignals > 0, timeoutSec: 5.0, "the status transition signal");
            sw.Stop();

            Assert.True(engine.TotalSignals > 0, "event-driven ingest must fire the status transition");
            Assert.True(sw.ElapsedMilliseconds < 4000,
                $"status ingest reacted in {sw.ElapsedMilliseconds}ms; expected event-driven <~4s, "
                + "far below the 30s fallback (proves not poll-bound)");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Fixed_Fallback_Timer_Path_Still_Drains_When_The_Watcher_Cannot()
    {
        // Reliability net in isolation: with the FileSystemWatcher disabled and a
        // small fixed internal poll, the timer alone must consume the write — so
        // if the OS watcher ever misses a write (overflow, unusual FS layer), the
        // bridge still reacts, just on the fixed fallback cadence.
        var dir = MakeDir("fallback");
        try
        {
            var engine = JournalEngine();
            var bridge = new LiveBridge(engine, new EventLog(),
                fallbackPollSec: 0.05, watcherEnabled: false);
            var sw = Stopwatch.StartNew();
            bridge.Start(dir);

            AppendJournal(dir, "Journal.2026-09-25T130000.01.log", "{\"event\":\"FSDJump\"}\n");
            WaitFor(() => engine.TotalSignals > 0, timeoutSec: 3.0, "the journal signal via timer fallback");
            sw.Stop();

            Assert.True(engine.TotalSignals > 0,
                "the fixed timer fallback must consume the write even with the watcher off");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Fallback_Interval_Is_A_Fixed_Sane_Constant_Not_A_User_Knob()
    {
        // Operator scope-add (2026-09-25): no 'Status Poll Hz' knob survives —
        // the fallback is a fixed internal 200ms reliability net. If this value
        // ever becomes configurable/unbounded, that rule is broken again.
        Assert.Equal(0.2, LiveBridge.FallbackPollSec, precision: 3);
        Assert.True(LiveBridge.FallbackPollSec > 0.0 && LiveBridge.FallbackPollSec <= 0.5,
            "fallback poll must stay a small fixed constant");
    }
}