// t_4538c22b (phase-6 governing architecture): the engine single-sources the
// module-base ANCHOR at attach. The bundled XML stores each chain's first offset
// relative to EliteDangerous64.exe's module base, with Base defaulting to 0 — so an
// un-anchored table walks low absolute addresses and reads NaN, tripping the sanity
// gate and falling into a (repeated) re-scan. The GUI production path never anchored
// (its PickOffsetTable also chose the wrong section), which is exactly why the direct
// chain read showed a frozen 739.2 wall while the memscan CLI route (which DID anchor)
// read live. Anchoring to the live module base inside RetryingMemorySource — the
// production composition used by BOTH StartMemory and memscan — makes the DIRECT chain
// read the primary path with no scanner in it.

using System;
using System.Collections.Generic;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.LiveConnect;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using Xunit;

namespace EdMoza.Harness.Tests;

public class RetryingMemorySourceAnchorTests
{
    // A provider whose live view is a byte buffer laid out relative to the module base
    // M, so a chain anchored to M resolves a live Speed. Un-anchored (Base 0) the same
    // chain reads out-of-range zeros -> NaN, exactly the production bug this guards.
    private sealed class AnchorViewProvider(long moduleBase, byte[] bytes) : MemoryViewProvider
    {
        public MemoryView? Attach(string processName) => new ByteArrayMemoryView(bytes, moduleBase);
        public long? ResolvePid(string processName) => 1001;
    }

    /// <summary>Write an 8-byte LE pointer at the given absolute (module-relative)
    /// offset within the buffer.</summary>
    private static void PutPtr(byte[] b, long off, long val)
    {
        for (int i = 0; i < 8; i++) b[off + i] = (byte)((ulong)val >> (8 * i));
    }

    private static void PutF32(byte[] b, long off, float v)
    {
        var bits = BitConverter.GetBytes(v);
        for (int i = 0; i < 4; i++) b[off + i] = bits[i];
    }

    /// <summary>Lay out a 3-hop chain relative to module base M: Speed chain offsets
    /// [0x100, 8, 0x10] ending in a float at M+0x310. The pointers chain M+0x100 -> M+0x200,
    /// M+0x200+8 -> M+0x300, M+0x300+0x10 -> float. Deref targets are ABSOLUTE addresses within
    /// the mapped region (as a real game chain produces), so the view maps them to buffer offsets.</summary>
    private static (byte[] bytes, OffsetTable table) BuildAnchoredFixture(long moduleBase)
    {
        var bytes = new byte[0x400];
        PutPtr(bytes, 0x100, moduleBase + 0x200);
        PutPtr(bytes, 0x208, moduleBase + 0x300);
        PutF32(bytes, 0x310, 221.0f);
        var table = new OffsetTable("probe", "4.4.1.1", "Odyssey",
            new List<OffsetField> { new OffsetField("Speed", new long[] { 0x100, 8, 0x10 }) });
        return (bytes, table);
    }

    [Fact]
    public void Anchors_To_ModuleBase_At_Attach_DirectRead_Resolves_LiveValue()
    {
        long M = 0x7FF7_0000_0000L;
        var (bytes, table) = BuildAnchoredFixture(M);
        var provider = new AnchorViewProvider(M, bytes);
        double now = 1000.0;
        var log = new EventLog();

        var src = new RetryingMemorySource(provider, "EliteDangerous64", table,
            () => VehicleMode.Ship, log, () => now, retryIntervalSec: 1.0,
            moduleResolver: (pid, name) => new ModuleImage("EliteDangerous64", M, 0x1000));

        var inner = src.EnsureAttached(now);
        Assert.NotNull(inner);

        var sample = src.Sample(now);
        Assert.NotNull(sample);
        // The DIRECT chain read through the anchored table resolves the live Speed —
        // no scanner in the path. Without the anchor this same read is NaN.
        Assert.Equal(221.0, sample.Speed, 3);
        Assert.Contains(log.Records(), r => r.Detail.Contains("module-base"));
    }

    [Fact]
    public void No_Resolvable_Module_Leaves_Table_Unanchored_DirectRead_Is_NaN()
    {
        long M = 0x7FF7_0000_0000L;
        var (bytes, table) = BuildAnchoredFixture(M);
        var provider = new AnchorViewProvider(M, bytes);
        double now = 1000.0;
        var log = new EventLog();

        // moduleResolver deliberately returns null: nothing to anchor to, so the bundled
        // (Base 0) table walks low absolute addresses -> out-of-range -> NaN. This is the
        // honest no-signal the engine must report rather than a frozen wall, and the
        // trigger that allows the ONE-bounded recovery re-scan (phase-6 NaN backstop).
        var src = new RetryingMemorySource(provider, "EliteDangerous64", table,
            () => VehicleMode.Ship, log, () => now, retryIntervalSec: 1.0,
            moduleResolver: (pid, name) => null);

        var inner = src.EnsureAttached(now);
        Assert.NotNull(inner); // attach itself must still succeed without a module anchor

        var sample = src.Sample(now);
        Assert.NotNull(sample);
        Assert.True(double.IsNaN(sample.Speed), "an unanchored chain must read NaN, never a plausible float");
    }
}
