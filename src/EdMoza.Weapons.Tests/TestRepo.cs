using System.Buffers.Binary;
using System.Text;
using EdMoza.Harness.Engine;
using EdMoza.Weapons.Diagnostics;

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
    /// The capture the CLI parity number was measured on (Fer-de-Lance, 4x medium burst laser,
    /// 2026-12-19). It is the SHIPPED fixture, not the gitignored *.log: the parity test used to
    /// depend on evidence/tap-capture-20261219/tap-burst-laser.log and threw FileNotFoundException
    /// in a clean checkout (audit t_8dd1cec9 item 6). The fixture carries the same 3,053 events in
    /// a .tapcap container, so the number is unchanged and the oracle travels with the repo.
    /// EDMOZA_TAP_CAPTURE still wins, for re-measuring against a fresh session.
    /// </summary>
    public static string CapturePath()
        => Environment.GetEnvironmentVariable("EDMOZA_TAP_CAPTURE")
           ?? Path.Combine(RepoRoot(), "fixtures", "tap", "tap-burst-laser-20261219.tapcap");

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
    { "event_id": 3707292169, "family": "cannon", "size": "huge", "voice": "weapon_cannon_huge", "mount": "cannon-huge", "kind": "post", "magnitude": 0.9, "evidence": "w17-test: one physical hardpoint" },
    { "event_id": 2451328951, "family": "cannon", "size": "small", "voice": "weapon_cannon_huge", "mount": "cannon-small", "kind": "post", "magnitude": 0.9, "evidence": "w17-test: the other cannon hardpoint" }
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

    // ---- t_9f673a05: the LIVE ring (tap.bin) fixture ------------------------------------
    // The tap writes a 64-byte TapHeader at the front of tap.bin (src/EdMoza.Tap/tap.c:29-46):
    //   magic u32 @0 | version u16 @4 | header_bytes u16 @6 | slot_bytes u16 @8 |
    //   capacity u16 @10 | game_pid u32 @12 | session_id u64 @16 | write_index u64 @24 |
    //   heartbeat_ms u64 @32 | overflow_policy u16 @40 | flags u16 @42 | reserved[16] @44
    public const uint TapRingMagic = 0x454D5450u;   // "EMTP"
    public const ushort TapRingVersion = 2;

    /// <summary>Write a synthetic tap.bin carrying the same header the tap publishes.
    /// <paramref name="heartbeatUtc"/> null = heartbeat_ms 0 (present but never loaded);
    /// <paramref name="truncateTo"/> writes a short header (torn / half-initialized file).</summary>
    public static void WriteTapRing(string path,
                                    DateTime? heartbeatUtc = null,
                                    uint magic = TapRingMagic,
                                    ushort version = TapRingVersion,
                                    ushort headerFlags = 1,
                                    int truncateTo = -1)
    {
        var buf = new byte[TapRingProbe.HeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), magic);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), version);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6), TapRingProbe.HeaderBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8), 64);      // slot_bytes
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(10), 256);    // capacity
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12), 4242);   // game_pid
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(16), 1);      // session_id
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(24), 0);      // write_index
        var heartbeatMs = heartbeatUtc is null
            ? 0UL
            : (ulong)new DateTimeOffset(heartbeatUtc.Value.ToUniversalTime()).ToUnixTimeMilliseconds();
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(TapRingProbe.HeartbeatOffset), heartbeatMs);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(40), 1);      // overflow_policy
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(42), headerFlags);
        if (truncateTo >= 0) buf = buf[..truncateTo];
        File.WriteAllBytes(path, buf);
    }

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
