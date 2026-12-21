// Write-path regression tests (t_be6c148d): the ONE-PROCESS FFB write path —
// MainViewModel.Start → AttachFfbWritePath → OpenFirstFlightBase →
// SignalRouter → AdapterSink → MozaSdkAdapter.SendSync (native device write).
//
// Why this file exists: a post-merge build silently stopped issuing device
// writes (frozen adapter-trace, engine still computing). Root cause was never
// a wired-path drop (the adapter/VM files were byte-identical across the
// merge) but an UNOBSERVABLE, UNTESTABLE write path: the base-open failure
// degraded to a lone log line and no automated test could assert a device
// write. These tests inject a fake underlying NativeMoza so the FULL path
// runs headless in CI and asserts real device writes land on a "device":
//   (a) Start() opens the base (OpenFirstFlightBase → device handle set),
//   (b) the SignalRouter->AdapterSink path writes FFB commands to a device,
//   (c) a base-open failure is reflected in exposed state (not silent).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Native;

namespace EdMoza.AvaloniaUI.Tests;

/// <summary>Headless NativeMoza used to drive the real write path without hardware.</summary>
public sealed class FakeWriteNativeMoza : NativeMoza
{
    public readonly List<int> SentCommandIds = new();     // every CommandSendSync id
    // W18 review round 1: the id alone cannot distinguish FfbControl(StopAll=3) from
    // StopCalculation(0)/ResetFreeAll(2) — every control op shares command id 610. Record the
    // packed arguments too so a test can assert the ACTUAL op that reached the base.
    public readonly ConcurrentQueue<(int CommandId, IReadOnlyList<FfbArgument> Args)> SentCommands = new();
    public int DeviceOpens;                                 // OpenFirstFlightBase calls DeviceOpen
    public int DeviceCloses;
    // t_6764c9f2: count session INITIALIZES so a test can prove a refused Test
    // never opened a second MozaSdkAdapter session while the engine runs.
    public int InitializeCalls;
    public bool ShouldFailOpen;                             // simulate no base
    // Simulate a base that is NOT enumerated at Start but becomes available later
    // (MOZA-service/device enumeration timing, contention). The next N DeviceOpen
    // calls fail; once exhausted the device is reachable — the trigger that today's
    // one-shot attach never retried (t_be6c148d write-path recovery supervisor).
    public int FailOpenTimesRemaining = 0;

    // Stale-handle injection (t_be6c148d): when a nonzero InvalidHandleCommandId
    // is set, CommandSendSync returns MOZA_ERR_INVALID_HANDLE for that command id.
    // InvalidHandleTimes controls how many times to fail: >0 = that many, or
    // -1 = forever (0 = never fail). This models the rig's mid-session handle
    // invalidation so the adapter's self-heal (re-open + retry) and the VM's
    // send-success seam are both exercisable headless.
    public int InvalidHandleCommandId;
    public int InvalidHandleTimes = 0;                      // 0 = never; -1 = forever

    public int Initialize() { InitializeCalls++; return MozaErrno.NoError; }
    public int Shutdown() => MozaErrno.NoError;

    public (int Err, IReadOnlyList<MozaDevice> Devices) GetDeviceList()
    {
        // One AS flight base so OpenFirstFlightBase resolves a target.
        return (MozaErrno.NoError, new List<MozaDevice> { new MozaDevice(1, "AB6", 2, 0) });
    }

    public (int Err, long Handle) DeviceOpen(long deviceId)
    {
        DeviceOpens++;
        if (FailOpenTimesRemaining > 0) { FailOpenTimesRemaining--; return (MozaErrno.DeviceNotFound, 0); }
        return ShouldFailOpen ? (MozaErrno.DeviceNotFound, 0) : (MozaErrno.NoError, 42);
    }

    public int DeviceClose(long handle) { DeviceCloses++; return MozaErrno.NoError; }

    public (int Err, int CommandId) CommandGetInfoByName(long handle, string name)
        => (MozaErrno.DeviceNotFound, -1);

    public (int Err, MozaValue? Reply) CommandSendSync(
        long handle, int commandId, IReadOnlyList<FfbArgument> args, int timeoutMs)
    {
        SentCommandIds.Add(commandId);
        SentCommands.Enqueue((commandId, args?.ToArray() ?? Array.Empty<FfbArgument>()));
        // Fail the targeted command id while a failure budget remains (-1 = forever).
        if (InvalidHandleCommandId != 0 && commandId == InvalidHandleCommandId
            && (InvalidHandleTimes == -1 || InvalidHandleTimes > 0))
        {
            if (InvalidHandleTimes != -1) InvalidHandleTimes--;
            return (MozaErrno.InvalidHandle, null);
        }
        return (MozaErrno.NoError, null);
    }

    public (int Err, MozaValue? Reply) ParameterGetValueSync(long handle, int paramId, int timeoutMs)
        => (MozaErrno.NoError, new MozaValue(MozaValueType.Int, 1));

    public (int Err, MozaValue? Reply) ParameterSetValueSync(
        long handle, int paramId, MozaValue value, int timeoutMs)
        => (MozaErrno.NoError, value);
}

/// <summary>
/// NativeMoza that models the t_4f073060 native fault: once <see cref="Fault"/>
/// is set, every <see cref="CommandSendSync"/> throws an
/// <see cref="AccessViolationException"/> — the exact error class a concurrent
/// CLI writer's stale-handle CommandSendSync produces in the real MOZA DLL
/// (native dereferences protected memory; no managed catch can contain a real
/// one, so the correct defence is that the recovery path NEVER lets a faulting
/// send escape the timer). This fake records the raw handle handed to the seam
/// so a test can assert a released/zeroed adapter never reaches native.
/// </summary>
public sealed class FaultingWriteNativeMoza : NativeMoza
{
    /// <summary>When true, CommandSendSync faults (native AV model).</summary>
    public bool Fault;

    /// <summary>Every handle handed to CommandSendSync, in order (assert no zero).</summary>
    public readonly System.Collections.Concurrent.ConcurrentQueue<long> SendHandles = new();

    public int DeviceOpens;

    public int Initialize() => MozaErrno.NoError;
    public int Shutdown() => MozaErrno.NoError;

    public (int Err, IReadOnlyList<MozaDevice> Devices) GetDeviceList()
        => (MozaErrno.NoError, new List<MozaDevice> { new MozaDevice(1, "AB6", 2, 0) });

    public (int Err, long Handle) DeviceOpen(long deviceId)
    {
        DeviceOpens++;
        return (MozaErrno.NoError, 0x42);
    }

    public int DeviceClose(long handle) => MozaErrno.NoError;

    public (int Err, int CommandId) CommandGetInfoByName(long handle, string name)
        => (MozaErrno.DeviceNotFound, -1);

    public (int Err, MozaValue? Reply) CommandSendSync(
        long handle, int commandId, IReadOnlyList<FfbArgument> args, int timeoutMs)
    {
        SendHandles.Enqueue(handle);
        if (Fault)
            throw new AccessViolationException(
                "simulated native deref of a stale FFB handle (t_4f073060 concurrent CLI writer)");
        return (MozaErrno.NoError, null);
    }

    public (int Err, MozaValue? Reply) ParameterGetValueSync(long handle, int paramId, int timeoutMs)
        => (MozaErrno.NoError, new MozaValue(MozaValueType.Int, 1));

    public (int Err, MozaValue? Reply) ParameterSetValueSync(
        long handle, int paramId, MozaValue value, int timeoutMs)
        => (MozaErrno.NoError, value);
}

public class WritePathRegressionTests
{
    /// <summary>A config with a fireable (non-overlapping) effect so a fed cause
    /// actually reaches the router — mirrors the real UnderAttack path.</summary>
    private static void ConfigureUnderAttack(MainViewModel vm)
    {
        vm.Config.TelemetryDir = System.IO.Path.GetTempPath();
        // Isolate the durable bridge.log per test (t_ac868897 CI flake): the default
        // Logging.File is the global %LOCALAPPDATA%\EDMozaBridge\bridge.log, which
        // parallel test PROCESSES on the same runner hold open — vm.Start → Save →
        // ValidateLogFile probe-appends to it and fails with "being used by another
        // process", turning a passing write-path test red. A unique per-test file
        // removes the cross-process contention deterministically.
        vm.Config.Logging = new LoggingConfig(
            System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "edmoza-writepath-" + Guid.NewGuid().ToString("N") + ".log"),
            "info", 1048576, 3);
        vm.Config.Effects.Clear();
        vm.Config.Effects.Add(new Effect("UnderAttack", true, EffectType.sine, 0.6, 300, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
    }

    [Fact]
    public void Start_Opens_The_Base_And_Activates_The_Write_Path()
    {
        var fake = new FakeWriteNativeMoza();
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.FfbWritePathActive, "base open should make the write path live");
            Assert.True(fake.DeviceOpens >= 1, "OpenFirstFlightBase must call DeviceOpen");
            vm.Stop();
            Assert.False(vm.FfbWritePathActive, "Stop must release the write path");
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SignalRouter_Routes_To_AdapterSink_And_Writes_To_Device()
    {
        var fake = new FakeWriteNativeMoza();
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);

            // A real engine signal (journal cause -> EffectEngine.Emit ->
            // SignalRouter.OnSignal -> AdapterSink.Send -> MozaSdkAdapter.SendSync ->
            // native device write). This is the exact route the write path uses.
            host.FeedJournal("UnderAttack", observedAt: 0.0);

            // The write path must have pushed FFB commands to the device:
            // a register (603 NewEffect), a send (606 periodic here, since
            // UnderAttack is a sine voice) and a start (609 operation).
            Assert.NotEmpty(fake.SentCommandIds);
            Assert.Contains(603, fake.SentCommandIds);
            Assert.Contains(606, fake.SentCommandIds);
            Assert.Contains(609, fake.SentCommandIds);
            vm.Stop();
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// t_97efa630 round-trip (config -> MainViewModel -> adapter sink): the
    /// Configure Logging checkbox value must reach the flight-session AdapterSink
    /// as its <c>traceSuccesses</c> gate — not merely render in the UI. When the
    /// flag is TRUE, feeding a journal signal that lands on the device write path
    /// leaves a per-command "-> OK" line in the adapter-trace file.
    /// </summary>
    [Fact]
    public void Config_TraceAdapterSuccesses_True_Reaches_The_Session_Sink_And_Traces_Ok()
    {
        var fake = new FakeWriteNativeMoza();
        var host = new HarnessHost();

        // Inject a throwaway adapter-trace path (never the real %LOCALAPPDATA%
        // file) via the write-path trace seam.
        var tracePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "edmoza-adaptertrace-" + Guid.NewGuid().ToString("N") + ".log");
        var vm = new MainViewModel(host, fake, adapterTracePath: tracePath);
        ConfigureUnderAttack(vm);
        vm.Config.Logging = new LoggingConfig(vm.Config.Logging.File, vm.Config.Logging.Level,
            vm.Config.Logging.MaxBytes, vm.Config.Logging.BackupCount, TraceAdapterSuccesses: true);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.FfbWritePathActive);

            host.FeedJournal("UnderAttack", observedAt: 0.0);
            Assert.NotEmpty(fake.SentCommandIds);   // signal reached the device

            var trace = System.IO.File.Exists(tracePath) ? System.IO.File.ReadAllText(tracePath) : "";
            Assert.Contains("-> OK", trace);   // the config value reached the sink's traceSuccesses gate
            vm.Stop();
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
            try { if (System.IO.File.Exists(tracePath)) System.IO.File.Delete(tracePath); } catch { }
        }
    }

    /// <summary>
    /// t_97efa630: with the config flag FALSE (the quiet default) the flight
    /// session's AdapterSink must NOT write "-> OK" lines to adapter-trace.log —
    /// the default path stays silent exactly as before this feature.
    /// </summary>
    [Fact]
    public void Config_TraceAdapterSuccesses_False_Keeps_Session_Trace_Quiet()
    {
        var fake = new FakeWriteNativeMoza();
        var host = new HarnessHost();

        var tracePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "edmoza-adaptertrace-" + Guid.NewGuid().ToString("N") + ".log");
        var vm = new MainViewModel(host, fake, adapterTracePath: tracePath);
        ConfigureUnderAttack(vm);                       // default LoggingConfig: TraceAdapterSuccesses=false

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.FfbWritePathActive);

            host.FeedJournal("UnderAttack", observedAt: 0.0);
            Assert.NotEmpty(fake.SentCommandIds);   // device still written (only the trace is gated)

            var trace = System.IO.File.Exists(tracePath) ? System.IO.File.ReadAllText(tracePath) : "";
            Assert.DoesNotContain("-> OK", trace);   // quiet default: no success lines
            vm.Stop();
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
            try { if (System.IO.File.Exists(tracePath)) System.IO.File.Delete(tracePath); } catch { }
        }
    }

    [Fact]
    public void Base_Open_Failure_Is_Visible_Not_Silent()
    {
        var fake = new FakeWriteNativeMoza { ShouldFailOpen = true };
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            // Engine still starts (display-only is non-fatal) but the write path
            // must be reported as OFF — the regression-visibility seam.
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.False(vm.FfbWritePathActive);
            Assert.Contains("FFB write path OFF", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(fake.SentCommandIds);   // nothing reached the device
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d: a mid-session MOZA_ERR_INVALID_HANDLE (the rig's
    /// stale-handle storm) must SELF-HEAL — the adapter re-opens the base and the
    /// retried command lands on the device, write path stays live.</summary>
    [Fact]
    public void Stale_Handle_Invalid_On_Send_Self_Heals_And_Device_Still_Writes()
    {
        // A single transient INVALID_HANDLE on the periodic send (606): the
        // adapter should re-open the base and retry, not drop the write.
        var fake = new FakeWriteNativeMoza
        {
            InvalidHandleCommandId = FfbCommandIds.Periodic,   // 606
            InvalidHandleTimes = 1,                            // fail once, then NoError
        };
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.FfbWritePathActive);

            int opensAfterStart = fake.DeviceOpens;
            host.FeedJournal("UnderAttack", observedAt: 0.0);

            // Self-heal engaged: the base was re-opened (one for attach, one more
            // for the stale-handle recovery) and the payload still reached the device.
            Assert.True(fake.DeviceOpens > opensAfterStart, "stale handle must trigger a re-open");
            Assert.Contains(FfbCommandIds.Periodic, fake.SentCommandIds);
            Assert.True(vm.FfbWritePathActive, "a self-healed send keeps the write path live");
            Assert.DoesNotContain("FFB write failed", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d: if the handle stays invalid/unrecoverable, the SEND
    /// failure must flip the visible FfbWritePathActive state OFF — the seam must
    /// reflect SEND-success (not just attach-success). The old fake always
    /// returned NoError, so an unrecoverable send failure was invisible.</summary>
    [Fact]
    public void Unrecoverable_Send_Failure_Is_Visible_Not_Silent()
    {
        // Infinite INVALID_HANDLE on the periodic send (606): even after the
        // adapter's re-open + single retry the send still fails.
        var fake = new FakeWriteNativeMoza
        {
            InvalidHandleCommandId = FfbCommandIds.Periodic,   // 606
            InvalidHandleTimes = -1,                           // keep failing forever
        };
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            // Start is green: attach + reset (Control 610) don't target the failed id.
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.FfbWritePathActive);

            // A fed signal with an unrecoverable send failure must surface itself.
            host.FeedJournal("UnderAttack", observedAt: 0.0);

            Assert.False(vm.FfbWritePathActive, "unrecovered send failure must flip the seam OFF");
            Assert.Contains("FFB write failed", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(FfbCommandIds.NewEffect, fake.SentCommandIds);   // register still attempted
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d — THE REPORTED MODE: the base is not enumerated during
    /// the ~5s Start window, so the one-process attach silently degrades to
    /// display-only for the whole session ("engine computes forces, zero device
    /// writes", the 2026-10-15 adapter-trace silent gaps). The recovery supervisor
    /// must re-attempt the base-open while the engine runs, and once the device
    /// becomes available mid-session the SignalRouter->AdapterSink path issues real
    /// device writes WITHOUT a restart.</summary>
    [Fact]
    public void Base_Not_Enumerated_At_Start_Recovers_MidSession_And_Device_Writes()
    {
        // The device is not reachable for the FIRST open attempt (Start), then is.
        var fake = new FakeWriteNativeMoza { FailOpenTimesRemaining = 1 };
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);   // no interval → tests drive the supervisor directly
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            // Start succeeds (display-only is non-fatal) but the write path is OFF —
            // the exact "zero device writes" state the rig reported.
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.False(vm.FfbWritePathActive);
            Assert.Contains("FFB write path OFF", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(fake.SentCommandIds);   // engine runs, nothing reaches the device

            // The device is now reachable. One supervisor tick must re-open + attach.
            vm.RecoverFfbWritePath();
            Assert.True(vm.FfbWritePathActive, "supervisor must re-open the base once available");
            Assert.Contains("RECOVERED", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);

            // A fed signal now routes through the re-attached router to the device.
            host.FeedJournal("UnderAttack", observedAt: 0.0);
            Assert.NotEmpty(fake.SentCommandIds);
            Assert.Contains(FfbCommandIds.NewEffect, fake.SentCommandIds);   // 603 register
            Assert.Contains(FfbCommandIds.Periodic, fake.SentCommandIds);    // 606 send
            Assert.Contains(FfbCommandIds.Operation, fake.SentCommandIds);   // 609 start
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d: a recovery tick on an already-live write path is a no-op
    /// — it must not tear down and re-open a healthy base (that would cause needless
    /// device churn / contention with MOZA Cockpit).</summary>
    [Fact]
    public void Recovery_Tick_Is_NoOp_When_Write_Path_Is_Live()
    {
        var fake = new FakeWriteNativeMoza();
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.FfbWritePathActive);
            int opensAfterStart = fake.DeviceOpens;

            vm.RecoverFfbWritePath();   // must early-return (path already live)

            Assert.True(vm.FfbWritePathActive);
            Assert.Equal(opensAfterStart, fake.DeviceOpens);   // no re-open on a live path
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d: an UNRECOVERED send failure flips the write path OFF
    /// (send-success seam); once the underlying fault clears, the recovery supervisor
    /// must re-attach and bring the path back LIVE — the closed loop that turns the
    /// reported "die silent, stay dead all session" behaviour into self-recovery.</summary>
    [Fact]
    public void Send_Failure_Then_Recovery_ReAttaches_The_Write_Path()
    {
        var fake = new FakeWriteNativeMoza
        {
            InvalidHandleCommandId = FfbCommandIds.Periodic,   // 606
            InvalidHandleTimes = -1,                           // keep failing (unrecoverable)
        };
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.FfbWritePathActive);

            host.FeedJournal("UnderAttack", observedAt: 0.0);   // send fails forever → seam OFF
            Assert.False(vm.FfbWritePathActive);
            Assert.Contains("FFB write failed", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);

            // The transient fault clears; the supervisor re-opens + re-attaches.
            fake.InvalidHandleTimes = 0;
            vm.RecoverFfbWritePath();

            Assert.True(vm.FfbWritePathActive, "recovery must re-attach a dead write path");
            Assert.Contains("RECOVERED", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("FFB write failed", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d, fea5737 rig crash — teardown guard: the write-path
    /// recovery supervisor (real background timer) must NOT re-attach the write
    /// path or open the device AFTER Stop() tears down. A late timer tick that
    /// raced Stop (or an ErrorHandler lands on the UI thread after the lock is
    /// released) is the crash/re-attach-after-release race the fea5737 build hit
    /// on the rig. After Stop, a recovery tick must be a NO-OP: no device open.</summary>
    [Fact]
    public void Recovery_Tick_After_Stop_Is_NoOp_No_ReOpen()
    {
        var fake = new FakeWriteNativeMoza { ShouldFailOpen = true };   // path OFF at Start -> recovery armed
        var host = new HarnessHost();
        // Real cadence so the supervisor genuinely ticks in the background.
        var vm = new MainViewModel(host, fake, writeRecoveryInterval: TimeSpan.FromMilliseconds(10));
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.False(vm.FfbWritePathActive);       // fail-open -> OFF -> supervisor armed+active

            Thread.Sleep(60);                          // let the background timer genuinely fire
            vm.Stop();
            int opensAtStop = fake.DeviceOpens;

            Thread.Sleep(40);                          // any late tick that raced Stop lands here
            vm.RecoverFfbWritePath();                  // direct call simulating a post-Stop tick

            Assert.False(vm.FfbWritePathActive, "a late recovery must never re-attach after Stop");
            Assert.Equal(opensAtStop, fake.DeviceOpens);   // and must not open the device
        }
        finally
        {
            try { vm.Stop(); } catch { }
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d — recovery re-attach must DETACH the dead router. When a
    /// send failure flips the write path OFF, the (live) router stays subscribed; a
    /// recovered re-attach that did NOT detach it would leave TWO routers routing
    /// every signal → each FFB command sent twice AND the stale router sending to a
    /// released/shut-down adapter (the concurrent-native-access crash). This asserts
    /// recovery severs the old subscription: after re-attach every command id is
    /// sent EXACTLY once per signal.</summary>
    [Fact]
    public void Recovery_ReAttach_Detaches_Old_Router_No_Double_Routing()
    {
        var fake = new FakeWriteNativeMoza
        {
            InvalidHandleCommandId = FfbCommandIds.Periodic,   // 606 fails (unrecoverable)
            InvalidHandleTimes = -1,
        };
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.FfbWritePathActive);

            host.FeedJournal("UnderAttack", observedAt: 0.0);   // 606 fails forever -> seam OFF, old router still attached
            Assert.False(vm.FfbWritePathActive);

            // The fault clears; the supervisor re-opens + re-attaches a fresh router.
            fake.InvalidHandleTimes = 0;
            vm.RecoverFfbWritePath();
            Assert.True(vm.FfbWritePathActive, "recovery must re-attach");

            fake.SentCommandIds.Clear();
            host.FeedJournal("UnderAttack", observedAt: 0.0);

            // Exactly ONE of each command id per signal: the old router was detached.
            Assert.Equal(1, fake.SentCommandIds.Count(id => id == FfbCommandIds.NewEffect));
            Assert.Equal(1, fake.SentCommandIds.Count(id => id == FfbCommandIds.Periodic));
            Assert.Equal(1, fake.SentCommandIds.Count(id => id == FfbCommandIds.Operation));
        }
        finally
        {
            try { vm.Stop(); } catch { }
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d, fea5737 rig crash — UI-thread marshaling seam: every
    /// write-path mutation from a BACKGROUND thread (the recovery supervisor timer
    /// and the emit-thread ErrorHandler) must route through the Ui dispatch seam, so
    /// bound collections/state are never mutated off the UI thread. This drives a
    /// recovery tick on a real background thread and asserts the seam was used.</summary>
    [Fact]
    public void Background_Write_Path_Mutations_Route_Through_Ui_Seam()
    {
        int marshals = 0;
        Action<Action> uiDispatch = a => { Interlocked.Increment(ref marshals); a(); };
        var fake = new FakeWriteNativeMoza { ShouldFailOpen = true };   // path OFF -> recovery ticks call EmitLogLine/status
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake, writeRecoveryInterval: null, uiDispatch: uiDispatch);
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.False(vm.FfbWritePathActive);
            int before = marshals;

            // A real background thread drives the recovery tick (like the timer does).
            var t = new Thread(() => vm.RecoverFfbWritePath());
            t.Start();
            t.Join();

            Assert.True(marshals > before,
                "a background recovery tick must marshal its UI mutations through the Ui seam");
        }
        finally
        {
            try { vm.Stop(); } catch { }
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d, fea5737 rig crash — the reported crash: a real recovery
    /// timer ticking in the background while Start/Stop and the ErrorHandler
    /// (permanent send failure) fire concurrently. This is the churn the fea5737
    /// build showed on the rig. The stress must complete with NO exception escaping
    /// and the VM left clean — the crash-proofing (thread marshaling, write-path
    /// lock, teardown guard, router detach, adapter native lock) must make this
    /// churn safe. A regression that reintroduces the crash throws here.</summary>
    [Fact]
    public void Concurrent_Timer_Tick_ErrorHandler_And_StartStop_Do_Not_Crash()
    {
        var fake = new FakeWriteNativeMoza
        {
            InvalidHandleCommandId = FfbCommandIds.Periodic,   // 606 fails forever -> ErrorHandler churn
            InvalidHandleTimes = -1,
        };
        var host = new HarnessHost();
        // Real cadence: the recovery supervisor genuinely ticks on a background thread.
        var vm = new MainViewModel(host, fake, writeRecoveryInterval: TimeSpan.FromMilliseconds(8));
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        var cfgPath = System.IO.Path.Combine(cfgDir, "config.json");
        var exceptions = new ConcurrentQueue<Exception>();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        try
        {
            int i = 0;
            while (i < 8 && DateTime.UtcNow < deadline)
            {
                try
                {
                    Assert.True(vm.Start(cfgPath), vm.ErrorMessage);
                    for (int k = 0; k < 4; k++) host.FeedJournal("UnderAttack", observedAt: 0.0);   // ErrorHandler loop
                    Thread.Sleep(15);                                                               // let the timer tick mid-session
                    vm.Stop();
                }
                catch (Exception ex) { exceptions.Enqueue(ex); }
                i++;
            }
            Assert.Empty(exceptions);
            Assert.False(vm.FfbWritePathActive);   // cleanly torn down
        }
        finally
        {
            try { vm.Stop(); } catch { }
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_4f073060 — THE REPORTED CRASH reproduced end-to-end at the VM
    /// recovery seam: a CONCURRENT CLI writer (separate process driving the same
    /// base during live voice-tuning) makes the in-process adapter's
    /// CommandSendSync FAULT with the native AccessViolation error class. The
    /// write-path recovery timer Simulates this by flipping the fake into
    /// Fault mode, feeding a live signal (send -> faults -> write path flips
    /// OFF, ErrorHandler armed), then ticking RecoverFfbWritePath. The recovery
    /// timer must NOT let the fault escape and kill the process: it logs +
    /// retries, the VM stays alive, and once the fault clears the SAME recovery
    /// path re-attaches (RECOVERED). A regression that reintroduces the crash
    /// surfaces the AV here (uncaught in RecoverFfbWritePath) and throws.</summary>
    [Fact]
    public void Recovery_Timer_Survives_Concurrent_Faulting_CommandSendSync_And_Retries()
    {
        var fake = new FaultingWriteNativeMoza();
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);   // no timer interval -> drive recovery directly
        ConfigureUnderAttack(vm);

        var cfgDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-writepath-av-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(System.IO.Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.FfbWritePathActive);

            // Concurrent CLI writer invalidad the base: from here on every
            // CommandSendSync faults exactly like the native AV in the rig trace.
            fake.Fault = true;

            // The concurrent fault takes the write path down: the live send faults,
            // ErrorHandler flips the send-success seam off and arms recovery.
            host.FeedJournal("UnderAttack", observedAt: 0.0);
            Assert.False(vm.FfbWritePathActive,
                "a faulting send must flip the write-path seam OFF (send-success, not attach-success)");

            // The armed recovery supervisor ticks (timer callback in production,
            // driven directly here). Fault still active: the tick must LOG + RETRY,
            // never crash the process with the AV.
            vm.RecoverFfbWritePath();
            Assert.False(vm.FfbWritePathActive, "recovery under a live fault must not claim the path live");
            Assert.True(vm.IsRunning, "the recovery timer fault must not have killed the engine/process");

            // Fault clears (CLI writer released the base); the SAME recovery path
            // must now re-open the base and come back LIVE.
            fake.Fault = false;
            vm.RecoverFfbWritePath();
            Assert.True(vm.FfbWritePathActive, "recovery must re-attach once the concurrent fault clears");
            Assert.Contains("RECOVERED", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { vm.Stop(); } catch { }
            try { System.IO.Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    /// <summary>t_be6c148d, fea5737 rig crash — the REPORTED crash class, reproduced
    /// end-to-end against a real mounted view: while the write path's background
    /// sources (recovery-supervisor timer, emit-thread ErrorHandler) append UI lines,
    /// they mutate the bound ObservableCollection&lt;string&gt; LogEntries that the
    /// Diagnostics view's ItemsControl is reading to realize containers. Appending
    /// from a background thread WHILE the UI generates a container at a stale index
    /// is what crashed the rig with System.ArgumentOutOfRangeException ("Index must
    /// be within the bounds of the List.", HRESULT 0x80131502 — Avalonia re-injecting
    /// a container at an index that fell out of range after the collection size
    /// changed under it).
    /// The Ui() marshal seam is the fix: with the production dispatcher wrapper
    /// (App.axaml.cs does "if CheckAccess() run inline else Dispatcher.UIThread.Post"),
    /// EVERY LogEntries append runs on the UI thread — no cross-thread mutation, no
    /// stale-index container generation. This test mounts the Real DiagnosticsView,
    /// hammers EmitLogLine from a REAL background thread while the UI thread keeps
    /// realizing containers, and asserts nothing escapes.
    /// RED (seam bypassed, uiDispatch:null): the background thread mutates the bound
    /// collection off the UI thread and the ItemsControl throws ArgumentOutOfRangeException.
    /// GREEN (seam wired): every append is marshaled onto the UI thread, no crash.</summary>
    [AvaloniaFact]
    public async Task Background_LogAppend_While_ItemsControl_Realizes_Does_Not_Throw_ArgumentOutOfRange()
    {
        var fake = new FakeWriteNativeMoza();

        // The GREEN seam — a genuine background→UI marshal WITHOUT touching the
        // headless-test dispatcher (the shipped App.axaml.cs wires Dispatcher.Post,
        // which wedges Avalonia's unit-test dispatcher when many background threads
        // post concurrently; this thread-safe queue drained on the UI thread is its
        // headless-equivalent). Every append lands on the UI thread, never off it.
        // (Swap this shim to "action => action()" / pass uiDispatch:null to reproduce
        // the RED crash: the background threads then mutate the bound ObservableCollection
        // directly, and Avalonia's ItemsControl throws the rig's
        // ArgumentOutOfRangeException "Index must be within the bounds of the List.")
        var uiActions = new System.Collections.Generic.Queue<Action>();
        object uiLock = new();
        Action<Action> uiDispatch = action => { lock (uiLock) uiActions.Enqueue(action); };
        void DrainUiQueue()
        {
            lock (uiLock)
                while (uiActions.Count > 0) uiActions.Dequeue()();
        }
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake, writeRecoveryInterval: null, uiDispatch: uiDispatch);
        ConfigureUnderAttack(vm);

        // Mount the REAL Diagnostics view so its ItemsControl is bound to
        // LogEntries and actively realizing containers while it is appended to.
        var diag = new DiagnosticsView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(diag);
        Assert.NotNull(HeadlessUiHarness.FindByName<ScrollViewer>(diag, "LogScroll"));

        // A REAL background thread hammers log appends exactly like the emit-thread
        // ErrorHandler / recovery supervisor do, while the UI thread below keeps
        // pumping so the ItemsControl keeps generating containers. Any exception the
        // background path throws (the ArgumentOutOfRangeException crash class) is
        // captured so the test asserts "nothing escaped" instead of dying mid-run.
        var escaped = new ConcurrentQueue<Exception>();

        // Mountain of REAL background threads hammers log appends concurrently —
        // exactly what the write path's emit-thread ErrorHandler and recovery
        // supervisor do under a device storm — while the UI thread keeps pumping
        // so the ItemsControl keeps generating containers. Each worker's exception
        // (the ArgumentOutOfRangeException crash class) is captured per-thread so
        // the test asserts "nothing escaped" instead of dying mid-run.
        const int Workers = 8;
        const int AppendsPerWorker = 3000;
        var workersDone = new ManualResetEventSlim(false);
        var workers = new Thread[Workers];
        for (var w = 0; w < Workers; w++)
        {
            workers[w] = new Thread(() =>
            {
                try
                {
                    for (var i = 0; i < AppendsPerWorker; i++)
                        vm.EmitLogLine("write-path background append");
                }
                catch (Exception ex) { escaped.Enqueue(ex); }
                finally { workersDone.Set(); }
            });
        }
        foreach (var w in workers) w.Start();

        // UI thread: pump layout/realization passes against a collection that is
        // growing on many other threads — the container-at-a-stale-index generator.
        // The pump STOPS as soon as the workers are done (it must not keep draining
        // their whole backlog through the ItemsControl — that would stall the test),
        // and the window is bounded so a regression FAILS cleanly rather than hangs.
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (!workersDone.IsSet && stopwatch.ElapsedMilliseconds < 20_000)
        {
            await HeadlessUiHarness.SettleAsync(3);
            DrainUiQueue();                 // play marshaled appends on the UI thread
        }
        foreach (var w in workers) w.Join(5_000);
        DrainUiQueue();                     // flush any stragglers

        // GREEN (seam wired): every append was marshaled onto the UI thread — nothing
        // escaped. No exercise of the background path may throw ArgumentOutOfRangeException
        // ("Index must be within the bounds of the List.", HRESULT 0x80131502).
        Assert.Empty(escaped);
        Assert.True(vm.LogEntries.Count > 0, "marshaled appends must still land in the bound list");
    }
}