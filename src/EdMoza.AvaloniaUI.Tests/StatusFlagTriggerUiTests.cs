// t_b3e5a391: the Status Flag Triggers section — Config seeds one row per
// enumerated Status.json flag (Flags + Flags2), the section JSON-round-trips, and
// ConfigMapper folds only ENABLED triggers into the engine (each with its bound
// edge). With the default config (every trigger OFF) nothing is owned, so the
// engine keeps today's unchanged flag behavior.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Engine;
using System.Text.Json;

namespace EdMoza.AvaloniaUI.Tests;

public class StatusFlagTriggerUiTests
{
    [Fact]
    public void Default_Config_Seeds_One_Trigger_Per_Enumerated_Flag_All_Off()
    {
        var config = new Config();

        // One row per status flag across BOTH fields, all opt-in (disabled).
        Assert.NotNull(config.StatusFlagTriggers);
        Assert.Equal(
            FlagBits.Registry.Count + FlagBits.Registry2.Count,
            config.StatusFlagTriggers!.Count);
        Assert.All(config.StatusFlagTriggers, kv => Assert.False(kv.Value.Enabled));
        // Canonical names are the keys — every registered flag is bindable.
        Assert.Contains("Overheating", config.StatusFlagTriggers.Keys);
        Assert.Contains("GlideMode", config.StatusFlagTriggers.Keys);
        Assert.Contains("FsdHyperdriveCharging", config.StatusFlagTriggers.Keys);
    }

    [Fact]
    public void StatusFlagTriggers_Json_Roundtrips_Enabled_And_Edge()
    {
        var config = new Config();
        config.StatusFlagTriggers!["SrvDriveAssist"] = new StatusFlagTrigger(
            Enabled: true,
            Edge: FlagEdge.Cleared,
            Type: EffectType.square,
            Mag: 0.7,
            DurationMs: 300,
            Axis: EffectAxis.y,
            Direction: new[] { 0, 0 },
            Envelope: new EffectEnvelope(0.0, 0.0, 0, 0));

        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        var back = JsonSerializer.Deserialize<Config>(json) ?? new Config();

        var t = back.StatusFlagTriggers!["SrvDriveAssist"];
        Assert.True(t.Enabled);
        Assert.Equal(FlagEdge.Cleared, t.Edge);
        Assert.Equal(EffectType.square, t.Type);
        Assert.Equal(0.7, t.Mag);
        Assert.Equal(300, t.DurationMs);
        Assert.Equal(EffectAxis.y, t.Axis);
    }

    // ---- ConfigMapper forward-only-enabled -----------------------------------

    private static Config ConfigWithOneEnabledTrigger()
    {
        var config = new Config();
        config.StatusFlagTriggers!["SrvDriveAssist"] = new StatusFlagTrigger(
            Enabled: true, FlagEdge.Cleared, EffectType.square, 0.7, 300, EffectAxis.y,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0));
        return config;
    }

    [Fact]
    public void ToRuntime_Forwards_Enabled_Trigger_With_Its_Edge_And_Voice()
    {
        var runtime = ConfigMapper.ToRuntime(ConfigWithOneEnabledTrigger());

        Assert.NotNull(runtime.StatusFlagTriggers);
        var spec = Assert.Single(runtime.StatusFlagTriggers!);
        Assert.Equal("SrvDriveAssist", spec.FlagName);
        Assert.Equal(StatusFlagEdge.Cleared, spec.Edge);
        Assert.Equal("square", spec.Spec.EffectType);
        Assert.Equal(0.7, spec.Spec.Magnitude);
        Assert.Equal(300, spec.Spec.DurationMs);
        Assert.Equal("y", spec.Spec.Axis);
    }

    [Fact]
    public void ToRuntime_Drops_Disabled_Triggers()
    {
        var config = new Config(); // every trigger is OFF by default

        var runtime = ConfigMapper.ToRuntime(config);

        Assert.Null(runtime.StatusFlagTriggers);
    }

    [Fact]
    public void ToRuntime_Maps_Every_Edge()
    {
        var config = new Config();
        config.StatusFlagTriggers!["SrvDriveAssist"] = new StatusFlagTrigger(
            true, FlagEdge.Set, EffectType.sine, 0.5, 200, EffectAxis.both, new[] { 0, 0 },
            new EffectEnvelope(0.0, 0.0, 0, 0));
        config.StatusFlagTriggers!["HasLatLong"] = new StatusFlagTrigger(
            true, FlagEdge.Both, EffectType.sine, 0.5, 200, EffectAxis.both, new[] { 0, 0 },
            new EffectEnvelope(0.0, 0.0, 0, 0));

        var runtime = ConfigMapper.ToRuntime(config);
        var byName = runtime.StatusFlagTriggers!.ToDictionary(t => t.FlagName);

        Assert.Equal(StatusFlagEdge.Set, byName["SrvDriveAssist"].Edge);
        Assert.Equal(StatusFlagEdge.Both, byName["HasLatLong"].Edge);
    }
}