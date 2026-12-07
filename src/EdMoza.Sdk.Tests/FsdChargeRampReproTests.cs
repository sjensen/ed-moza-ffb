// DEFECT REPRO (headless, no hardware): a Status.json FsdCharging:ON transition
// must, through the FULL LiveToWriteBridge -> RecordingSink (the zero-HW stand-in
// for the AdapterSink/Moza base), emit register(603) -> SEND periodic(606) ->
// start(609) IN THAT ORDER. A periodic that is started without its parameter-send
// (606) produces ZERO force on the base — exactly the 2026-10-14 hardware symptom
// (the base does NOT render constant; ramp+periodic render, and a duration-0
// waveform renders nothing).
//
// t_90bac8f4: FsdCharging:ON is now the MOZA StartJump charge buzz (continuous
// PERIODIC sine), released on FsdCharging:OFF / FSDJump. This proves the ENGINE
// emits the 606 periodic SEND for the continuous charge recipe BEFORE the start.

using System.Diagnostics;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Sdk.Write;

namespace EdMoza.Sdk.Tests;

public class FsdChargeRampReproTests
{
    private static void WaitUntil(Func<bool> pred, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (!pred() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(20);
    }

    /// <summary>Write a Status.json with the given Flags bitfield (mtime must change).</summary>
    private static void WriteStatus(string path, long flags)
    {
        File.WriteAllText(path, $"{{\"timestamp\":\"2026-10-14T18:00:00Z\",\"Flags\":{flags}}}\n");
    }

    [Fact]
    public void FsdCharging_On_Emits_603_606_609_With_Periodic_Send_Before_Start()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-fsdchg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var status = Path.Combine(dir, "Status.json");
        WriteStatus(status, 0);   // baseline: FsdCharging OFF (bit 17 clear)

        try
        {
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Start(dir);

            // Let the status monitor establish its baseline (first valid read = no transition).
            Thread.Sleep(250);
            sink.Clear();

            // FsdCharging:ON = Flags bit 17 set.
            WriteStatus(status, 1L << 17);   // 131072

            WaitUntil(() => sink.Recorded().Any(c => c.CommandId == 609),
                timeoutMs: 8000);

            var cmds = sink.Recorded().Select(c => c.CommandId).ToList();
            bridge.Stop();

            // The full charge-buzz lifecycle: register(603) -> periodic send(606) -> start(609).
            // FsdCharging is mapped to the continuous PERIODIC sine charge voice
            // (t_90bac8f4), released on FsdCharging:OFF / FSDJump. The register and
            // the periodic send must both appear BEFORE the start.
            Assert.True(engine.TotalCauses >= 1, "expected FsdCharging:ON cause to be consumed");
            Assert.Contains(603, cmds);                                       // NewEffect (register)
            Assert.Contains(606, cmds);                                       // Periodic parameter send
            Assert.Contains(609, cmds);                                       // EffectOperation start

            int idxSend = cmds.IndexOf(606);
            int idxStart = cmds.IndexOf(609);
            int idxReg = cmds.IndexOf(603);
            Assert.True(idxReg >= 0, "register 603 must be present");
            Assert.True(idxSend >= 0, "periodic send 606 must be present");
            Assert.True(idxStart >= 0, "start 609 must be present");
            Assert.True(idxReg < idxSend, $"register(603)@{idxReg} must precede send(606)@{idxSend}");
            Assert.True(idxSend < idxStart, $"periodic send(606)@{idxSend} must precede start(609)@{idxStart}");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
