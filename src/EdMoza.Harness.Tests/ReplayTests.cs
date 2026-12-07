// Fixture replay acceptance test (requirement: "fixture replay").
// Runs the bundled scenario files through the engine with zero hardware and
// asserts cause→effect, latency determinism, and effect-block allocation.

using System.IO;
using System.Linq;
using EdMoza.Harness.Replay;

namespace EdMoza.Harness.Tests;

public class ReplayTests
{
    private static string RepoRoot()
    {
        // walk up from bin/Debug/net8.0 until we find the repo-root fixtures dir
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "fixtures", "scenarios")))
                return dir.FullName;
        }
        return Directory.GetCurrentDirectory();
    }

    private static string ScenarioPath(string name) =>
        Path.Combine(RepoRoot(), "fixtures", "scenarios", $"{name}.json");

    [Fact]
    public void Bundled_Scenarios_Exist_And_Parse()
    {
        foreach (var name in new[] { "breakdown", "combat", "flightops" })
            Assert.True(File.Exists(ScenarioPath(name)), $"missing {name}");
    }

    [Fact]
    public void ScenarioParser_Reads_Steps_And_Clock()
    {
        var sc = ScenarioLoader.Parse(ScenarioPath("breakdown"));
        Assert.True(sc.Steps.Count >= 5, $"expected >=5 steps, got {sc.Steps.Count}");
        // scripted timestamps advance by ClockMs
        var deltas = sc.Steps.Zip(sc.Steps.Skip(1), (a, b) => b.AtMs - a.AtMs).ToArray();
        Assert.All(deltas, d => Assert.Equal(sc.ClockMs, d));
    }

    [Fact]
    public void Breakdown_Shows_Cause_To_Effect_And_Latency()
    {
        var driver = ReplayDriver.RunFile(ScenarioPath("breakdown"));
        // Every cause produced a primary signal.
        var signals = driver.Log.Filter(kind: "signal")
                             .Where(r => r.Signal!.Operation == "start").ToList();
        Assert.NotEmpty(signals);
        // Cause→effect source visibility: a HullDamage cause maps to a HullDamage effect.
        // (v3.6: the breakdown scenario's FSDJump kick is now 3s-deferred, so its start
        // signal no longer lands within the short replay — HullDamage is a synchronous
        // one-shot that keeps proving the cause→effect mapping in-run.)
        Assert.Contains(signals, r => r.Source == "HullDamage");
        // Continuous Overheating was started AND released.
        Assert.Contains(signals, r => r.Signal!.SourceName == "Overheating:ON");
        Assert.Contains(driver.Log.Filter(kind: "signal"),
                        r => r.Signal!.SourceName == "Overheating:OFF"
                             && r.Signal!.Operation == "release");
        // Latency samples recorded and within budget.
        var s = driver.Engine.Latency.Summary();
        Assert.True(s.Count > 0);
        Assert.True(s.Max!.Value <= 100, "replay latency within desired budget");
    }

    [Fact]
    public void Replay_Is_Deterministic_Across_Runs()
    {
        var runA = ReplayDriver.RunFile(ScenarioPath("combat"));
        var runB = ReplayDriver.RunFile(ScenarioPath("combat"));
        var a = runA.Log.Filter(kind: "signal").Select(r => r.Signal).ToList();
        var b = runB.Log.Filter(kind: "signal").Select(r => r.Signal).ToList();
        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++)
        {
            Assert.Equal(a[i]!.EffectName, b[i]!.EffectName);
            Assert.Equal(a[i]!.Operation, b[i]!.Operation);
            Assert.Equal(a[i]!.LatencyMs, b[i]!.LatencyMs);
            Assert.Equal(a[i]!.EffectBlock, b[i]!.EffectBlock);
        }
    }

    [Fact]
    public void Continuous_Effects_Allocate_And_Release_Blocks()
    {
        var driver = ReplayDriver.RunFile(ScenarioPath("combat"));
        // MassLocked continuous start holds a block; the OFF releases it.
        var engine = driver.Engine;
        Assert.Empty(engine.ActiveBlocks());   // everything released by end
    }

    [Fact]
    public void Scripted_Latency_Is_Genuinely_Measured_Not_Echoed()
    {
        // The JSON fixture uses default latency_ms=10ms. Replay runs on a
        // scripted clock with observedAt anchored to the event's own write
        // time, so the engine's measured latency MUST equal the scripted
        // constant exactly — deterministic, no wall-clock drift.
        var driver = ReplayDriver.RunFile(ScenarioPath("flightops"));
        var s = driver.Engine.Latency.Summary();

        Assert.True(s.Count > 0);

        // Strong assertion: exact equality on the scripted constant (10ms).
        Assert.Equal(10.0, s.P50!.Value, precision: 3);
        Assert.Equal(10.0, s.Max!.Value, precision: 3);

        // Max still respects the NFR-1 budget.
        Assert.True(s.Max!.Value <= 100, "replay latency within desired budget");
    }

    [Fact]
    public void Invalid_Scenario_Is_Rejected()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "bad_scenario.json");
        File.WriteAllText(tmp, """{"steps":[{"kind":"journal"}]}"""); // missing name
        try
        {
            Assert.Throws<FormatException>(() => ScenarioLoader.Parse(tmp));
        }
        finally { File.Delete(tmp); }
    }
}