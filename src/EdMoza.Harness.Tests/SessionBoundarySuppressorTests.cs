// t_db04bb99 — HARDENING: the exit-to-menu / game-close journal burst.
//
// OPERATOR (Scott, 2026-09-29): closing ED down or exiting to the main menu
// writes a FLURRY of journal entries at once. Those are session-teardown
// artifacts, NOT live state transitions — the reader must not act on them
// (no spurious FFB, no errant mode flips, no bogus samples). The canonical
// session-end marker is the "Shutdown" event; everything after it in the same
// teardown is absorbed, and processing resumes only at the next session
// boundary (the "Fileheader" that opens a new journal file, or a "LoadGame").
//
// These tests pin the pure guard (SessionBoundarySuppressor) plus the LiveBridge
// wiring that short-circuits the burst before it can log a cause, mutate the
// mode/planet trackers, or fire FFB.

using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Harness.Telemetry;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

/// <summary>Pure state-machine tests for the burst-absorption guard.</summary>
public class SessionBoundarySuppressorTests
{
    [Fact]
    public void Normal_Events_Pass_Before_Any_Shutdown()
    {
        var g = new SessionBoundarySuppressor();
        Assert.False(g.Absorb("SupercruiseExit"));
        Assert.False(g.Absorb("Docked"));
        Assert.False(g.Absorb("LaunchSRV"));
        Assert.False(g.IsSuppressing);
    }

    [Fact]
    public void Shutdown_Is_Absorbed_And_Arms_Suppression()
    {
        var g = new SessionBoundarySuppressor();
        Assert.True(g.Absorb("Shutdown"), "the Shutdown itself is a teardown artifact");
        Assert.True(g.IsSuppressing);
    }

    [Fact]
    public void Trailing_Burst_Events_Are_Suppressed()
    {
        var g = new SessionBoundarySuppressor();
        g.Absorb("Shutdown");
        // A live-looking transition in the teardown burst must be absorbed —
        // it would otherwise flip mode (Docked) and fire FFB (Touchdown/...).
        Assert.True(g.Absorb("Docked"));
        Assert.True(g.Absorb("Touchdown"));
        Assert.True(g.Absorb("Liftoff"));
        Assert.True(g.Absorb("Undocked"));
        Assert.True(g.IsSuppressing);
    }

    [Fact]
    public void Fileheader_Ends_Suppression_And_Delivers_The_Marker()
    {
        var g = new SessionBoundarySuppressor();
        g.Absorb("Shutdown");
        Assert.True(g.Absorb("Touchdown"));
        // A new journal file opens the next session.
        Assert.False(g.Absorb("Fileheader"), "Fileheader starts the new session; it is live");
        Assert.False(g.IsSuppressing);
    }

    [Fact]
    public void LoadGame_Ends_Suppression_And_Delivers_The_Marker()
    {
        var g = new SessionBoundarySuppressor();
        g.Absorb("Shutdown");
        Assert.True(g.Absorb("Undocked"));
        // The operator loads a save from the menu -> new live session.
        Assert.False(g.Absorb("LoadGame"), "LoadGame starts the new session; it is live");
        Assert.False(g.IsSuppressing);
    }

    [Fact]
    public void After_Resume_Live_Events_Pass_Again()
    {
        var g = new SessionBoundarySuppressor();
        g.Absorb("Shutdown");
        Assert.True(g.Absorb("Touchdown"));
        g.Absorb("LoadGame");
        Assert.False(g.Absorb("SupercruiseExit"), "post-resume events are live again");
        Assert.False(g.Absorb("Docked"));
    }

    [Fact]
    public void Null_And_Empty_Keep_Current_State()
    {
        var g = new SessionBoundarySuppressor();
        Assert.False(g.Absorb(null), "no signal before shutdown: pass through");
        Assert.False(g.Absorb(""));

        g.Absorb("Shutdown");
        Assert.True(g.Absorb(null), "inside the burst: stay suppressed on null");
        Assert.True(g.Absorb(""));
        Assert.True(g.IsSuppressing);
    }

    [Fact]
    public void Suppression_Re_Arms_On_The_Next_Shutdown()
    {
        var g = new SessionBoundarySuppressor();
        g.Absorb("Shutdown");
        g.Absorb("Fileheader");   // next session
        Assert.False(g.Absorb("Docked"));   // live again

        g.Absorb("Shutdown");     // ...which closes again
        Assert.True(g.IsSuppressing);
        Assert.True(g.Absorb("Touchdown"));  // next teardown suppressed too
    }
}

/// <summary>
/// The production wiring: LiveBridge.JournalLoop must short-circuit the
/// teardown burst before it can log a cause, mutate VehicleModeTracker /
/// AtmosphereStateTracker, or reach EffectEngine (FFB).
/// </summary>
public class LiveBridgeExitBurstTests
{
    [Fact]
    public void Journal_Burst_After_Shutdown_Produces_No_FFB_And_No_Mode_Flip()
    {
        var dir = TempDir();
        try
        {
            WriteJournal(dir, "Fileheader");   // pre-bridge header (not drained on fresh start)

            var tracker = new VehicleModeTracker();
            var engine = new EffectEngine(() => 100.0, () => tracker.Current);
            // Signals are appended by the bridge's background thread while the test
            // thread enumerates them (WaitFor / Assert.Contains), so a plain
            // List<Signal> races ("Collection was modified") on Windows runners.
            var signals = new System.Collections.Concurrent.ConcurrentQueue<Signal>();
            engine.Subscribe(s => signals.Enqueue(s));
            var bridge = new LiveBridge(engine, new EventLog(), fallbackPollSec: 0.05,
                vehicle: tracker);
            try
            {
                bridge.Start(dir);
                // edmoza-gui-v3: fresh-at-tail reads no pre-bridge history, so the
                // burst (and its pre-burst LaunchSRV) must arrive LIVE, as ED writes it.
                AppendJournal(dir, "LoadGame", "LaunchSRV");
                WaitFor(() => tracker.Current == VehicleMode.Srv);
                // Operator exits to the menu: Shutdown + teardown flurry that LOOKS like
                // live transitions (Docked would flip mode; Touchdown/Liftoff/Undocked
                // would fire FFB one-shots). All of it must be absorbed.
                AppendJournal(dir, "Shutdown", "Docked", "Touchdown", "Liftoff", "Undocked");
                Thread.Sleep(300);

                // No errant mode flip from the trailing Docked in the burst.
                Assert.Equal(VehicleMode.Srv, tracker.Current);
                // Only the pre-burst LaunchSRV reached the engine/counters
                // (Fileheader is pre-bridge and never read; LoadGame, LaunchSRV = 2 causes;
                // Shutdown/Docked/Touchdown/Liftoff/Undocked must NOT be counted).
                Assert.Equal(2, engine.TotalCauses);
                // No FFB from the absorbed burst events.
                Assert.DoesNotContain(signals, s => s.SourceName == "Docked");
                Assert.DoesNotContain(signals, s => s.SourceName == "Touchdown");
                Assert.DoesNotContain(signals, s => s.SourceName == "Liftoff");
                Assert.DoesNotContain(signals, s => s.SourceName == "Undocked");
                // ...but LaunchSRV did fire (the burst must not kill real causes).
                Assert.Contains(signals, s => s.SourceName == "LaunchSRV");
            }
            finally { bridge.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void New_Session_After_Burst_Resumes_Live_Events_And_Resyncs_Mode()
    {
        var dir = TempDir();
        try
        {
            WriteJournal(dir, "Fileheader");   // pre-bridge header (not drained)

            var tracker = new VehicleModeTracker();
            var engine = new EffectEngine(() => 100.0, () => tracker.Current);
            // Signals are appended by the bridge's background thread while the test
            // thread enumerates them (WaitFor / Assert.Contains), so a plain
            // List<Signal> races ("Collection was modified") on Windows runners.
            var signals = new System.Collections.Concurrent.ConcurrentQueue<Signal>();
            engine.Subscribe(s => signals.Enqueue(s));
            var bridge = new LiveBridge(engine, new EventLog(), fallbackPollSec: 0.05,
                vehicle: tracker);
            try
            {
                bridge.Start(dir);
                // All events arrive LIVE. Exit-to-menu burst, then the operator loads a
                // save: LoadGame starts a new session so subsequent real transitions must
                // process again (no stuck suppression), and the tracker re-syncs to Ship.
                AppendJournal(dir, "LoadGame", "LaunchSRV");
                AppendJournal(dir, "Shutdown", "Touchdown", "Undocked");
                AppendJournal(dir, "LoadGame", "Docked");
                // The post-resume Docked (a real subsequent dock) must fire.
                WaitFor(() => signals.Any(s => s.SourceName == "Docked"));

                // The resumed LoadGame re-synced the tracker to Ship.
                Assert.Equal(VehicleMode.Ship, tracker.Current);
                // The absorbed burst stayed off the engine: only the live events reached
                // it — LoadGame, LaunchSRV, LoadGame (resume), Docked = 4 causes;
                // Shutdown/Touchdown/Undocked were absorbed, and the pre-bridge
                // Fileheader is never read.
                Assert.Equal(4, engine.TotalCauses);
            }
            finally { bridge.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SystemsShutdown_Recipe_Survives_The_Exit_Burst_Guard()
    {
        // t_25373a37 / judge r1: the SystemShutdown recipe must be wired to a
        // cause that actually reaches EffectEngine in the live path. The plain
        // "Shutdown" teardown marker arms suppression and is absorbed (proven
        // above); a recipe bound to it would be dead. The in-game "SystemsShutdown"
        // event (real power-down, e.g. Thargoid shutdown field) is a distinct
        // token the suppressor does NOT absorb, so it MUST fire — then the real
        // teardown marker + its burst must STILL be absorbed. This is the
        // end-to-end wiring proof: the same bridge that absorbs the exit burst
        // also delivers the SystemsShutdown recipe.
        var dir = TempDir();
        try
        {
            WriteJournal(dir, "Fileheader");   // pre-bridge header (not drained on fresh start)

            var tracker = new VehicleModeTracker();
            var engine = new EffectEngine(() => 100.0, () => tracker.Current);
            // Signals are appended by the bridge's background thread while the test
            // thread enumerates them (WaitFor / Assert.Contains), so a plain
            // List<Signal> races ("Collection was modified") on Windows runners.
            var signals = new System.Collections.Concurrent.ConcurrentQueue<Signal>();
            engine.Subscribe(s => signals.Enqueue(s));
            var bridge = new LiveBridge(engine, new EventLog(),
                vehicle: tracker, fallbackPollSec: 0.05);
            try
            {
                bridge.Start(dir);
                // edmoza-gui-v3: fresh-at-tail reads no pre-bridge history, so the
                // in-game power-down must arrive LIVE, as ED writes it.
                AppendJournal(dir, "LoadGame", "SystemsShutdown");  // SystemsShutdown — must fire
                WaitFor(() => signals.Any(s => s.SourceName == "SystemsShutdown"));
                // Operator exits to the menu: Shutdown + teardown flurry that looks
                // live — all of it must be absorbed.
                AppendJournal(dir, "Shutdown", "Docked", "Touchdown", "Liftoff", "Undocked");
                Thread.Sleep(150);   // let the teardown burst drain + be absorbed

                // In-game power-down fired: a distinct tactile cue for the pilot.
                Assert.Contains(signals, s => s.SourceName == "SystemsShutdown");
                // The real Exit-to-menu marker and its burst were absorbed — the
                // hardening (t_db04bb99) is intact alongside the new recipe.
                // TotalCauses: Fileheader is pre-bridge and never read; the live
                // LoadGame + SystemsShutdown = 2 causes; the burst is not counted.
                Assert.Equal(2, engine.TotalCauses);
                Assert.DoesNotContain(signals, s => s.SourceName == "Docked");
                Assert.DoesNotContain(signals, s => s.SourceName == "Touchdown");
                Assert.DoesNotContain(signals, s => s.SourceName == "Liftoff");
                Assert.DoesNotContain(signals, s => s.SourceName == "Undocked");
            }
            finally { bridge.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // --- helpers (mirror AtmosphereHapticTests) -------------------------------

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-burst-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteJournal(string dir, string ev)
    {
        var path = Path.Combine(dir, "Journal.2026-09-29T200000.01.log");
        File.WriteAllText(path, $"{{\"event\":\"{ev}\",\"timestamp\":\"2026-09-29T20:00:00Z\"}}\n");
    }

    private static void AppendJournal(string dir, params string[] events)
    {
        var path = Path.Combine(dir, "Journal.2026-09-29T200000.01.log");
        var sb = new System.Text.StringBuilder();
        foreach (var e in events)
            sb.Append($"{{\"event\":\"{e}\",\"timestamp\":\"2026-09-29T20:00:01Z\"}}\n");
        File.AppendAllText(path, sb.ToString());
    }

    private static void WaitFor(Func<bool> condition, double timeoutSec = 5.0)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        while (DateTime.UtcNow <= deadline)
        {
            if (condition()) return;
            Thread.Sleep(20);
        }
        Assert.Fail("condition not met within timeout");
    }
}

/// <summary>
/// t_f255ee6e regression: on a FRESH HarnessHost.StartLive the tailer drains the
/// whole newest journal as history. If that history ends with a stale "Shutdown"
/// (ED was closed, or the newest file carries a prior session's teardown), the
/// teardown-burst suppressor must NOT stay armed for the live tail — otherwise every
/// live journal event that follows (StartJump/SupercruiseEntry) is swallowed until a
/// new Fileheader/LoadGame, while Status-flag events (FsdCooldown, which bypass the
/// suppressor) keep firing. That asymmetry is exactly the live in-game no-FFB defect:
/// FsCooldown fires but the FSD jump produces nothing. The fix clears the suppressor
/// to the not-teardowning baseline once the history drain completes, so only a
/// Shutdown OBSERVED while the bridge is live arms it (genuine exit-to-menu burst,
/// t_db04bb99, still absorbed). These tests drive the REAL HarnessHost.StartLive path
/// (the exact one the one-process GUI uses) against a fixture directory.
/// </summary>
public class LiveBridgeFreshHistoryShutdownTests
{
    private static string MakeDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-fresh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static string J(string ev, string ts)
        => "{\"timestamp\":\"" + ts + "Z\",\"event\":\"" + ev + "\"}\n";

    private static void Write(string path, string text)
    {
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-2));   // older than later appends
    }

    // t_3de7a108: this is the live-append helper used by the fresh-history Shutdown
    // tests. It deliberately performs NO isolated SetLastWriteTimeUtc after writing.
    // Real ED appends set the journal's mtime naturally as part of the byte write;
    // a separate metadata-only mtime touch can land AFTER the tailer has already
    // drained those bytes (size == _offset), and JournalTailer._rewritten() then
    // mistakes that for an in-place journal rewrite and reopens from byte 0 —
    // replaying pre-bridge history (the Fileheader) as a LIVE cause, so
    // Fresh_Start_Still_Absorbs_Genuine_Live_Teardown_Burst saw TotalCauses
    // intermittently jump 0 -> 1. Appending bytes only (natural mtime) keeps
    // size-based growth detection intact with no fabricated rewrite signal.
    private static void Append(string path, string text)
    {
        using var sw = File.AppendText(path);
        sw.Write(text);
        sw.Flush();
    }

    private static void WriteStatus(string dir, long flags)
    {
        var p = Path.Combine(dir, "Status.json");
        File.WriteAllText(p, "{\"event\":\"Status\",\"Flags\":" + flags + "}");
        // unique mtime each write so StatusMonitor sees a change
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow);
    }

    private static EngineRuntimeConfig Cfg(string dir) => new(
        dir, 1.0,
        new[]
        {
            HarnessEffectBuilder.Build("StartJump", true, "ramp", 0.45, 800, "x")!,
            HarnessEffectBuilder.Build("SupercruiseEntry", true, "constant", 0.40, 250, "x")!,
        });

    private static void WaitFor(Func<bool> condition, double timeoutSec = 8.0)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        while (DateTime.UtcNow <= deadline)
        {
            if (condition()) return;
            Thread.Sleep(20);
        }
        Assert.Fail("condition not met within timeout");
    }

    [Fact]
    public void Fresh_Start_Reads_No_PreBridge_History_And_Live_Events_Fire()
    {
        // edmoza-gui-v3 CRITICAL fresh-start fix: on a fresh LiveBridge/HarnessHost
        // start (no resume watermark) the tailer opens at the LIVE END of the newest
        // journal. Pre-bridge history (including a stale Shutdown) is NEVER replayed
        // into the engine — the spurious stick-jump + X-axis sine on first start.
        // Only events appended AFTER the bridge starts fire.
        var dir = MakeDir();
        try
        {
            var now = DateTime.UtcNow.AddHours(-1);
            string T(double mins) => now.AddMinutes(mins).ToString("yyyy-MM-ddTHH:mm:ss");
            var journal = Path.Combine(dir, "Journal.2026-10-14T090000.01.log");
            // Pre-existing history with an FFB-bearing SupercruiseEntry and a stale
            // Shutdown — exactly what used to be replayed on a fresh start.
            Write(journal,
                J("Fileheader", T(0)) +
                J("SupercruiseEntry", T(5)) +
                J("Shutdown", T(9)));
            WriteStatus(dir, 0);   // all-clear Status baseline

            var host = new HarnessHost();
            try
            {
                Assert.Null(host.StartLive(Cfg(dir)));
                // A few tailer steps (journalPoll=0.25s): confirm NONE of the
                // pre-bridge history is replayed. Poll across a few cycles (not a
                // fixed sleep) so a loaded CI runner can't starve the background
                // thread and make the 0-cause assertion vacuous; the steady state is
                // TotalCauses==0 (fresh start reads nothing), which must hold.
                var settledBy = DateTime.UtcNow.AddSeconds(3.0);
                while (DateTime.UtcNow < settledBy)
                {
                    Assert.Equal(0, host.Engine.TotalCauses);
                    Thread.Sleep(20);
                }
                Assert.DoesNotContain(host.Log.Filter(), r => r.Kind == "cause"
                    && r.Source == "SupercruiseEntry");
                Assert.DoesNotContain(host.Log.Filter(), r => r.Kind == "signal"
                    && r.Source == "__fsd_charge");

                // ED appends a LIVE StartJump AND Status.json flips FsCooldown ON.
                Append(journal, J("StartJump", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss")));
                WriteStatus(dir, 1L << 18);   // FsCooldown ON

                // Live events are NOT swallowed by any stale-history suppressor (there
                // is none — no history drained) and fire normally. Generous bounded
                // wait (not a fixed cap): on a saturated windows CI runner the
                // journal + status background threads can be starved past any cap;
                // these MUST STILL genuinely fire (never a disabling skip).
                // Wait for the FULL set the assertions below verify — each triggered
                // source pair (cause then signal) is written sequentially by the
                // bridge reactor, so gating only on the cause could return in the
                // gap before its signal lands. Waiting on cause AND signal together
                // closes that sampling race (same class as the LiveBridge List<>
                // race, but here on the EventLog snapshot read order).
                var fired = host.Log.Filter().ToList();
                bool LiveOk()
                {
                    fired = host.Log.Filter().ToList();
                    return fired.Any(r => r.Kind == "cause" && r.Source == "StartJump")
                        && fired.Any(r => r.Kind == "cause" && r.Source.StartsWith("FsdCooldown"))
                        && fired.Any(r => r.Kind == "signal" && r.Source == "__fsd_charge")
                        && fired.Any(r => r.Kind == "signal" && r.Source == "FsdCooldown");
                }
                WaitFor(LiveOk, 30);

                Assert.True(fired.Any(r => r.Kind == "cause" && r.Source == "StartJump"),
                    "live StartJump must fire (fresh start reads no pre-bridge history)");
                Assert.True(fired.Any(r => r.Kind == "signal" && r.Source == "__fsd_charge"),
                    "live StartJump must emit a signal (t_90bac8f4: the charge-voice effect __fsd_charge engages)");
                Assert.True(fired.Any(r => r.Kind == "cause" && r.Source.StartsWith("FsdCooldown")),
                    "FsdCooldown flag must fire as a live cause");
                Assert.True(fired.Any(r => r.Kind == "signal" && r.Source == "FsdCooldown"),
                    "FsdCooldown flag must still emit a signal");
            }
            finally { host.Stop(); }
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void Fresh_Start_Still_Absorbs_Genuine_Live_Teardown_Burst()
    {
        // t_db04bb99 intent preserved: after the bridge is live, a Shutdown it
        // OBSERVES must still suppress the trailing teardown burst. The fresh-start
        // fix only changes WHERE the tailer begins (live tail, so pre-bridge history
        // is never read); live teardown absorption is unchanged.
        var dir = MakeDir();
        try
        {
            var now = DateTime.UtcNow.AddHours(-1);
            string T(double mins) => now.AddMinutes(mins).ToString("yyyy-MM-ddTHH:mm:ss");
            var journal = Path.Combine(dir, "Journal.2026-10-14T100000.01.log");
            Write(journal, J("Fileheader", T(0)));   // pre-bridge, not drained on fresh start

            var host = new HarnessHost();
            try
            {
                Assert.Null(host.StartLive(Cfg(dir)));
                // Fresh start at the live tail: poll across a few tailer cycles
                // asserting the 0-cause steady state (never a fixed sleep) so a
                // loaded CI runner can't starve the background thread and make the
                // baseline vacuous — steady state TotalCauses==0 must hold.
                var settledBy = DateTime.UtcNow.AddSeconds(3.0);
                while (DateTime.UtcNow < settledBy)
                {
                    Assert.Equal(0, host.Engine.TotalCauses);
                    Thread.Sleep(20);
                }
                int baseCauses = host.Engine.TotalCauses;
                Assert.Equal(0, baseCauses);

                // ED closes WHILE the bridge is live: Shutdown + a burst that looks
                // live. Both land in the file in order, so whichever drain step reads
                // them the suppressor arms on the Shutdown first and absorbs the
                // trailing SupercruiseEntry/StartJump — no sleep needed between them.
                Append(journal,
                    J("Shutdown", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss")));
                Append(journal,
                    J("SupercruiseEntry", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss"))
                    + J("StartJump", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss")));

                // The live teardown burst was absorbed: poll across several tailer
                // cycles (not one fixed sleep) — the absorption steady state must
                // hold: nothing new ever fires, no StartJump signal ever appears.
                var absorbedBy = DateTime.UtcNow.AddSeconds(3.0);
                while (DateTime.UtcNow < absorbedBy)
                {
                    Assert.Equal(baseCauses, host.Engine.TotalCauses);
                    Assert.DoesNotContain(host.Log.Filter(), r => r.Kind == "signal" && r.Source == "StartJump");
                    Thread.Sleep(20);
                }
            }
            finally { host.Stop(); }
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }
}