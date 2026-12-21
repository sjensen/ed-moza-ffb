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

    // ---- t_3ea650e5: bounded memory ------------------------------------------------

    /// <summary>
    /// The report is BOUNDED: feeding more distinct ids than the cap keeps exactly
    /// <see cref="UnmappedReportLog.Capacity"/> rows, evicts the OLDEST first-seen rows first, and
    /// never loses the aggregate occurrence count (evicted ids still count) or the eviction total
    /// (the UI must be able to say the report was truncated).
    /// </summary>
    [Fact]
    public void Report_IsBounded_EvictsOldestFirstSeen_AndKeepsCountingEveryOccurrence()
    {
        const int cap = UnmappedReportLog.Capacity;
        const int extra = 5;                 // ids fed BEYOND the cap
        var lines = new List<string>();
        ulong seq = 1;
        long tick = 1000;
        for (int i = 0; i < cap + extra; i++)
            lines.Add(TestRepo.TapLine(seq++, tick += 10, (uint)(9000 + i), 100));

        var sandbox = SandboxWith(lines.ToArray());
        var log = new List<string>();
        using var runtime = Start(sandbox, log);
        runtime.Step();

        var snap = runtime.SnapshotStatus();

        // Row count is capped, never grows with the traffic.
        Assert.Equal(cap, snap.UnmappedEvents.Count);

        // Oldest-first-seen eviction: the retained rows are the LAST `cap` ids, in first-seen order.
        var expected = Enumerable.Range(extra, cap).Select(i => (uint)(9000 + i)).ToArray();
        Assert.Equal(expected, snap.UnmappedEvents.Select(r => r.Id).ToArray());

        // The aggregate counter still counts EVERY occurrence, evicted ids included.
        Assert.Equal(cap + extra, snap.Unmapped);

        // The truncation is surfaced, never silent: distinct ids recorded + how many were evicted.
        Assert.Equal(cap + extra, snap.UnmappedDistinctIds);
        Assert.Equal(extra, snap.UnmappedEvicted);
        Assert.Equal(snap.UnmappedDistinctIds - snap.UnmappedEvents.Count, snap.UnmappedEvicted);
    }

    /// <summary>
    /// A re-sighting of a still-retained id is a COUNT update, not a new row: it must not re-sort
    /// the report (first-seen stays pinned) and must not evict anything.
    /// </summary>
    [Fact]
    public void ReSightingOfRetainedId_KeepsFirstSeenOrder_AndEvictsNothing()
    {
        const int cap = UnmappedReportLog.Capacity;
        var lines = new List<string>();
        ulong seq = 1;
        long tick = 1000;
        for (int i = 0; i < cap; i++)
            lines.Add(TestRepo.TapLine(seq++, tick += 10, (uint)(9000 + i), 100));

        var sandbox = SandboxWith(lines.ToArray());
        var tapPath = Path.Combine(sandbox, "tap.log");
        var log = new List<string>();
        using var runtime = Start(sandbox, log);
        runtime.Step();

        var before = runtime.SnapshotStatus();
        Assert.Equal(cap, before.UnmappedEvents.Count);
        Assert.Equal(0, before.UnmappedEvicted);
        var oldest = before.UnmappedEvents[0];

        // Re-sight the OLDEST retained id (and the newest one) after the report is already full.
        File.AppendAllText(tapPath,
            TestRepo.TapLine(seq++, tick + 10, oldest.Id, 100) + "\n" +
            TestRepo.TapLine(seq++, tick + 20, before.UnmappedEvents[cap - 1].Id, 100) + "\n");
        runtime.Step();

        var after = runtime.SnapshotStatus();

        // Still full, nothing evicted, order unchanged (the re-sighted oldest row did NOT move).
        Assert.Equal(cap, after.UnmappedEvents.Count);
        Assert.Equal(0, after.UnmappedEvicted);
        Assert.Equal(before.UnmappedEvents.Select(r => r.Id).ToArray(),
                     after.UnmappedEvents.Select(r => r.Id).ToArray());

        var stillOldest = after.UnmappedEvents[0];
        Assert.Equal(oldest.Id, stillOldest.Id);
        Assert.Equal(oldest.FirstSeenUtc, stillOldest.FirstSeenUtc);   // first-seen pinned
        Assert.Equal(oldest.RawTapLine, stillOldest.RawTapLine);       // raw line pinned
        Assert.Equal(oldest.Occurrences + 1, stillOldest.Occurrences); // repeat folded in

        Assert.Equal(before.Unmapped + 2, after.Unmapped);
        Assert.Equal(cap, after.UnmappedDistinctIds);
    }

    /// <summary>
    /// CRITICAL 2 (QA t_fb56d04e): SnapshotStatus() is the UI refresh path and is documented as
    /// never throwing. A reader polling it while the reactor records unmapped events must see no
    /// exception at all, and every snapshot it sees must be internally consistent (rows ≤ cap,
    /// occurrences ≥ rows).
    /// </summary>
    [Fact]
    public void SnapshotStatus_WhileRecordingUnmapped_NeverThrows_AndStaysConsistent()
    {
        var sandbox = SandboxWith();               // empty tap log; the writer appends chunk by chunk
        var tapPath = Path.Combine(sandbox, "tap.log");
        var log = new List<string>();
        using var runtime = Start(sandbox, log);

        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        long snapshots = 0;
        int stop = 0;

        var reader = new Thread(() =>
        {
            while (Volatile.Read(ref stop) == 0)
            {
                try
                {
                    var s = runtime.SnapshotStatus();
                    Interlocked.Increment(ref snapshots);
                    if (s.UnmappedEvents.Count > UnmappedReportLog.Capacity)
                        failures.Enqueue($"rows {s.UnmappedEvents.Count} exceeds cap {UnmappedReportLog.Capacity}");
                    if (s.Unmapped < s.UnmappedEvents.Count)
                        failures.Enqueue($"occurrences {s.Unmapped} < rows {s.UnmappedEvents.Count}");
                    if (s.UnmappedEvicted < 0 || s.UnmappedDistinctIds < s.UnmappedEvents.Count)
                        failures.Enqueue($"inconsistent totals distinct={s.UnmappedDistinctIds} evicted={s.UnmappedEvicted}");
                }
                catch (Exception e)
                {
                    failures.Enqueue($"{e.GetType().Name}: {e.Message}");
                }
            }
        }) { IsBackground = true };
        reader.Start();

        const int chunks = 20, perChunk = 200;    // 4,000 distinct unmapped ids
        ulong seq = 1;
        long tick = 1000;
        try
        {
            for (int c = 0; c < chunks; c++)
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < perChunk; i++)
                    sb.Append(TestRepo.TapLine(seq++, tick += 10, (uint)(10000 + c * perChunk + i), 100)).Append('\n');
                File.AppendAllText(tapPath, sb.ToString());
                runtime.Step();
            }
        }
        finally
        {
            Volatile.Write(ref stop, 1);
            reader.Join(TimeSpan.FromSeconds(30));
        }

        Assert.True(snapshots > 0, "the reader thread never completed a snapshot");
        Assert.Empty(failures);

        var final = runtime.SnapshotStatus();
        Assert.Equal(chunks * perChunk, final.Unmapped);                                  // every occurrence counted
        Assert.Equal(UnmappedReportLog.Capacity, final.UnmappedEvents.Count);             // memory bounded
        Assert.Equal(chunks * perChunk - UnmappedReportLog.Capacity, final.UnmappedEvicted);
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

    // ---- t_3ea650e5: ordering + eviction contract (unit level, no runtime) ----------------

    /// <summary>
    /// The report's published order is first-seen wall clock, ties by id — and it holds even when
    /// sightings arrive out of clock order. Storage is arrival order, so this is what proves the
    /// read path does the ordering rather than accidentally relying on arrival.
    /// </summary>
    [Fact]
    public void Report_OrdersByFirstSeenThenId_AndARepSightingKeepsFirstSeenPinned()
    {
        var t0 = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
        var log = new UnmappedReportLog();
        log.Record(300, "", "line-300", t0.AddSeconds(30));   // arrives first, seen LAST
        log.Record(100, "", "line-100", t0.AddSeconds(10));
        log.Record(200, "", "line-200", t0.AddSeconds(10));   // ties with 100 -> lower id first

        Assert.Equal(new uint[] { 100, 200, 300 }, log.Snapshot().Entries.Select(e => e.Id).ToArray());

        // A repeat is a count update only: first-seen (and therefore the order) stays pinned.
        log.Record(300, "", "repeat-300", t0);
        var after = log.Snapshot();
        Assert.Equal(new uint[] { 100, 200, 300 }, after.Entries.Select(e => e.Id).ToArray());

        var e300 = Assert.Single(after.Entries, e => e.Id == 300);
        Assert.Equal(t0.AddSeconds(30), e300.FirstSeenUtc);
        Assert.Equal("line-300", e300.RawTapLine);   // the FIRST sighting's line, not the repeat's
        Assert.Equal(2, e300.Occurrences);
        Assert.Equal(3, after.DistinctIds);
        Assert.Equal(0, after.Evicted);
    }

    /// <summary>
    /// Eviction drops the row with the OLDEST FIRST-SEEN, not the first row that arrived. Here id 1
    /// arrives first but is seen 90 s in, so when the report overflows it is id 2 (seen 2 s in) that
    /// must go — the arrival-order shortcut would have evicted the wrong row.
    /// </summary>
    [Fact]
    public void Eviction_DropsTheEarliestFirstSeen_NotTheFirstToArrive()
    {
        var t0 = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
        var log = new UnmappedReportLog();
        log.Record(1, "", "line-1", t0.AddSeconds(90));                       // arrives first, seen last
        for (uint id = 2; id <= UnmappedReportLog.Capacity; id++)             // seen 2s..10s in
            log.Record(id, "", $"line-{id}", t0.AddSeconds(id));

        Assert.Equal(UnmappedReportLog.Capacity, log.Snapshot().Entries.Count);

        log.Record(11, "", "line-11", t0.AddSeconds(200));                    // overflow

        var snap = log.Snapshot();
        Assert.Equal(UnmappedReportLog.Capacity, snap.Entries.Count);
        Assert.DoesNotContain(snap.Entries, e => e.Id == 2);                  // earliest first-seen went
        Assert.Contains(snap.Entries, e => e.Id == 1);                        // the first arrival stayed
        Assert.Contains(snap.Entries, e => e.Id == 11);
        Assert.Equal(1, snap.Evicted);
        Assert.Equal(UnmappedReportLog.Capacity + 1, snap.DistinctIds);

        // Eviction is oldest-first-seen all the way, and the order is first-seen, not arrival:
        // ids 3..10 were seen 3s..10s, id 1 at 90s, id 11 at 200s.
        Assert.Equal(Enumerable.Range(3, 8).Select(i => (uint)i).Concat(new uint[] { 1, 11 }),
                     snap.Entries.Select(e => e.Id).ToArray());
    }
}
