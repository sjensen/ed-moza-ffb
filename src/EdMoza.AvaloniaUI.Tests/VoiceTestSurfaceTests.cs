// t_e03753ef V4 UI test surface (headless): the per-voice ▶ Test seam on the
// Configure tab. These tests prove the UI plumbing end-to-end WITHOUT hardware —
// the SAME injected NativeMoza seam the write-path tests use flows into the
// VoiceTestFirer, so pressing a voice's Test button really drives the base (fake)
// and reports back through the status bar. The engine cadence timer is the only
// real-clock part, so each fire test polls for the terminal status text.

using System;
using System.Linq;
using System.Threading;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using EdMoza.Sdk.Models;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class VoiceTestSurfaceTests
{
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

    // ---------------------------------------------------- ConfigureViewModel

    [Fact]
    public void ConfigureViewModel_Lists_Every_Seed_Voice_As_A_Test_Row()
    {
        var vm = new ConfigureViewModel();
        Assert.NotEmpty(vm.VoiceItems);
        // One row per seed voice (config voices default = the seed library).
        Assert.Equal(vm.Config.Voices.Count, vm.VoiceItems.Count);
        foreach (var item in vm.VoiceItems)
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Id));
            Assert.False(string.IsNullOrWhiteSpace(item.Name));
            Assert.False(string.IsNullOrWhiteSpace(item.Composition));
        }
    }

    [Fact]
    public void VoiceRow_Timing_Label_Is_Continuous_For_The_Sway()
    {
        var vm = new ConfigureViewModel();
        var sway = vm.VoiceItems.Single(v => v.Id == EdMoza.Harness.Engine.VoiceLibrary.Ids.HyperspaceSway);
        Assert.Contains("continuous", sway.Timing);
    }

    [Fact]
    public void RequestVoiceTest_Raises_Event_With_The_Exact_Id()
    {
        var vm = new ConfigureViewModel();
        string? raised = null;
        vm.VoiceTestRequested += id => raised = id;
        vm.RequestVoiceTest("cargo_scoop_down");
        Assert.Equal("cargo_scoop_down", raised);
    }

    // ------------------------------------------------------- MainViewModel

    [Fact]
    public void MainViewModel_RequestVoiceTest_Refuses_Unknown_Id_Without_Hardware()
    {
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake);
        vm.ConfigureViewModel.RequestVoiceTest("does_not_exist");

        // Refusal is synchronous (checked before any base work) — no polling needed.
        Assert.Contains("unknown voice", vm.ErrorMessage);
        Assert.Empty(fake.SentCommandIds);
    }

    [Fact]
    public void MainViewModel_Voice_Test_Fires_Whole_Voice_On_Base_Headless()
    {
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake, mozaCockpitDetector: () => true);

        vm.ConfigureViewModel.RequestVoiceTest("cargo_scoop_down");

        // The fire runs on a background thread (real engine cadence timer); wait
        // for the terminal status text proving the session ran to completion.
        Assert.True(WaitUntil(() => vm.StatusBarText.Contains("released")),
            $"expected terminal 'released' status, got: '{vm.StatusBarText}'");

        // A whole named voice must have: registered a block (603), sent at least
        // one effect build (604 constant / 606 periodic), and STOPPED the base
        // (610 control op from the release/StopAll).
        Assert.Contains(FfbCommandIds.NewEffect, fake.SentCommandIds);
        Assert.True(fake.SentCommandIds.Contains(FfbCommandIds.Constant)
                    || fake.SentCommandIds.Contains(FfbCommandIds.Periodic),
            "a non-empty timeline must send at least one effect build");
        Assert.Contains(FfbCommandIds.Control, fake.SentCommandIds);
        Assert.True(fake.DeviceOpens >= 1, "the voice-test session must open the base");
        Assert.True(fake.DeviceCloses >= 1, "the voice-test session must close the base");
    }

    [Fact]
    public void MainViewModel_Voice_Test_Continuous_Sway_Holds_Then_Releases()
    {
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake, mozaCockpitDetector: () => true);

        vm.ConfigureViewModel.RequestVoiceTest(EdMoza.Harness.Engine.VoiceLibrary.Ids.HyperspaceSway);

        Assert.True(WaitUntil(() => vm.StatusBarText.Contains("released")),
            $"expected terminal 'released' status, got: '{vm.StatusBarText}'");
        // The continuous sway registers its blocks and still ends with a StopAll.
        Assert.Contains(FfbCommandIds.NewEffect, fake.SentCommandIds);
        Assert.Contains(FfbCommandIds.Control, fake.SentCommandIds);
    }

    [Fact]
    public void MainViewModel_Voice_Test_SweepSeam_Is_Refused_Visibly()
    {
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake);

        vm.ConfigureViewModel.RequestVoiceTest(EdMoza.Harness.Engine.VoiceLibrary.Ids.FsdCharge);

        Assert.Contains("sweep seam", vm.ErrorMessage);
        Assert.Empty(fake.SentCommandIds);
    }
}
