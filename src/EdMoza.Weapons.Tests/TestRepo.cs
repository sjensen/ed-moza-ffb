using System.Text;
using EdMoza.Harness.Engine;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// Shared offline fixtures for the W7 runtime tests: repo-root resolution (so the real
/// cue map and the real capture can be read from any working directory), and a temp
/// sandbox that holds a synthetic cue map, journal Loadout files and a tap log.
/// </summary>
internal static class TestRepo
{
    /// <summary>The ed-moza-ffb checkout root, found by walking up from the test bin dir.</summary>
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "EdMoza.Weapons")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException(
            "cannot locate the ed-moza-ffb repo root from " + AppContext.BaseDirectory);
    }

    /// <summary>
    /// The W7 capture the CLI parity number was measured on. Overridable via EDMOZA_TAP_CAPTURE;
    /// it now SHIPS in the repo (fixtures/tap/burst-laser-parity-20261219.tapcap, a byte-identical
    /// copy of evidence/tap-capture-20261219/tap-burst-laser.log, which is gitignored by *.log) so
    /// the suite is self-contained on a fresh clone (t_164a891b).
    /// </summary>
    public static string CapturePath()
        => Environment.GetEnvironmentVariable("EDMOZA_TAP_CAPTURE")
           ?? Path.Combine(RepoRoot(), "fixtures", "tap", "burst-laser-parity-20261219.tapcap");

    /// <summary>The operator's real Anaconda capture (Anaconda DAUNTLESS, 2026-12-20a).</summary>
    public static string OperatorCapturePath()
        => Path.Combine(RepoRoot(), "fixtures", "tap", "anaconda-operator-20261220a.tapcap");

    /// <summary>The shipped cue map the CLI `simulate` parity run used.</summary>
    public static string CueMapPath()
        => Path.Combine(RepoRoot(), "data", "cue-map-20261219.json");

    public static EffectEngine NewEngine() => new(() => 1.0);

    /// <summary>A fresh sandbox directory (deleted with the OS temp dir).</summary>
    public static string TempDir(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-weapons-tests", $"{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public const string SyntheticCueMap = """
{
  "game_version": "test-1",
  "source": "derived",
  "captured_at": "2026-12-19T00:00:00Z",
  "cues": [
    { "event_id": 101, "family": "pulse",  "size": "medium", "voice": "weapon_pulse_medium",  "kind": "post",  "magnitude": 0.5, "evidence": "test-fixture" },
    { "event_id": 201, "family": "beam",   "size": "medium", "voice": "weapon_beam_medium",   "kind": "start", "magnitude": 0.4, "continuous": true, "timeout_ms": 700, "evidence": "test-fixture" },
    { "event_id": 301, "family": "plasma", "size": "medium", "voice": "weapon_plasma_medium", "kind": "post",  "magnitude": 0.8, "evidence": "test-fixture" }
  ],
  "ignored": []
}
""";

    /// <summary>Anaconda carrying burst lasers - matches what the CLI parity run gated on.</summary>
    public const string AnacondaBurstLoadout =
        """{"timestamp":"2026-12-19T12:00:00Z","event":"Loadout","Ship":"anaconda","ShipName":"DAUNTLESS","ShipIdent":"AAA-111","Modules":[{"Slot":"MediumHardpoint1","Item":"hpt_pulselaserburst_medium"},{"Slot":"MediumHardpoint2","Item":"hpt_pulselaserburst_medium"}]}""";

    /// <summary>Anaconda carrying beam + pulse + plasma (synthetic-map tests).</summary>
    public const string AnacondaMixedLoadout =
        """{"timestamp":"2026-12-19T12:00:00Z","event":"Loadout","Ship":"anaconda","ShipName":"DAUNTLESS","ShipIdent":"AAA-111","Modules":[{"Slot":"LargeHardpoint1","Item":"hpt_beamlaser_fixed_large"},{"Slot":"MediumHardpoint1","Item":"hpt_pulselaser_fixed_medium"},{"Slot":"MediumHardpoint2","Item":"hpt_plasmaaccelerator_fixed_medium"}]}""";

    /// <summary>Krait MkII carrying only plasma - the ship-change second hull.</summary>
    public const string KraitPlasmaLoadout =
        """"{"timestamp":"2026-12-19T13:00:00Z","event":"Loadout","Ship":"krait_mkii","ShipName":"NEMESIS","ShipIdent":"BBB-222","Modules":[{"Slot":"MediumHardpoint1","Item":"hpt_plasmaaccelerator_fixed_medium"}]}"""";

    /// <summary>
    /// W17 (t_87c4ee5c): the same cannon id posted on several GameObjects. With a mount identity the
    /// binder treats the whole id as ONE hardpoint - one huge slot, everyone reuses it - instead of
    /// letting each object consume a fresh slot and exhaust the fit.
    /// </summary>
    public const string MountedCannonCueMap = """
{
  "game_version": "test-w17",
  "source": "derived",
  "captured_at": "2026-12-20T00:00:00Z",
  "cues": [
    { "event_id": 3707292169, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge", "mount": "cannon-huge", "mount_size": "huge", "kind": "post", "magnitude": 0.9, "evidence": "w17-test: one physical hardpoint" },
    { "event_id": 2451328951, "family": "cannon", "size": "small", "voice": "weapon_cannon_huge", "mount": "cannon-small", "mount_size": "small", "kind": "post", "magnitude": 0.9, "evidence": "w17-test: the other cannon hardpoint" }
  ],
  "ignored": []
}
""";

    /// <summary>
    /// t_164a891b defect 1: the SHIPPED map's shape for the Anaconda cannons. The small mount's id
    /// keeps its CAPTURED size ("huge" - the capture was taken on the huge cannon) and carries its
    /// hardpoint identity separately (mount "cannon-small", mount_size "small"). Plus the huge
    /// cannon's own id and its magazine-feed id, which map to the SAME hardpoint. Binding must follow
    /// mount_size, so the small mount resolves small regardless of fire order and of whether the feed
    /// (or the huge id) ever fires.
    /// </summary>
    public const string ShippedShapeCannonCueMap = """
{
  "game_version": "test-t_164a891b",
  "source": "derived",
  "captured_at": "2026-12-20T00:00:00Z",
  "cues": [
    { "event_id": 3707292169, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge", "mount": "cannon-huge", "mount_size": "huge", "kind": "post", "magnitude": 0.55, "evidence": "t_164a891b: huge cannon id" },
    { "event_id": 3554266277, "family": "cannon_feed", "size": "huge", "voice": "weapon_cannon_huge_feed", "mount": "cannon-huge", "mount_size": "huge", "kind": "post", "magnitude": 0.35, "evidence": "t_164a891b: feed clunk on the same hardpoint" },
    { "event_id": 2451328951, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge", "mount": "cannon-small", "mount_size": "small", "kind": "post", "magnitude": 0.55, "evidence": "t_164a891b: small mount id captured at the huge cannon's size" }
  ],
  "ignored": []
}
""";

    /// <summary>Cannon cue with NO mount identity - forces the legacy object-keyed path.</summary>
    public const string PlainCannonCueMap = """
{
  "game_version": "test-w17",
  "source": "derived",
  "captured_at": "2026-12-20T00:00:00Z",
  "cues": [
    { "event_id": 403, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge", "kind": "post", "magnitude": 0.9, "evidence": "w17-test: unmounted cannon" }
  ],
  "ignored": []
}
""";

    /// <summary>
    /// W14 (t_435679a9): a cannon cue map with a two-event shot LAYER PAIR - two ids, same family,
    /// same object, same tick - plus a single extra cannon id for mount-binding tests.
    /// </summary>
    public const string CannonPairCueMap = """
{
  "game_version": "test-w14",
  "source": "derived",
  "captured_at": "2026-12-20T00:00:00Z",
  "cues": [
    { "event_id": 401, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge", "kind": "post", "magnitude": 0.9, "evidence": "w14-test: layer pair A" },
    { "event_id": 402, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge", "kind": "post", "magnitude": 0.9, "evidence": "w14-test: layer pair B" },
    { "event_id": 403, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge", "kind": "post", "magnitude": 0.9, "evidence": "w14-test: extra cannon" }
  ],
  "ignored": []
}
""";

    /// <summary>Anaconda with a huge cannon and a small cannon - W14 mount binding.</summary>
    public const string AnacondaCannonLoadout =
        """"{"timestamp":"2026-12-19T12:00:00Z","event":"Loadout","Ship":"anaconda","ShipName":"DAUNTLESS","ShipIdent":"AAA-111","Modules":[{"Slot":"HugeHardpoint1","Item":"hpt_cannon_gimbal_huge"},{"Slot":"SmallHardpoint2","Item":"hpt_cannon_gimbal_small"}]}"""";

    /// <summary>
    /// The operator's real Anaconda (W14 live test 2026-12-20): every family his capture fires,
    /// so the guard lets the whole session through and the collapse/binding numbers stay clean.
    /// </summary>
    public const string AnacondaOperatorLoadout =
        """"{"timestamp":"2026-12-19T12:00:00Z","event":"Loadout","Ship":"anaconda","ShipName":"DAUNTLESS","ShipIdent":"AAA-111","Modules":[{"Slot":"HugeHardpoint1","Item":"hpt_cannon_gimbal_huge"},{"Slot":"LargeHardpoint1","Item":"hpt_beamlaser_fixed_large"},{"Slot":"LargeHardpoint2","Item":"hpt_slugshot_fixed_large"},{"Slot":"LargeHardpoint3","Item":"hpt_plasmaaccelerator_fixed_large"},{"Slot":"MediumHardpoint1","Item":"hpt_pulselaser_gimbal_medium"},{"Slot":"MediumHardpoint2","Item":"hpt_dumbfiremissilerack_fixed_medium"},{"Slot":"SmallHardpoint1","Item":"hpt_pulselaserburst_gimbal_small"},{"Slot":"SmallHardpoint2","Item":"hpt_cannon_gimbal_small"}]}"""";

    public static void WriteJournal(string dir, string name, string loadoutLine, DateTime writeTimeUtc)
    {
        File.WriteAllText(Path.Combine(dir, name), loadoutLine + "\n", Encoding.UTF8);
        File.SetLastWriteTimeUtc(Path.Combine(dir, name), writeTimeUtc);
    }

    public static void WriteTapLog(string path, IEnumerable<string> lines)
    {
        var sb = new StringBuilder();
        foreach (var l in lines) sb.Append(l).Append('\n');
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>A tap log line in the v2 format EdMoza.Tap writes.</summary>
    public static string TapLine(ulong seq, long tick, uint id, ulong obj, ushort kind = TapEvent.KindPost)
        => $"ev seq={seq} tick={tick} id={id} obj={obj} kind={kind} sem=1 d=0.00 az=0.00 fl=1";

    /// <summary>A freshly seeded sandbox: synthetic cue map + journal Loadout + (optional) tap log.</summary>
    public static string Sandbox(
        string name,
        string cueMap = SyntheticCueMap,
        string? journalName = null,
        string? loadout = null,
        DateTime? journalTime = null,
        string? tapName = null,
        IEnumerable<string>? tapLines = null)
    {
        var dir = TempDir(name);
        File.WriteAllText(Path.Combine(dir, "cue-map.json"), cueMap, Encoding.UTF8);
        if (journalName is not null && loadout is not null)
        {
            var journalDir = Path.Combine(dir, "journal");
            Directory.CreateDirectory(journalDir);
            WriteJournal(journalDir, journalName, loadout, journalTime ?? DateTime.UtcNow.AddDays(-1));
        }
        if (tapName is not null)
        {
            if (tapLines is not null) WriteTapLog(Path.Combine(dir, tapName), tapLines);
            else File.WriteAllText(Path.Combine(dir, tapName), "", Encoding.UTF8);
        }
        return dir;
    }
}
