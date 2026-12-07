// M3-UI-WIRING: the HarnessHost seam — Start/Stop, live config consumption,
// telemetry dir binding, and the diagnostics snapshot. These prove the piece
// the AvaloniaUI delegates to, without hardware or a screen.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Memory.Offsets;

namespace EdMoza.Harness.Tests;

public class HarnessEffectBuilderTests
{
    [Fact]
    public void Disabled_Or_Blank_Id_Produces_No_Override()
    {
        Assert.Null(HarnessEffectBuilder.Build("", enabled: true, "sine", 0.5, 300, "x"));
        Assert.Null(HarnessEffectBuilder.Build("HullDamage", enabled: false, "sine", 0.5, 300, "x"));
    }

    [Fact]
    public void Type_And_Axis_Are_Normalized()
    {
        var spec = HarnessEffectBuilder.Build("Jam", true, "sawtoothUp", 0.7, 200, "y");
        Assert.NotNull(spec);
        Assert.Equal("sawtooth_up", spec!.EffectType);
        Assert.Equal("y", spec.Axis);
        Assert.Equal(6, spec.TypeCode);
    }

    [Fact]
    public void Zero_Duration_Is_Continuous()
    {
        var spec = HarnessEffectBuilder.Build("Scooping", true, "sine", 0.15, 0, "both");
        Assert.True(spec!.Continuous);
        Assert.Equal(0, spec.DurationMs);
    }

    [Fact]
    public void Magnitude_Is_Clamped_To_Unit_Interval()
    {
        Assert.Equal(1.0, HarnessEffectBuilder.Build("Hot", true, "constant", 5.0, 10, "x")!.Magnitude);
        Assert.Equal(0.0, HarnessEffectBuilder.Build("Cold", true, "constant", -1.0, 10, "x")!.Magnitude);
    }
}

public class HarnessHostTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "fixtures", "scenarios")))
                return dir.FullName;
        }
        return Directory.GetCurrentDirectory();
    }

    private static string ScenarioPath(string name) =>
        Path.Combine(RepoRoot(), "fixtures", "scenarios", $"{name}.json");

    private static EngineRuntimeConfig MakeConfig(EffectSpec? effect = null)
    {
        var effects = effect is not null
            ? new[] { effect }
            : new[] { HarnessEffectBuilder.Build("FSDJump", true, "sine", 0.55, 400, "x")! };
        return new EngineRuntimeConfig(null, 1.0, effects);
    }

    [Fact]
    public void StartLive_With_No_TelemetryDir_Returns_Error_And_Does_Not_Run()
    {
        var host = new HarnessHost();
        var err = host.StartLive(new EngineRuntimeConfig(null, 1.0, new EffectSpec[0]));
        Assert.False(string.IsNullOrWhiteSpace(err));
        Assert.False(host.Running);
        Assert.Equal("idle", host.Mode);
    }

    [Fact]
    public void FeedFlag_And_Snapshot_Drain_Real_Counts_And_Latency()
    {
        var host = new HarnessHost();
        host.ApplyConfig(MakeConfig());
        host.FeedFlag("MassLocked", on: true, observedAt: 0.0);
        host.FeedFlag("MassLocked", on: false, observedAt: 0.5);

        var snap = host.Snapshot();
        Assert.Equal(2, snap.TotalCauses);
        Assert.True(snap.TotalSignals >= 4);   // continuous start (3) + release (1)
        Assert.Equal(0, snap.DroppedNoEffect);
        Assert.True(snap.Latency.Count > 0);
        Assert.Equal("idle", snap.Mode);        // not bound to telemetry
    }

    [Fact]
    public void DroppedNoEffect_Reflected_In_Snapshot()
    {
        var host = new HarnessHost();
        host.FeedFlag("MassLocked", on: false);   // OFF with nothing held → dropped
        var snap = host.Snapshot();
        Assert.Equal(1, snap.TotalCauses);
        Assert.Equal(1, snap.DroppedNoEffect);
    }

    [Fact]
    public void ApplyConfig_Replaces_Engine_Overrides()
    {
        // v3.6: uses HullDamage (a synchronous one-shot) as the override vehicle rather
        // than FSDJump, whose default kick is now 3s-deferred — keeps this test focused
        // on override replacement, not binding timing.
        var host = new HarnessHost();
        host.ApplyConfig(new EngineRuntimeConfig(null, 1.0,
            new[] { HarnessEffectBuilder.Build("HullDamage", true, "square", 0.9, 200, "y")! }));

        var sig = host.FeedJournal("HullDamage", observedAt: 0.0);
        Assert.NotNull(sig);
        Assert.Equal("square", sig!.EffectType);
        Assert.Equal(0.9, sig.Magnitude);
    }

    [Fact]
    public void MasterGain_Scales_Emitted_Magnitude()
    {
        var host = new HarnessHost();
        host.ApplyConfig(new EngineRuntimeConfig(null, 0.5,
            new[] { HarnessEffectBuilder.Build("HullDamage", true, "sine", 0.6, 400, "x")! }));

        var sig = host.FeedJournal("HullDamage", observedAt: 0.0);
        Assert.Equal(0.3, sig!.Magnitude, precision: 3);
    }

    [Fact]
    public void RunReplay_Drives_Engine_And_Emits_To_Log()
    {
        var host = new HarnessHost();
        host.RunReplay(ScenarioPath("breakdown"));
        var snap = host.Snapshot();
        Assert.Equal("replay", snap.Mode);
        Assert.True(snap.TotalCauses >= 5);
        Assert.Contains(snap.Log, r => r.Kind == "signal");
        Assert.True(snap.Latency.Count > 0);
    }

    [Fact]
    public void Stop_Then_Start_Replay_Emits_Matching_Signals()
    {
        // Stop→Start idempotency regression (t_ddb7cfe8): running the SAME
        // scenario, then Stop, then running it again must emit the SAME signals —
        // same effect block indices, operations, sources, magnitudes, types.
        // Before the fix the EffectEngine kept allocating from a non-reset block
        // counter and never reset the event log, so cross-run state leaked: the
        // second run's signals diverged (block indices climbed) and a live restart
        // replayed history / stopped matching fresh causes.
        var host = new HarnessHost();
        host.RunReplay(ScenarioPath("combat"));
        var run1 = host.Log.Filter("signal").Select(r => r.Signal).ToList();

        host.Stop();                             // clean run boundary
        host.RunReplay(ScenarioPath("combat"));  // restart, same scenario
        var run2 = host.Log.Filter("signal").Select(r => r.Signal).ToList();

        // Compare the deterministic signal identity (the "what fires" tuple). The
        // EmittedAtSec / LatencyMs wall-clock timestamps legitimately differ by the
        // microseconds elapsed between the two runs, so they are not part of
        // matching — the bug was block allocation + log leakage, not the clock.
        Assert.True(run1.Count > 0, "scenario must produce signals");
        Assert.Equal(run1.Count, run2.Count);
        Assert.Equal(SignalFingerprint(run1), SignalFingerprint(run2));
    }

    /// <summary>The deterministic identity of a signal — everything except the
    /// wall-clock timestamps, which drift between runs by design.</summary>
    private static List<string> SignalFingerprint(List<Signal?> signals)
    {
        return signals.Select(s => s is null ? "<null>"
                : $"{s.Operation}|{s.EffectName}|{s.EffectType}|{s.Magnitude}|{s.DurationMs}|"
                + $"{s.Axis}|{s.EffectBlock}|{s.CommandId}|{s.SourceKind}|{s.SourceName}").ToList();
    }

    [Fact]
    public void Stop_Is_Idempotent_And_Resets_Mode()
    {
        var host = new HarnessHost();
        host.RunReplay(ScenarioPath("combat"));
        Assert.Equal("replay", host.Mode);
        host.Stop();
        host.Stop();   // idempotent
        Assert.Equal("idle", host.Mode);
        Assert.False(host.Running);
        host.Dispose();
    }

    [Fact]
    public void Stop_Then_Start_Live_Keeps_Journal_Matching_And_Does_Not_Replay_History()
    {
        // End-to-end LIVE Stop→Start regression (t_ddb7cfe8). The replay-variant
        // test drives causes straight into the engine via ReplayDriver, so it does
        // NOT exercise the journal tailer / LiveBridge / resume watermark. This one
        // drives the exact production path the bug lives in: StartLive tails a real
        // Journal file, Stop(), a NEW cause line is appended, StartLive() again.
        // It asserts (a) the fresh cause STILL fires its signal (matching is not
        // lost after restart — the reported "counter climbs, actions don't fire")
        // and (b) the history line already consumed is NOT re-drained/re-fired.
        var dir = MakeTempDir();
        try
        {
            var journal = Path.Combine(dir, "Journal.2026-09-22T120000.01.log");
            WriteJournal(journal, "FSDJump");     // pre-existing history (never replayed)

            var host = new HarnessHost();
            var cfg = new EngineRuntimeConfig(dir, 1.0,
                new[] { HarnessEffectBuilder.Build("HullDamage", true, "sine", 0.55, 400, "x")! });

            try
            {
                // Run 1 (edmoza-gui-v3): a FRESH start lands at the LIVE TAIL — the
                // pre-existing history line is NOT drained or fired (no spurious FFB).
                Assert.Null(host.StartLive(cfg));
                WaitFor(() => host.Engine.TotalCauses >= 0);
                Assert.Equal(0, host.Engine.TotalCauses);
                Assert.Equal(0, host.Engine.TotalSignals);

                host.Stop();   // clean run boundary: quiesce tailer, capture watermark, reset
                Assert.Equal(0, host.Engine.TotalSignals);
                Assert.Equal(0, host.Engine.TotalCauses);

                // Between runs, ED writes a NEW cause line to the SAME journal.
                using var sw = File.AppendText(journal);
                sw.Write("{\"event\":\"HullDamage\"}\n");
                sw.Flush();

                // Run 2: must fire the FRESH cause (a line appended after the resume
                // watermark) and NOT replay the pre-existing history.
                Assert.Null(host.StartLive(cfg));
                WaitFor(() => host.Engine.TotalCauses > 0);
                Assert.Equal(1, host.Engine.TotalCauses);          // history NOT replayed
                Assert.True(host.Engine.TotalSignals > 0, "the fresh cause must fire a signal");
            }
            finally
            {
                host.Stop();
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Repeated_Rapid_Stop_Start_Keeps_Fresh_Journal_Matching_And_Never_Replays()
    {
        // t_a6b0b73a (reopened t_ddb7cfe8): the single-cycle resume test passed,
        // but live evidence showed that after the FIRST successful stop→start a
        // subsequent stop→start REPLAYED the whole journal history as fresh causes
        // (and, in the deployed cycle, appeared to stall). This encodes the
        // reported multi-restart failure mode: after every restart a fresh journal
        // line must be read exactly once (never a re-drain of history) and its
        // signal must still fire — for MANY rapid restarts, not just the first.
        var dir = MakeTempDir();
        try
        {
            var journal = Path.Combine(dir, "Journal.2026-09-24T194733.01.log");
            // History exists before the first start — with the fresh-at-live-tail fix it
            // must NOT be drained/replayed on any fresh start (no spurious FFB).
            AppendJournal(journal, "Fileheader");
            AppendJournal(journal, "Commander");
            AppendJournal(journal, "FSDJump");

            var host = new HarnessHost();
            var cfg = new EngineRuntimeConfig(dir, 1.0,
                new[] { HarnessEffectBuilder.Build("HullDamage", true, "sine", 0.55, 400, "x")! });

            try
            {
                // Cycle 1 (edmoza-gui-v3): a FRESH start lands at the LIVE TAIL — the
                // pre-existing history is NOT drained or fired.
                Assert.Null(host.StartLive(cfg));
                Thread.Sleep(400);
                int run1Causes = host.Engine.TotalCauses;
                Assert.Equal(0, run1Causes);

                // Cycles 2..6: each restart appends ONE fresh FSDJump (resumed from
                // watermark) and must fire EXACTLY that event (no history replay).
                int? signalBaseline = null;
                for (int cycle = 2; cycle <= 6; cycle++)
                {
                    host.Stop();                     // reset engine/log, capture watermark
                    Assert.Equal(0, host.Engine.TotalCauses);
                    Assert.Equal(0, host.Engine.TotalSignals);

                    AppendJournal(journal, "HullDamage");   // ED appends a fresh event

                    Assert.Null(host.StartLive(cfg));   // resume from watermark
                    WaitFor(() => host.Engine.TotalCauses >= 1);
                    Assert.Equal(1, host.Engine.TotalCauses);        // history NOT replayed
                    if (signalBaseline is null) signalBaseline = host.Engine.TotalSignals;
                    Assert.Equal(signalBaseline.Value, host.Engine.TotalSignals);  // matching preserved
                }
            }
            finally
            {
                host.Stop();
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>A disposable temp telemetry dir for live-path tests.</summary>
    private static string MakeTempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void WriteJournal(string path, string eventName) =>
        File.WriteAllText(path, "{\"event\":\"" + eventName + "\"}\n");

    private static void AppendJournal(string path, string eventName)
    {
        using var sw = File.AppendText(path);
        sw.Write("{\"event\":\"" + eventName + "\"}\n");
        sw.Flush();
    }

    /// <summary>Polls a condition until true or the timeout elapses (the live
    /// tailer polls the journal on a background loop, so assertions must wait).</summary>
    private static void WaitFor(Func<bool> condition, double timeoutSec = 5.0)
    {
        double deadline = DateTime.UtcNow.Ticks / 10_000_000.0 + timeoutSec;
        while (!condition())
        {
            if (DateTime.UtcNow.Ticks / 10_000_000.0 > deadline)
                throw new TimeoutException("timed out waiting for live journal to be consumed");
            Thread.Sleep(20);
        }
    }
}

// t_e1df8409: the LOCKED-STRUCT live readout is surfaced through the snapshot so the
// Diagnostics pane can render it. The host only carries what SurfaceLockedCandidates
// set; a specific mem address must be set for HasLockedCandidates to read true.
public class HarnessLockedCandidateTests
{
    [Fact]
    public void Snapshot_Routes_LockedStructReadout_WhenMemAddressIsSet()
    {
        var host = new HarnessHost();
        Assert.False(host.MemoryStatus.HasLockedCandidates, "no address set yet => pane hidden");

        host.SurfaceLockedCandidates(0x588EEE4B00L,
            "live tracked=2 game-state: \"mode=ship\"  \"base | speed | pitch | roll | yaw | state\"\n"
            + "live 588EEE4B00 speed=739.2 pitch=0.857 roll=0.907 yaw=0.000 [changed]\n"
            + "live 588EEE5588 speed=1.000 pitch=0.800 roll=0.900 yaw=0.000 [frozen]",
            "mode=ship");

        var mem = host.Snapshot().Memory;
        Assert.NotNull(mem);
        Assert.True(mem!.HasLockedCandidates);
        Assert.Equal(0x588EEE4B00L, mem!.LockedBase);
        Assert.Contains("speed=", mem!.CandidateReadout ?? "");
        Assert.Equal("mode=ship", mem!.GameState);
    }

    [Fact]
    public void Stop_Clears_LockedStructReadout()
    {
        var host = new HarnessHost();
        host.SurfaceLockedCandidates(0x1234L, "live tracked=1 base | speed | ...");
        Assert.True(host.MemoryStatus.HasLockedCandidates);

        host.Stop();
        Assert.False(host.MemoryStatus.HasLockedCandidates);
    }

    // ------------------------------------------------------------------ t_e1df8409 END-TO-END

    /// <summary>A fake live-process view provider: Attach/ResolvePid succeed while a view is
    /// set (exactly what the production ProcessMemoryViewProvider does once the process is up).</summary>
    private sealed class FakeLiveProvider : MemoryViewProvider
    {
        public MemoryView? View;
        public long Pid = 4242;
        public MemoryView? Attach(string processName) => View;
        public long? ResolvePid(string processName) => View is not null ? Pid : null;
    }

    /// <summary>Write a full 7-float constellation (Speed + 6 channels) at a byte offset so
    /// the tracker's structural read sees a plausible, above-floor real struct.</summary>
    private static void WriteStruct(byte[] bytes, long off, float speed,
        float surge, float sway, float heave, float pitch, float yaw, float roll)
    {
        var deltas = new long[] { 0x270, 0x268, 0x26C, 0x288, 0x290, 0x28C };
        var vals = new float[] { surge, sway, heave, pitch, roll, yaw };
        WriteFloat(bytes, off, speed);
        for (int i = 0; i < deltas.Length; i++)
            WriteFloat(bytes, off + deltas[i], vals[i]);
    }

    private static void WriteFloat(byte[] bytes, long off, float value)
    {
        var bits = BitConverter.GetBytes(value);
        for (int i = 0; i < bits.Length; i++)
            bytes[off + i] = bits[i];
    }

    /// <summary>
    /// End-to-end (t_e1df8409): the LOCKED-STRUCT readout is produced by the REAL live memory
    /// pipeline — HarnessHost.StartLive with a fake view provider -> background MemoryBridge
    /// ticker -> OnTick advances a MotionCandidateTracker at the SAMPLE cadence -> it narrows to
    /// the injected survivor set and calls SurfaceLockedCandidates, so Snapshot().Memory carries
    /// HasLockedCandidates=true. This is the REAL snapshot path — SurfaceLockedCandidates is NEVER
    /// called directly here. It also proves the game-state is the REAL journal-derived mode
    /// (VehicleModeTracker: LaunchSRV => mode=srv), NOT connection telemetry (Review CRITICAL 2).
    /// </summary>
    [Fact]
    public void StartLive_Surfaces_LockedStruct_Through_Real_Pipeline_Without_CallingSeam()
    {
        const long memBase = 0x1_0000_0000L;
        const long regionLen = 1L * 1024 * 1024;
        var bytes = new byte[regionLen];
        const long realOfs = 0x2000 + 0x40;
        const long decoyOfs = 0x2000 + 0x100;
        WriteStruct(bytes, realOfs, 739.2f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        WriteStruct(bytes, decoyOfs, 1.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
        long realBase = memBase + realOfs, decoyBase = memBase + decoyOfs;

        var provider = new FakeLiveProvider { View = new ByteArrayMemoryView(bytes, memBase) };
        var host = new HarnessHost(viewProvider: provider);

        var dir = Path.Combine(Path.GetTempPath(), "edmoza-e2e-locked-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Bundled game version (not major drift) + a channel that resolves overlap => reaches
            // the live retry path with a fake view, then the background ticker drives the tracker.
            string version = OffsetDataCatalog.BundledGameVersion();
            // t_e1df8409 (Review CRITICAL 1): the narrowed survivor set flows in through the
            // PRODUCTION config feed (MemoryRuntimeConfig.SurvivorBases — the memscan --bases
            // route), NOT a ctor seam. The tracker tracks just these bases; the pane surfaces
            // from real live data through the real StartLive config path.
            var mem = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", version, 8,
                new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
                new List<long> { realBase, decoyBase });
            var cfg = new EngineRuntimeConfig(dir, 1.0, new EffectSpec[0], mem);

            var err = host.StartLive(cfg);
            Assert.Null(err);

            // CRITICAL 2: the game-state must be the REAL journal-driven mode. Fire LaunchSRV
            // (journal evidence) so VehicleModeTracker flips to SRV — the surfaced readout must
            // reflect mode=srv, never connection telemetry (state=/signals=).
            host.Vehicle.HandleEvent("LaunchSRV");
            Assert.Equal(EdMoza.Memory.Models.VehicleMode.Srv, host.Vehicle.Current);

            // Wait for the REAL pipeline to surface the locked readout (background ticker => tracker
            // => SurfaceLockedCandidates). No direct seam call anywhere in this test.
            MemoryStatus? memStatus = null;
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline)
            {
                memStatus = host.Snapshot().Memory;
                if (memStatus is not null && memStatus.HasLockedCandidates) break;
                Thread.Sleep(50);
            }

            Assert.NotNull(memStatus);
            Assert.True(memStatus!.HasLockedCandidates,
                "the REAL live pipeline must surface the locked readout without calling the seam directly");
            Assert.Contains(realBase.ToString("X"), memStatus.CandidateReadout ?? "");
            Assert.Contains(decoyBase.ToString("X"), memStatus.CandidateReadout ?? "");
            Assert.Equal(realBase, memStatus.LockedBase);
            // CRITICAL 2: journal-driven game-state (mode=srv), and NEVER the mislabeled telemetry.
            Assert.Equal("mode=srv", memStatus.GameState);
            Assert.Contains("game-state: \"mode=srv\"", memStatus.CandidateReadout ?? "");
        }
        finally
        {
            host.Stop();
            try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
        }
    }

    // t_6f00a5e7: the HOST's default engine is gated on the SAME VehicleModeTracker
    // the memory path samples with (CurrentMode). Flip the host's journal-driven
    // tracker to SRV and the engine must suppress ship-class journal events;
    // return to Ship (DockSRV) and they fire again. This proves production wiring
    // (engine.modeProvider == the host tracker), not just an engine-unit seam.
    [Fact]
    public void Host_Default_Engine_Is_Gated_On_Host_Vehicle_Tracker()
    {
        var host = new HarnessHost();
        var signals = new List<Signal>();
        host.Engine.Subscribe(signals.Add);

        // Ship mode by default => ship-class events fire (no regression).
        Assert.Equal(EdMoza.Memory.Models.VehicleMode.Ship, host.Vehicle.Current);
        var shipLiftoff = host.Engine.HandleJournalEvent("Liftoff", observedAt: 100.0);
        Assert.NotNull(shipLiftoff);
        signals.Clear();

        // In SRV => the same event is suppressed.
        host.Vehicle.HandleEvent("LaunchSRV");
        Assert.Equal(EdMoza.Memory.Models.VehicleMode.Srv, host.Vehicle.Current);
        var srvLiftoff = host.Engine.HandleJournalEvent("Liftoff", observedAt: 200.0);
        Assert.Null(srvLiftoff);
        Assert.Empty(signals);

        // Back in the ship (DockSRV) => fires again.
        host.Vehicle.HandleEvent("DockSRV");
        Assert.Equal(EdMoza.Memory.Models.VehicleMode.Ship, host.Vehicle.Current);
        var postDock = host.Engine.HandleJournalEvent("Liftoff", observedAt: 300.0);
        Assert.NotNull(postDock);
    }
}
