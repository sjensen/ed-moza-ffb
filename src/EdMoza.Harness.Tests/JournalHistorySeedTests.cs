// t_de46df71: Stop->Start in an SRV must NOT reset the vehicle to Ship. The fresh
// VehicleModeTracker (and AtmosphereStateTracker) constructed on Start are seeded
// from journal HISTORY (up to the carried resume watermark), so pre-watermark mode
// events (LaunchSRV etc.) that the tailer will never re-see still establish the
// initial mode. These tests prove the seed derivation is journal-driven only —
// never inferred from telemetry values.
//
// Each discriminating test is a Stop->Start CYCLE so it genuinely requires the
// seed: run 1 drains the journal (mode becomes Srv via the live tailer), Stop
// captures the watermark, and run 2's tailer resumes AFTER that watermark — so a
// tracker left at its Ship default would NEVER re-see the LaunchSRV. GREEN requires
// the journal-history seed; RED would leave mode == Ship.

using System;
using System.IO;
using System.Threading;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

/// <summary>
/// Journal-history seed used to initialise the vehicle-mode and planet-state
/// trackers at Start — the fix for Stop->Start resetting an SRV deployment to Ship.
/// </summary>
public class JournalHistorySeedTests
{
    // ------------------------------------------------------------------ helpers

    private static string MakeTempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-seed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static string JournalPath(string dir, string name = "Journal.2026-09-28T160000.01.log")
        => Path.Combine(dir, name);

    private static void WriteJournal(string path, params string[] eventNames)
    {
        using var sw = File.CreateText(path);
        foreach (var n in eventNames)
            sw.WriteLine("{\"event\":\"" + n + "\"}");
        sw.Flush();
    }

    private static void AppendJournal(string path, params string[] eventNames)
    {
        var sw = File.AppendText(path);
        foreach (var n in eventNames)
            sw.Write("{\"event\":\"" + n + "\"}\n");
        sw.Flush();
        sw.Dispose();
    }

    private static EngineRuntimeConfig MakeCfg(string dir, string eventName = "FSDJump")
        => new EngineRuntimeConfig(dir, 1.0,
            new[] { HarnessEffectBuilder.Build(eventName, true, "sine", 0.55, 400, "x")! });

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

    // ------------------------------------------------------------------ AC 1 + AC 4: the real defect shape

    [Fact]
    public void StopThenStart_While_In_SRV_Resumes_SRV_Mode()
    {
        var dir = MakeTempDir();
        try
        {
            var journal = JournalPath(dir);
            // Start with a session header on disk. With the fresh-at-live-tail fix the
            // bridge opens at the CURRENT END, so the mode-establishing events must be
            // APPENDED LIVE (run 1) to be seen — exactly what happens when the GUI is
            // started mid-session. The seed-under-test is run 2's recovery.
            WriteJournal(journal, "Fileheader");

            var host = new HarnessHost();
            try
            {
                // Run 1: establish SRV via LIVE appends after the fresh-at-tail start.
                Assert.Null(host.StartLive(MakeCfg(dir)));
                AppendJournal(journal, "LoadGame", "ApproachBody", "LaunchSRV");
                WaitFor(() => host.Vehicle.Current == VehicleMode.Srv);

                // Stop the engine while deployed in the SRV (the reported defect). Stop
                // resets run state but keeps the _vehicle ref; the NEXT StartLive builds
                // a fresh tracker.
                host.Stop();

                // Between runs the operator drives the SRV — ED writes more lines to the
                // same journal (non-mode-affecting motion / dismissed-ship noise).
                AppendJournal(journal, "Touchdown", "SAASignalsFound", "CarrierJump");

                // Run 2: the seed must recover SRV from pre-watermark history; the tailer
                // resumes after the watermark and would otherwise leave the fresh tracker
                // at Ship (== the observable defect: SHIP chain vs SRV memory => 0).
                Assert.Null(host.StartLive(MakeCfg(dir)));
                WaitFor(() => host.Vehicle.Current == VehicleMode.Srv);
                Assert.Equal(VehicleMode.Srv, host.Vehicle.Current);
            }
            finally { host.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void StopThenStart_On_A_Planet_Reseeds_OnPlanet_Atmosphere()
    {
        var dir = MakeTempDir();
        try
        {
            var journal = JournalPath(dir);
            WriteJournal(journal, "Fileheader");

            var host = new HarnessHost();
            try
            {
                Assert.Null(host.StartLive(MakeCfg(dir)));
                // Append LIVE so the fresh-at-tail run 1 sees them.
                AppendJournal(journal, "LoadGame", "ApproachBody");
                WaitFor(() => host.Atmosphere.Current == AtmosphereState.OnPlanet);

                host.Stop();

                AppendJournal(journal, "SAASignalsFound"); // non-planet-state noise

                // Run 2 must reseed OnPlanet from history, not default to Unknown.
                Assert.Null(host.StartLive(MakeCfg(dir)));
                WaitFor(() => host.Atmosphere.Current == AtmosphereState.OnPlanet);
                Assert.Equal(AtmosphereState.OnPlanet, host.Atmosphere.Current);
            }
            finally { host.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ------------------------------------------------------------------ AC 4: seed resolves the TRAILING mode event

    [Fact]
    public void Seed_Journal_Ending_In_Docked_Stays_Ship_Across_Restart()
    {
        var dir = MakeTempDir();
        try
        {
            var journal = JournalPath(dir);
            // Launched SRV, then Docked (reboarded the ship) last.
            WriteJournal(journal, "Fileheader");

            var host = new HarnessHost();
            try
            {
                Assert.Null(host.StartLive(MakeCfg(dir)));
                // Append LIVE (fresh-at-tail run 1) so the SRV->Docked arc is seen.
                AppendJournal(journal, "LoadGame", "LaunchSRV", "Docked");
                WaitFor(() => host.Vehicle.Current == VehicleMode.Ship);

                host.Stop();   // watermark captured AFTER: ... LaunchSRV, Docked
                Assert.Null(host.StartLive(MakeCfg(dir)));
                // Without the seed, run 2's fresh tracker defaults Ship and stays Ship —
                // which happens to MATCH. So this is a guard: the seed must NOT wrongly
                // resurrect SRV from the earlier LaunchSRV; trailing Docked wins.
                WaitFor(() => host.Vehicle.Current == VehicleMode.Ship);
                Assert.Equal(VehicleMode.Ship, host.Vehicle.Current);
            }
            finally { host.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Seed_Journal_Ending_In_DockSRV_Stays_Ship_Across_Restart()
    {
        var dir = MakeTempDir();
        try
        {
            var journal = JournalPath(dir);
            // LaunchSRV then DockSRV (docked the SRV back aboard) last.
            WriteJournal(journal, "Fileheader");

            var host = new HarnessHost();
            try
            {
                Assert.Null(host.StartLive(MakeCfg(dir)));
                AppendJournal(journal, "LoadGame", "LaunchSRV", "DockSRV");
                WaitFor(() => host.Vehicle.Current == VehicleMode.Ship);

                host.Stop();
                Assert.Null(host.StartLive(MakeCfg(dir)));
                WaitFor(() => host.Vehicle.Current == VehicleMode.Ship);
                Assert.Equal(VehicleMode.Ship, host.Vehicle.Current);
            }
            finally { host.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ------------------------------------------------------------------ AC 2: dismissed-ship noise must not un-SRV the seed

    [Fact]
    public void StopThenStart_Exits_SRV_Despite_Dismissed_Ship_Noise()
    {
        var dir = MakeTempDir();
        try
        {
            var journal = JournalPath(dir);
            // Operator in SRV, ship dismissed -> ship-class events land in the journal
            // while the operator is STILL in the SRV. The seed must ignore them and
            // resolve SRV (LaunchSRV remains the trailing mode event).
            WriteJournal(journal, "Fileheader");

            var host = new HarnessHost();
            try
            {
                Assert.Null(host.StartLive(MakeCfg(dir)));
                // Append LIVE (fresh-at-tail run 1).
                AppendJournal(journal, "LoadGame", "LaunchSRV",
                    "Liftoff", "SAASignalsFound", "Touchdown", "GearUp", "GearDown");
                WaitFor(() => host.Vehicle.Current == VehicleMode.Srv);

                host.Stop();
                AppendJournal(journal, "SAASignalsFound");   // more dismissed-ship noise

                Assert.Null(host.StartLive(MakeCfg(dir)));
                WaitFor(() => host.Vehicle.Current == VehicleMode.Srv);
                Assert.Equal(VehicleMode.Srv, host.Vehicle.Current);
            }
            finally { host.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ------------------------------------------------------------------ AC 5: InSpace reseed on a fresh departure

    [Fact]
    public void StopThenStart_After_Leaving_A_Body_Reseeds_InSpace()
    {
        var dir = MakeTempDir();
        try
        {
            var journal = JournalPath(dir);
            // Approached, then left the body last => InSpace.
            WriteJournal(journal, "Fileheader");

            var host = new HarnessHost();
            try
            {
                Assert.Null(host.StartLive(MakeCfg(dir)));
                // Append LIVE (fresh-at-tail run 1).
                AppendJournal(journal, "LoadGame", "ApproachBody", "LeaveBody");
                WaitFor(() => host.Atmosphere.Current == AtmosphereState.InSpace);

                host.Stop();
                AppendJournal(journal, "SAASignalsFound");

                Assert.Null(host.StartLive(MakeCfg(dir)));
                WaitFor(() => host.Atmosphere.Current == AtmosphereState.InSpace);
                Assert.Equal(AtmosphereState.InSpace, host.Atmosphere.Current);
            }
            finally { host.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ------------------------------------------------------------------ v3.4.1 FRESH-start SRV recovery
    // The reported defect: if the engine STARTS while the player is ALREADY in the
    // SRV, the VehicleModeTracker stays Ship for the whole session (dead v3.4 SRV
    // surge scale + wrong memory-reader chain). Unlike the Stop->Start tests above,
    // these are a SINGLE fresh start with NO resume watermark (brand-new HarnessHost,
    // _journalResume null) and the LaunchSRV living entirely in PRE-bridge journal
    // history. GREEN requires the fresh-start seed from the LIVE-END boundary; RED
    // (the shipped v3.4 behavior) leaves the mode at Ship.

    [Fact]
    public void FreshStart_Already_In_SRV_Recovers_SRV_Mode()
    {
        var dir = MakeTempDir();
        try
        {
            // Newest journal ALREADY ends in LaunchSRV — the operator is in the SRV
            // before the engine ever launches. This whole file is pre-bridge history
            // the fresh tailer deliberately never re-reads.
            WriteJournal(JournalPath(dir),
                "Fileheader", "LoadGame", "ApproachBody", "LaunchSRV");

            var host = new HarnessHost(); // brand-new: no resume watermark -> fresh seed path
            try
            {
                Assert.Null(host.StartLive(MakeCfg(dir)));
                // The fresh-start seed must resolve the trailing LaunchSRV into the
                // tracker immediately (synchronously at Start), before any live ticks.
                Assert.Equal(VehicleMode.Srv, host.Vehicle.Current);
            }
            finally { host.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void FreshStart_Already_In_SRV_Also_Seeds_OnPlanet_Atmosphere()
    {
        var dir = MakeTempDir();
        try
        {
            // In the SRV on a planet => LaunchSRV AND ApproachBody in pre-bridge history.
            WriteJournal(JournalPath(dir),
                "Fileheader", "LoadGame", "ApproachBody", "LaunchSRV");

            var host = new HarnessHost();
            try
            {
                Assert.Null(host.StartLive(MakeCfg(dir)));
                Assert.Equal(AtmosphereState.OnPlanet, host.Atmosphere.Current);
            }
            finally { host.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void FreshStart_Seed_Is_StateOnly_Fires_No_FFB()
    {
        var dir = MakeTempDir();
        try
        {
            // The pre-bridge history contains an effect-firing event (FSDJump, which
            // MakeCfg maps to a sine recipe) BEFORE the trailing LaunchSRV. If the
            // fresh-start seed or the tailer ever replayed it through the ENGINE the
            // boot stick-jump / spurious-FFB protection would be broken. The seed is
            // STATE-ONLY: it must fold ONLY the trackers (mode/planet), never _engine.
            WriteJournal(JournalPath(dir),
                "Fileheader", "LoadGame", "FSDJump", "LaunchSRV");

            var host = new HarnessHost();
            try
            {
                Assert.Null(host.StartLive(MakeCfg(dir)));
                // State recovered from the trailing LaunchSRV...
                Assert.Equal(VehicleMode.Srv, host.Vehicle.Current);
                // ...but the pre-bridge FSDJump fires NOTHING (no cause, no signal).
                // TotalCauses/TotalSignals must be 0: the seed never touches the engine,
                // and the tailer opened at the live end with nothing appended since.
                WaitFor(() => host.Engine.TotalSignals == 0);
                Assert.Equal(0, host.Engine.TotalCauses);
                Assert.Equal(0, host.Engine.TotalSignals);
            }
            finally { host.Stop(); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
