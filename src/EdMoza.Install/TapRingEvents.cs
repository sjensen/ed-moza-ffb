// W4 §R3.8 AttributionUnavailable (t_cf045e18): read the tap ring's published events to establish
// whether the listener transform was ever observed.
//
// src/EdMoza.Tap/tap.c publishes a 64-byte TapHeader followed by RING_CAPACITY 64-byte slots:
//   slot+0  seq_version (odd while being written, even when complete)
//   slot+8  seq, +16 tick_ms, +24 unix_ms, +32 game_object, +40 event_id,
//   slot+44 kind, +46 semantic_id, +48 flags (bit0 positioned, bit1 no listener, bit2 far),
//   slot+52 distance_m, +56 azimuth
// A slot is only trusted when its seq_version is even AND its seq is the one we asked for — this is
// the same tear protection the reader in the bridge would need. Nothing here writes.

using System.Buffers.Binary;
using System.IO;

namespace EdMoza.Install;

/// <summary>One published tap event, as the ring records it.</summary>
public sealed record TapRingEvent(
    ulong Seq,
    uint EventId,
    ushort Kind,
    ushort SemanticId,
    uint Flags,
    float DistanceM,
    float Azimuth)
{
    /// <summary>bit0: the object transform and the listener were both known.</summary>
    public bool Positioned => (Flags & 1u) != 0;

    /// <summary>bit1: the listener transform was not known when this event was published.</summary>
    public bool NoListener => (Flags & 2u) != 0;

    /// <summary>bit2: the source was farther than 200 m.</summary>
    public bool Far => (Flags & 4u) != 0;
}

/// <summary>What the ring's events establish. <see cref="ListenerObserved"/> is null when no event
/// could be sampled — the one case in which no attribution claim may be made.</summary>
public sealed record TapRingEventsObservation(
    bool Present,
    int Published,
    IReadOnlyList<TapRingEvent> Events,
    int Positioned,
    int Torn,
    string? Reason,
    IReadOnlyList<string> Evidence)
{
    /// <summary>True: at least one sampled event carried the positioned flag. Null: nothing sampled.</summary>
    public bool? ListenerObserved => Events.Count == 0 ? null : Positioned > 0;
}

public static class TapRingEvents
{
    public const int HeaderBytes = 64;
    public const int SlotBytes = 64;
    public const uint Magic = 0x454D5450u; // "EMTP"
    public const ushort SupportedVersion = 2;

    private const int WriteIndexOffset = 24;
    private const int MagicOffset = 0;
    private const int VersionOffset = 4;
    private const int CapacityOffset = 10;

    /// <summary>
    /// Read up to <paramref name="max"/> of the newest published events. Never throws: an absent,
    /// short, foreign or IO-blocked ring is reported with a reason and no claim.
    /// </summary>
    public static TapRingEventsObservation Probe(string path, int max = 32, DateTime? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Absent("no ring path");

        byte[] bytes;
        try
        {
            if (Directory.Exists(path)) return Absent($"ring path '{path}' is a directory, not a file");
            if (!File.Exists(path)) return Absent($"no ring at '{path}'");
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            return Absent($"ring '{path}' could not be read: {ex.Message}");
        }

        if (bytes.Length < HeaderBytes)
            return Absent($"ring '{path}' is shorter than its header ({bytes.Length} of {HeaderBytes} bytes)");

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(MagicOffset));
        var version = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(VersionOffset));
        if (magic != Magic || version != SupportedVersion)
            return Absent($"ring '{path}' is not this tap's protocol (magic 0x{magic:X8}, version {version})");

        var capacity = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(CapacityOffset));
        if (capacity == 0 || capacity > 4096 || (capacity & (capacity - 1)) != 0)
            return Absent($"ring '{path}' declares an implausible capacity {capacity} (must be a power of two)");

        var writeIndex = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(WriteIndexOffset));
        var evidence = new List<string> { $"ring '{path}' published {writeIndex} event(s)" };

        if (writeIndex == 0)
            return new TapRingEventsObservation(true, 0, Array.Empty<TapRingEvent>(), 0, 0, null,
                evidence.Append("no events published yet - no attribution claim").ToArray());

        var wanted = Math.Min((ulong)Math.Max(0, max), writeIndex);
        var events = new List<TapRingEvent>((int)wanted);
        var torn = 0;
        var truncated = false;

        for (var seq = writeIndex; seq > writeIndex - wanted; seq--)
        {
            var at = HeaderBytes + (int)((seq - 1) & (ulong)(capacity - 1)) * SlotBytes;
            if (at + SlotBytes > bytes.Length)
            {
                truncated = true;
                continue;
            }

            var seqVersion = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at));
            if ((seqVersion & 1UL) != 0)
            {
                // Mid-write: the tap is publishing this slot right now.
                torn++;
                continue;
            }

            var slotSeq = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at + 8));
            if (slotSeq != seq)
            {
                // Reused slot or a torn write: it no longer holds the event we asked for.
                torn++;
                continue;
            }

            events.Add(new TapRingEvent(
                Seq: slotSeq,
                EventId: BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 40)),
                Kind: BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at + 44)),
                SemanticId: BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at + 46)),
                Flags: BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 48)),
                DistanceM: BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(at + 52)),
                Azimuth: BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(at + 56))));
        }

        events.Reverse(); // ascending sequence order, the order the tap published them

        if (truncated)
            evidence.Add("ring is truncated: the newest slots are not all on disk yet");
        if (torn > 0)
            evidence.Add($"{torn} slot(s) torn or reused and skipped");

        var positioned = events.Count(e => e.Positioned);
        evidence.Add($"{positioned} of {events.Count} sampled event(s) positioned");

        return new TapRingEventsObservation(true, (int)Math.Min(writeIndex, int.MaxValue), events, positioned, torn,
            truncated ? "ring truncated" : null, evidence);
    }

    private static TapRingEventsObservation Absent(string reason) =>
        new(false, 0, Array.Empty<TapRingEvent>(), 0, 0, reason, new[] { reason });
}