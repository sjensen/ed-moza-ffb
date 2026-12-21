// t_164a891b defect 3 + defect 4 (backend half):
//   * a cue-size vs hardpoint-size DISAGREEMENT must be observable (SizeMismatch), never a silent
//     voice rewrite that claims the mount resolved;
//   * the binding failure reasons must reach StatusSnapshot (the Weapons panel reads only that).
using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

public class MountBindingReasonTests
{
    private static WeaponHit Shot(ulong obj = 5, uint id = 2451328951) => new(
        1000, id, obj, "weapon_cannon_huge", "cannon", "huge", "post", 0.55, "fired");

    private static JournalFit FitOf(params JournalFit.Weapon[] weapons) => new()
    {
        Ship = "anaconda",
        ShipName = "DAUNTLESS",
        Weapons = weapons,
    };

    private static CueMap MapOf(string mount, string mountSize, string cueSize = "huge")
    {
        var map = new CueMap { GameVersion = "test-mismatch" };
        map.Cues.Add(new Cue
        {
            EventId = 2451328951,
            Family = "cannon",
            Size = cueSize,
            Voice = "weapon_cannon_huge",
            Mount = mount,
            MountSize = mountSize,
            Magnitude = 0.55,
        });
        return map;
    }

    [Fact]
    public void CueMountSizeMissingFromTheFit_IsCounted_AndNeverSilentlyRebinds()
    {
        // Defect 3's exact probe: the cue names a HUGE mount, the fit carries only a SMALL cannon.
        // A hardpoint of the named size does not exist, so the shot must keep the CUE's own voice
        // (it must NOT be re-labelled weapon_cannon_small as if the mount had resolved) and the
        // disagreement must be counted where an operator can see it.
        var logs = new List<string>();
        var binder = new MountBinder(
            FitOf(new JournalFit.Weapon("SmallHardpoint2", "hpt_cannon_gimbal_small", "cannon", "small")),
            logs.Add, MapOf("cannon-huge", "huge"));

        var resolved = binder.Resolve(Shot());

        Assert.Equal("weapon_cannon_huge", resolved.Voice);   // cue's own voice, not a guess
        Assert.Equal("huge", resolved.Size);
        Assert.Equal(0.55, resolved.Magnitude, 6);            // no size re-band either
        Assert.Equal(1, binder.SizeMismatch);                 // OBSERVABLE
        Assert.Equal(0, binder.SizeUnmapped);                 // not "no hardpoint" - a hardpoint exists
        Assert.Contains(logs, l => l.Contains("size mismatch", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Contains("no 'huge' cannon hardpoint", StringComparison.Ordinal));
    }

    [Fact]
    public void CueWithoutMountSize_TakingADifferentSizeSlot_IsCountedToo()
    {
        // Legacy shape (no mount_size): the binder still has to pick a slot. When the only free slot
        // is a different size it binds it (the mount is real) - but it must be counted, because the
        // voice it rewrites to no longer matches the cue's own size evidence.
        var binder = new MountBinder(
            FitOf(new JournalFit.Weapon("SmallHardpoint2", "hpt_cannon_gimbal_small", "cannon", "small")),
            log: null, MapOf("cannon-small", ""));
        var resolved = binder.Resolve(Shot());
        Assert.Equal("weapon_cannon_small", resolved.Voice);   // bound: the shot plays
        Assert.Equal(1, binder.SizeMismatch);
        Assert.Equal(0, binder.SizeUnmapped);

        // An UNMOUNTED cue taking a different-size object slot is the same disagreement.
        var objectBinder = new MountBinder(
            FitOf(new JournalFit.Weapon("SmallHardpoint2", "hpt_cannon_gimbal_small", "cannon", "small")),
            log: null, map: null);
        var objectResolved = objectBinder.Resolve(Shot());
        Assert.Equal("weapon_cannon_small", objectResolved.Voice);
        Assert.Equal(1, objectBinder.SizeMismatch);
    }

    [Fact]
    public void MatchingSize_IsNeverCountedAsAMismatch()
    {
        // The counter must be a disagreement signal, not a "binder did something" counter.
        var binder = new MountBinder(
            FitOf(new JournalFit.Weapon("HugeHardpoint1", "hpt_cannon_gimbal_huge", "cannon", "huge")),
            log: null, MapOf("cannon-huge", "huge"));
        var resolved = binder.Resolve(Shot());
        Assert.Equal("weapon_cannon_huge", resolved.Voice);
        Assert.Equal(0, binder.SizeMismatch);
        Assert.Equal(0, binder.SizeUnmapped);
    }

    [Fact]
    public void DeclaredMountSizeWinsOverFireOrder_AndOverTheCapturedCueSize()
    {
        // Defect 1 at the binder seam: the cue's captured size says "huge" but the mount's declared
        // hardpoint is SMALL. Firing the small mount FIRST (before any huge id) must still bind small.
        var binder = new MountBinder(
            FitOf(
                new JournalFit.Weapon("HugeHardpoint1", "hpt_cannon_gimbal_huge", "cannon", "huge"),
                new JournalFit.Weapon("SmallHardpoint2", "hpt_cannon_gimbal_small", "cannon", "small")),
            log: null, MapOf("cannon-small", "small"));
        var resolved = binder.Resolve(Shot());
        Assert.Equal("weapon_cannon_small", resolved.Voice);
        Assert.Equal("small", resolved.Size);
        Assert.Equal(0, binder.SizeMismatch);
        Assert.Equal(1, binder.FreeSlots["cannon"]);   // the huge slot is still free for its own id
    }

    // ---- defect 4: the reasons must reach StatusSnapshot (the panel's only data source) ----------

    private const string CannonOnlyMap = """
{
  "game_version": "test-binding-reasons",
  "source": "derived",
  "captured_at": "2026-12-20T00:00:00Z",
  "cues": [
    { "event_id": 2451328951, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge",
      "mount": "cannon-huge", "mount_size": "huge", "kind": "post", "magnitude": 0.55,
      "evidence": "t_164a891b: cue names a huge mount" }
  ],
  "ignored": []
}
""";

    private static WeaponsRuntime StartCannonRuntime(string loadout, out RecordingSink sink, out string tapPath,
        string cueMap = CannonOnlyMap)
    {
        var sandbox = TestRepo.Sandbox("binding-reasons", cueMap: cueMap,
            journalName: "Journal.2026-12-19T120000.01.log", loadout: loadout,
            tapName: "tap.log");
        tapPath = Path.Combine(sandbox, "tap.log");
        sink = new RecordingSink();
        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = Path.Combine(sandbox, "tap.log"),
            JournalDir = Path.Combine(sandbox, "journal"),
            CueMapPath = Path.Combine(sandbox, "cue-map.json"),
            StartAtTail = false,
            ManualStep = true,
        };
        var runtime = WeaponsRuntime.TryStart(options, new EffectEngine(() => 1.0), sink, _ => { });
        Assert.NotNull(runtime);
        return runtime!;
    }

    /// <summary>
    /// Fire one cannon shot AFTER the fit is known: Step() drains the tap before it re-reads the
    /// journal, so writing the line up front would resolve the first shot before the fit exists.
    /// </summary>
    private static void FireOneCannon(WeaponsRuntime runtime, string tapPath, ulong obj = 5)
    {
        runtime.Step();                                     // discovers the fit
        File.AppendAllText(tapPath, TestRepo.TapLine(1, 1000, 2451328951, obj) + "\n");
        runtime.Step();                                     // drains the shot against the fit
        runtime.FlushPending();                             // end of stream
    }

    [Fact]
    public void NoFitAndNotPaired_AreCountedSeparately_AndNeitherIsASizeMismatch()
    {
        // The three W17 reasons must stay separate (t_87c4ee5c) and a missing hardpoint is NOT the
        // same thing as a hardpoint of the wrong size (t_164a891b defect 3). Checked at the binder
        // seam, where both states are reachable without the session guard's family gate.
        var noBinder = new MountBinder(fit: null, log: null, map: MapOf("cannon-huge", "huge"));
        noBinder.Resolve(Shot());
        Assert.Equal(1, noBinder.NoFitUnmapped);
        Assert.Equal(1, noBinder.SizeUnmapped);
        Assert.Equal(0, noBinder.NotPairedUnmapped);
        Assert.Equal(0, noBinder.SizeMismatch);

        var otherFamilyFit = FitOf(
            new JournalFit.Weapon("LargeHardpoint1", "hpt_beamlaser_fixed_large", "beam", "large"));
        var notPaired = new MountBinder(otherFamilyFit, log: null, map: MapOf("cannon-huge", "huge"));
        notPaired.Resolve(Shot());
        Assert.Equal(1, notPaired.NotPairedUnmapped);
        Assert.Equal(1, notPaired.SizeUnmapped);
        Assert.Equal(0, notPaired.NoFitUnmapped);
        Assert.Equal(0, notPaired.SizeMismatch);
    }

    [Fact]
    public void StatusSnapshot_ExposesSizeUnmapped_AndTheExhaustedReason()
    {
        // Reachable end to end: the fit CARRIES a cannon (so the session guard lets the shot through)
        // but there is only one cannon slot. The second object has no free hardpoint -> the shot keeps
        // the cue's captured size and the reason shown is "exhausted", not "not paired".
        using var runtime = StartCannonRuntime(
            """{"timestamp":"2026-12-19T12:00:00Z","event":"Loadout","Ship":"anaconda","ShipName":"DAUNTLESS","ShipIdent":"AAA-111","Modules":[{"Slot":"HugeHardpoint1","Item":"hpt_cannon_gimbal_huge"}]}""",
            out var sink, out var tap, cueMap: TestRepo.PlainCannonCueMap);
        runtime.Step();                                     // discovers the fit
        File.AppendAllText(tap, TestRepo.TapLine(1, 1000, 403, 5) + "\n");
        File.AppendAllText(tap, TestRepo.TapLine(2, 1200, 403, 6) + "\n");
        runtime.Step();
        runtime.FlushPending();

        var snap = runtime.SnapshotStatus();
        Assert.Equal(1, snap.ExhaustedUnmapped);
        Assert.Equal(0, snap.NoFitUnmapped);
        Assert.Equal(0, snap.NotPairedUnmapped);
        Assert.Equal(1, snap.SizeUnmapped);
        Assert.Equal(0, snap.SizeMismatch);
        Assert.Equal(2, sink.Entries.Count(e => e.Action == "play"));   // both shots still play
    }

    [Fact]
    public void StatusSnapshot_ExposesASizeMismatch_ThatIsNotAnUnmappedShot()
    {
        // Fit carries ONLY a small cannon while the cue names a huge mount -> a size mismatch: the
        // shot plays on the cue's own voice and NOTHING is counted as unmapped.
        using var runtime = StartCannonRuntime(
            """{"timestamp":"2026-12-19T12:00:00Z","event":"Loadout","Ship":"anaconda","ShipName":"DAUNTLESS","ShipIdent":"AAA-111","Modules":[{"Slot":"SmallHardpoint2","Item":"hpt_cannon_gimbal_small"}]}""",
            out var sink, out var tap);
        FireOneCannon(runtime, tap);

        var snap = runtime.SnapshotStatus();
        Assert.Equal(1, snap.SizeMismatch);
        Assert.Equal(0, snap.SizeUnmapped);
        Assert.Equal(0, snap.NoFitUnmapped + snap.NotPairedUnmapped + snap.ExhaustedUnmapped);
        Assert.Equal(1, sink.Entries.Count(e => e.Action == "play"));
        Assert.Contains(sink.Entries, e => e.Voice == "weapon_cannon_huge");
    }
}
