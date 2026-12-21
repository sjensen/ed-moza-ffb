using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// t_6da02fdb item 4: a cue family with no planning recipe must be REPORTED AS UNMAPPED, never
/// guessed. Before this test, <see cref="VoicePlan.Plan"/> fell through to a "no recipe for family
/// ... default impulse used" command, so a family nobody had measured still reached the stick with
/// an invented 15/120 ms envelope. The operator cannot tell an invented cue from a measured one -
/// which is exactly the failure mode the map's evidence rule exists to prevent.
/// </summary>
public class VoicePlanUnmappedTests
{
    private static WeaponHit Fired(string family, uint id = 777)
        => new(1000, id, 1, "weapon_" + family + "_medium", family, "medium", "post", 0.5, "fired");

    /// <summary>
    /// A map whose FAMILY no recipe covers (the shipped table stops at the measured families). The
    /// voice is a real catalog voice so the runtime installs it and starts: the only thing wrong
    /// with this cue is that nobody measured how the family should feel.
    /// </summary>
    private const string UnknownFamilyCueMap = """
{
  "game_version": "test-unmapped-family",
  "source": "derived",
  "captured_at": "2026-12-21T00:00:00Z",
  "cues": [
    { "event_id": 777, "family": "mining_laser", "size": "medium", "voice": "weapon_pulse_medium", "kind": "post", "magnitude": 0.5, "evidence": "unmapped-family-test" }
  ],
  "ignored": []
}
""";

    [Fact]
    public void Plan_ForAFamilyWithNoRecipe_ReturnsNoCommand()
    {
        // No plan means no invented envelope: the caller must report, not guess.
        Assert.Null(VoicePlan.Plan(Fired("mining_laser")));
        Assert.False(VoicePlan.IsMapped("mining_laser"));
    }

    [Fact]
    public void Plan_ForEveryShippedFamily_StillReturnsACommand()
    {
        // The guard above must not eat real families: every family in the shipped map plans.
        string[] shipped =
        {
            "beam", "pulse", "burst", "multicannon", "cannon", "cannon_feed",
            "frag", "plasma", "rail", "rail_charge", "missile", "repeater",
        };
        foreach (var family in shipped)
        {
            Assert.True(VoicePlan.IsMapped(family), $"'{family}' is a shipped family and must plan");
            Assert.NotNull(VoicePlan.Plan(Fired(family)));
        }
    }

    [Fact]
    public void Runtime_UnknownFamilyReachesTheUnmappedReport_AndNeverTheSink()
    {
        // End to end: a map that names a family with no recipe must produce ZERO haptic commands and
        // ONE unmapped-report row carrying the family, so Diagnostics shows the operator what is
        // missing instead of the stick playing a made-up thump.
        var sandbox = TestRepo.Sandbox(
            "unmapped-family",
            cueMap: UnknownFamilyCueMap,
            tapName: "tap.log",
            tapLines: new[] { TestRepo.TapLine(1, 1000, 777, 42) });

        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),   // absent: no fit, the map is trusted as-is
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            StartAtTail = false,
            ManualStep = true,
        };

        var engine = TestRepo.NewEngine();
        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Assert.IsType<WeaponsRuntime>(
            WeaponsRuntime.TryStart(options, engine, sink, log.Add));

        runtime.Step();

        Assert.Empty(sink.Entries);            // nothing reached the stick
        Assert.Equal(0, runtime.CommandCount); // no command counted, no force implied

        var row = Assert.Single(runtime.UnmappedReport);
        Assert.Equal(777u, row.Id);
        Assert.Equal("mining_laser", row.Family);
        Assert.Contains("id=777", row.RawTapLine);   // the exact tap line is retained for the report
        Assert.Equal(1, row.Occurrences);
        Assert.Equal(1, runtime.UnattributedUnmapped);
    }

    [Fact]
    public void Runtime_UnknownFamilyIsCountedOncePerId_NotPerShot()
    {
        // Repeat sightings fold into the same row (the report dedupes by event id), so a family nobody
        // has measured floods neither the panel nor the log.
        var sandbox = TestRepo.Sandbox(
            "unmapped-family-repeat",
            cueMap: UnknownFamilyCueMap,
            tapName: "tap.log",
            tapLines: new[]
            {
                TestRepo.TapLine(1, 1000, 777, 42),
                TestRepo.TapLine(2, 2000, 777, 42),
                TestRepo.TapLine(3, 3000, 777, 42),
            });

        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            StartAtTail = false,
            ManualStep = true,
        };

        var sink = new RecordingSink();
        var log = new List<string>();
        using var runtime = Assert.IsType<WeaponsRuntime>(
            WeaponsRuntime.TryStart(options, TestRepo.NewEngine(), sink, log.Add));

        runtime.Step();

        Assert.Empty(sink.Entries);
        var row = Assert.Single(runtime.UnmappedReport);
        Assert.Equal(3, row.Occurrences);
        Assert.Equal(3, runtime.UnattributedUnmapped);
    }
}
