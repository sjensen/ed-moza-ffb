// W13-DEV (t_6bd03ec5): the two new config keys the operator's directive added —
// memoryTelemetry.autoUpdateOffsets (default TRUE) and memoryTelemetry.offsetsSource
// (default the pinned Wagnard upstream). Missing in old JSON -> defaults preserved.
// No network anywhere: these tests only exercise serialization and mapping.

using System.Linq;
using EdMoza.AvaloniaUI.ViewModels;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class OffsetsAutoUpdateConfigTests
{
    [Fact]
    public void Defaults_AutoUpdate_True_And_OffsetsSource_Pinned()
    {
        // Old-style construction site (6 positional args, no new keys) must keep
        // the operator-mandated defaults: autoUpdate on, source = pinned Wagnard URL.
        var tel = new MemoryTelemetryConfig(true, "EliteDangerous64", 30, "", "wagnard-xml", "");
        Assert.True(tel.AutoUpdateOffsets);
        Assert.Equal(
            EdMoza.Harness.LiveConnect.WagnardOffsetsFetcher.PinnedSourceUrl,
            tel.OffsetsSource);
    }

    [Fact]
    public void Old_Json_Without_New_Keys_Loads_With_Defaults()
    {
        var json = """
            {
              "telemetryDir": "%USERPROFILE%\\Saved Games\\Frontier Developments\\Elite Dangerous",
              "statusPollHz": 5,
              "masterGain": 1.0,
              "memoryTelemetry": { "enabled": true, "processName": "EliteDangerous64", "sampleHz": 30, "gameVersion": "", "source": "wagnard-xml", "survivorBases": "" },
              "thrustVectors": { "enabled": true, "channel": "Surge", "axis": "both", "threshold": 0.15, "scale": 0.35, "maxForce": 0.65, "damping": 0.6, "attackMs": 120, "decayMs": 350, "enableThrustX": true, "enableThrustY": true, "exponent": 1.0 },
              "mozaEvents": { }
            }
            """;
        var cfg = Config.FromPersistedJson(json, out _);
        Assert.NotNull(cfg.MemoryTelemetry);
        Assert.True(cfg.MemoryTelemetry!.AutoUpdateOffsets);       // default true per directive
        Assert.Equal(
            EdMoza.Harness.LiveConnect.WagnardOffsetsFetcher.PinnedSourceUrl,
            cfg.MemoryTelemetry.OffsetsSource);
    }

    [Fact]
    public void Json_With_New_Keys_Round_Trips()
    {
        var json = """
            {
              "telemetryDir": "%USERPROFILE%\\Saved Games\\Frontier Developments\\Elite Dangerous",
              "statusPollHz": 5,
              "masterGain": 1.0,
              "memoryTelemetry": { "enabled": true, "processName": "EliteDangerous64", "sampleHz": 30, "gameVersion": "", "source": "wagnard-xml", "survivorBases": "", "autoUpdateOffsets": false, "offsetsSource": "https://example.invalid/upstream" },
              "thrustVectors": { "enabled": true, "channel": "Surge", "axis": "both", "threshold": 0.15, "scale": 0.35, "maxForce": 0.65, "damping": 0.6, "attackMs": 120, "decayMs": 350, "enableThrustX": true, "enableThrustY": true, "exponent": 1.0 },
              "mozaEvents": { }
            }
            """;
        var cfg = Config.FromPersistedJson(json, out _);
        Assert.False(cfg.MemoryTelemetry!.AutoUpdateOffsets);
        Assert.Equal("https://example.invalid/upstream", cfg.MemoryTelemetry.OffsetsSource);
    }

    [Fact]
    public void ConfigMapper_Carries_New_Keys_To_Runtime()
    {
        var config = new Config();
        config.MemoryTelemetry = new MemoryTelemetryConfig(
            true, "EliteDangerous64", 30, "", "wagnard-xml", "",
            AutoUpdateOffsets: false, OffsetsSource: "https://example.invalid/upstream");

        var mem = ConfigMapper.ToRuntime(config).Memory;

        Assert.NotNull(mem);
        Assert.False(mem!.AutoUpdateOffsets);
        Assert.Equal("https://example.invalid/upstream", mem.OffsetsSource);
    }
}
