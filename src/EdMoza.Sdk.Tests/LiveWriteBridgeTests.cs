// Tests for the live→write bridge (t_f255ee6e): the composition that wires a
// live ED journal tail (LiveBridge + EffectEngine) to the SDK write path
// (SignalRouter → CommandSink). Zero hardware: run against a fixture journal
// and assert the resulting 603–610 command stream, exactly like the replay
// mode does for scenarios — proving the M1→M2 link end-to-end on any machine.

using System.Diagnostics;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Sdk.Write;

namespace EdMoza.Sdk.Tests;

public class LiveWriteBridgeTests
{
    private static string MakeJournalDir(string body, out string file)
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-lwb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        // A journal filename that sorts/activates: newest by mtime is picked.
        file = Path.Combine(dir, "Journal.2026-10-13T220000.01.log");
        File.WriteAllText(file, body);
        return dir;
    }

    private static readonly string HealthFixture =
        // Fileheader opens a session (delivered, unmapped → no signal), then two
        // mapped one-shot events that MUST drive the stick.
        "{\"timestamp\":\"2026-10-13T22:00:00Z\",\"event\":\"Fileheader\"}\n"
        + "{\"timestamp\":\"2026-10-13T22:00:01Z\",\"event\":\"FSDJump\"}\n"
        + "{\"timestamp\":\"2026-10-13T22:00:02Z\",\"event\":\"HullDamage\"}\n";

    /// <summary>Spin-wait until <paramref name="pred"/> is true or the timeout fires.</summary>
    private static void WaitUntil(Func<bool> pred, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (!pred() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(20);
    }

    [Fact]
    public void Live_Bridge_Routes_Journal_Signals_To_Command_Stream()
    {
        // edmoza-gui-v3 fresh-start fix: the tailer begins at the live tail, so a
        // fresh start does NOT replay pre-written history. To exercise routing, the
        // events must arrive AFTER the bridge starts (exactly as ED appends them).
        var dir = MakeJournalDir("", out var f);
        try
        {
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Start(dir);

            // Write the mapped events live (Fileheader opens a session, then the two
            // mapped one-shots that must drive the stick).
            Thread.Sleep(200);
            File.AppendAllText(f, HealthFixture);

            WaitUntil(() => sink.Count > 0);
            bridge.Stop();

            var lines = sink.Lines();
            Assert.NotEmpty(lines);

            // The stream begins with a register (603) and includes a sine send
            // (606) + start (609) for the mapped jump/damage events.
            Assert.StartsWith("603 ", lines[0], StringComparison.Ordinal);
            Assert.Contains(lines, l => l.StartsWith("606 ", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("609 ", StringComparison.Ordinal));
            Assert.True(engine.TotalCauses >= 2, $"expected both mapped events to be consumed (saw {engine.TotalCauses})");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // t_eea9e9f5 (chief DONE-GATE 2026-10-19): the shield-hit/hull-hit defect card
    // is NOT done without an end-to-end LiveToWriteBridge regression that feeds raw
    // journal lines for BOTH UnderAttack (shield-hit) AND HullDamage (hull-hit) and
    // asserts the 603/606/609 FFB command stream lands on the sink plus the engine
    // consumed both causes (TotalCauses>=2). The earlier HealthFixture covered
    // FSDJump+HullDamage but NEVER UnderAttack — the exact shield-hit event the
    // operator reported silent at the rig — so this closes that blind spot.
    [Fact]
    public void Live_Bridge_Routes_UnderAttack_And_HullDamage_To_Command_Stream()
    {
        var body =
            "{\"timestamp\":\"2026-10-19T02:20:35Z\",\"event\":\"Fileheader\"}\n"
            + "{\"timestamp\":\"2026-10-19T02:20:36Z\",\"event\":\"UnderAttack\",\"Target\":\"You\"}\n"
            + "{\"timestamp\":\"2026-10-19T02:20:40Z\",\"event\":\"HullDamage\"}\n";
        var dir = MakeJournalDir("", out var f);
        try
        {
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Start(dir);

            Thread.Sleep(200);
            File.AppendAllText(f, body);   // live after the fresh-at-tail start

            // Both one-shots must produce register(603)+periodic send(606)+start(609).
            WaitUntil(() => sink.Recorded().Count(c => c.CommandId == 603) >= 2, timeoutMs: 8000);
            bridge.Stop();

            var cmds = sink.Recorded().Select(c => c.CommandId).ToList();
            Assert.Contains(603, cmds);   // register square type 3 (UnderAttack + HullDamage)
            Assert.Contains(606, cmds);   // periodic square send (both are square type → 606)
            Assert.Contains(609, cmds);   // operation start
            Assert.True(engine.TotalCauses >= 2,
                $"expected BOTH UnderAttack + HullDamage journal events consumed (saw {engine.TotalCauses})");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // t_eea9e9f5 done-gate companion: assert the EXACT wire contract for the two
    // combat-impact one-shots — UnderAttack = square mag 0.15 / 100ms axis-y,
    // HullDamage = square mag 0.51 / 140ms axis-y (EffectTuning.cs:287-297) — so a
    // future regression in the tuned magnitudes/durations (a "voice that plays
    // nothing" because it got re-tuned to a dropped shape) is caught headless.
    [Fact]
    public void UnderAttack_And_HullDamage_OneShots_Carry_Tuned_Square_Wire_Contract()
    {
        var body =
            "{\"timestamp\":\"2026-10-19T02:20:35Z\",\"event\":\"Fileheader\"}\n"
            + "{\"timestamp\":\"2026-10-19T02:20:36Z\",\"event\":\"UnderAttack\",\"Target\":\"You\"}\n"
            + "{\"timestamp\":\"2026-10-19T02:20:40Z\",\"event\":\"HullDamage\"}\n";
        var dir = MakeJournalDir("", out var f);
        try
        {
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Start(dir);

            Thread.Sleep(200);
            File.AppendAllText(f, body);

            WaitUntil(() => sink.Recorded().Count(c => c.CommandId == 606) >= 2, timeoutMs: 8000);
            bridge.Stop();

            var sends = sink.Recorded().Where(c => c.CommandId == 606)
                                       .Select(c => c.Arguments.Select(a => a.Value).ToList()).ToList();
            // FfbPeriodic order: [block, mag, offset, phase, period, duration, axis, dirX, dirY]
            // UnderAttack: square mag 0.15 → 4915, default period 200, 100ms, axis-y (bits 6)
            Assert.Contains(sends, a => a.Count >= 8
                && a[1] == 4915        // SdkScale.Magnitude(0.15) = round(0.15*32767)
                && a[4] == 200         // default period 200ms (EffectSpec.DefaultPeriodMs)
                && a[5] == 100         // UnderAttackDurationMs = 100ms
                && a[6] == 6);         // axis bits y (CombatImpactAxis = "y" → bit1 + DirectionEnable)
            // HullDamage: square mag 0.51 → 16711, default period 200, 140ms, axis-y (bits 6)
            Assert.Contains(sends, a => a.Count >= 8
                && a[1] == 16711       // SdkScale.Magnitude(0.51) = round(0.51*32767)
                && a[4] == 200         // default period 200ms
                && a[5] == 140         // HullDamageDurationMs = 140ms
                && a[6] == 6);         // axis bits y
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Live_Bridge_Emits_Register_Before_Any_Send()
    {
        var dir = MakeJournalDir("", out var f);
        try
        {
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Start(dir);

            Thread.Sleep(200);
            File.AppendAllText(f, HealthFixture);   // live events after the fresh-at-tail start

            WaitUntil(() => sink.Recorded().Any(c => c.CommandId == 603));
            bridge.Stop();

            // The very first command a base receives must be the register that
            // allocates the effect block — nothing can be sent before it.
            var first = sink.Recorded()[0];
            Assert.Equal(603, first.CommandId);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Live_Bridge_Unmapped_Events_Produce_No_Commands()
    {
        // Fileheader (session marker, unmapped) + "Music" (unmapped): the tail
        // must CONSUME the causes but emit zero FFB commands — proving silent
        // events never reach the sink.
        var body =
            "{\"timestamp\":\"2026-10-13T22:00:00Z\",\"event\":\"Fileheader\"}\n"
            + "{\"timestamp\":\"2026-10-13T22:00:01Z\",\"event\":\"Music\"}\n";
        var dir = MakeJournalDir("", out var f);
        try
        {
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Start(dir);

            Thread.Sleep(200);
            File.AppendAllText(f, body);   // live events after the fresh-at-tail start

            // Give the tail a few cycles to drain, then confirm no commands.
            WaitUntil(() => engine.TotalCauses >= 1);
            Thread.Sleep(300);
            bridge.Stop();

            Assert.True(engine.TotalCauses >= 1, "the tail should have consumed the journal causes");
            Assert.Empty(sink.Recorded());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// t_f255ee6e REGRESSION: reproduce the REAL 2026-10-14 live session — a bare
    /// EffectEngine exactly as the `live` handler constructs it (no recipe load,
    /// no wiring beyond the router), tailing a journal that ROTATES, consuming the
    /// actual FSD supercruise start sequence. If StartJump never maps to a command
    /// the effect table were somehow empty, this test fails; it must pass to prove
    /// the live path routes journal events to FFB commands.
    /// </summary>
    [Fact]
    public void Live_Bridge_Bare_Engine_Routes_StartJump_To_Command_Across_Journal_Rotation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-lwb-real-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Older journal first; the bridge tails it as the active file.
            var oldFile = Path.Combine(dir, "Journal.2026-10-14T113624.01.log");
            File.WriteAllText(oldFile,
                "{\"timestamp\":\"2026-10-14T15:00:00Z\",\"event\":\"Fileheader\"}\n"
                + "{\"timestamp\":\"2026-10-14T15:00:01Z\",\"event\":\"LoadGame\"}\n");

            // Bare engine, exactly like EdMoza.Sdk Program.Live: new EffectEngine(),
            // no EffectSpec/recipe registration anywhere.
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Start(dir);

            // The session rotates to a NEW journal (as ED did at 13:42), which
            // reopens Fileheader then carries the real StartJump(Supercruise) ->
            // SupercruiseEntry -> SupercruiseExit from the 2026-10-14 session.
            Thread.Sleep(200);   // let the tail drain the initial file
            var newFile = Path.Combine(dir, "Journal.2026-10-14T134245.01.log");
            File.WriteAllText(newFile,
                "{\"timestamp\":\"2026-10-14T17:42:45Z\",\"event\":\"Fileheader\"}\n"
                + "{\"timestamp\":\"2026-10-14T17:43:39Z\",\"event\":\"LoadGame\"}\n"
                + "{\"timestamp\":\"2026-10-14T18:04:36Z\",\"event\":\"StartJump\",\"JumpType\":\"Supercruise\",\"Taxi\":false}\n"
                + "{\"timestamp\":\"2026-10-14T18:04:41Z\",\"event\":\"SupercruiseEntry\",\"Taxi\":false}\n"
                + "{\"timestamp\":\"2026-10-14T18:04:47Z\",\"event\":\"SupercruiseExit\",\"Taxi\":false}\n");

            WaitUntil(() => sink.Recorded().Any(c => c.CommandId == 603), timeoutMs: 8000);

            // t_90bac8f4: StartJump engages the CONTINUOUS charge voice — register(603)
            // + periodic send(606) + start(609) — routed to FFB. (The old one-shot ramp
            // send 605 for StartJump was replaced by the charge buzz.)
            Assert.True(engine.TotalCauses >= 3, $"expected the tail to consume the jump events (saw {engine.TotalCauses})");
            Assert.NotEmpty(sink.Recorded());
            Assert.Contains(sink.Recorded(), c => c.CommandId == 603);   // register
            Assert.Contains(sink.Recorded(), c => c.CommandId == 606);   // periodic send for StartJump charge buzz
            Assert.Contains(sink.Recorded(), c => c.CommandId == 609);   // operation start/stop
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FSD_Charge_Then_Jump_Emits_ChargeBuzz_Then_Entry_Surge_Kick()
    {
        // t_90bac8f4 + t_fsdentryexit acceptance (a)+(b): a real FSD hyperspace start
        // then jump must (1) engage the continuous periodic charge buzz (603 register →
        // 606 sine send → 609 start) at StartJump, then (2) at FSDJump release the
        // charge (609 stop on the SAME block) and fire the one-shot ENTRY SURGE kick
        // (603 register → 605 RAMP send → 609 start) — end-to-end through the live
        // bridge, in event order. t_hyperspace_sway_defer (2026-10-27): the hyperspace
        // tunnel sway no longer engages at StartJump — it engages ~FsdEntryKickDelayMs
        // later at witchspace entry, so feed StartJump and wait for the charge AND the
        // deferred sway to land BEFORE the FSDJump arrival reads them.
        // edmoza-gui-v3: events are APPENDED after the fresh-at-tail start (a fresh start
        // replays no pre-written history).
        var startLine =
            "{\"timestamp\":\"2026-10-14T18:00:01Z\",\"event\":\"StartJump\",\"JumpType\":\"Hyperspace\"}\n";
        var jumpLine =
            "{\"timestamp\":\"2026-10-14T18:00:06Z\",\"event\":\"FSDJump\"}\n";
        var dir = MakeJournalDir("", out var f);
        try
        {
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Start(dir);

            Thread.Sleep(200);

            // StartJump(Hyperspace): the charge buzz engages immediately; the tunnel sway
            // engages ~5s later with the deferred entry jolt at witchspace entry. Wait for
            // the sway's REGISTER commands (603) — charge(1) + sway X + sway Y = 3 — to
            // prove the deferred sway landed (extra 606 sends come from the Status
            // FsdCharging:ON keep-alive, so 606 count can NOT confirm the sway).
            File.AppendAllText(f,
                "{\"timestamp\":\"2026-10-14T18:00:00Z\",\"event\":\"Fileheader\"}\n" + startLine);
            WaitUntil(() => sink.Recorded().Count(c => c.CommandId == 603) >= 3, timeoutMs: 12000);

            // Now the jump arrives: releases charge + tunnel sway and fires the ENTRY SURGE
            // ramp kick (FIRES AT FSDJump — no added delay; t_27ed2bd6).
            File.AppendAllText(f, jumpLine);
            WaitUntil(() => sink.Recorded().Count(c => c.CommandId == 605) >= 1, timeoutMs: 8000);
            Thread.Sleep(300);   // let the trailing kick start (609) flush after its 605 send
            bridge.Stop();

            var cmds = sink.Recorded().Select(c => c.CommandId).ToList();
            Assert.Contains(606, cmds);   // periodic charge-buzz send (StartJump)
            Assert.True(cmds.Count(c => c == 606) >= 3,
                "charge buzz (StartJump) + hyperspace sway X + sway Y are periodic sends (606), all engaged by witchspace entry");
            Assert.True(cmds.Count(c => c == 605) >= 1,
                "FSDJump ENTRY kick is a soft->hard RAMP send (605) — never square (604)");
            Assert.True(cmds.Count(c => c == 609) >= 4,
                "charge start + charge release + kick start + sway voices");
            Assert.Equal(new[] { 603, 605, 609 }, cmds.TakeLast(3));   // entry surge RAMP kick closes the stream
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Attach_Is_Idempotent_No_Double_Routing()
    {
        var dir = MakeJournalDir(HealthFixture, out _);
        try
        {
            var engine = new EffectEngine();
            var sink = new RecordingSink();
            using var bridge = new LiveToWriteBridge(engine, new EventLog(), sink,
                fallbackPollSec: 0.05);
            bridge.Attach();
            bridge.Attach();             // second call must not subscribe twice
            bridge.Start(dir);

            WaitUntil(() => engine.TotalCauses >= 1);
            Thread.Sleep(250);
            bridge.Stop();

            // Each signal translated exactly once → command count for FSDJump's
            // sine equals ENGINE's per-event emission (3), not doubled.
            var signals = engine.TotalSignals;           // register+send+start per event
            var commands = sink.Count;
            Assert.Equal(signals, commands);             // 1:1 signal→command
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}