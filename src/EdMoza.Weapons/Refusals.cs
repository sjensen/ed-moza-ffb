using System.Text;

namespace EdMoza.Weapons;

/// <summary>
/// Why a tap event was refused. The enum IS the display list: the UI enumerates
/// <see cref="Enum.GetValues(Type)"/> of this type so a newly added reason can never silently
/// disappear from the reasons view. The first block is R2.1's attribution predicate, in the
/// order the predicate evaluates it; the rest are the runtime gates that can also refuse a shot.
/// </summary>
public enum RefusalCode
{
    // R2.1 attribution predicate failures (evaluated in this order).
    NoSpatial,          // #1 no spatial sample (tap says no listener/no sample; d<0 alone is lenient)
    Far,                // #2 distance > local radius (configurable, default 30 m) or the tap's far flag
    Npc,                // #3 emitter flagged NPC / other player (tap registry bit 3)
    Duplicate,          // #4 duplicate within the dedup window for the same emitter (tap bit 4)
    Stale,              // #5 event not fresh relative to the position sample (tap bit 5)

    // Mapping and runtime gates.
    NotInMap,           // event id absent from the cue map
    FamilyNotCarried,   // SessionGuard: the ship's journal fit does not carry this family
    Ignored,            // cue map lists the id as a non-weapon
    KindIgnored,        // start/stop marker on a one-shot cue (not a shot)
    BurstSkipped,       // projectile flight tail past BurstMax
    StrideSkipped,      // twin-barrel pair collapsed by Stride
    RateCapped,         // start rate / concurrent-continuous safety cap
}

/// <summary>Stable, renderable identifiers for <see cref="RefusalCode"/>.</summary>
public static class RefusalCodes
{
    /// <summary>UPPER_SNAKE code derived mechanically from the enum name (no second list to drift).</summary>
    public static string Code(RefusalCode code)
    {
        var name = code.ToString();
        var sb = new StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i])) sb.Append('_');
            sb.Append(char.ToUpperInvariant(name[i]));
        }
        return sb.ToString();
    }
}

/// <summary>
/// One refused event, exactly as the live runtime saw it. Values come from the TapEvent / hit
/// that the runtime actually refused - never synthesized.
/// </summary>
public readonly record struct RefusalEntry(
    uint EventId,
    string Family,
    RefusalCode Code,
    float DistanceM,
    long TickMs,
    bool LocalVerified);

/// <summary>
/// The live runtime's bounded refusal buffer: the last <see cref="Capacity"/> refused events plus
/// counts aggregated from that same buffer (so the counts and the list can never disagree, and
/// clearing the list zeroes the counts).
/// </summary>
public sealed class RefusalLog
{
    /// <summary>How many refused events the diagnostics reasons view keeps (the last N).</summary>
    public const int Capacity = 50;

    private readonly object _gate = new();
    private readonly List<RefusalEntry> _entries = new(Capacity);

    /// <summary>Append one refusal, dropping the oldest once the buffer is full.</summary>
    public void Record(RefusalEntry entry)
    {
        lock (_gate)
        {
            _entries.Add(entry);
            if (_entries.Count > Capacity) _entries.RemoveAt(0);
        }
    }

    /// <summary>Chronological copy of the retained refusals (oldest first).</summary>
    public IReadOnlyList<RefusalEntry> Snapshot()
    {
        lock (_gate) return _entries.ToArray();
    }

    /// <summary>Counts by reason code, aggregated from the retained buffer.</summary>
    public IReadOnlyDictionary<RefusalCode, int> Counts()
    {
        lock (_gate)
        {
            var counts = new Dictionary<RefusalCode, int>();
            foreach (var e in _entries)
                counts[e.Code] = counts.GetValueOrDefault(e.Code) + 1;
            return counts;
        }
    }

    /// <summary>Empty the buffer. Never touches engine, guard or scheduler state.</summary>
    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }
}

/// <summary>
/// R2.1 attribution predicate over a TapEvent. An event is only local-verified when every
/// condition holds; absent any, the bridge records the reason code and fires nothing (fallback
/// is silence, never assumption).
///
/// The as-built tap publishes a FLAG WORD, not a boolean: bit0 positioned, bit1 no listener,
/// bit2 far (&gt;200 m). Legacy v1 lines carry no flag field and default to bit0, exactly as the
/// captures the baselines were measured on.
///
/// As-built notes (t_e279e9ee), each pinned by a test:
/// - Predicate #1 is deliberately LENIENT. The bridge refuses NoSpatial only when the tap says
///   no listener / no spatial sample (bit1 or bit6); <c>distance_m &lt; 0</c> ALONE does not
///   refuse. 33 events in the operator capture carry fl=0 / d=-1 and the established baselines
///   fire them, so refusing them here would change what the stick does. R2.1 §1's stricter
///   reading is recorded in docs/WEAPON-HAPTICS-DESIGN-R2.md.
/// - <see cref="TapEvent.LocalVerified"/> is DERIVED (<see cref="IsLocalVerified(TapEvent)"/>), never
///   the truthiness of the whole flag word, so a refused row can never claim verification.
/// - Bits 3..5 are the protocol contract for the external tap's object registry (NPC /
///   duplicate / stale). The bridge consumes them; nothing in this repo's tap produces them
///   yet, so those counters read zero in the field until the tap publishes them.
/// </summary>
public static class AttributionGate
{
    /// <summary>R2.1 default local attribution radius in metres.</summary>
    public const float LocalRadiusM = 30f;

    // As-built tap.c flag bits.
    public const uint FlagPositioned = 1u << 0;
    public const uint FlagNoListener = 1u << 1;
    public const uint FlagFar = 1u << 2;

    // R2.1 predicate flags (tap object registry classes the emitter).
    public const uint FlagNpc = 1u << 3;
    public const uint FlagDuplicate = 1u << 4;
    public const uint FlagStale = 1u << 5;
    public const uint FlagNoSpatial = 1u << 6;

    /// <summary>
    /// The configured radius, or the documented 30 m default when the config carries a
    /// nonsense value (zero, negative, NaN, infinity). One place, so the live runtime and the
    /// offline paths can never disagree about what "in range" means.
    /// </summary>
    public static float RadiusOrDefault(float configured)
        => float.IsFinite(configured) && configured > 0f ? configured : LocalRadiusM;

    /// <summary>The reason this event must be refused, or null when no predicate fails.</summary>
    public static RefusalCode? ReasonFor(TapEvent e) => ReasonFor(e, LocalRadiusM);

    /// <summary>The reason this event must be refused at a configured local radius, or null.</summary>
    public static RefusalCode? ReasonFor(TapEvent e, float localRadiusM)
        => ReasonFor(e.Flags, e.DistanceM, localRadiusM);

    /// <summary>
    /// The predicate itself, over the raw fields the tap publishes. Evaluated in R2.1's order so
    /// the recorded reason is always the FIRST failure (no spatial sample, far, NPC, duplicate,
    /// stale).
    /// </summary>
    public static RefusalCode? ReasonFor(uint flags, float distanceM, float localRadiusM = LocalRadiusM)
    {
        var radius = RadiusOrDefault(localRadiusM);
        if ((flags & FlagNoSpatial) != 0 || (distanceM < 0f && (flags & FlagNoListener) != 0))
            return RefusalCode.NoSpatial;
        if ((flags & FlagFar) != 0 || distanceM > radius) return RefusalCode.Far;
        if ((flags & FlagNpc) != 0) return RefusalCode.Npc;
        if ((flags & FlagDuplicate) != 0) return RefusalCode.Duplicate;
        if ((flags & FlagStale) != 0) return RefusalCode.Stale;
        return null;
    }

    /// <summary>
    /// The ONE derivation of the LocalVerified verdict the refusal view shows: the tap positioned
    /// the emitter AND every R2.1 predicate holds at the effective radius. A refused row is
    /// therefore always "no"; only events refused by a later gate (map, fit, dedup) stay "yes".
    /// </summary>
    public static bool IsLocalVerified(TapEvent e) => IsLocalVerified(e, LocalRadiusM);

    /// <summary>LocalVerified at a configured radius (the live runtime's effective radius).</summary>
    public static bool IsLocalVerified(TapEvent e, float localRadiusM)
        => IsLocalVerified(e.Flags, e.DistanceM, localRadiusM);

    /// <summary>LocalVerified from the raw tap fields (used by the replay parser).</summary>
    public static bool IsLocalVerified(uint flags, float distanceM, float localRadiusM = LocalRadiusM)
        => (flags & FlagPositioned) != 0 && ReasonFor(flags, distanceM, localRadiusM) is null;
}
