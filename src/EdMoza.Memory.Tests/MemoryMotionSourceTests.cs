// Tests for the motion-source integration seam: given a table + synthetic view, it
// samples all seven canonical channels into a MemorySample (ship and SRV modes).

using System.Collections.Generic;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using EdMoza.Memory.Reading;

namespace EdMoza.Memory.Tests;

public class MemoryMotionSourceTests
{
    private const long Base = 0x1000;

    /// <summary>Build a buffer + table pairing each canonical channel (in
    /// MemorySample.Fields order, indices*0x80 offset) with its value.</summary>
    private static (byte[] buf, OffsetTable table) Build(
        System.Collections.Generic.IDictionary<string, double> values)
    {
        var buf = new byte[Base + 0x1000];
        var list = new System.Collections.Generic.List<OffsetField>();
        var i = 0;
        foreach (var name in EdMoza.Memory.Models.MemorySample.Fields)
        {
            if (values.TryGetValue(name, out var v))
            {
                var off = i * 0x80;
                Float32.EncodeLe(buf, off, (float)v);
                list.Add(new OffsetField(name, new long[] { off }, Base));
            }
            i++;
        }
        return (buf, new OffsetTable("test", "4.4.1.0", "S", list));
    }

    [Fact]
    public void Ship_Source_Samples_All_Seven_Channels()
    {
        var fields = new System.Collections.Generic.Dictionary<string, double>
        {
            ["Speed"] = 100.0, ["Surge"] = 0.5, ["Sway"] = -0.2,
            ["Heave"] = 0.1, ["Roll"] = 0.3, ["Pitch"] = -0.4, ["Yaw"] = 0.6,
        };
        var (buf, table) = Build(fields);
        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), table);

        var sample = source.Sample(42.0);
        Assert.Equal(42.0, sample.EmittedAtSec, 9);
        Assert.Equal(VehicleMode.Ship, sample.Mode);
        Assert.Equal(100.0, sample.Speed, 5);
        Assert.Equal(0.5, sample.Surge, 5);
        Assert.Equal(-0.2, sample.Sway, 5);
        Assert.Equal(0.1, sample.Heave, 5);
        Assert.Equal(0.3, sample.Roll, 5);
        Assert.Equal(-0.4, sample.Pitch, 5);
        Assert.Equal(0.6, sample.Yaw, 5);
    }

    [Fact]
    public void Srv_Source_Prefers_SRV_Chains_And_Falls_Back()
    {
        // SRV table: only Speed present as SRV_Speed; Surge only as plain Surge.
        var table = new OffsetTable("test", "4.4.1.0", "S",
            new System.Collections.Generic.List<OffsetField>
            {
                new("SRV_Speed", new long[] { 0x00 }, Base),
                new("Surge", new long[] { 0x80 }, Base),
            });
        var buf = new byte[Base + 0x1000];
        Float32.EncodeLe(buf, 0x00, 25.0f);   // SRV_Speed
        Float32.EncodeLe(buf, 0x80, 0.75f);   // Surge (fallback)

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), table, VehicleMode.Srv);
        var sample = source.Sample(1.0);

        Assert.Equal(VehicleMode.Srv, sample.Mode);
        Assert.Equal(25.0, sample.Speed, 5);     // from SRV_Speed
        Assert.Equal(0.75, sample.Surge, 5);     // fallback to plain Surge
    }

    [Fact]
    public void Missing_Channel_Is_NaN_Not_Zero()
    {
        var fields = new System.Collections.Generic.Dictionary<string, double> { ["Speed"] = 10.0 };
        var (buf, table) = Build(fields);
        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), table);

        var sample = source.Sample(0.0);
        Assert.Equal(10.0, sample.Speed, 5);
        Assert.True(double.IsNaN(sample.Pitch));   // no chain -> NaN, never silent zero
    }

    // ---------------------------------------------------------------------
    // Offset-refresh guard (latent-defect regression, t_22613282).
    // The original guard `double.IsNaN(field.Offsets[0])` was a no-op: Offsets is
    // a long[], and a long widened to double is never NaN (and [0] throws on an
    // empty array). The real "no usable offsets" signal, matching ChainWalker, is
    // `Offsets == null || Offsets.Length == 0`. These tests lock in both firing
    // (empty chain refreshes the table) and not firing (healthy chain is kept).
    // ---------------------------------------------------------------------

    /// <summary>Speed sitting at buffer offset 0x20 (Base-relative).</summary>
    private static OffsetField SpeedAt(long off) => new OffsetField("Speed", new long[] { off }, Base);
    private static OffsetTable TableWith(List<OffsetField> fields) =>
        new OffsetTable("test", "4.4.1.0", "S", fields);

    /// <summary>Refresh loader that always serves <paramref name="fields"/> (ignores the
    /// R1 scan-trace sink — deterministic fixture returns a fixed table).</summary>
    private static System.Func<MemoryView, Action<string>?, List<OffsetTable>> LoaderServing(
        List<OffsetTable> tables) => (v, _) => tables;

    [Fact]
    public void ValidateOffsets_EmptyChain_Fires_And_Reads_Refreshed_Field()
    {
        // Arrange: the bundled chain for Speed is empty (no usable offsets — the
        // real trigger). The refresh loader serves a table whose Speed chain reads
        // 999.0. The guard must fire and swap in the refreshed field.
        var buf = new byte[Base + 0x1000];
        Float32.EncodeLe(buf, 0x20, 999.0f);

        var staleTable = TableWith(new List<OffsetField> {
            new OffsetField("Speed", System.Array.Empty<long>(), Base),
        });
        var freshTable = TableWith(new List<OffsetField> { SpeedAt(0x20) });

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), staleTable,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            /*validateOffsets*/ true, LoaderServing(new List<OffsetTable> { freshTable }));

        // Act
        var sample = source.Sample(0.0);

        // Assert: the empty chain triggered a refresh that read the fresh field.
        Assert.Equal(999.0, sample.Speed, 5);
    }

    [Fact]
    public void ValidateOffsets_HealthyChain_Does_Not_Fire_Keeps_Original_Field()
    {
        // Arrange: Speed has a valid chain reading 42.0. A refresh loader is present
        // that would serve 999.0, proving the guard must NOT fire for a healthy chain.
        var buf = new byte[Base + 0x1000];
        Float32.EncodeLe(buf, 0x00, 42.0f);
        Float32.EncodeLe(buf, 0x20, 999.0f);

        var table = TableWith(new List<OffsetField> { SpeedAt(0x00) });
        var decoy = TableWith(new List<OffsetField> { SpeedAt(0x20) });

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), table,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            /*validateOffsets*/ true, LoaderServing(new List<OffsetTable> { decoy }));

        // Act
        var sample = source.Sample(0.0);

        // Assert: the healthy chain reads its own value — the loader was never used.
        Assert.Equal(42.0, sample.Speed, 5);
    }

    [Fact]
    public void ValidateOffsets_Disabled_EmptyChain_Stays_NaN_And_Loads_Nothing()
    {
        // Arrange: validation is OFF, so even an empty chain must not refresh —
        // it degrades to silent NaN exactly like an ungated source.
        var buf = new byte[Base + 0x1000];
        Float32.EncodeLe(buf, 0x20, 999.0f);

        var table = TableWith(new List<OffsetField> {
            new OffsetField("Speed", System.Array.Empty<long>(), Base),
        });

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), table,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            /*validateOffsets*/ false,
            // If the guard fired when disabled, this decoy (999.0) would leak in.
            LoaderServing(new List<OffsetTable> { TableWith(new List<OffsetField> { SpeedAt(0x20) }) }));

        // Act
        var sample = source.Sample(0.0);

        // Assert: no refresh, no fabricated value — silent NaN.
        Assert.True(double.IsNaN(sample.Speed));
    }

    // ---------------------------------------------------------------------
    // LIVE-PATH WIRING (REWORK t_23200942): the real trigger for offset refresh
    // is a MISREAD — a stale/misaligned chain (non-empty) that reads NaN/out-of-domain
    // after sanity gating — exactly how a point-release moved field (e.g. the 4.4.1.1
    // Surge base) manifests. When validateOffsets=true (the live path), that misread
    // must invoke the validator and yield a real float, NOT silently pass NaN through.
    // ---------------------------------------------------------------------

    /// <summary>A stale-but-non-empty Surge chain that reads NaN at offset 0x40.</summary>
    [Fact]
    public void ValidateOffsets_Stale_Surge_Misread_Yields_Real_Float_After_Refresh()
    {
        // Arrange: Speed is healthy (0x00 = 100.0), but the Surge chain is STALE
        // (points at 0x40, which holds NaN — a moved offset in the live game). The
        // refresh loader supplies a table whose Surge reads 0.05 at 0x3C0.
        var buf = new byte[Base + 0x1000];
        Float32.EncodeLe(buf, 0x00, 100.0f);
        Float32.EncodeLe(buf, 0x40, float.NaN);       // stale Surge slot -> NaN read
        Float32.EncodeLe(buf, 0x3C0, 0.05f);          // correct (post-move) Surge

        var staleTable = TableWith(new List<OffsetField> {
            new OffsetField("Speed", new long[] { 0x00 }, Base),
            new OffsetField("Surge", new long[] { 0x40 }, Base),   // misaligned -> NaN
        });
        var freshTable = TableWith(new List<OffsetField> {
            new OffsetField("Speed", new long[] { 0x00 }, Base),
            new OffsetField("Surge", new long[] { 0x3C0 }, Base),  // correct
        });

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), staleTable,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            /*validateOffsets*/ true, LoaderServing(new List<OffsetTable> { freshTable }));

        // Act
        var sample = source.Sample(0.0);

        // Assert: the misread Surge triggered a refresh that read the correct float —
        // NOT silently NaN-passed. This is the live-path guarantee (surge=0.0X real).
        Assert.Equal(100.0, sample.Speed, 5);
        Assert.Equal(0.05, sample.Surge, 5);
        Assert.False(double.IsNaN(sample.Surge));
    }

    [Fact]
    public void ValidateOffsets_Disabled_Stale_Surge_Misread_Stays_NaN()
    {
        // Arrange: validateOffsets=false (legacy callers) — a stale Surge misread stays
        // NaN (no validation, no fabrication), preserving the old ungated behaviour.
        var buf = new byte[Base + 0x1000];
        Float32.EncodeLe(buf, 0x00, 100.0f);
        Float32.EncodeLe(buf, 0x40, float.NaN);
        Float32.EncodeLe(buf, 0x3C0, 0.05f);

        var staleTable = TableWith(new List<OffsetField> {
            new OffsetField("Speed", new long[] { 0x00 }, Base),
            new OffsetField("Surge", new long[] { 0x40 }, Base),
        });

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), staleTable,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            /*validateOffsets*/ false,
            LoaderServing(new List<OffsetTable> { TableWith(new List<OffsetField> {
                new OffsetField("Surge", new long[] { 0x3C0 }, Base) }) }));

        // Act
        var sample = source.Sample(0.0);

        // Assert: validation disabled -> no refresh, Surge stays NaN (silent no-signal).
        Assert.True(double.IsNaN(sample.Surge));
    }

    [Fact]
    public void ValidateOffsets_Refresh_Is_Bounded_To_One_Attempt_Per_Source()
    {
        // Arrange: the loader is called at most ONCE per source lifetime even if the
        // fresh table is still unreliable — so a persistently-stale game never re-scans
        // process memory on every tick (bounded-cost guard).
        var buf = new byte[Base + 0x1000];
        Float32.EncodeLe(buf, 0x00, 100.0f);
        Float32.EncodeLe(buf, 0x40, float.NaN);

        var staleTable = TableWith(new List<OffsetField> {
            new OffsetField("Speed", new long[] { 0x00 }, Base),
            new OffsetField("Surge", new long[] { 0x40 }, Base),
        });
        // The refresh loader also yields a table whose Surge is still NaN (bad fresh data).
        var stillBad = TableWith(new List<OffsetField> {
            new OffsetField("Speed", new long[] { 0x00 }, Base),
            new OffsetField("Surge", new long[] { 0x40 }, Base),
        });

        var calls = 0;
        System.Func<MemoryView, Action<string>?, List<OffsetTable>> loader = (v, _) => { calls++; return new List<OffsetTable> { stillBad }; };
        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), staleTable,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            /*validateOffsets*/ true, loader);

        // Act: sample twice — a misread on every tick must only refresh once.
        source.Sample(0.0);
        source.Sample(1.0);

        // Assert: exactly one validation/refresh attempt across both samples.
        Assert.Equal(1, calls);
    }
}