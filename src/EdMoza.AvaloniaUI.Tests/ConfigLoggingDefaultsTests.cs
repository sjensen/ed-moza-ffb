// Durable-log default verbosity (t_9428733f + t_dd5ca805, operator directive
// 2026-10-28: "the log is saving WAY too much stuff right now. Perhaps default
// to a higher log level"): the <see cref="Config.Logging"/> default level must
// be QUIET ("warn") so the GUI's default bridge.log does NOT capture the
// per-sample "translation thrust" telemetry (Level="info") or the lifecycle/
// attach lines — causes/signals (hardwired "critical") and warnings/errors
// still write. The operator raises the level on demand via the Configure UI
// Level combo (or the config file) when deep telemetry is needed.
//
// t_97efa630: the per-command adapter-trace success line ("-> OK") is ALSO
// quiet by default. <see cref="LoggingConfig.TraceAdapterSuccesses"/> defaults
// to FALSE so a fresh config and an existing config that lacks the key keep the
// quiet default (adapter-trace.log records only "-> FAIL"); the operator opts
// in for an audited session through the Configure UI Logging checkbox.

using EdMoza.AvaloniaUI.ViewModels;
using System.Text.Json;

namespace EdMoza.AvaloniaUI.Tests;

public class ConfigLoggingDefaultsTests
{
    [Fact]
    public void Default_Logging_Level_Is_Quiet_Warn()
    {
        var config = new Config();
        Assert.Equal("warn", config.Logging.Level);
    }

    [Fact]
    public void Default_Logging_Retains_A_Bridge_Log_Path()
    {
        var config = new Config();
        Assert.Contains("bridge.log", config.Logging.File);
        Assert.True(config.Logging.MaxBytes > 0);
    }

    [Fact]
    public void Default_Logging_TraceAdapterSuccesses_Is_False()
    {
        // t_97efa630: the adapter-trace '-> OK' line must stay OFF by default so
        // a fresh config keeps the quiet adapter-trace.log (only FAILs write).
        var config = new Config();
        Assert.False(config.Logging.TraceAdapterSuccesses);
    }

    [Fact]
    public void Config_Missing_TraceAdapterSuccesses_Key_Defaults_False()
    {
        // t_97efa630 acceptance: an EXISTING config that lacks the key (every
        // config saved before this feature) must load with the quiet default,
        // never flip on and flood adapter-trace.log.
        var json = """{ "configSchemaVersion": 1, "logging": { "file": "bridge.log", "level": "warn", "maxBytes": 1048576, "backupCount": 3 } }""";
        var cfg = Config.FromPersistedJson(json, out _);
        Assert.False(cfg.Logging.TraceAdapterSuccesses);
    }

    [Fact]
    public void TraceAdapterSuccesses_Round_Trips_Through_Json()
    {
        // t_97efa630 round-trip (config layer): the flag serializes under
        // logging.traceAdapterSuccesses and comes back as the operator set it.
        var config = new Config();
        config.Logging = new LoggingConfig(config.Logging.File, config.Logging.Level,
            config.Logging.MaxBytes, config.Logging.BackupCount, TraceAdapterSuccesses: true);
        var json = JsonSerializer.Serialize(config);
        Assert.Contains("\"traceAdapterSuccesses\":true", json);

        var loaded = Config.FromPersistedJson(json, out _);
        Assert.True(loaded.Logging.TraceAdapterSuccesses);
    }
}
