// t_ed5f8a7b — VERSIONED CONFIG SCHEMA + upgrade chain. A config carried across a
// version change (the self-updater PRESERVES the operator's config) must load safely
// into a newer build: older schemas are stepped up, missing keys backfilled with code
// defaults, renamed/removed fields mapped/removed, and an unknown/future version loads
// as fresh defaults + a warning — never a crash.

using System;
using System.Text.Json;
using EdMoza.AvaloniaUI.ViewModels;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class ConfigSchemaMigrationTests
{
    private const string DefaultStateJson = @"{ ""statusPollHz"": 40, ""logging"": { ""file"": ""x.log"", ""maxBytes"": 1048576, ""backupCount"": 3 } }";

    [Fact]
    public void Current_Config_Passes_Through_Unchanged()
    {
        var json = @"{ ""configSchemaVersion"": 1, ""masterGain"": 0.8 }";
        var cfg = Config.FromPersistedJson(json, out _, out var warn);
        Assert.Equal(1, cfg.ConfigSchemaVersion);
        Assert.Equal(0.8, cfg.MasterGain);
        Assert.Null(warn);                                  // already current, no migration
    }

    [Fact]
    public void Legacy_Config_Backfills_Logging_Level_To_Warn()
    {
        // A pre-versioning config whose logging section never persisted 'level' (the
        // historical default) must pick up the current quiet-default 'warn'.
        var cfg = Config.FromPersistedJson(DefaultStateJson, out _, out var warn);
        Assert.Equal(ConfigSchemaMigrator.DefaultLogLevel, cfg.Logging.Level);
        Assert.NotNull(warn);
    }

    [Fact]
    public void Explicit_Legacy_Level_Is_Honoured_Not_Clobbered()
    {
        // A deliberate operator choice ('debug') must survive the upgrade.
        var json = @"{ ""logging"": { ""file"": ""x.log"", ""level"": ""debug"", ""maxBytes"": 1, ""backupCount"": 1 } }";
        var cfg = Config.FromPersistedJson(json, out _, out _);
        Assert.Equal("debug", cfg.Logging.Level);
    }

    [Fact]
    public void Removed_StatusPollHz_Field_Is_Dropped()
    {
        // statusPollHz was ADDED then REMOVED; the field must not linger.
        var cfg = Config.FromPersistedJson(DefaultStateJson, out _, out _);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(cfg));
        Assert.False(doc.RootElement.TryGetProperty("statusPollHz", out _),
            "the removed statusPollHz key must not survive a legacy upgrade");
    }

    [Fact]
    public void Non_Object_Voices_Reseed_From_Default_Library()
    {
        // A legacy config that persisted 'voices' as an array would break the dict-typed
        // model; the upgrade drops it so the loader re-seeds the authoritative library.
        var json = @"{ ""configSchemaVersion"": 0, ""voices"": [ 1, 2, 3 ], ""voiceBindings"": [ ""x"" ] }";
        var cfg = Config.FromPersistedJson(json, out _, out var warn);
        Assert.NotNull(cfg.Voices);
        Assert.Contains(cfg.Voices, kv => !string.IsNullOrEmpty(kv.Key));   // library re-seeded
        Assert.Empty(cfg.VoiceBindings);                                    // empty bindings default
        Assert.NotNull(warn);
    }

    [Fact]
    public void Saved_Config_Is_Stamped_With_Current_Schema()
    {
        var cfg = new Config();
        var json = JsonSerializer.Serialize(cfg);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(ConfigSchemaMigrator.CurrentSchemaVersion,
            doc.RootElement.GetProperty("configSchemaVersion").GetInt32());
    }

    [Fact]
    public void Future_Newer_Schema_Loads_Defaults_And_Warns_Never_Crashes()
    {
        // A config written by a build NEWER than this one is unreadable-by-contract;
        // we must load fresh defaults + a warning, not throw on unknown keys.
        var json = @"{ ""configSchemaVersion"": 99, ""masterGain"": 0.9, ""unknownFutureKey"": 1 }";
        var cfg = Config.FromPersistedJson(json, out bool migrated, out var warn);
        Assert.NotNull(cfg);                                    // no crash
        Assert.False(migrated);
        Assert.NotNull(warn);                                   // operator warned
        Assert.Contains("newer", warn, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ConfigSchemaMigrator.CurrentSchemaVersion, cfg.ConfigSchemaVersion);
    }

    [Fact]
    public void Corrupt_File_Is_Surfaced_As_Error_By_The_Loader_Not_A_Crash()
    {
        // A genuinely corrupt file (not merely a newer schema) is surfaced through the
        // loader's existing error path (Import sets the error banner) rather than
        // crashing the process — AND it must not be silently defaulted.
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-schemacorrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bad = Path.Combine(dir, "config.json");
            File.WriteAllText(bad, "not json {{");
            var vm = new MainViewModel(new EdMoza.Harness.Host.HarnessHost());
            vm.ImportFrom(bad);                                  // must not throw
            Assert.True(vm.HasError, "a corrupt config file must surface an import error");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Upgrade_Step_Removes_StatusPollHz_And_Stamps_Version()
    {
        // Direct chain check on the raw JSON: the removed field is gone and the schema
        // version is stamped, without touching unrelated operator keys.
        var upgraded = ConfigSchemaMigrator.Upgrade(
            @"{ ""statusPollHz"": 40, ""masterGain"": 0.5 }", out int from, out bool migrated);
        using var doc = JsonDocument.Parse(upgraded);
        Assert.Equal(0, from);
        Assert.True(migrated);
        var root = doc.RootElement;
        Assert.False(root.TryGetProperty("statusPollHz", out _));
        Assert.Equal(0.5, root.GetProperty("masterGain").GetDouble());   // untouched
        Assert.Equal(ConfigSchemaMigrator.CurrentSchemaVersion,
            root.GetProperty("configSchemaVersion").GetInt32());
    }
}