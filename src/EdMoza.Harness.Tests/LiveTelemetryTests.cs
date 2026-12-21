// Tests for live-diag telemetry: journal tail/rotation and Status.json diff.
// These mirror the M1 reference behavior so live mode is proven without ED.

using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Harness.Telemetry;

namespace EdMoza.Harness.Tests;

public class JournalTailerTests
{
    private static string MakeDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-jt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Write(string path, string text) =>
        File.WriteAllText(path, text);

    [Fact]
    public void Tailer_Reads_Appended_Journal_Lines()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T100000.01.log");
            Write(f, "{\"event\":\"Fileheader\"}\n");
            var tailer = new JournalTailer(dir);
            var first = tailer.Step();
            Assert.Single(first);
            // Append more lines.
            using var sw = File.AppendText(f);
            sw.Write("{\"event\":\"StartJump\"}\n{\"event\":\"FSDJump\"}\n");
            sw.Flush();
            var second = tailer.Step();
            Assert.Equal(2, second.Count);
            Assert.Equal("StartJump",
                (string)System.Text.Json.JsonDocument.Parse(second[0]).RootElement
                    .GetProperty("event").GetString()!);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Tailer_Follows_Rotation_To_New_Session()
    {
        var dir = MakeDir();
        try
        {
            var f1 = Path.Combine(dir, "Journal.2026-09-22T080000.01.log");
            Write(f1, "{\"event\":\"A\"}\n");
            var tailer = new JournalTailer(dir);
            Assert.Single(tailer.Step());

            // A newer session file appears (sorts after by mtime).
            var f2 = Path.Combine(dir, "Journal.2026-09-22T090000.02.log");
            Thread.Sleep(20);
            Write(f2, "{\"event\":\"B\"}\n");
            var rotated = tailer.Step();
            Assert.Single(rotated);
            Assert.Contains("B", rotated[0]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ── M1-T1 audit regressions (t_a738e1bf → t_8e580db0) ────────────────────
    // The journal is written by the game in fixed-size flushes, so a JSON line
    // can land in two writes. The tailer must keep the unterminated tail in its
    // buffer and only surface lines terminated by '\n'; the audit proved the C#
    // port lost such an event permanently (the Python reference buffers across
    // reads). This probe fails on the pre-fix code (2 fragments, StartJump never
    // delivered) and passes only when the tail is buffered.
    [Fact]
    public void PROBE_T1_Partial_Line_Survives_Two_Write_Flush()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T100000.01.log");
            // First flush ends mid-line.
            Write(f, "{\"event\":\"Fileheader\"}\n{\"event\":\"Sta");
            var t = new JournalTailer(dir);
            var first = t.Step();
            // ONLY the terminated line may be emitted; no partial fragment.
            Assert.Single(first);
            Assert.Contains("Fileheader", first[0]);
            Assert.DoesNotContain(first, l => l.Contains("Sta"));

            // Second flush completes the line.
            using (var sw = File.AppendText(f)) { sw.Write("rtJump\"}\n"); sw.Flush(); }
            var second = t.Step();
            Assert.Single(second);
            Assert.Contains("StartJump", second[0]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // On in-place truncation/rewrite the tailer must not replay bytes it has
    // already delivered (no duplicate causes → no duplicate FFB). Pre-fix code
    // reopened at offset 0 and re-emitted "A".
    [Fact]
    public void PROBE_T1_Truncation_Does_Not_Duplicate_Events()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T100000.01.log");
            Write(f, "{\"event\":\"A\"}\n{\"event\":\"B\"}\n{\"event\":\"C\"}\n");
            var t = new JournalTailer(dir);
            Assert.Equal(3, t.Step().Count);

            // Shrink the file below the read watermark (same-name rewrite).
            Write(f, "{\"event\":\"A\"}\n{\"event\":\"D\"}\n");
            var after = t.Step();
            Assert.DoesNotContain(after, l => l.Contains("\"A\""));   // no replay
            Assert.DoesNotContain(after, l => l.Contains("\"B\""));
            Assert.DoesNotContain(after, l => l.Contains("\"C\""));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // After a truncation the tailer must still tail forward from the new EOF:
    // freshly appended lines arrive exactly once, and never a replayed prefix.
    [Fact]
    public void Tailer_After_Truncation_Tails_New_Appends_Once()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T100000.01.log");
            Write(f, "{\"event\":\"A\"}\n{\"event\":\"B\"}\n{\"event\":\"C\"}\n");
            var t = new JournalTailer(dir);
            Assert.Equal(3, t.Step().Count);

            Write(f, "{\"event\":\"A\"}\n{\"event\":\"D\"}\n");   // shorter rewrite
            Assert.Empty(t.Step());                              // nothing replayed

            using (var sw = File.AppendText(f)) { sw.Write("{\"event\":\"E\"}\n"); sw.Flush(); }
            var live = t.Step();
            Assert.Single(live);
            Assert.Contains("\"E\"", live[0]);
            Assert.Empty(t.Step());                              // and never twice
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // A UTF-8 sequence split across two writes must be decoded once it is whole —
    // byte-safe buffering, not char-safe, is required for this.
    [Fact]
    public void Tailer_Partial_Line_Buffers_Split_Multibyte_Utf8()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T100000.01.log");
            var bytes = System.Text.Encoding.UTF8.GetBytes(
                "{\"event\":\"StartJump\",\"Faction\":\"Né\"}\n");
            int cut = Array.IndexOf(bytes, (byte)0xC3) + 1;   // inside the é codepoint
            Assert.True(cut > 0 && cut < bytes.Length, "test needs a split inside the multibyte char");
            File.WriteAllBytes(f, bytes[..cut]);

            var t = new JournalTailer(dir);
            Assert.Empty(t.Step());                           // no complete line yet

            using (var fs = new FileStream(f, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            {
                fs.Write(bytes, cut, bytes.Length - cut);
                fs.Flush();
            }
            var lines = t.Step();
            Assert.Single(lines);
            Assert.Contains("StartJump", lines[0]);
            Assert.Contains("Né", lines[0]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // Position() is the Stop→Start watermark. It must not sit past buffered,
    // undelivered bytes: a tailer resuming from it completes the partial line
    // instead of resuming mid-JSON and losing the event.
    [Fact]
    public void Position_Resume_Completes_A_Buffered_Partial_Line()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T100000.01.log");
            Write(f, "{\"event\":\"A\"}\n{\"event\":\"Sta");
            var first = new JournalTailer(dir);
            Assert.Single(first.Step());                      // consumes A only
            var watermark = first.Position();

            // The engine stops here; on restart the partial line completes.
            var restarted = new JournalTailer(dir, resumeFrom: watermark);
            Assert.Empty(restarted.Step());                   // still incomplete
            using (var sw = File.AppendText(f)) { sw.Write("rtJump\"}\n"); sw.Flush(); }
            var lines = restarted.Step();
            Assert.Single(lines);
            Assert.Contains("StartJump", lines[0]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // CRLF journals must yield the line without the '\r', and a trailing partial
    // must never be emitted early.
    [Fact]
    public void Tailer_Trims_Cr_And_Holds_Partial_Crlf_Line()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T100000.01.log");
            Write(f, "{\"event\":\"A\"}\r\n{\"event\":\"B\"}\r");   // B terminated by \r only
            var t = new JournalTailer(dir);
            var first = t.Step();
            Assert.Single(first);
            Assert.Equal("{\"event\":\"A\"}", first[0]);

            using (var sw = File.AppendText(f)) { sw.Write('\n'); sw.Flush(); }
            var second = t.Step();
            Assert.Single(second);
            Assert.Equal("{\"event\":\"B\"}", second[0]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Tailer_With_No_Journal_Returns_Empty()
    {
        var dir = MakeDir();
        try
        {
            var tailer = new JournalTailer(dir);
            Assert.Empty(tailer.Step());
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Position_Reports_Current_Journal_File_And_Offset()
    {
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T100000.01.log");
            Write(f, "{\"event\":\"A\"}\n");
            var tailer = new JournalTailer(dir);
            Assert.Single(tailer.Step());   // consumes the one existing line
            var pos = tailer.Position();
            Assert.NotNull(pos.Source);
            Assert.Equal(f, pos.Source);
            Assert.True(pos.Offset > 0, "offset should point past the consumed line");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Resume_From_Position_Does_Not_Replay_Prior_Lines()
    {
        // Stop→Start regression (t_ddb7cfe8): a tailer resumed from a recorded
        // position must NOT re-drain lines already consumed before the stop —
        // otherwise every restart replays the whole journal as fresh causes
        // (duplicate signals, climbing counter, lost fresh-cause matching). It
        // must return only lines appended after the watermark.
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T100000.01.log");
            Write(f, "{\"event\":\"A\"}\n");
            var first = new JournalTailer(dir);
            Assert.Single(first.Step());          // consumes A
            var watermark = first.Position();

            using var sw = File.AppendText(f);
            sw.Write("{\"event\":\"B\"}\n");
            sw.Flush();

            var restarted = new JournalTailer(dir, resumeFrom: watermark);
            var lines = restarted.Step();
            Assert.Single(lines);                 // only the NEW line, NOT A again
            Assert.Contains("B", lines[0]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Fresh_Start_At_Live_Tail_Replays_No_PreExisting_History()
    {
        // edmoza-gui-v3 CRITICAL fresh-start fix: a FRESH start (no resume watermark)
        // opens the newest journal at its CURRENT END via LiveEndOfNewestJournal —
        // exactly what LiveBridge.Start now passes as its start position. The pre-bridge
        // history (with FFB-bearing events) must return NONE of it; only lines APPENDED
        // after the start fire. This reproduces the first-engine-start stick-jump +
        // X-axis sine defect shape at the tailer level.
        var dir = MakeDir();
        try
        {
            var f = Path.Combine(dir, "Journal.2026-09-22T120000.01.log");
            // Pre-existing history that used to be replayed on a fresh start.
            Write(f, "{\"event\":\"EngineStarting\"}\n{\"event\":\"FSDJump\"}\n");

            // The fresh-start position = the newborn live tail (current end of newest journal).
            var liveEnd = LiveBridge.ActiveJournalPath(dir);
            Assert.NotNull(liveEnd);
            Assert.Equal(f, liveEnd);
            long len = new FileInfo(f!).Length;
            var tailer = new JournalTailer(dir, resumeFrom: new TailPosition(liveEnd, len));

            // First Step over a file with history: NONE of the pre-existing lines return.
            var lines = tailer.Step();
            Assert.Empty(lines);

            // Lines appended AFTER the fresh-at-end start fire (live tail).
            using var sw = File.AppendText(f);
            sw.Write("{\"event\":\"FSDJump\"}\n");
            sw.Flush();
            var live = tailer.Step();
            Assert.Single(live);
            Assert.Contains("FSDJump", live[0]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

// NOTE: the t_42f76766 Hz->interval converter tests were removed with the
// StatusPollHz surface (t_277c3858): ingest is event-driven (FileSystemWatcher)
// and the only retained poll is the fixed internal FallbackPollSec constant,
// locked by EventDrivenIngestTests.Fallback_Interval_Is_A_Fixed_Sane_Constant.

public class StatusMonitorTests
{
    private static string MakeDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-sm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void WriteStatus(string dir, long flags)
    {
        // freshen mtime so the fingerprint changes
        var p = Path.Combine(dir, "Status.json");
        File.WriteAllText(p, $"{{\"event\":\"Status\",\"Flags\":{flags}}}");
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddSeconds(1));
    }

    [Fact]
    public void First_Read_Establishes_Baseline_No_Transitions()
    {
        var dir = MakeDir();
        try
        {
            WriteStatus(dir, 1048581);   // Overheating + Supercruise + Docked
            var m = new StatusMonitor(Path.Combine(dir, "Status.json"));
            var transitions = m.PollOnce();
            Assert.Empty(transitions);
            Assert.NotNull(m.Snapshot);
            Assert.True(m.Snapshot!.Flags["Overheating"]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Flag_Change_Emits_ON_OFF()
    {
        var dir = MakeDir();
        try
        {
            string path = Path.Combine(dir, "Status.json");
            WriteStatus(dir, 0);                       // all clear baseline
            var m = new StatusMonitor(path);
            m.PollOnce();

            WriteStatus(dir, 1L << 20);                // Overheating ON
            var on = m.PollOnce();
            Assert.Single(on);
            Assert.Equal("Overheating", on[0].Flag);
            Assert.True(on[0].On);

            WriteStatus(dir, 0);                       // Overheating OFF
            var off = m.PollOnce();
            Assert.Single(off);
            Assert.Equal("Overheating", off[0].Flag);
            Assert.False(off[0].On);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Torn_Write_Is_Skipped_Not_Applied()
    {
        var dir = MakeDir();
        try
        {
            string path = Path.Combine(dir, "Status.json");
            WriteStatus(dir, 0);
            var m = new StatusMonitor(path);
            m.PollOnce();

            File.WriteAllText(path, "{\"event\":\"Status\",\"Flags\":104"); // torn
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            var ignored = m.PollOnce();
            Assert.Empty(ignored);
            // Still the previous valid snapshot (Overheating remains OFF).
            Assert.False(m.Snapshot!.Flags["Overheating"]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Flag_Transition_ObservedAt_Is_Status_File_Mtime()
    {
        // NFR-1 runtime wiring (round 4): the full Status flag path — StatusMonitor
        // emits a transition whose observedAt is anchored to the Status.json file
        // WRITE time (mtime), and LiveBridge.OnFlagTransition forwards that anchor
        // to the engine, producing a realistic (~350ms) latency, not ~0ms. This
        // drives the real monitor + the real bridge handler, not a hand-anchored
        // engine call.
        var dir = MakeDir();
        try
        {
            string path = Path.Combine(dir, "Status.json");
            WriteStatus(dir, 0);               // all-clear baseline
            var m = new StatusMonitor(path);
            m.PollOnce();

            var written = DateTime.UtcNow.AddMilliseconds(-350.0);
            File.WriteAllText(path, "{\"event\":\"Status\",\"Flags\":" + (1L << 20) + "}");
            File.SetLastWriteTimeUtc(path, written);   // write happened 350ms ago

            var on = m.PollOnce();
            Assert.Single(on);
            Assert.Equal("Overheating", on[0].Flag);
            Assert.True(on[0].On);

            // The transition's observedAt must equal the file mtime in engine base.
            double expected = written.Ticks / 10_000_000.0;
            Assert.True(Math.Abs(on[0].ReadAtSec - expected) < 0.05,
                $"observedAt {on[0].ReadAtSec} should be anchored to file mtime {expected}");

            // Drive it through the REAL LiveBridge handler with a live engine + log.
            var engine = new EffectEngine();
            var signals = new List<Signal>();
            engine.Subscribe(signals.Add);
            var bridge = new LiveBridge(engine, new EventLog());
            bridge.OnFlagTransition(on[0]);

            var send = signals.FirstOrDefault(s => s.Operation == "send");
            Assert.NotNull(send);
            Assert.True(send.LatencyMs > 100.0 && send.LatencyMs < 600.0,
                $"status latency {send.LatencyMs}ms should be ≈350ms (mtime-anchored), not ~0ms");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

// NFR-1 live journal E2E (round 5): the ISO-timestamp timezone regression guard.
// The existing anchor tests hand-supply `observedAt`, so a bug in the production
// timestamp parser can break live latency while every anchor test stays green.
// This test drives the REAL production path — JournalEvent.FromLine ->
// SourceTimestampSeconds() -> EffectEngine (the exact LiveBridge.JournalLoop
// calls) — with a freshly-generated current UTC timestamp string from the journal
// line itself. It asserts the parsed instant lands on the engine clock base
// (sub-second round-trip), so live journal latency is honest (< a few seconds),
// NOT inflated by the machine's local-timezone offset (~4h == ~14.4M ms).
public class JournalLatencyEndToEndTests
{
    [Fact]
    public void Live_Journal_UtcTimestamp_Parses_To_Engine_Clock_Base()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        // A journal line ED writes "right now": timestamp is a fresh current-UTC
        // ISO string with the trailing 'Z' designator. We do NOT choose observedAt;
        // it must come out of the line's own timestamp field via production code.
        var nowUtc = DateTime.UtcNow;
        var isoTimestamp = nowUtc.ToString(@"yyyy-MM-dd'T'HH:mm:ss'Z'");
        var line = $"{{\"event\":\"HullDamage\",\"timestamp\":\"{isoTimestamp}\"}}";

        var ev = JournalEvent.FromLine(line, "Journal.LIVE.log", 1);
        Assert.NotNull(ev.TimestampSeconds);

        // Round-trip: a freshly generated current-UTC string must land ~on engine
        // Now (delta < a few seconds), NOT ~4h behind (America/New_York EDT).
        double engineNow = DateTime.UtcNow.Ticks / 10_000_000.0;
        double sourceTs = ev.SourceTimestampSeconds();
        double roundTripDeltaMs = (engineNow - sourceTs) * 1000.0;
        Assert.True(roundTripDeltaMs < 3000.0,
            $"journal round-trip should be sub-second on engine clock base, got {roundTripDeltaMs}ms"
            + " (~14.4M ms means the ISO 'Z' was parsed as local time again)");

        // Feed it to the engine exactly as LiveBridge.JournalLoop does.
        var primary = engine.HandleJournalEvent(ev.EventName, observedAt: sourceTs);
        Assert.NotNull(primary);

        var send = signals.FirstOrDefault(s => s.Operation == "send");
        Assert.NotNull(send);
        // Honest NFR-1 latency: sub-second here (a few seconds). The timezone bug
        // made every journal event report ~4h regardless of real pipeline latency.
        Assert.True(send.LatencyMs < 5000.0,
            $"live journal latency {send.LatencyMs}ms should be small (< a few seconds),"
            + " not ~14.4M ms (4h TZ offset)");
    }
}
