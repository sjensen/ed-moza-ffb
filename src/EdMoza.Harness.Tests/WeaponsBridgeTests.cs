using EdMoza.Harness.Engine;
using EdMoza.Harness.Weapons;

namespace EdMoza.Harness.Tests;

/// <summary>
/// W10 (t_79621b29): the harness side of the weapons seam — enabled:false starts
/// nothing (no thread, no handle, zero log noise), a missing weapons assembly is
/// one clear line, and an enabled start emits the operator's one ACTIVE line.
/// The weapons side (module-initializer registration + real runtime behavior) is
/// covered in EdMoza.Weapons.Tests; here the starter is a fake so the harness
/// contract is exercised deterministically without the weapons assembly.
/// </summary>
public class WeaponsBridgeTests
{
    private static EffectEngine NewEngine() => new(() => 1.0);

    private sealed class FakeDisposable : IDisposable
    {
        public int Disposed;
        public void Dispose() => Disposed++;
    }

    [Fact]
    public void Disabled_ReturnsNull_NoLogs_StarterNotInvoked()
    {
        int calls = 0;
        WeaponsBridge.Starter = (_, _, _) => { calls++; return null; };
        try
        {
            var log = new List<string>();
            var status = WeaponsBridge.TryStart(new WeaponsConfig(Enabled: false), NewEngine(), log.Add);
            Assert.Null(status);       // silent-at-info: exactly today's startup
            Assert.Empty(log);
            Assert.Equal(0, calls);    // nothing constructed: no thread, no handle
        }
        finally { WeaponsBridge.Starter = null; }
    }

    [Fact]
    public void NullSection_ReturnsNull_Silent()
    {
        WeaponsBridge.Starter = (_, _, _) => throw new InvalidOperationException("must not be called");
        try
        {
            var log = new List<string>();
            var status = WeaponsBridge.TryStart(null, NewEngine(), log.Add);
            Assert.Null(status);
            Assert.Empty(log);
        }
        finally { WeaponsBridge.Starter = null; }
    }

    [Fact]
    public void Enabled_AssemblyMissing_LogsOneLine_ReturnsNull()
    {
        var empty = Path.Combine(Path.GetTempPath(), "edmoza-w10-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(empty);
        WeaponsBridge.Starter = null;
        WeaponsBridge.ProbeOverride = new[] { Path.Combine(empty, "EdMoza.Weapons.dll") };
        try
        {
            var log = new List<string>();
            var status = WeaponsBridge.TryStart(new WeaponsConfig(Enabled: true), NewEngine(), log.Add);
            Assert.Null(status);
            Assert.Single(log);
            Assert.StartsWith("weapons: enabled but no EdMoza.Weapons.dll found", log[0]);
        }
        finally
        {
            WeaponsBridge.ProbeOverride = null;
            WeaponsBridge.Starter = null;
        }
    }

    [Fact]
    public void Enabled_StarterThrows_LogsOneLine_ReturnsNull_NeverThrows()
    {
        WeaponsBridge.Starter = (_, _, _) => throw new InvalidOperationException("boom");
        try
        {
            var log = new List<string>();
            var status = WeaponsBridge.TryStart(new WeaponsConfig(Enabled: true), NewEngine(), log.Add);
            Assert.Null(status);
            Assert.Single(log);
            Assert.Contains("start failed", log[0]);
        }
        finally { WeaponsBridge.Starter = null; }
    }

    [Fact]
    public void Enabled_WithStarter_EmitsActiveLineWithShipCueTap()
    {
        var disposable = new FakeDisposable();
        WeaponsBridge.Starter = (section, engine, log) =>
            new WeaponsStartStatus(true, "Krait Mk II", section.CueMap, @"C:\tap\tap.log", disposable);
        try
        {
            var log = new List<string>();
            var status = WeaponsBridge.TryStart(new WeaponsConfig(Enabled: true), NewEngine(), log.Add);
            Assert.NotNull(status);
            Assert.True(status!.Active);
            var line = Assert.Single(log);   // the ONE startup line the operator greps
            Assert.Equal("weapons: ACTIVE ship=Krait Mk II cue=data/cue-map-20261219.json tap=C:\\tap\\tap.log", line);

            status.Runtime!.Dispose();       // shutdown: dispose exactly once, no throw
            Assert.Equal(1, disposable.Disposed);
        }
        finally { WeaponsBridge.Starter = null; }
    }

    [Fact]
    public void Enabled_InertStatus_NoActiveLine()
    {
        // A runtime that started but is inert (bad cue map) already logged its OWN
        // one clear line; the seam must not add a second one.
        WeaponsBridge.Starter = (_, _, _) =>
            new WeaponsStartStatus(false, null, "data/bad.json", "tap", null);
        try
        {
            var log = new List<string>();
            var status = WeaponsBridge.TryStart(new WeaponsConfig(Enabled: true), NewEngine(), log.Add);
            Assert.NotNull(status);
            Assert.False(status!.Active);
            Assert.Empty(log);
        }
        finally { WeaponsBridge.Starter = null; }
    }

    [Fact]
    public void ProbeCandidates_IncludeEnvColocatedAndRepoLayouts()
    {
        var candidates = WeaponsBridge.ProbeCandidates().ToList();
        // EDMOZA_WEAPONS_DLL is not set in the test env; colocated + repo-relative probes exist.
        Assert.Contains(candidates, p => p.EndsWith(Path.Combine("EdMoza.Weapons.dll"), StringComparison.Ordinal));
        Assert.Contains(candidates, p => p.Replace('\\', '/').Contains("src/EdMoza.Weapons/bin/"));
    }
}
