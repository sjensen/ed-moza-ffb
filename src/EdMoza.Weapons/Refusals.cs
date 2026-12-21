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
    NoSpatial,          // #1 no spatial sample (distance_m < 0)
    Far,                // #2 distance > local radius (or the tap's far flag)
    Npc,                // #3 emitter flagged NPC / other player
    Duplicate,          // #4 duplicate within the dedup window for the same emitter
    Stale,              // #5 event not fresh relative to the position sample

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
/// The as-built tap publishes flags: bit0 positioned, bit1 no listener, bit2 far (&gt;200 m).
/// The NPC/other-player, duplicate, stale and no-spatial classifications are part of the R2.1
/// predicate; reserved bits 3..6 let the tap class an emitter with a reason code. Legacy events
/// that carry none of these classification bits (including fl=0 events the established replay
/// baselines fired) are left to the engine's existing gates, so turning diagnostics on never
/// changes what the stick does.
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

    /// <summary>The reason this event must be refused, or null when no predicate fails.</summary>
    public static RefusalCode? ReasonFor(TapEvent e)
    {
        if ((e.Flags & FlagNoSpatial) != 0 || (e.DistanceM < 0f && (e.Flags & FlagNoListener) != 0))
            return RefusalCode.NoSpatial;
        if ((e.Flags & FlagFar) != 0 || e.DistanceM > LocalRadiusM) return RefusalCode.Far;
        if ((e.Flags & FlagNpc) != 0) return RefusalCode.Npc;
        if ((e.Flags & FlagDuplicate) != 0) return RefusalCode.Duplicate;
        if ((e.Flags & FlagStale) != 0) return RefusalCode.Stale;
        return null;
    }
}
