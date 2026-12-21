using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// t_e279e9ee: pins the attribution-flag semantics the refusal view displays, so a refused row
/// can never claim LOCAL VERIFIED while its own reason code says the R2.1 predicate failed.
/// LocalVerified is DERIVED (the tap positioned the emitter AND every predicate holds); the
/// as-built tap's flag word is a bitfield, not a boolean, so truthiness of the whole word is
/// wrong (fl=2 is "no listener", not "verified").
///
/// Also pins the two deliberate spec deviations so they cannot drift silently:
/// - R2.1's predicate #1 is lenient in the bridge: d &lt; 0 alone does not refuse (legacy fl=0
///   events keep firing; 33 of them in the operator capture hold the 134-play baseline);
/// - the local radius is configurable (default 30 m) and its options plumbing is tested.
/// </summary>
public class AttributionSemanticsTests
{
    private static TapEvent Event(uint flags, float distanceM, uint id = 301)
        => new(1, 1000, 0, 7, id, TapEvent.KindPost, flags, distanceM, 0f, LocalVerified: false);

    private static WeaponsRuntimeOptions Options(string sandbox, float? localRadiusM = null)
        => new()
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            StartAtTail = false,
            ManualStep = true,
            LocalRadiusM = localRadiusM ?? AttributionGate.LocalRadiusM,
        };

    private static WeaponsRuntime Start(string sandbox, RecordingSink sink, float? radius = null)
        => Assert.IsType<WeaponsRuntime>(WeaponsRuntime.TryStart(
            Options(sandbox, radius), TestRepo.NewEngine(), sink, _ => { }));

    private static string RawLine(ulong seq, long tick, uint id, ulong obj, float d, uint fl)
        => $"ev seq={seq} tick={tick} id={id} obj={obj} kind=1 sem=1 d={d:0.00} az=0.00 fl={fl}";

    // ---- LocalVerified is a derived verdict, never the truthiness of the flag word ---------

    [Theory]
    [InlineData(AttributionGate.FlagPositioned, 5f, null, true)]
    [InlineData(AttributionGate.FlagPositioned, 45f, RefusalCode.Far, false)]
    [InlineData(AttributionGate.FlagNoListener, -1f, RefusalCode.NoSpatial, false)]
    [InlineData(AttributionGate.FlagNoSpatial, -1f, RefusalCode.NoSpatial, false)]
    [InlineData(AttributionGate.FlagPositioned | AttributionGate.FlagNpc, 5f, RefusalCode.Npc, false)]
    [InlineData(AttributionGate.FlagPositioned | AttributionGate.FlagDuplicate, 5f, RefusalCode.Duplicate, false)]
    [InlineData(AttributionGate.FlagPositioned | AttributionGate.FlagStale, 5f, RefusalCode.Stale, false)]
    [InlineData(0u, 5f, null, false)]   // not positioned: never local-verified
    [InlineData(0u, -1f, null, false)]  // legacy leniency: d<0 alone is not a refusal (see below)
    public void LocalVerified_Requires_Positioned_And_A_Clean_Predicate(
        uint flags, float distanceM, RefusalCode? expectedReason, bool expectedVerified)
    {
        var e = Event(flags, distanceM);

        Assert.Equal(expectedReason, AttributionGate.ReasonFor(e));
        Assert.Equal(expectedVerified, AttributionGate.IsLocalVerified(e));
    }

    [Fact]
    public void Predicate_Evaluates_In_R21_Order_So_The_Reason_Is_The_First_Failure()
    {
        // flags could claim several failures at once; the view must show the first one R2.1 tests.
        Assert.Equal(RefusalCode.NoSpatial,
            AttributionGate.ReasonFor(Event(AttributionGate.FlagNoSpatial | AttributionGate.FlagNpc, -1f)));
        Assert.Equal(RefusalCode.Far,
            AttributionGate.ReasonFor(Event(AttributionGate.FlagFar | AttributionGate.FlagNpc, 1f)));
        Assert.Equal(RefusalCode.Npc,
            AttributionGate.ReasonFor(Event(AttributionGate.FlagNpc | AttributionGate.FlagStale, 1f)));
    }

    [Theory]
    [InlineData(2u, -1f, false)]    // no-listener bit: the operator capture's fl=2 event
    [InlineData(1u, 12.5f, true)]   // positioned, in range, no classification bits
    [InlineData(1u, 45f, false)]    // positioned but outside the 30 m radius: predicate fails
    [InlineData(0u, 12.5f, false)]  // not positioned
    public void Replay_Derives_LocalVerified_From_The_Flag_Bits_Not_The_Whole_Word(
        uint fl, float distanceM, bool expected)
    {
        var line = $"ev seq=1 tick=1000 id=301 obj=7 kind=1 sem=1 d={distanceM:0.00} az=0.00 fl={fl}";

        Assert.True(Replay.TryParseLine(line, out var ev));
        Assert.Equal(expected, ev.LocalVerified);
    }

    // ---- the live refusal buffer carries the same verdict ----------------------------------

    [Fact]
    public void LiveRuntime_Refused_Rows_Never_Claim_LocalVerified()
    {
        var sandbox = TestRepo.Sandbox(
            "semantics-refused",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout,
            tapName: "tap.log",
            tapLines: new[]
            {
                RawLine(1, 1000, 301, 11, -1f, AttributionGate.FlagNoListener),  // NO_SPATIAL (fl=2)
                RawLine(2, 2000, 301, 12, 45f, AttributionGate.FlagPositioned),  // FAR
                RawLine(3, 3000, 999, 13, 0f, AttributionGate.FlagPositioned),   // NOT_IN_MAP (gate passed)
            });
        var sink = new RecordingSink();
        using var runtime = Start(sandbox, sink);
        runtime.Step();

        var snap = runtime.SnapshotStatus();

        Assert.False(Assert.Single(snap.Refusals, r => r.Code == RefusalCode.NoSpatial).LocalVerified);
        Assert.False(Assert.Single(snap.Refusals, r => r.Code == RefusalCode.Far).LocalVerified);
        // NOT_IN_MAP is a later gate: the event itself WAS locally verified.
        Assert.True(Assert.Single(snap.Refusals, r => r.Code == RefusalCode.NotInMap).LocalVerified);
        // R2.1 fallback is silence for the predicate refusals.
        Assert.DoesNotContain(sink.Entries, e => e.Action == "play");
    }

    // ---- the deliberate deviations, pinned ------------------------------------------------

    [Fact]
    public void OperatorCapture_Legacy_NoSpatial_Leniency_Is_Deliberate_And_Unchanged()
    {
        var capture = Path.Combine(TestRepo.RepoRoot(), "fixtures", "tap",
            "anaconda-operator-20261220a.tapcap");
        var events = Replay.Read(capture).ToArray();

        Assert.Equal(9796, events.Length);

        // 33 legacy events carry d=-1 with fl=0. A strict reading of R2.1 §1 (distance_m >= 0)
        // would refuse them; the bridge deliberately lets them through so diagnostics never
        // change what the stick does. (They are what keeps the 134-play operator baseline.)
        var legacy = events.Where(e => e.DistanceM < 0f && e.Flags == 0).ToArray();
        Assert.Equal(33, legacy.Length);
        Assert.All(legacy, e => Assert.Null(AttributionGate.ReasonFor(e)));
        Assert.All(legacy, e => Assert.False(e.LocalVerified));

        // The single fl=2 event ("no listener") is the one the reasons view used to mislabel.
        var noListener = Assert.Single(events.Where(e =>
            (e.Flags & AttributionGate.FlagNoListener) != 0));
        Assert.Equal(RefusalCode.NoSpatial, AttributionGate.ReasonFor(noListener));
        Assert.False(noListener.LocalVerified);

        // Every positioned capture event is inside the 30 m default radius, so it is verified.
        Assert.All(events.Where(e => e.Flags == AttributionGate.FlagPositioned),
            e => Assert.True(e.LocalVerified));
    }

    [Fact]
    public void Real_Operator_Capture_NoListener_Event_Row_Says_Not_Verified()
    {
        // The exact record the judge found mislabelled (fl=2, d=-1) replayed through the real
        // runtime: it must be a NO_SPATIAL refusal whose LOCAL VERIFIED column reads "no".
        var capture = Path.Combine(TestRepo.RepoRoot(), "fixtures", "tap",
            "anaconda-operator-20261220a.tapcap");
        var firstTwo = File.ReadLines(capture).Where(l => l.StartsWith("ev ")).Take(2).ToArray();
        Assert.EndsWith("fl=2", firstTwo[0]);

        var sandbox = TestRepo.Sandbox("semantics-real-capture",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaOperatorLoadout,
            tapName: "tap.log", tapLines: firstTwo);
        var sink = new RecordingSink();
        using var runtime = Start(sandbox, sink);
        runtime.Step();

        var refusal = Assert.Single(runtime.SnapshotStatus().Refusals,
            r => r.Code == RefusalCode.NoSpatial);
        Assert.Equal(584727657u, refusal.EventId);
        Assert.Equal(-1f, refusal.DistanceM, 3);
        Assert.False(refusal.LocalVerified);   // used to read "yes" before t_e279e9ee
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public void Local_Radius_Defaults_To_30_M_And_Is_Configurable()
    {
        static string[] Lines() => new[]
        {
            RawLine(1, 1000, 301, 21, 20f, AttributionGate.FlagPositioned), // inside 30, outside 10
        };

        // default (no options override): 20 m fires.
        var defaultDir = TestRepo.Sandbox("radius-default",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout, tapName: "tap.log", tapLines: Lines());
        var defaultSink = new RecordingSink();
        using (var rt = Start(defaultDir, defaultSink))
        {
            rt.Step();
            Assert.Equal(1, defaultSink.Entries.Count(e => e.Action == "play"));
            Assert.Empty(rt.SnapshotStatus().Refusals);
        }

        // 10 m configured: the same event is FAR and fires nothing.
        var tightDir = TestRepo.Sandbox("radius-10",
            journalName: "Journal.2026-12-19T120000.01.log",
            loadout: TestRepo.AnacondaMixedLoadout, tapName: "tap.log", tapLines: Lines());
        var tightSink = new RecordingSink();
        using (var rt = Start(tightDir, tightSink, radius: 10f))
        {
            rt.Step();
            Assert.DoesNotContain(tightSink.Entries, e => e.Action == "play");
            var refusal = Assert.Single(rt.SnapshotStatus().Refusals);
            Assert.Equal(RefusalCode.Far, refusal.Code);
            Assert.Equal(20f, refusal.DistanceM, 3);
        }

        // Nonsense values fall back to the documented 30 m default instead of widening/closing
        // attribution silently.
        Assert.Equal(AttributionGate.LocalRadiusM, AttributionGate.RadiusOrDefault(0f));
        Assert.Equal(AttributionGate.LocalRadiusM, AttributionGate.RadiusOrDefault(-5f));
        Assert.Equal(AttributionGate.LocalRadiusM, AttributionGate.RadiusOrDefault(float.NaN));
        Assert.Equal(AttributionGate.LocalRadiusM, AttributionGate.RadiusOrDefault(float.PositiveInfinity));
        Assert.Equal(10f, AttributionGate.RadiusOrDefault(10f));
    }
}
