// Telemetry is PRODUCTION (t_c1fa8a90): the memory-telem line ships in the live
// harness, so
//   1) a fresh config enables the telemetry toggle by DEFAULT (no longer
//      off-by-default 'prototype'), and
//   2) the memory path survives the ConfigMapper fold only while the kill-switch
//      is explicitly disabled — a regression guard that we did NOT invert the
//      off-switch while flipping the default.
//
// These are pure VM/ConfigMapper contract tests (no GUI), following the
// MainViewModelWiringTests / ConfigureActionsListTests pattern.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class TelemetryProductionTests
{
    [Fact]
    public void Fresh_Config_Defaults_Memory_Telemetry_Enabled()
    {
        var config = new Config();
        Assert.True(config.MemoryTelemetry.Enabled,
            "a fresh config must enable the telemetry toggle by default (production)");
    }

    [Fact]
    public void Fresh_Config_Routes_To_Enabled_MemoryRuntime()
    {
        // A default config must map to an ACTIVE (non-Off) memory runtime — the
        // same fold the running engine consumes, so default-on actually runs.
        var rt = ConfigMapper.ToRuntime(new Config());
        var mem = rt.Memory;
        Assert.NotNull(mem);
        Assert.True(mem!.Enabled, "a fresh config must route to an enabled memory runtime");
        Assert.Equal("EliteDangerous64", mem.ProcessName);
    }

    [Fact]
    public void Explicitly_Disabled_Telemetry_Still_Offs_The_Path()
    {
        // Flip-the-default must not break the operator kill-switch: setting
        // Enabled=false must still fully disable the memory path.
        var c = new Config();
        c.MemoryTelemetry = new MemoryTelemetryConfig(false, "EliteDangerous64", 30, "", "wagnard-xml", "");
        var rt = ConfigMapper.ToRuntime(c);
        Assert.NotNull(rt.Memory);
        Assert.False(rt.Memory!.Enabled, "explicitly disabled telemetry must trip the memory kill-switch");
    }

    [Fact]
    public void Telemetry_Defaults_Are_Serialized_As_Enabled()
    {
        // What the editor writes to disk: a default config serializes the
        // memoryTelemetry.enabled field as true so a fresh save keeps telemetry on.
        var vm = new ConfigureViewModel();
        var json = ConfigureViewModel.JsonString(vm.Config);
        Assert.Contains("\"memoryTelemetry\":", json);
        Assert.Contains("\"enabled\":true", json);
    }
}