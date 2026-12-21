// W13 rework (t_eab859f7) — MAJOR: mid-session adoption must actually reach the live
// source. The audit proved `_servedTableVersion` had no consumer: the host re-picked a
// table on LoadGame/Fileheader, logged "adopted", and the running motion source kept
// the OLD table object. These tests pin the swap seam directly (proved by a READ) and
// the refusal seam used when the new live version has no table at all.

using System;
using System.Collections.Generic;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.LiveConnect;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using Xunit;

namespace EdMoza.Harness.Tests;

public class RetryingMemorySourceAdoptTests
{
    private const double now = 1000.0;
    /// <summary>A synthetic memory map: 64-bit pointer slot 0x40 → struct at 0x1000, floats at
    /// 0x1000 + each field's last offset (the real community chain shape).</summary>
    private sealed class SyntheticMemory : MemoryView
    {
        private readonly Dictionary<long, long> _ptrs;
        private readonly Dictionary<long, float> _floats;
        public SyntheticMemory(Dictionary<long, long> ptrs, Dictionary<long, float> floats)
        { _ptrs = ptrs; _floats = floats; }
        public long ReadPointer(long address) => _ptrs.TryGetValue(address, out var v) ? v : 0L;
        public float ReadFloat(long address) => _floats.TryGetValue(address, out var v) ? v : float.NaN;
    }

    private sealed class Provider(MemoryView view) : MemoryViewProvider
    {
        public MemoryView? Attach(string processName) => view;
        public long? ResolvePid(string processName) => 4242;
    }

    private const long PointerSlot = 0x40;
    private const long StructBase = 0x1000;

    private static OffsetTable Table(string version, long speedOffset)
        => new OffsetTable("test", version, "Odyssey",
            new List<OffsetField>
            {
                new OffsetField("Speed", new long[] { PointerSlot, speedOffset }),
                new OffsetField("Surge", new long[] { PointerSlot, speedOffset + 0x10 }),
                new OffsetField("Sway", new long[] { PointerSlot, speedOffset + 0x14 }),
                new OffsetField("Heave", new long[] { PointerSlot, speedOffset + 0x18 }),
                new OffsetField("Roll", new long[] { PointerSlot, speedOffset + 0x1C }),
                new OffsetField("Pitch", new long[] { PointerSlot, speedOffset + 0x20 }),
                new OffsetField("Yaw", new long[] { PointerSlot, speedOffset + 0x24 }),
            });

    private static SyntheticMemory View(params (long Offset, float Speed)[] cells)
    {
        var floats = new Dictionary<long, float>();
        foreach (var (offset, speed) in cells)
        {
            floats[StructBase + offset] = speed;
            floats[StructBase + offset + 0x10] = 0.1f;
            floats[StructBase + offset + 0x14] = 0.1f;
            floats[StructBase + offset + 0x18] = 0.1f;
            floats[StructBase + offset + 0x1C] = 0.1f;
            floats[StructBase + offset + 0x20] = 0.1f;
            floats[StructBase + offset + 0x24] = 0.1f;
        }
        return new SyntheticMemory(new Dictionary<long, long> { [PointerSlot] = StructBase }, floats);
    }

    [Fact]
    public void AdoptTable_ReAttaches_And_The_Next_Read_Uses_The_New_Table()
    {
        const long a = 0x100, b = 0x200;
        var src = new RetryingMemorySource(new Provider(View((a, 111.0f), (b, 642.0f))),
            "EliteDangerous64", Table("4.5.0.2", a), () => VehicleMode.Ship, new EventLog(),
            clock: () => now, retryIntervalSec: 1.0);

        var first = src.Sample(now);
        Assert.NotNull(first);
        Assert.Equal(111.0, first!.Speed, 3);

        src.AdoptTable(Table("4.5.0.3", b), "4.5.0.3");

        var second = src.Sample(now);
        Assert.NotNull(second);
        Assert.Equal(642.0, second!.Speed, 3);   // THE read that proves adoption applied
        Assert.Equal("4.5.0.3", src.ServedTableVersion);
        Assert.True(src.AdoptedInSession);
    }

    [Fact]
    public void AdoptTable_Before_Attach_Applies_On_The_First_Read()
    {
        const long b = 0x200;
        var src = new RetryingMemorySource(new Provider(View((b, 321.0f))),
            "EliteDangerous64", Table("4.5.0.2", 0x100), () => VehicleMode.Ship, new EventLog(),
            clock: () => now, retryIntervalSec: 1.0);

        src.AdoptTable(Table("4.5.0.3", b), "4.5.0.3");

        var sample = src.Sample(now);
        Assert.NotNull(sample);
        Assert.Equal(321.0, sample!.Speed, 3);
    }

    [Fact]
    public void Refuse_Stops_Sampling_And_AdoptTable_Resumes_Service()
    {
        const long a = 0x100;
        var src = new RetryingMemorySource(new Provider(View((a, 500.0f))),
            "EliteDangerous64", Table("4.5.0.2", a), () => VehicleMode.Ship, new EventLog(),
            clock: () => now, retryIntervalSec: 1.0);

        Assert.NotNull(src.Sample(now));
        Assert.True(src.Attached);

        src.Refuse("live 4.6.0.1 has no offset table");

        Assert.True(src.Refused);
        Assert.False(src.Attached, "a refused source must drop its attach");
        Assert.Null(src.Sample(now));
        Assert.Equal("live 4.6.0.1 has no offset table", src.RefusalReason);

        src.AdoptTable(Table("4.6.0.1", a), "4.6.0.1");
        Assert.False(src.Refused);
        var revived = src.Sample(now);
        Assert.NotNull(revived);
        Assert.Equal(500.0, revived!.Speed, 3);
    }
}
