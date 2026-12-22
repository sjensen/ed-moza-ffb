// W4 §R3.8 AttributionUnavailable (t_cf045e18): "the tap listener transform was never observed".
//
// The tap publishes, per event, a flags word whose bit 0 means "positioned" (transform + listener
// both known). That is the ONLY honest evidence that attribution is available: if the tap has
// published events and none of them is positioned, attribution never resolved. These tests build
// real tap.bin ring images (same 64-byte header / 64-byte slot layout as src/EdMoza.Tap/tap.c) and
// pin the reader: tearing is skipped, an absent ring claims nothing, and the counts are reported.

using System.Buffers.Binary;
using EdMoza.Install;

namespace EdMoza.Install.Tests;

public class TapRingEventsTests
{
    private const int Capacity = 256;

    private static string WriteRing(string dir, (uint EventId, uint Flags, ulong Seq)[] events,
        ulong writeIndex = 0, uint magic = 0x454D5450u, ushort version = 2, ushort capacity = Capacity)
    {
        var path = Path.Combine(dir, "tap.bin");
        var bytes = new byte[64 + Capacity * 64];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0), magic);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), version);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), capacity);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(24), writeIndex);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(32), 1_790_000_000_000UL);

        foreach (var (eventId, flags, seq) in events)
        {
            var at = 64 + (int)((seq - 1) & (Capacity - 1)) * 64;
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at), 2UL);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at + 8), seq);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at + 32), 1000UL + seq);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 40), eventId);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 44), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 48), flags);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at + 52), 12.5f);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at + 56), -3.0f);
        }

        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Positioned_Events_Prove_The_Listener_Was_Observed()
    {
        var path = WriteRing(Fixtures.TempDir("ring-positioned"), new[]
        {
            (101u, 1u, 1UL), (102u, 1u, 2UL), (103u, 0u, 3UL),
        }, writeIndex: 3);

        var probe = TapRingEvents.Probe(path);

        Assert.True(probe.Present);
        Assert.Equal(3, probe.Published);
        Assert.Equal(3, probe.Events.Count);
        Assert.Equal(2, probe.Positioned);
        Assert.True(probe.ListenerObserved);
        Assert.Equal(101u, probe.Events[0].EventId);
        Assert.Equal(12.5f, probe.Events[0].DistanceM);
        Assert.Equal(-3.0f, probe.Events[0].Azimuth);
    }

    [Fact]
    public void Events_With_No_Positioned_Flag_Prove_Attribution_Is_Unavailable()
    {
        var path = WriteRing(Fixtures.TempDir("ring-unpositioned"),
            new[] { (201u, 2u, 1UL), (202u, 2u, 2UL) }, writeIndex: 2);

        var probe = TapRingEvents.Probe(path);

        Assert.Equal(2, probe.Published);
        Assert.Equal(0, probe.Positioned);
        Assert.False(probe.ListenerObserved);
    }

    [Fact]
    public void An_Empty_Ring_Makes_No_Attribution_Claim()
    {
        var path = WriteRing(Fixtures.TempDir("ring-empty"), Array.Empty<(uint, uint, ulong)>());

        var probe = TapRingEvents.Probe(path);

        Assert.Equal(0, probe.Published);
        Assert.Empty(probe.Events);
        Assert.Null(probe.ListenerObserved);
    }

    [Fact]
    public void An_Absent_Ring_Claims_Nothing()
    {
        var path = Path.Combine(Fixtures.TempDir("ring-absent"), "tap.bin");

        var probe = TapRingEvents.Probe(path);

        Assert.False(probe.Present);
        Assert.Null(probe.ListenerObserved);
        Assert.NotNull(probe.Reason);
    }

    [Fact]
    public void A_Slot_Being_Written_By_The_Tap_Is_Skipped_Not_Reported_Torn()
    {
        var dir = Fixtures.TempDir("ring-torn");
        var path = WriteRing(dir, new[] { (301u, 1u, 1UL), (302u, 1u, 2UL) }, writeIndex: 2);

        // Mark slot 2 as mid-write (odd seq_version), exactly what Publish() leaves between barriers.
        var bytes = File.ReadAllBytes(path);
        var at = 64 + 1 * 64;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at), 3UL); // odd => in flight
        File.WriteAllBytes(path, bytes);

        var probe = TapRingEvents.Probe(path);

        Assert.Equal(2, probe.Published);
        Assert.Single(probe.Events);
        Assert.Equal(301u, probe.Events[0].EventId);
        Assert.Contains(probe.Evidence, e => e.Contains("torn", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_Foreign_Ring_Is_Not_Read_As_Events()
    {
        var path = WriteRing(Fixtures.TempDir("ring-foreign"),
            new[] { (401u, 1u, 1UL), (402u, 1u, 2UL) }, writeIndex: 2, magic: 0xDEADBEEFu);

        var probe = TapRingEvents.Probe(path);

        Assert.False(probe.Present);
        Assert.Null(probe.ListenerObserved);
        Assert.NotNull(probe.Reason);
    }

    [Fact]
    public void A_Short_Or_Truncated_Ring_Is_Reported_With_A_Reason()
    {
        var dir = Fixtures.TempDir("ring-short");
        var path = Path.Combine(dir, "tap.bin");

        // A valid header (so the file IS this tap's ring) followed by only part of one slot: the
        // newest slots are not on disk yet. The reader must say so instead of inventing events.
        var bytes = new byte[80];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0), 0x454D5450u);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), Capacity);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(24), 2UL);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(32), 1_790_000_000_000UL);
        File.WriteAllBytes(path, bytes);

        var probe = TapRingEvents.Probe(path);

        Assert.True(probe.Present);
        Assert.Empty(probe.Events);
        Assert.Contains(probe.Evidence, e => e.Contains("short", StringComparison.OrdinalIgnoreCase)
                                          || e.Contains("truncated", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_Ring_Whose_Capacity_Is_Not_A_Power_Of_Two_Is_Not_Decoded()
    {
        // The tap indexes slots with (seq-1) & (capacity-1); a capacity that is not a power of two
        // would make that mask alias slots, so the reader refuses rather than decoding garbage.
        var path = WriteRing(Fixtures.TempDir("ring-capacity"),
            new[] { (601u, 1u, 1UL) }, writeIndex: 1, capacity: 100);

        var probe = TapRingEvents.Probe(path);

        Assert.False(probe.Present);
        Assert.Null(probe.ListenerObserved);
        Assert.Contains("capacity", probe.Reason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Only_The_Requested_Number_Of_Events_Is_Decoded_From_The_Tail()
    {
        var events = Enumerable.Range(1, 40).Select(i => ((uint)(500 + i), 1u, (ulong)i)).ToArray();
        var path = WriteRing(Fixtures.TempDir("ring-tail"), events, writeIndex: 40);

        var probe = TapRingEvents.Probe(path, max: 5, nowUtc: null);

        Assert.Equal(40, probe.Published);
        Assert.Equal(5, probe.Events.Count);
        Assert.Equal(540u, probe.Events[^1].EventId);
        Assert.All(probe.Events, e => Assert.Equal(1, e.Kind));
    }
}