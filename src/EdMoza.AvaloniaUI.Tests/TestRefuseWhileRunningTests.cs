// t_6764c9f2 UI crash guard (headless): with the engine RUNNING — i.e. the
// live engine already holds the MOZA base — every Test entry point must
// REFUSE to open a second base session. The 2026-10-28 APPCRASH (Exception
// Code c0000005 AccessViolation in coreclr.dll) happened exactly when a
// per-row/per-voice Test clicked through and opened its OWN concurrent
// MozaSdkAdapter session while the engine held the base. These tests run a
// REAL running harness (vm.Start + the injected FakeWriteNativeMoza seam so
// the base exists headless), press the same seams the buttons raise, and
// assert: a visible refusal on the status bar + error banner, and ZERO extra
// device-open / command-send activity. The stopped-engine fire path (covered
// by VoiceTestSurfaceTests and the last test here) must still open the base.

using System;
using System.IO;
using System.Linq;
using System.Threading;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Models;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class TestRefuseWhileRunningTests
{
    /// <summary>Exact refusal wording the guard writes to StatusBarText + ErrorMessage.</summary>
    public const string Refusal = "Test unavailable while engine is running — press Stop first";

    private static bool WaitUntil(Func<bool> cond, int timeoutMs = 20000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (cond()) return true;
            Thread.Sleep(50);
        }
        return cond();
    }

    /// <summary>Build + Start a REAL running engine over the fake base, run the
    /// body, then Stop + clean up. Mirrors WritePathRegressionTests' headless
    /// Start pattern: temp telemetry dir, per-test isolated bridge log.</summary>
    private static void WithRunningEngine(Action<MainViewModel, FakeWriteNativeMoza, HarnessHost> body)
    {
        var fake = new FakeWriteNativeMoza();
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        vm.Config.TelemetryDir = Path.GetTempPath();
        vm.Config.Logging = new LoggingConfig(
            Path.Combine(Path.GetTempPath(), "edmoza-refuse-" + Guid.NewGuid().ToString("N") + ".log"),
            "info", 1048576, 3);

        var cfgDir = Path.Combine(Path.GetTempPath(), "edmoza-refuse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cfgDir);
        try
        {
            Assert.True(vm.Start(Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.IsRunning, "the harness must be running while the engine holds the base");
            body(vm, fake, host);
        }
        finally
        {
            vm.Stop();
            try { Directory.Delete(cfgDir, recursive: true); } catch { }
        }
    }

    private static void AssertNoSecondSession(
        FakeWriteNativeMoza fake, int initsBefore, int opensBefore, string what)
    {
        // A refusal must not even ENTER the background fire path: give any
        // stray background work a beat, then assert ZERO new session activity.
        // (The running engine itself writes to the base on its own cadence, so
        // raw command counts are a race — Initialize/DeviceOpen are the precise
        // "second MozaSdkAdapter session" signals the crash guard forbids.)
        Thread.Sleep(300);
        Assert.True(fake.InitializeCalls == initsBefore,
            $"{what}: engine running must not Initialize a second session (inits {initsBefore} -> {fake.InitializeCalls})");
        Assert.True(fake.DeviceOpens == opensBefore,
            $"{what}: engine running must not open a second base (opens {opensBefore} -> {fake.DeviceOpens})");
    }

    // ------------------------------------------------ per-voice ▶ Test

    [Fact]
    public void Voice_Test_Refuses_While_Engine_Running_And_Opens_No_Base()
    {
        WithRunningEngine((vm, fake, _) =>
        {
            int initsBefore = fake.InitializeCalls;
            int opensBefore = fake.DeviceOpens;

            vm.ConfigureViewModel.RequestVoiceTest("cargo_scoop_down");

            Assert.Equal(Refusal, vm.StatusBarText);
            Assert.Equal(Refusal, vm.ErrorMessage);
            AssertNoSecondSession(fake, initsBefore, opensBefore, "voice Test");
        });
    }

    // ------------------------------------------------ Configured-Actions row Test

    [Fact]
    public void EffectRow_Test_Refuses_While_Engine_Running_And_Opens_No_Base()
    {
        WithRunningEngine((vm, fake, _) =>
        {
            var row = vm.ConfigureViewModel.EffectItems.First(
                it => it.BoundVoice == ConfigureViewModel.NoVoice);
            int initsBefore = fake.InitializeCalls;
            int opensBefore = fake.DeviceOpens;

            row.RequestTest();

            Assert.Equal(Refusal, vm.StatusBarText);
            Assert.Equal(Refusal, vm.ErrorMessage);
            AssertNoSecondSession(fake, initsBefore, opensBefore, "Configured-Actions row Test");
        });
    }

    // ------------------------------------------------ voice-editor Test

    [Fact]
    public void VoiceEditor_Test_Refuses_While_Engine_Running_And_Opens_No_Base()
    {
        WithRunningEngine((vm, fake, _) =>
        {
            string id = vm.ConfigureViewModel.Config.Voices.Keys.First();
            vm.ConfigureViewModel.OpenVoice(id);
            Assert.True(vm.ConfigureViewModel.IsVoiceEditorOpen, "editor must be open before its Test fires");
            int initsBefore = fake.InitializeCalls;
            int opensBefore = fake.DeviceOpens;

            vm.ConfigureViewModel.RequestVoiceEditorTest();

            Assert.Equal(Refusal, vm.StatusBarText);
            Assert.Equal(Refusal, vm.ErrorMessage);
            AssertNoSecondSession(fake, initsBefore, opensBefore, "voice-editor Test");
        });
    }

    // ------------------------------------------------ stopped engine still fires

    [Fact]
    public void Effect_Test_Still_Fires_On_Base_When_Engine_Stopped()
    {
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake, mozaCockpitDetector: () => true);
        var spec = new EffectSpec("RefuseGuardProbe", "constant", 0.5, 600, "x",
            Continuous: false, PeriodMs: 200, DirectionX: 0, DirectionY: 0);

        vm.ConfigureViewModel.RequestTest(spec);

        // The fire runs on a background thread; the 'playing' status proves the
        // session opened, programmed and started the effect on the base.
        Assert.True(WaitUntil(() => vm.StatusBarText.Contains("playing")),
            $"expected 'playing' status, got: '{vm.StatusBarText}'");
        Assert.True(fake.InitializeCalls >= 1, "stopped-engine effect Test must Initialize the SDK");
        Assert.True(fake.DeviceOpens >= 1, "stopped-engine effect Test must open the base");
        Assert.Contains(FfbCommandIds.NewEffect, fake.SentCommandIds);
        Assert.Contains(FfbCommandIds.Control, fake.SentCommandIds);
    }
}
