// v3.5 ED AUTO-DETECT + AUTO-CONNECT supervisor tests (headless). The GUI's
// background supervisor (a real timer in production, driven directly here) polls
// "is Elite Dangerous running AND is a live journal present?" and auto-starts the
// engine once both are true — the identical Start a manual click would do. These
// tests drive AutoConnectTick() directly with fakes (fake ED-process predicate +
// fake NativeMoza write path + concrete temp journal dir), never real hardware:
//   (a) state mapping: ED-not-running -> Disconnected / ED-run-no-journal ->
//       Disconnected / ED+journal -> Connected;
//   (b) auto-connect auto-starts on positive detection (fake harness turns running);
//   (c) manual Stop latches auto-off, explicit re-Start clears the latch;
//   (d) idempotent double-tick does not double-start;
//   (e) process-detect predicate routes through the injected fake;
//   (f) background-tick UI mutations route through the Ui marshal seam.

using System;
using System.IO;
using System.Threading;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;

namespace EdMoza.AvaloniaUI.Tests;

public class AutoConnectSupervisorTests
{
    /// <summary>A valid, fireable config so Start() passes the validation gate, with
    /// the telemetry dir pointed at the test's concrete journal dir (independent of
    /// the host config/env).</summary>
    private static void ConfigureEd(MainViewModel vm)
    {
        vm.Config.Effects.Clear();
        vm.Config.Effects.Add(new Effect("UnderAttack", true, EffectType.sine, 0.6, 300, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-autoconnect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteJournal(string dir)
    {
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Journal.2026-10-17T120000.01.log"),
            "{\"event\":\"Fileheader\"}\n");
    }

    /// <summary>Build a VM with fakes AND a concrete journal dir; returns it plus
    /// the fake ED-process flag the test flips to simulate ED appearing/leaving.</summary>
    private sealed record Rig(MainViewModel Vm, FakeWriteNativeMoza Fb, HarnessHost Host,
        bool[] EdRunning, string JournalDir, string CfgDir, string PriorCwd);

    private static readonly object CwdLock = new();

    private static Rig BuildRig(Action<MainViewModel>? extraConfig = null,
        Action<Action>? uiDispatch = null)
    {
        // ISOLATE THE WORKING DIRECTORY for this test. AutoConnectTick -> Start()
        // saves the config to the relative default "config.json" (CWD); a stray file
        // there would corrupt the pre-existing ProfileManagement "first run uses
        // defaults" test that keys off an empty CWD. Test parallelization is disabled
        // assembly-wide, so swapping the process CWD for the duration of one test
        // (restored in Cleanup) is deterministic and eliminates the pollution.
        string? priorCwd = null;
        lock (CwdLock)
        {
            var isolated = Path.Combine(Path.GetTempPath(),
                "edmoza-cwd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(isolated);
            priorCwd = Environment.CurrentDirectory;
            Environment.CurrentDirectory = isolated;
        }
        var edRunning = new[] { false };
        var host = new HarnessHost();
        var fb = new FakeWriteNativeMoza();
        var vm = new MainViewModel(host, fb, writeRecoveryInterval: null,
            uiDispatch: uiDispatch, autoConnectInterval: null,
            edProcessDetector: () => edRunning[0], mozaCockpitDetector: () => true);
        ConfigureEd(vm);
        var journalDir = NewTempDir();
        var cfgDir = NewTempDir();
        vm.Config.TelemetryDir = journalDir;
        extraConfig?.Invoke(vm);
        return new Rig(vm, fb, host, edRunning, journalDir, cfgDir, priorCwd!);
    }

    private static void Cleanup(Rig rig)
    {
        try { rig.Vm.Stop(); } catch { }
        try { Directory.Delete(rig.JournalDir, recursive: true); } catch { }
        try { Directory.Delete(rig.CfgDir, recursive: true); } catch { }
        // Restore the working directory to what the process had before this test
        // (see BuildRig: the isolated CWD is where Start wrote its stray config.json).
        lock (CwdLock)
        {
            var isolated = Environment.CurrentDirectory;
            try { Environment.CurrentDirectory = rig.PriorCwd; } catch { }
            try { if (isolated != rig.PriorCwd) Directory.Delete(isolated, recursive: true); } catch { }
        }
    }

    /// <summary>Drive ticks until the engine is connected (auto-start fired twice:
    /// tick1 starts, tick2 reads the now-live engine as Connected).</summary>
    private static void DriveToConnected(Rig rig)
    {
        rig.Vm.AutoConnectTick();
        rig.Vm.AutoConnectTick();
    }

    // ---- (a) state mapping ------------------------------------------------

    [Fact]
    public void Ed_Not_Running_Is_Disconnected()
    {
        var rig = BuildRig();
        try
        {
            WriteJournal(rig.JournalDir);      // journal present, ED process absent
            rig.Vm.AutoConnectTick();

            Assert.Equal(ConnectionState.Disconnected, rig.Vm.ConnectionState);
            Assert.True(rig.Vm.IsDisconnected);
            Assert.False(rig.Vm.IsConnected);
            Assert.False(rig.Vm.IsRunning);
            Assert.Contains("not connected — waiting for Elite Dangerous",
                rig.Vm.ConnectionStatusText, StringComparison.Ordinal);
        }
        finally { Cleanup(rig); }
    }

    [Fact]
    public void Ed_Running_No_Journal_Is_Disconnected()
    {
        var rig = BuildRig();
        try
        {
            rig.EdRunning[0] = true;           // ED process present, journal absent
            rig.Vm.AutoConnectTick();

            Assert.Equal(ConnectionState.Disconnected, rig.Vm.ConnectionState);
            Assert.False(rig.Vm.IsRunning, "no journal must not start the engine");
            Assert.Contains("waiting for journal", rig.Vm.ConnectionStatusText,
                StringComparison.OrdinalIgnoreCase);
        }
        finally { Cleanup(rig); }
    }

    [Fact]
    public void Ed_And_Journal_Is_Connected()
    {
        var rig = BuildRig();
        try
        {
            rig.EdRunning[0] = true;
            WriteJournal(rig.JournalDir);

            DriveToConnected(rig);

            Assert.Equal(ConnectionState.Connected, rig.Vm.ConnectionState);
            Assert.True(rig.Vm.IsConnected);
            Assert.False(rig.Vm.IsDisconnected);
            Assert.True(rig.Vm.IsRunning);
            Assert.True(rig.Vm.FfbWritePathActive);
            Assert.Contains("connected — engine started", rig.Vm.ConnectionStatusText,
                StringComparison.Ordinal);
        }
        finally { Cleanup(rig); }
    }

    // ---- (b) auto-connect auto-starts on positive detection ----------------

    [Fact]
    public void Auto_Connect_Auto_Starts_On_Positive_Detection()
    {
        var rig = BuildRig();
        try
        {
            rig.EdRunning[0] = true;
            WriteJournal(rig.JournalDir);

            rig.Vm.AutoConnectTick();

            // The tick that detected ED+journal must have started the engine +
            // write path (the same Start a manual click does).
            Assert.True(rig.Vm.IsRunning, "positive detection must auto-start the engine");
            Assert.True(rig.Vm.FfbWritePathActive, "auto-start must bring up the write path");
            Assert.True(rig.Fb.DeviceOpens >= 1, "auto-start must open the MOZA base");
            Assert.False(rig.Fb.ShouldFailOpen);
        }
        finally { Cleanup(rig); }
    }

    // ---- (c) manual Stop latch / explicit re-Start clears -------------------

    [Fact]
    public void Manual_Stop_Latches_And_ReStart_Clears()
    {
        var rig = BuildRig();
        try
        {
            rig.EdRunning[0] = true;
            WriteJournal(rig.JournalDir);
            DriveToConnected(rig);
            Assert.True(rig.Vm.IsConnected);

            // Manual Stop: latches auto-off (even though ED+journal are still present).
            rig.Vm.Stop();
            int opensAtStop = rig.Fb.DeviceOpens;

            rig.Vm.AutoConnectTick();
            Assert.Equal(ConnectionState.Disconnected, rig.Vm.ConnectionState);
            Assert.False(rig.Vm.IsRunning, "latched stop must NOT auto-restart the engine");
            Assert.True(opensAtStop == rig.Fb.DeviceOpens, "latched stop must not re-open the base");
            Assert.Contains("stopped", rig.Vm.ConnectionStatusText, StringComparison.OrdinalIgnoreCase);

            // Explicit manual Start clears the latch and re-arms auto behavior.
            rig.Vm.Start(Path.Combine(rig.CfgDir, "config.json"));
            Assert.True(rig.Vm.IsRunning);

            rig.Vm.AutoConnectTick();
            Assert.True(rig.Vm.ConnectionState == ConnectionState.Connected,
                "explicit re-Start must clear the latch and allow Connected again");
        }
        finally { Cleanup(rig); }
    }

    // ---- (d) idempotent double-tick does not double-start -------------------

    [Fact]
    public void Double_Tick_Does_Not_Double_Start()
    {
        var rig = BuildRig();
        try
        {
            rig.EdRunning[0] = true;
            WriteJournal(rig.JournalDir);
            DriveToConnected(rig);
            int opensAfterConnect = rig.Fb.DeviceOpens;

            rig.Vm.AutoConnectTick();          // redundant tick on a Connected engine
            rig.Vm.AutoConnectTick();

            Assert.Equal(ConnectionState.Connected, rig.Vm.ConnectionState);
            Assert.True(rig.Vm.IsRunning);
            Assert.True(opensAfterConnect == rig.Fb.DeviceOpens,
                "a tick on an already-connected engine must not re-open/re-start");
        }
        finally { Cleanup(rig); }
    }

    // ---- (e) process-detect predicate routes through the injected fake -------

    [Fact]
    public void Process_Detect_Predicate_Is_Honored_True_Then_False()
    {
        var rig = BuildRig();
        try
        {
            WriteJournal(rig.JournalDir);

            // Fake says running -> detection can go positive; fake says absent -> stays red.
            rig.EdRunning[0] = true;
            rig.Vm.AutoConnectTick();
            Assert.True(rig.Vm.IsRunning);

            rig.Vm.Stop();
            rig.EdRunning[0] = false;
            rig.Vm.AutoConnectTick();
            Assert.False(rig.Vm.IsRunning, "predicate false must keep the engine stopped");
            Assert.Equal(ConnectionState.Disconnected, rig.Vm.ConnectionState);
        }
        finally { Cleanup(rig); }
    }

    // ---- (f) background-tick UI mutations route through the Ui seam ----------

    [Fact]
    public void Background_AutoConnect_Mutations_Route_Through_Ui_Seam()
    {
        int marshals = 0;
        Action<Action> uiDispatch = a => { Interlocked.Increment(ref marshals); a(); };
        var rig = BuildRig(uiDispatch: uiDispatch);
        try
        {
            rig.EdRunning[0] = true;
            WriteJournal(rig.JournalDir);

            var before = marshals;
            var t = new Thread(rig.Vm.AutoConnectTick);   // like the production timer thread
            t.Start();
            t.Join();

            Assert.True(marshals > before,
                "a background auto-connect tick must marshal its UI property changes through the Ui seam");
        }
        finally { Cleanup(rig); }
    }
}