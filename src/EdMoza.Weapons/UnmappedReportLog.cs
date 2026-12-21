namespace EdMoza.Weapons;

/// <summary>
/// A consistent read of the live unmapped report, taken under the report's lock so a reader can
/// never observe a half-mutated collection (the 2026-12-21 QA failure: enumerating the live
/// dictionary threw ArgumentException out of <c>SnapshotStatus()</c> and silently killed the
/// weapons panel refresh under unmapped traffic).
/// </summary>
/// <param name="Entries">The retained rows, oldest first-seen first (ties by id).</param>
/// <param name="DistinctIds">Distinct unmapped ids this session has recorded (retained + evicted).</param>
/// <param name="Evicted">Rows the cap has dropped — the report is truncated when this is non-zero.</param>
public sealed record UnmappedReportSnapshot(
    IReadOnlyList<UnmappedReportEntry> Entries,
    int DistinctIds,
    int Evicted);

/// <summary>
/// The live runtime's BOUNDED unmapped-event report: one row per distinct unmapped event id, capped
/// at <see cref="Capacity"/> rows — the sibling of <see cref="RefusalLog"/> and deliberately built
/// the same way (one lock, oldest-dropped).
///
/// <para><b>Ordering.</b> <see cref="Snapshot"/> reports rows by first-seen wall clock, ties broken
/// by id — the same order the report has always published. Rows are stored in arrival order and
/// ordered on read, so a repeat sighting can never re-sort the report.</para>
///
/// <para><b>Eviction policy.</b> The report keeps the <see cref="Capacity"/> most recent distinct
/// ids by FIRST-SEEN. When a new distinct id arrives and the report is already full, the single row
/// with the oldest first-seen (ties: lowest id) is evicted and
/// <see cref="UnmappedReportSnapshot.Evicted"/> increments, so the truncation is always visible to
/// the operator — no id disappears silently. A re-sighting of a still-retained id is NOT a new row:
/// it only bumps that row's occurrence count and last-seen clock, leaving first-seen (and therefore
/// the ordering) pinned, so it can never re-sort the report or evict anything.</para>
///
/// <para><b>Capacity = 10</b> because the requirement that owns this report — PRD URI-4,
/// "last 10 unmapped IDs" — names ten. (<see cref="RefusalLog"/> keeps 50; that is a different
/// feed with a different requirement, not a second convention for this one.)</para>
///
/// <para><b>Aggregate counting is NOT bounded by this cap.</b> The occurrence total shown next to
/// the report is the engine's own <c>Unmapped</c> counter, which counts every occurrence including
/// ids whose row has been evicted. <see cref="UnmappedReportSnapshot.DistinctIds"/> is the number of
/// rows this session has created (an id evicted and then seen again is a new row, because the
/// report no longer remembers it) — bounded memory means the report cannot keep a set of every id
/// it has ever seen.</para>
///
/// <para><b>Lifetime.</b> Per runtime session: in-memory only, cleared on runtime start and by
/// <see cref="Clear"/>, exactly like the counters. Nothing is persisted and nothing survives a
/// restart, because the runtime only reports what it actually observed.</para>
/// </summary>
public sealed class UnmappedReportLog
{
    /// <summary>How many distinct unmapped ids the report keeps (the last N by first-seen).</summary>
    public const int Capacity = 10;

    private readonly object _gate = new();
    private readonly List<UnmappedReportEntry> _entries = new(Capacity);   // arrival order; ordered on read
    private readonly Dictionary<uint, int> _index = new(Capacity);         // id -> position in _entries
    private int _distinct;   // rows created this session (retained + evicted)
    private int _evicted;    // rows the cap dropped

    /// <summary>
    /// Fold one unmapped sighting into the report. A new id appends a row (evicting the oldest
    /// first-seen row when full); a repeat id only bumps that row's count and last-seen.
    /// </summary>
    public void Record(uint id, string family, string rawLine, DateTime seenUtc)
    {
        lock (_gate)
        {
            if (_index.TryGetValue(id, out var at))
            {
                var existing = _entries[at];
                _entries[at] = existing with
                {
                    Occurrences = existing.Occurrences + 1,
                    LastSeenUtc = seenUtc,
                    // A later sighting may be the one that can name the family (an id whose family
                    // has no measured envelope is reported here); never blank a known one.
                    Family = existing.Family.Length > 0 ? existing.Family : family,
                };
                return;
            }

            if (_entries.Count >= Capacity)
            {
                _entries.RemoveAt(OldestPosition());
                _evicted++;
                Reindex();
            }

            _entries.Add(new UnmappedReportEntry(id, family, seenUtc, rawLine, 1, seenUtc));
            _index[id] = _entries.Count - 1;
            _distinct++;
        }
    }

    /// <summary>
    /// A consistent copy of the retained rows (first-seen order, ties by id) plus the session's
    /// distinct/evicted totals.
    /// </summary>
    public UnmappedReportSnapshot Snapshot()
    {
        lock (_gate)
        {
            var ordered = _entries
                .OrderBy(r => r.FirstSeenUtc)
                .ThenBy(r => r.Id)
                .ToArray();
            return new UnmappedReportSnapshot(ordered, _distinct, _evicted);
        }
    }

    /// <summary>Empty the report and its totals. Never touches engine, guard or scheduler state.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _index.Clear();
            _distinct = 0;
            _evicted = 0;
        }
    }

    /// <summary>
    /// Position of the row with the oldest first-seen (ties: lowest id) — the eviction victim.
    /// Scan, not "head of list", so the policy holds even if sightings arrive out of clock order.
    /// </summary>
    private int OldestPosition()
    {
        int oldest = 0;
        for (int i = 1; i < _entries.Count; i++)
        {
            var candidate = _entries[i];
            var best = _entries[oldest];
            if (candidate.FirstSeenUtc < best.FirstSeenUtc ||
                (candidate.FirstSeenUtc == best.FirstSeenUtc && candidate.Id < best.Id))
            {
                oldest = i;
            }
        }
        return oldest;
    }

    /// <summary>Rebuild the id -> position index after a row was evicted.</summary>
    private void Reindex()
    {
        _index.Clear();
        for (int i = 0; i < _entries.Count; i++) _index[_entries[i].Id] = i;
    }
}
