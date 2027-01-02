using EdMoza.Harness.Weapons;

namespace EdMoza.Harness.Tests;

/// <summary>
/// W10 (t_79621b29): the bridge config loader — the weapons section of the SAME
/// config.json the GUI reads. enabled true/false, blank vs explicit paths, and
/// every failure mode (missing file, malformed JSON, absent section) with the
/// one-clear-line rule.
/// </summary>
public class BridgeConfigFileTests
{
    private static string TempFile(string json)
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-w10-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void EnabledTrue_ParsesSection()
    {
        var cfg = BridgeConfigFile.Load(TempFile(
            """{"weapons":{"enabled":true,"tapLog":"C:\\tap\\tap.log","journalDir":"C:\\journal","cueMap":"data/custom.json"}}"""));
        Assert.NotNull(cfg);
        Assert.True(cfg!.Enabled);
        Assert.Equal(@"C:\tap\tap.log", cfg.TapLog);
        Assert.Equal(@"C:\journal", cfg.JournalDir);
        Assert.Equal("data/custom.json", cfg.CueMap);
    }

    [Fact]
    public void EnabledFalse_DefaultsApply()
    {
        var cfg = BridgeConfigFile.Load(TempFile("""{"weapons":{"enabled":false}}"""));
        Assert.NotNull(cfg);
        Assert.False(cfg!.Enabled);
        Assert.Equal("", cfg.TapLog);        // blank = %LOCALAPPDATA%\EDMozaTap\tap.log at runtime
        Assert.Equal("", cfg.JournalDir);    // blank = Saved Games default at runtime
        Assert.Equal("data/cue-map-20261219.json", cfg.CueMap);
    }

    [Fact]
    public void BlankVsExplicitPaths_Preserved()
    {
        var cfg = BridgeConfigFile.Load(TempFile("""{"weapons":{"enabled":true}}"""));
        Assert.NotNull(cfg);
        Assert.True(cfg!.Enabled);
        Assert.Equal("", cfg.TapLog);
        Assert.Equal("", cfg.JournalDir);
        Assert.Equal("data/cue-map-20261219.json", cfg.CueMap);   // the shipped default
    }

    // The GUI and the CLI read the SAME config.json, so a `weapons:` section that omits
    // `enabled` must mean the same thing in both bridges. The GUI record defaults it ON
    // (operator directive 2027-01-01), so the CLI's view of the section must too — this
    // was a real split (GUI ON / CLI OFF) while this record still said "false" under a
    // doc claiming it "mirrors ... exactly".
    [Fact]
    public void OmittedEnabled_Reads_On_Like_The_Gui()
    {
        var cfg = BridgeConfigFile.Load(TempFile("""{"weapons":{"cueMap":"data/custom.json"}}"""));
        Assert.NotNull(cfg);
        Assert.True(cfg!.Enabled, "a weapons section with no 'enabled' must read ON in the CLI too");
        Assert.Equal("data/custom.json", cfg.CueMap);
        Assert.True(new WeaponsConfig().Enabled);   // the record default itself
    }

    [Fact]
    public void MissingFile_ReturnsNull_Silent()
    {
        var log = new List<string>();
        var cfg = BridgeConfigFile.Load(
            Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N") + ".json"), log.Add);
        Assert.Null(cfg);
        Assert.Empty(log);   // no config at all = today's silent default
    }

    [Fact]
    public void AbsentWeaponsKey_ReturnsNull_Silent()
    {
        var log = new List<string>();
        var cfg = BridgeConfigFile.Load(TempFile("""{"telemetryDir":"%USERPROFILE%\\Saved Games\\x"}"""), log.Add);
        Assert.Null(cfg);
        Assert.Empty(log);
    }

    [Fact]
    public void MalformedJson_LogsOneLine_ReturnsNull()
    {
        var log = new List<string>();
        var cfg = BridgeConfigFile.Load(TempFile("{ this is not json"), log.Add);
        Assert.Null(cfg);
        Assert.Single(log);
        Assert.Contains("not valid JSON", log[0]);
        Assert.Contains("weapons off", log[0]);
    }

    [Fact]
    public void UnreadableFile_LogsOneLine_ReturnsNull()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-w10-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        File.WriteAllText(path, "{}");
        // A directory in the file's place is unreadable as a file — deterministic on every OS.
        var blocker = Path.Combine(dir, "blocked.json");
        Directory.CreateDirectory(blocker);
        var log = new List<string>();
        var cfg = BridgeConfigFile.Load(blocker, log.Add);
        Assert.Null(cfg);
        Assert.Single(log);
        Assert.Contains("unreadable", log[0]);
    }

    [Fact]
    public void ExplicitPath_Wins_OverEnvAndCwd()
    {
        var cfgPath = TempFile("""{"weapons":{"enabled":true}}""");
        var resolved = BridgeConfigFile.ResolveConfigPath(cfgPath, cwd: "/elsewhere", envRoot: "/envroot");
        Assert.Equal(cfgPath, resolved);
    }

    [Fact]
    public void EnvRoot_Wins_OverWritableCwd()
    {
        var resolved = BridgeConfigFile.ResolveConfigPath(null, cwd: "/tmp", envRoot: "/envroot", writableProbe: _ => true);
        Assert.Equal(Path.Combine("/envroot", "config.json"), resolved);
    }

    [Fact]
    public void WritableCwd_Used_OverLocalAppData()
    {
        var resolved = BridgeConfigFile.ResolveConfigPath(null, cwd: "/tmp", envRoot: null, localAppData: "/la", writableProbe: _ => true);
        Assert.Equal(Path.Combine("/tmp", "config.json"), resolved);
    }

    [Fact]
    public void ReadOnlyCwd_FallsBackToLocalAppData()
    {
        var resolved = BridgeConfigFile.ResolveConfigPath(null, cwd: "/ro", envRoot: null, localAppData: "/la", writableProbe: _ => false);
        Assert.Equal(Path.Combine("/la", "EDMozaBridge", "config.json"), resolved);
    }
}
