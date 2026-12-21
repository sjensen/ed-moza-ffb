using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// t_db9ab802 (R2.1 / W18): every refused tap event is explained with a reason code, the
/// event id, family, distance, event timestamp and the LocalVerified flag, and the reasons view
/// is fed only from the live runtime buffer. Covers: the R2.1 predicate codes, buffer append
/// with a bounded capacity, counts derived from the same buffer, clear (without touching engine
/// state), and that a refused event never reaches the sink (R2.1 fallback = silence).
/// </summary>
public class RefusalReasonTests
{
    private static WeaponsRuntimeOptions Options(string sandbox)
        => new()
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            StartAtTail = false,
            ManualStep = true,
        };

    private static WeaponsRuntime Start(string sandbox, RecordingSink sink)
        => Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(
            Options(sandbox), TestRepo.NewEngine(), sink, _ => { }));

    private static string RawLine(ulong seq, long tick, uint id, ulong obj, float d, uint fl,
        ushort kind = TapEvent.KindPost)
        => $"ev seq={seq} tick={tick} id={id} obj={obj} kind={kind} sem=1 d={d:0.00} az=0.00 fl={fl}";

    // ---- the enum is the display list -------------------------------------------------------

    [Fact]
    public void Every_R21_Reason_Has_A_Unique_Code_And_Is_Enumerated_By_The_Runtime_Type()
    {
        var all = Enum.GetValues<RefusalCode>();

        // R2.1's attribution predicate failures + the not-in-map refusal the card names.
        foreach (var required in new[]
                 {
                     RefusalCode.NoSpatial, RefusalCode.Far, RefusalCode.Npc,
                     RefusalCode.Duplicate, RefusalCode.Stale, RefusalCode.NotInMap,
                 })
        {
            Assert.Contains(required, all);
        }

        var codes = all.Select(RefusalCodes.Code).ToArray();
        Assert.Equal(all.Length, codes.Distinct().Count());
        Assert.All(codes, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c));
            Assert.Equal(c, c.ToUpperInvariant());
            Assert.DoesNotContain(' ', c);
        });
        Assert.Equal("NO_SPATIAL", RefusalCodes.Code(RefusalCode.NoSpatial));
        Assert.Equal("FAR", RefusalCodes.Code(RefusalCode.Far));
        Assert.Equal("NPC", RefusalCodes.Code(RefusalCode.Npc));
        Assert.Equal("DUPLICATE", RefusalCodes.Code(RefusalCode.Duplicate));
        Assert.Equal("STALE", RefusalCodes.Code(RefusalCode.Stale));
        Assert.Equal("NOT_IN_MAP", RefusalCodes.Code(RefusalCode.NotInMap));
    }

    // ---- buffer append / capacity / counts / clear -----------------------------------------

    [Fact]
    public void RefusalLog_Appends_In_Order_Keeps_Last_N_And_Counts_From_The_Same_Buffer()
    {
        var log = new RefusalLog();
        for (uint i = 0; i < RefusalLog.Capacity + 5; i++)
        {
            // First 5 entries are FAR and get pushed out; the rest are STALE except the last DUPLICATE.
            var code = i < 5 ? RefusalCode.Far : RefusalCode.Stale;
            if (i == RefusalLog.Capacity + 4) code = RefusalCode.Duplicate;
            log.Record(new RefusalEntry(i, "pulse", code, i, 1000 + i, true));
        }

        var entries = log.Snapshot();
        Assert.Equal(RefusalLog.Capacity, entries.Count);
        Assert.Equal(5u, entries[0].EventId);                       // oldest surviving entry
        Assert.Equal((uint)(RefusalLog.Capacity + 4), entries[^1].EventId);
        Assert.Equal(RefusalCode.Duplicate, entries[^1].Code);

        var counts = log.Counts();
        Assert.Equal(entries.Count, counts.Values.Sum());
        Assert.Equal(entries.Count(e => e.Code == RefusalCode.Stale), counts[RefusalCode.Stale]);
        Assert.Equal(1, counts[RefusalCode.Duplicate]);
        Assert.False(counts.ContainsKey(RefusalCode.Far));         // pushed out of the buffer
    }

    [Fact]
    public void RefusalLog_Clear_Empties_Buffer_And_Counts_Then_Repopulates()
    {
        var log = new RefusalLog();
        log.Record(new RefusalEntry(1, "pulse", RefusalCode.Far, 40, 10, true));
        log.Record(new RefusalEntry(2, "pulse", RefusalCode.Duplicate, 0, 11, true));

        log.Clear();
        Assert.Empty(log.Snapshot());
        Assert.Empty(log.Counts());

        log.Record(new RefusalEntry(3, "beam", RefusalCode.Stale, 5, 12, false));
        var entry = Assert.Single(log.Snapshot());
        Assert.Equal(3u, entry.EventId);
        Assert.Equal(RefusalCode.Stale, entry.Code);
        Assert.Equal(1, log.Counts()[RefusalCode.Stale]);
    }

    // ---- live runtime records every refusal with its real fields ---------------------------

    [Fact]
    public void LiveRuntime_Records_Every_R21_Refusal_With_Code_And_Event_Fields()
    {
        var lines = new[]
        {
            TestRepo.TapLine(1, 1000, 101, 1),                                  // normal pulse: fires
            TestRepo.TapLine(2, 2000, 999, 2),                                  // not in map
            TestRepo.TapLine(3, 3000, 101, 3),                                  // pulse: fires
            TestRepo.TapLine(4, 3001, 101, 3),                                  // duplicate (same id+obj < 8 ms)
            RawLine(5, 4000, 301, 4, 45.0f, 1),                                 // far (> 30 m)
            RawLine(6, 5000, 301, 5, 5.0f, 1 | AttributionGate.FlagStale),      // stale flag
            RawLine(7, 6000, 301, 6, -1.0f, AttributionGate.FlagNoListener),    // no spatial sample
            RawLine(8, 7000, 301, 7, 0.0f, 1 | AttributionGate.FlagNpc),        // NPC/other-player flag
        };
        var sandbox = TestRepo.Sandbox(
            "refusal-live",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log",
            tapLines: lines);
        var sink = new RecordingSink();
        using var runtime = Start(sandbox, sink);
        runtime.Step();

        var snap = runtime.SnapshotStatus();

        var notInMap = Assert.Single(snap.Refusals, r => r.Code == RefusalCode.NotInMap);
        Assert.Equal(999u, notInMap.EventId);
        Assert.Equal("", notInMap.Family);
        Assert.Equal(2000, notInMap.TickMs);
        Assert.True(notInMap.LocalVerified);

        var dup = Assert.Single(snap.Refusals, r => r.Code == RefusalCode.Duplicate);
        Assert.Equal(101u, dup.EventId);
        Assert.Equal("pulse", dup.Family);
        Assert.Equal(3001, dup.TickMs);

        var far = Assert.Single(snap.Refusals, r => r.Code == RefusalCode.Far);
        Assert.Equal(301u, far.EventId);
        Assert.Equal("plasma", far.Family);
        Assert.Equal(45.0f, far.DistanceM, 3);
        Assert.Equal(4000, far.TickMs);
        // t_e279e9ee: LocalVerified is the derived R2.1 verdict. A FAR event failed predicate #2,
        // so it is NOT local-verified even though the tap positioned it (fl bit0 set).
        Assert.False(far.LocalVerified);

        var stale = Assert.Single(snap.Refusals, r => r.Code == RefusalCode.Stale);
        Assert.Equal("plasma", stale.Family);
        Assert.Equal(5.0f, stale.DistanceM, 3);
        Assert.Equal(5000, stale.TickMs);

        var noSpatial = Assert.Single(snap.Refusals, r => r.Code == RefusalCode.NoSpatial);
        Assert.Equal("plasma", noSpatial.Family);
        Assert.Equal(-1.0f, noSpatial.DistanceM, 3);
        Assert.Equal(6000, noSpatial.TickMs);

        var npc = Assert.Single(snap.Refusals, r => r.Code == RefusalCode.Npc);
        Assert.Equal(301u, npc.EventId);
        Assert.Equal("plasma", npc.Family);

        // Counts are aggregated from the same live buffer.
        Assert.Equal(6, snap.RefusalCounts.Values.Sum());
        Assert.Equal(1, snap.RefusalCounts[RefusalCode.Far]);
        Assert.Equal(1, snap.RefusalCounts[RefusalCode.Stale]);
        Assert.Equal(1, snap.RefusalCounts[RefusalCode.Npc]);
        Assert.Equal(1, snap.RefusalCounts[RefusalCode.Duplicate]);
        Assert.Equal(1, snap.RefusalCounts[RefusalCode.NoSpatial]);
        Assert.Equal(1, snap.RefusalCounts[RefusalCode.NotInMap]);

        // R2.1 fallback is silence: refused events never produced a plasma play.
        Assert.DoesNotContain(sink.Entries,
            e => e.Action == "play" && e.Voice == "weapon_plasma_medium");
        Assert.Equal(2, sink.Entries.Count(e => e.Action == "play" && e.Voice == "weapon_pulse_medium"));
    }

    [Fact]
    public void LiveRuntime_Records_SessionGuard_Refusal_As_FamilyNotCarried()
    {
        // Krait carries plasma only; a pulse cue is a family the hull does not carry.
        var sandbox = TestRepo.Sandbox(
            "refusal-guard",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.KraitPlasmaLoadout,
            tapName: "tap.log",
            tapLines: new[] { TestRepo.TapLine(1, 1000, 101, 1) });
        var sink = new RecordingSink();
        using var runtime = Start(sandbox, sink);
        runtime.Step();

        var snap = runtime.SnapshotStatus();
        var refused = Assert.Single(snap.Refusals);
        Assert.Equal(RefusalCode.FamilyNotCarried, refused.Code);
        Assert.Equal("pulse", refused.Family);
        Assert.Equal(101u, refused.EventId);
        Assert.Equal(1, snap.Suppressed);
        Assert.Equal(0, snap.CommandsEmitted);
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public void ClearRefusals_Empties_Reason_Buffer_Without_Touching_Engine_State_And_Repopulates()
    {
        var sandbox = TestRepo.Sandbox(
            "refusal-clear",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log",
            tapLines: new[] { TestRepo.TapLine(1, 1000, 999, 1) });
        var sink = new RecordingSink();
        using var runtime = Start(sandbox, sink);
        runtime.Step();

        Assert.Single(runtime.SnapshotStatus().Refusals);
        Assert.Equal(1, runtime.SnapshotStatus().Unmapped);

        runtime.ClearRefusals();
        var cleared = runtime.SnapshotStatus();
        Assert.Empty(cleared.Refusals);
        Assert.Empty(cleared.RefusalCounts);
        Assert.Equal(1, cleared.Unmapped);          // engine state untouched
        Assert.True(cleared.Active);

        // A later refusal repopulates the buffer.
        File.AppendAllText(Path.Combine(sandbox, "tap.log"),
            RawLine(2, 2000, 301, 2, 50.0f, 1) + "\n");
        runtime.Step();
        var after = runtime.SnapshotStatus();
        var entry = Assert.Single(after.Refusals);
        Assert.Equal(RefusalCode.Far, entry.Code);
        Assert.Equal(301u, entry.EventId);
    }
}
