// Defect-repro (real rig headless): the live bridge opens the active journal,
// then ED APPENDS new journal events to that SAME already-open file. Existing
// tests pre-write the whole journal before the tailer opens it; none cover the
// live-append case end-to-end through the full LiveToWriteBridge. This proves
// whether appended lines are delivered and routed to FFB commands.
//
// Also proves the operator's preferred ONE-PROCESS architecture: the GUI's own
// HarnessHost engine (StartLive) can drive an FFB sink directly on live-append
// journal events — reads, maps, writes, and displays all in one process.

using System.Diagnostics;
using System.Text;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Mapping;
using EdMoza.Sdk.Write;

namespace EdMoza.Sdk.Tests;

public class LiveAppendBridgeTests
{
    private static string MakeDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-append-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void WaitUntil(Func<bool> pred, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (!pred() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(20);
    }

    /// <summary>
    /// Real-rig repro: tailer opens the journal containing only session header
    /// lines, then a NEW session's FSD supercruise-start sequence is APPENDED to
    /// the SAME open file (as ED does live). The full LiveToWriteBridge must
    /// deliver the appended lines and route StartJump -> 603/606/609 (the
    /// continuous charge buzz: register + periodic send + start).
    /// </summary>
    [Fact]
    public void Live_Bridge_Append_After_Open_Routes_StartJump_To_Commands()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-10-14T134245.01.log");
            File.WriteAllText(f,
                "{\"timestamp\":\"2026-10-14T17:42:45Z\",\"event\":\"Fileheader\"}\n"
                + "{\"timestamp\":\"2026-10-14T17:43:39Z\",\"event\":\"LoadGame\"}\n");

            // Bare engine, EXACTLY as Program.Live constructs it.
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Start(dir);   // tailer opens f and drains the 2 header lines

            // Let the initial drain land, then APPEND to the already-open file
            // with a real FileStream in append mode (miming ED's own writes).
            Thread.Sleep(200);
            using (var fs = new FileStream(f, FileMode.Append, FileAccess.Write,
                FileShare.Read | FileShare.Write))
            using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                w.Write("{\"timestamp\":\"2026-10-14T18:04:36Z\",\"event\":\"StartJump\",\"JumpType\":\"Supercruise\",\"Taxi\":false}\n");
                w.Write("{\"timestamp\":\"2026-10-14T18:04:41Z\",\"event\":\"SupercruiseEntry\",\"Taxi\":false}\n");
                w.Write("{\"timestamp\":\"2026-10-14T18:04:47Z\",\"event\":\"SupercruiseExit\",\"Taxi\":false}\n");
                w.Flush();
            }

            WaitUntil(() => sink.Recorded().Any(c => c.CommandId == 603), timeoutMs: 8000);

            // edmoza-gui-v3 fresh-start fix: the 2 pre-written header lines are NOT
            // replayed (a fresh start lands at the live tail); the APPENDED jump
            // events are the causes consumed. Assert the appended sequence routed.
            Assert.True(engine.TotalCauses >= 3,
                $"expected the appended jump events consumed (saw {engine.TotalCauses})");
            Assert.NotEmpty(sink.Recorded());
            Assert.Contains(sink.Recorded(), c => c.CommandId == 603);   // register
            Assert.Contains(sink.Recorded(), c => c.CommandId == 606);   // charge-buzz periodic send
            Assert.Contains(sink.Recorded(), c => c.CommandId == 609);   // operation start/stop
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// ONE-PROCESS PROOF (operator's preferred architecture): the GUI's own
    /// HarnessHost.StartLive engine — which SUBSCRIBES a SignalRouter to the live
    /// engine and routes to an FFB CommandSink — must drive the sink from journal
    /// events APPENDED to an already-open file. Reads, maps, writes, displays in
    /// one process. (Hardware-free: RecordingSink stands in for AdapterSink.)
    /// </summary>
    [Fact]
    public void HarnessHost_Engine_Drives_FFB_Sink_On_Appended_Journal()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-10-14T134245.01.log");
            File.WriteAllText(f,
                "{\"timestamp\":\"2026-10-14T17:42:45Z\",\"event\":\"Fileheader\"}\n");

            // The GUI constructs HarnessHost and StartLive; we make the SAME
            // choice, then subscribe a router so the engine's live signals flow
            // to an FFB sink (the write path the GUI currently lacks).
            var host = new HarnessHost();
            var sink = new RecordingSink();
            var router = new SignalRouter(host.Engine, sink);
            router.Attach();

            var config = new EngineRuntimeConfig(dir, MasterGain: 1.0,
                Array.Empty<EffectSpec>(), null);
            var err = host.StartLive(config);   // engine live-bound to dir
            Assert.Null(err);

            // Append a real FSD supercruise start to the SAME open file.
            Thread.Sleep(200);
            using (var fs = new FileStream(f, FileMode.Append, FileAccess.Write,
                FileShare.Read | FileShare.Write))
            using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                w.Write("{\"timestamp\":\"2026-10-14T18:04:36Z\",\"event\":\"StartJump\",\"JumpType\":\"Supercruise\",\"Taxi\":false}\n");
                w.Flush();
            }

            WaitUntil(() => sink.Recorded().Any(c => c.CommandId == 603), timeoutMs: 8000);

            Assert.True(host.Engine.TotalCauses >= 2,
                $"expected Fileheader + StartJump consumed (saw {host.Engine.TotalCauses})");
            Assert.Contains(sink.Recorded(), c => c.CommandId == 603);   // register
            // t_90bac8f4: StartJump engages the CONTINUOUS charge buzz (periodic
            // sine). The periodic send (606) MUST be present so the base does not
            // start the effect with zero force — an effect that is registered(603)
            // + started(609) but never sent a magnitude produces ZERO force, the
            // exact 2026-10-14 hardware symptom this guards against.
            Assert.Contains(sink.Recorded(), c => c.CommandId == 606);   // periodic send
            Assert.Contains(sink.Recorded(), c => c.CommandId == 609);   // operation start
            host.Stop();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}