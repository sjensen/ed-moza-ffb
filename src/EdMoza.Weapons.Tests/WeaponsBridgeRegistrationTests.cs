using System.Reflection;
using EdMoza.Harness.Weapons;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// W10 (t_79621b29): the weapons side of the harness-CLI seam. These tests go
/// through <see cref="WeaponsBridge.TryStart"/> so they exercise the REAL chain
/// the CLI uses: probe -> load this assembly -> module initializer self-registers
/// the starter -> the real WeaponsRuntime starts. The harness side of the
/// contract (assembly probing, one-line logging, dispose) is covered in
/// EdMoza.Harness.Tests with a fake starter.
/// </summary>
public class WeaponsBridgeRegistrationTests
{
    [Fact]
    public void ModuleInitializer_RegistersStarter_WhenAssemblyLoads()
    {
        // Reading WeaponsBridge.Starter (a harness type) never forces THIS assembly
        // to load, so the initializer may not have run yet — load it explicitly,
        // exactly as the seam's probe path does.
        Assembly.LoadFrom(typeof(WeaponsRuntime).Assembly.Location);
        Assert.NotNull(WeaponsBridge.Starter);
    }

    [Fact]
    public void DisabledSection_ReturnsNull_NoThreadsNoHandles()
    {
        var log = new List<string>();
        // enabled:false short-circuits BEFORE any assembly load or IO — the card's
        // "constructing the app path starts no runtime" case through the real seam.
        var status = WeaponsBridge.TryStart(new WeaponsConfig(Enabled: false), TestRepo.NewEngine(), log.Add);
        Assert.Null(status);
        Assert.Empty(log);                   // silent at info
    }

    [Fact]
    public void ToOptions_MapsSectionVerbatim()
    {
        var opts = WeaponsBridgeRegistration.ToOptions(new WeaponsConfig(
            Enabled: true, TapLog: @"C:\tap\tap.log", JournalDir: @"C:\journal", CueMap: "data/custom.json",
            LocalRadiusM: 12f));

        Assert.True(opts.Enabled);
        Assert.Equal(@"C:\tap\tap.log", opts.TapLogPath);
        Assert.Equal(@"C:\journal", opts.JournalDir);
        Assert.Equal("data/custom.json", opts.CueMapPath);
        Assert.Equal(12f, opts.LocalRadiusM); // t_e279e9ee: R2.1 radius is configurable
        Assert.True(opts.StartAtTail);       // live default: never replay pre-bridge history
        Assert.False(opts.ManualStep);       // the live reactor runs, not manual stepping
        // Default when the section omits it stays the documented R2.1 value.
        Assert.Equal(AttributionGate.LocalRadiusM,
            WeaponsBridgeRegistration.ToOptions(new WeaponsConfig(Enabled: true)).LocalRadiusM);
    }

    [Fact]
    public void UnreadableCueMap_ThroughSeam_Inert_NoThreads_OneLogLine()
    {
        // The card's "invalid cueMap path -> disabled + one log" through the REAL
        // seam: the runtime is created but inert (no reactor thread is ever
        // started) and exactly ONE line is emitted. The bridge keeps running.
        var log = new List<string>();
        var missing = Path.Combine(TestRepo.TempDir("w10-badmap"), "missing.json");
        var section = new WeaponsConfig(Enabled: true, CueMap: missing);

        var status = WeaponsBridge.TryStart(section, TestRepo.NewEngine(), log.Add);

        Assert.NotNull(status);
        Assert.False(status!.Active);        // started but inert: haptics off
        // Exactly ONE clear line names the failure (the standard "runtime
        // starting" line precedes it; the bridge must not add any more).
        var failureLines = log.Where(l => l.Contains("unreadable")).ToList();
        var line = Assert.Single(failureLines);
        Assert.Contains("weapon haptics off", line);

        status.Runtime!.Dispose();           // safe on an inert runtime; never throws
    }
}
