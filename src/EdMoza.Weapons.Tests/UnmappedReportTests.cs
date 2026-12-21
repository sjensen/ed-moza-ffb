using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// t_8f138f68: the unmapped-event report. The live runtime must report each DISTINCT unmapped
/// event id with its first-seen wall clock and the exact raw tap line that produced the first
/// sighting; repeats of the same id fold into the row's occurrence count instead of adding a
/// second row, and the aggregate counter keeps counting every occurrence (dups included).
/// Everything is driven by hand (ManualStep) against synthetic tap lines — no game, no hardware.
/// </summary>
public class UnmappedReportTests
{
    private static WeaponsRuntimeOptions Options(string sandbox, bool enabled = true)
        => new()
        {
            Enabled = enabled,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            StartAtTail = false, // read the whole (synthetic) capture
            ManualStep = true,  // the test drives the drain
        };

    private static WeaponsRuntime Start(string sandbox, List<string> log)
        => Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(
            Options(sandbox), TestRepo.NewEngine(), new RecordingSink(), log.Add));

    /// <summary>A sandbox with the synthetic map + anaconda fit + the given tap lines.</summary>
    private static string SandboxWith(params string[] tapLines)
        => TestRepo.Sandbox(
            "unmapped-report",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log",
            tapLines: tapLines);

    [Fact]
    public void UnmappedEvents_DistinctIdsDeduped_WithFirstSeenAndRawLine()
    {
        // Two unmapped ids, each sighted TWICE, plus one mapped id (101 / pulse) in between.
        // The mapped event must fire normally and never appear in the report.
        var first999 = TestRepo.TapLine(1, 1000, 999, 100);
        var dup999 = TestRepo.TapLine(2, 1010, 999, 200);
        var first1000 = TestRepo.TapLine(3, 1020, 1000, 300);
        var dup1000 = TestRepo.TapLine(4, 1030, 1000, 400);
        var mapped = TestRepo.TapLine(5, 1040, 101, 500);
        var sandbox = SandboxWith(first999, dup999, first1000, dup1000, mapped);

        var log = new List<string>();
        using var runtime = Start(sandbox, log);
        runtime.Step(); // one drain over the whole capture

        var snap = runtime.SnapshotStatus();

        // Aggregate counter: all four unmapped occurrences, duplicates included.
        Assert.Equal(4, snap.Unmapped);
        Assert.Equal(1, snap.ShotsSeen); // the mapped pulse fired once — unmapped events are not shots

        // Report: two DISTINCT rows, no duplicate rows, in first-seen order (999 before 1000).
        var report = snap.UnmappedEvents;
        Assert.Equal(2, report.Count);
        Assert.Equal(new[] { 999u, 1000u }, report.Select(r => r.Id).ToArray());

        var a = report[0];
        Assert.Equal(999u, a.Id);
        Assert.Equal(string.Empty, a.Family); // unmapped => family not attributable (reads "(unknown)")
        Assert.Equal(first999, a.RawTapLine); // the FIRST sighting's line, not the repeat's
        Assert.Equal(2, a.Occurrences);
        Assert.NotEqual(default, a.FirstSeenUtc);
        Assert.True(a.LastSeenUtc >= a.FirstSeenUtc, "last-seen must not precede first-seen");

        var b = report[1];
        Assert.Equal(1000u, b.Id);
        Assert.Equal(first1000, b.RawTapLine);
        Assert.Equal(2, b.Occurrences);

        // The report can never display a state the runtime did not report: occurrences sum to the
        // aggregate counter, and every row is a distinct id.
        Assert.Equal(snap.Unmapped, report.Sum(r => r.Occurrences));
        Assert.Equal(report.Count, report.Select(r => r.Id).Distinct().Count());
        Assert.DoesNotContain(report, r => r.Id == 101);
    }

    [Fact]
    public void RepeatSightings_FoldIntoRow_FirstSeenAndRawLineStayPinned()
    {
        var first999 = TestRepo.TapLine(1, 1000, 999, 100);
        var sandbox = SandboxWith(first999);
        var tapPath = Path.Combine(sandbox, "tap.log");

        var log = new List<string>();
        using var runtime = Start(sandbox, log);
        runtime.Step(); // sees id 999 once

        var before = Assert.Single(runtime.SnapshotStatus().UnmappedEvents);
        Assert.Equal(1, before.Occurrences);

        // More sightings of BOTH existing ids + one brand-new id, appended after the first drain.
        File.AppendAllText(tapPath,
            TestRepo.TapLine(2, 2000, 999, 100) + "\n" +
            TestRepo.TapLine(3, 2010, 1000, 300) + "\n" +
            TestRepo.TapLine(4, 2020, 999, 100) + "\n");
        runtime.Step();

        var snap = runtime.SnapshotStatus();
        Assert.Equal(4, snap.Unmapped); // 1 first + 2 repeats of 999 + 1 new id (1000)

        // Still one row per distinct id — repeats never add rows.
        Assert.Equal(2, snap.UnmappedEvents.Count);

        var after = Assert.Single(snap.UnmappedEvents, r => r.Id == 999);
        Assert.Equal(before.FirstSeenUtc, after.FirstSeenUtc);   // first-seen is pinned by the first sighting
        Assert.Equal(before.RawTapLine, after.RawTapLine);       // as is the raw line
        Assert.Equal(before.Occurrences + 2, after.Occurrences); // both repeats folded into the count
        Assert.True(after.LastSeenUtc >= before.LastSeenUtc);

        var fresh = Assert.Single(snap.UnmappedEvents, r => r.Id == 1000);
        Assert.Equal(1000u, fresh.Id);
        Assert.Equal(1, fresh.Occurrences);
        Assert.False(string.IsNullOrWhiteSpace(fresh.RawTapLine));
    }

    [Fact]
    public void ResetCounters_ClearsReport_WithTheAggregateCounter()
    {
        var sandbox = SandboxWith(
            TestRepo.TapLine(1, 1000, 999, 100),
            TestRepo.TapLine(2, 1010, 1000, 300));

        var log = new List<string>();
        using var runtime = Start(sandbox, log);
        runtime.Step();

        Assert.NotEmpty(runtime.SnapshotStatus().UnmappedEvents);
        Assert.Equal(2, runtime.SnapshotStatus().Unmapped);

        runtime.ResetCounters();

        var snap = runtime.SnapshotStatus();
        Assert.Equal(0, snap.Unmapped);
        Assert.Empty(snap.UnmappedEvents); // the report tracks the live session, like the counters
    }

    [Fact]
    public void NoUnmappedEvents_ReportIsEmpty_CountZero()
    {
        // Only mapped ids (101 pulse, 201 beam pair): nothing unmapped, nothing to report.
        var sandbox = SandboxWith(
            TestRepo.TapLine(1, 1000, 101, 100),
            TestRepo.TapLine(2, 1010, 201, 300, TapEvent.KindStart),
            TestRepo.TapLine(3, 1020, 201, 300, TapEvent.KindPost));

        var log = new List<string>();
        using var runtime = Start(sandbox, log);
        runtime.Step();

        var snap = runtime.SnapshotStatus();
        Assert.Equal(0, snap.Unmapped);
        Assert.Empty(snap.UnmappedEvents);
    }
}
