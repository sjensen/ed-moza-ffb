// t_03a1dd52 MOZA Cockpit pre-flight gate (headless): before the UI sends any
// test signal to the stick it must confirm the operator's MOZA Cockpit
// DeviceService is actually running. With the service DOWN no signal can
// reach the stick, so the Test handlers refuse with an ACTIONABLE message
// (status bar + error banner) and, critically, never open a base session.
//
// The probe is an injectable ctor seam (mozaCockpitDetector, default = real OS
// process enumeration). These tests drive both states and assert:
//   (a) probe DOWN + engine stopped  -> Test handlers open NO base and surface
//                                       the actionable message, no crash;
//   (b) probe UP                     -> stopped-engine fire path unchanged;
//   (c) the Diagnostics MOZA Cockpit readout reflects the probe result.

using System;
using System.Linq;
using System.Threading;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Models;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class MozaCockpitCheckTests
{
    /// <summary>Exact actionable message the gate writes to StatusBarText + ErrorMessage.</summary>
    public const string DownMessage =
        "MOZA Cockpit is not running — no signal can reach the stick. Start MOZA Cockpit, then retry.";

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

    // ------------------------------------------------ (a) Cockpit DOWN

    [Fact]
    public void Voice_Test_Refuses_And_Opens_No_Base_When_MozaCockpit_Not_Running()
    {
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake, mozaCockpitDetector: () => false);

        vm.ConfigureViewModel.RequestVoiceTest("cargo_scoop_down");

        // The gate is synchronous (probe check before any base work) — no polling.
        Assert.Equal(DownMessage, vm.StatusBarText);
        Assert.Equal(DownMessage, vm.ErrorMessage);
        Assert.Equal(0, fake.InitializeCalls);
        Assert.Equal(0, fake.DeviceOpens);
        Assert.Empty(fake.SentCommandIds);
    }

    [Fact]
    public void Effect_Test_Refuses_And_Opens_No_Base_When_MozaCockpit_Not_Running()
    {
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake, mozaCockpitDetector: () => false);
        var spec = new EffectSpec("CockpitDownProbe", "constant", 0.5, 600, "x",
            Continuous: false, PeriodMs: 200, DirectionX: 0, DirectionY: 0);

        vm.ConfigureViewModel.RequestTest(spec);

        Assert.Equal(DownMessage, vm.StatusBarText);
        Assert.Equal(DownMessage, vm.ErrorMessage);
        Assert.Equal(0, fake.InitializeCalls);
        Assert.Equal(0, fake.DeviceOpens);
        Assert.Empty(fake.SentCommandIds);
    }

    // ------------------------------------------------ (b) Cockpit UP -> unchanged

    [Fact]
    public void Effect_Test_Surfaces_Start_Message_Before_Fire_When_Cockpit_Running()
    {
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake, mozaCockpitDetector: () => true);
        var spec = new EffectSpec("CockpitUpProbe", "constant", 0.5, 600, "x",
            Continuous: false, PeriodMs: 200, DirectionX: 0, DirectionY: 0);

        vm.ConfigureViewModel.RequestTest(spec);

        Assert.True(WaitUntil(() => vm.StatusBarText.Contains("playing")),
            $"expected 'playing' status, got: '{vm.StatusBarText}'");
        Assert.Equal("", vm.ErrorMessage);                     // no refuse text
        Assert.Contains(FfbCommandIds.Control, fake.SentCommandIds);  // a real write landed
        Assert.True(fake.DeviceOpens >= 1, "Cockpit-up must still open the base");
    }

    // ------------------------------------------------ (c) Diagnostics readout

    [Fact]
    public void Diagnostics_MozaCockpit_Readout_Reflects_Probe_Down()
    {
        var vm = new MainViewModel(new HarnessHost(), mozaCockpitDetector: () => false);
        vm.RefreshDiagnostics();
        Assert.Equal("Not running", vm.DiagnosticsViewModel.MozaCockpitStatus);
        Assert.Equal("Not running", vm.MozaCockpitStatus);
    }

    [Fact]
    public void Diagnostics_MozaCockpit_Readout_Reflects_Probe_Up()
    {
        var vm = new MainViewModel(new HarnessHost(), mozaCockpitDetector: () => true);
        vm.RefreshDiagnostics();
        Assert.Equal("Running", vm.DiagnosticsViewModel.MozaCockpitStatus);
        Assert.Equal("Running", vm.MozaCockpitStatus);
    }
}