// Repro: EXACT GUI live condition — HarnessHost pre-registers effects at Start
// (init burst spools the block allocator), then a LATER FsdCharging:ON /
// StartJump live event must register+send+start ITS OWN fresh block. Assert the
// live block's command stream is register(603) THEN periodic-send(606) THEN
// start(609) on THE SAME freshly-allocated block — not a bare start(609) on a
// block that was never registered/parameterised (which produces ZERO force on
// the base: a periodic effect started with no parameters).
using System.Diagnostics;
using System.Text;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Write;

namespace EdMoza.Sdk.Tests;

public class LiveInitThenEventReproTests
{
    private static string MakeDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-initlive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void WaitUntil(Func<bool> pred, int timeoutMs = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!pred() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(20);
    }

    /// <summary>Cause init-time effects via the harness (spools _nextIndex + _active).</summary>
    private static void CauseInitBurst(HarnessHost host, params string[] events)
    {
        foreach (var e in events) host.FeedJournal(e, observedAt: 1_700_000_000.0);
    }

    /// <summary>The sequential index order of a 3-op effect on one block: 603, 606, 609.</summary>
    private static void AssertOneShotSequence(List<FfbCommand> cmds, out int block, string which)
    {
        var ids = cmds.Select(c => c.CommandId).ToList();
        int i603 = ids.IndexOf(FfbCommandIds.NewEffect);
        // Skip 606s that belong to the init-registered blocks? No: this is the
        // sink.Cleared window, so the first 606/603/609 after clear is the live effect.
        int i606 = ids.IndexOf(FfbCommandIds.Periodic);
        int i609 = ids.IndexOf(FfbCommandIds.Operation);
        Assert.True(i603 >= 0, $"{which}: register 603 must be present");
        Assert.True(i606 >= 0, $"{which}: periodic send 606 must be present");
        Assert.True(i609 >= 0, $"{which}: start 609 must be present");
        Assert.True(i603 < i606, $"{which}: register(603)@{i603} must precede send(606)@{i606}");
        Assert.True(i606 < i609, $"{which}: send(606)@{i606} must precede start(609)@{i609}");

        // All three ops target the SAME block (freshly allocated by the engine).
        var bReg = BlockOf(cmds[i603]);
        var bSend = BlockOf(cmds[i606]);
        var bStart = BlockOf(cmds[i609]);
        block = bReg;
        Assert.Equal(bReg, bSend);
        Assert.Equal(bReg, bStart);
    }

    private static int BlockOf(FfbCommand c)
    {
        // FfbNewEffect(603) args = [type, index] → block is args[1]; all other
        // effect commands carry the block in args[0].
        var a = c.Arguments;
        int idx = c.CommandId == FfbCommandIds.NewEffect ? 1 : 0;
        return (a != null && a.Count > idx) ? (int)a[idx].Value : -1;
    }

    [Fact]
    public void HarnessHost_Live_StartJump_After_Init_Emits_603_606_609_On_Fresh_Block()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-10-14T134245.01.log");
            File.WriteAllText(f, "{\"timestamp\":\"2026-10-14T17:42:45Z\",\"event\":\"Fileheader\"}\n");

            var host = new HarnessHost();
            var sink = new RecordingSink();
            var router = new SignalRouter(host.Engine, sink);
            router.Attach();

            var config = new EngineRuntimeConfig(dir, MasterGain: 1.0,
                Array.Empty<EffectSpec>(), null);
            var err = host.StartLive(config);
            Assert.Null(err);

            // INIT BURST (spools allocator like the GUI's initial journal drain).
            CauseInitBurst(host, "StartJump", "FSDJump", "StartJump", "HullDamage",
                "StartJump", "UnderAttack", "StartJump", "FSDJump");
            Thread.Sleep(200);
            sink.Clear();

            // LIVE EVENT: appended StartJump on the same open file.
            using (var fs = new FileStream(f, FileMode.Append, FileAccess.Write,
                FileShare.Read | FileShare.Write))
            using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                w.Write("{\"timestamp\":\"2026-10-14T18:04:36Z\",\"event\":\"StartJump\",\"JumpType\":\"Supercruise\",\"Taxi\":false}\n");
                w.Flush();
            }

            WaitUntil(() => sink.Count >= 3, timeoutMs: 10000);
            var cmds = sink.Recorded().ToList();
            host.Stop();

            AssertOneShotSequence(cmds, out int liveBlock, "live StartJump");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void HarnessHost_Live_FsdCharging_On_After_Init_Emits_Reg_Send_Start()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-10-14T134245.01.log");
            File.WriteAllText(f, "{\"timestamp\":\"2026-10-14T17:42:45Z\",\"event\":\"Fileheader\"}\n");

            var host = new HarnessHost();
            var sink = new RecordingSink();
            var router = new SignalRouter(host.Engine, sink);
            router.Attach();

            var config = new EngineRuntimeConfig(dir, MasterGain: 1.0,
                Array.Empty<EffectSpec>(), null);
            var err = host.StartLive(config);
            Assert.Null(err);

            // Init burst engages then RELEASES the charge (StartJump -> FSDJump) so
            // the live FsdCharging:ON below must engage ITS OWN fresh block (the
            // idempotent-engage rule: a StartJump that leaves the charge held would
            // make the live ON a no-op re-send, and the register+start would be
            // skipped — exactly the ZERO-force failure this repro guards against).
            CauseInitBurst(host, "StartJump", "FSDJump");
            Thread.Sleep(200);
            sink.Clear();

            // Live FsdCharging:ON via Status.json (bit 17 = 131072).
            var status = Path.Combine(dir, "Status.json");
            File.WriteAllText(status, "{\"timestamp\":\"2026-10-14T18:00:00Z\",\"Flags\":0}\n");
            Thread.Sleep(300);
            sink.Clear();
            File.WriteAllText(status, "{\"timestamp\":\"2026-10-14T18:01:00Z\",\"Flags\":131072}\n");

            WaitUntil(() => sink.Count >= 3, timeoutMs: 10000);
            var cmds = sink.Recorded().ToList();
            host.Stop();

            // t_90bac8f4: FsdCharging is the Status half of the charge voice — a
            // continuous PERIODIC sine (electricity/rotor buzz): register(603)
            // -> periodic send(606) -> start(609).
            Assert.Contains(cmds, c => c.CommandId == FfbCommandIds.NewEffect);
            Assert.Contains(cmds, c => c.CommandId == FfbCommandIds.Periodic);
            Assert.Contains(cmds, c => c.CommandId == FfbCommandIds.Operation);
            int i603 = cmds.FindIndex(c => c.CommandId == FfbCommandIds.NewEffect);
            int i606 = cmds.FindIndex(c => c.CommandId == FfbCommandIds.Periodic);
            int i609 = cmds.FindIndex(c => c.CommandId == FfbCommandIds.Operation);
            Assert.True(i603 >= 0 && i606 > i603 && i609 > i606,
                $"FsdCharging live must get 603->606->609; got [{string.Join(",", cmds.Select(c => c.CommandId))}]");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}