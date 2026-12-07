// TDD for the FROZEN-READ liveness instrument (t_a56ecb9e). Two overlapping
// concerns are proven deterministically WITHOUT a live game:
//   1. The instrument's semantics: it returns PINNED when a static buffer never
//      changes, LIVE when the backing store is rewriting between the two reads,
//      and NOT-SAMPLED when nothing is readable.
//   2. That a "frozen candidate" is distinguishable from a "pinned read": a live
//      span with a frozen sub-region still reports LIVE overall (the reader is
//      fine) while also isolating the frozen base — so any frozen candidate is
//      a genuine game constant, not an artifact of a pinned read layer.
//
// The production adapter then runs this exact probe against the live process.

using EdMoza.Memory.Offsets;
using EdMoza.Memory.Reading;

namespace EdMoza.Memory.Tests;

public class ReadLivenessProbeTests
{
    private static readonly LivenessProbeView LiveView = new();
    private static readonly LivenessProbeView StaticView = new();

    private sealed class LivenessProbeView
    {
        // Both views own byte storage so each test is fresh.
        public byte[] Bytes;
        public int WrittenTicks;
        public bool Mutate;

        public LivenessProbeView(byte[] bytes, bool mutate = false)
        {
            Bytes = bytes;
            Mutate = mutate;
        }

        public LivenessProbeView() : this(new byte[1], false) { }

        public MemoryView AsScalar(long baseAddr) =>
            new ByteArrayMemoryView(Bytes, baseAddr);

        public IBulkReadableMemoryView AsBulk(long baseAddr) =>
            new ByteArrayMemoryView(Bytes, baseAddr);

        /// <summary>Simulate the game rewriting the store every frame.</summary>
        public void FlipAWord(int offset)
        {
            Bytes[offset] ^= 0xFF;
            WrittenTicks++;
        }
    }

    // ------------------------------------------------------------------- helpers

    private static List<MemoryRegion> Regions(long start, bool[] writable)
    {
        var list = new List<MemoryRegion>();
        for (int i = 0; i < writable.Length; i++)
            list.Add(new MemoryRegion(start + (i * 16L * 1024 * 1024), 16L * 1024 * 1024, writable[i]));
        return list;
    }

    private static MemoryRegion OneRegion(long start, long len, bool writable = true)
        => new MemoryRegion(start, len, writable);

    // ------------------------------------------------------------- pinned buffer

    [Fact]
    public void StaticBuffer_ReportsPinned()
    {
        var bytes = new byte[64 * 1024];
        new Random(1).NextBytes(bytes);
        var view = new ByteArrayMemoryView(bytes, 0x1000);
        var probe = new ReadLivenessProbe(view, sleepMs: () => { });

        var result = probe.Probe(new[] { OneRegion(0x1000, bytes.Length) }, passes: 3, beatMs: 0);

        Assert.True(result.PassCount >= 3);
        Assert.Equal(0, result.TotalChangedWords);
        Assert.True(result.TotalSampledWords > 0);
        Assert.True(result.Pinned);
        Assert.False(result.Live);
        Assert.False(result.NotSampled);
    }

    // ----------------------------------------------------------------- live view

    [Fact]
    public void RewrittenBuffer_ReportsLive()
    {
        var bytes = new byte[64 * 1024];
        new Random(2).NextBytes(bytes);
        var backing = new LivenessProbeView(bytes, mutate: true);
        var view = new ByteArrayMemoryView(backing.Bytes, 0x1000);
        var probe = new ReadLivenessProbe(view, sleepMs: () => backing.FlipAWord(0));

        var result = probe.Probe(new[] { OneRegion(0x1000, bytes.Length) }, passes: 3, beatMs: 0);

        Assert.True(result.Live);
        Assert.True(result.TotalChangedWords > 0);
        Assert.False(result.Pinned);
    }

    // --------------------------------------------- frozen candidate, live reader

    [Fact]
    public void FrozenConstellation_WithinLiveSpan_StillReportsLiveAndIsolatesTheBase()
    {
        // One large span; the whole span is rewritten EXCEPT a 0x300-byte window at
        // the base of the strongest candidate (its 7-float constellation freezes while
        // surrounding heap churns). The reader must stay LIVE (it is re-reading) and
        // the frozen sub-region must measure 0 changes — the "frozen candidate is a
        // genuine constant, not a pinned reader" conclusion.
        int len = 4 * 1024 * 1024;
        var bytes = new byte[len];
        new Random(3).NextBytes(bytes);
        var backing = new LivenessProbeView(bytes, mutate: true);
        long focus = 0x1000 + 0x100_000;                   // ~1MB into the 4MB span
        int focusByte = (int)(focus - 0x1000);
        var view = new ByteArrayMemoryView(backing.Bytes, 0x1000);
        var probe = new ReadLivenessProbe(view, sleepMs: () =>
        {
            backing.WrittenTicks++;
            // Rewrite a far byte every beat so the span churns, but never touch the
            // focused constellation window (focus..focus+0x300 stays frozen).
            int far = (focusByte + 0x900) % (len - 8);
            backing.Bytes[far] ^= 0x01;
        });

        var result = probe.Probe(new[] { OneRegion(0x1000, len) }, passes: 3, beatMs: 0, focusAddress: focus);

        // The span reader is live (churn detected somewhere).
        Assert.True(result.Live, "reader must report LIVE when surrounding heap churns");
        // But the focused constellation itself is frozen (its own pass shows 0 changes).
        var focusPasses = result.Passes.FindAll(p => p.Start == focus);
        Assert.True(focusPasses.Count >= 1, "probe must re-read the focused candidate each pass");
        foreach (var fp in focusPasses)
            Assert.Equal(0, fp.ChangedWords);
    }

    // ------------------------------------------------------------ partial turnout

    [Fact]
    public void UnreadableSpan_IsSkipped_AndOtherRegionsStillCount()
    {
        var bytes = new byte[64 * 1024];
        new Random(4).NextBytes(bytes);
        var backing = new LivenessProbeView(bytes, mutate: true);
        var view = new ByteArrayMemoryView(backing.Bytes, 0x1000);
        var probe = new ReadLivenessProbe(view, sleepMs: () => backing.FlipAWord(0));

        // Region A far outside the buffer (unreadable -> skipped), region B inside.
        var regions = new List<MemoryRegion>
        {
            OneRegion(0xFFFF_0000, 8 * 1024 * 1024, writable: false),
            OneRegion(0x1000, bytes.Length),
        };

        var result = probe.Probe(regions, passes: 2, beatMs: 0);

        Assert.True(result.PassCount >= 1);            // at least the readable one returned
        Assert.True(result.Live);
        // Every returned pass must be the readable region only.
        foreach (var p in result.Passes)
            Assert.Equal(0x1000, p.Start);
    }

    // -------------------------------------------------------------- not sampled

    [Fact]
    public void NoReadableRegion_ReportsNotSampled()
    {
        var bytes = new byte[64];
        var view = new ByteArrayMemoryView(bytes, 0x1000);
        var probe = new ReadLivenessProbe(view, sleepMs: () => { });

        var result = probe.Probe(new[] { OneRegion(0x5000, 64, writable: true) }, passes: 2, beatMs: 0);

        Assert.True(result.NotSampled);
        Assert.False(result.Live);
        Assert.False(result.Pinned);
    }

    // ---------------------------------------------------- candidate float outage

    [Fact]
    public void UnreadableFocusAddress_ReadsZeroNotNaN()
    {
        // ByteArrayMemoryView returns 0.0f (finite) for out-of-range reads, so the
        // probe must forward that raw value rather than the NaN path (which only fires
        // when the underlying view itself yields a non-finite float).
        var bytes = new byte[16];
        var view = new ByteArrayMemoryView(bytes, 0x1000);
        var probe = new ReadLivenessProbe(view, sleepMs: () => { });
        Assert.Equal(0.0, probe.ReadFloatAt(0x9999_9999));
    }

    // ---------------------------------------------- non-bulk view is rejected

    [Fact]
    public void NonBulkView_IsRejected()
    {
        // A scalar-only view (no ReadBytes) cannot drive the probe.
        Assert.Throws<ArgumentException>(() =>
            new ReadLivenessProbe(new ScalarOnlyView(), sleepMs: () => { }));
    }

    private sealed class ScalarOnlyView : MemoryView
    {
        public long ReadPointer(long address) => 0L;
        public float ReadFloat(long address) => 0.0f;
    }
}
