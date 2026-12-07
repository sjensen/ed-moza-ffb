// Headless unit tests for the PURE chain-selection stage of the read-only
// PointerScanner (t_c5414e0c). These run on Linux with ByteArrayMemoryView +
// synthetic regions + a synthetic ModuleImage — no Windows API, no process.
//
// The scan model under test: given a static module range and a target address T,
// find 8-byte pointer slots *S == T (pointers pointing at T), then "pointers to
// pointers": slots whose value is a previous slot's ADDRESS, up to a bounded depth.
// A chain is complete when the outer slot lands inside the module range; its module
// offset is the restart-persistent anchor and intermediate offsets are 0 (the
// equality scan matches pointers-that-point-directly-at-the-next-slot).

using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

public sealed class PointerScannerTests
{
    // A single flat buffer over absolute addresses [0x1000, 0x6000). The view base is
    // the first address so byte index == address - viewBase.
    private const long ViewBase = 0x1000;
    private const long ModuleBase = 0x1000;
    private const long ModuleSize = 0x100;   // module range [0x1000, 0x1100)
    private const long HeapStart = 0x2000;
    private const long HeapLen = 0x3000;     // heap range [0x2000, 0x5000)

    private static MemoryRegion[] Regions() => new[]
    {
        new MemoryRegion(ModuleBase, ModuleSize),
        new MemoryRegion(HeapStart, HeapLen),
    };

    private static byte[] NewBuffer() => new byte[checked((int)(HeapStart + HeapLen - ViewBase))];

    private static void Put(byte[] buf, long addr, long value)
    {
        int i = checked((int)(addr - ViewBase));
        for (int b = 0; b < 8; b++)
            buf[i + b] = (byte)((value >> (8 * b)) & 0xFF);
    }

    private static ModuleImage Module() => new("EliteDangerous64.exe", ModuleBase, ModuleSize);

    /// <summary>Test 1 — a 4-deep module-rooted chain resolving exactly to the target.</summary>
    [Fact]
    public void FindsDeepChainResolvingToTarget()
    {
        const long target = 0x2000;
        var buf = NewBuffer();
        // Slot at 0x3200 holds the target value (level-0 site: *0x3200 == T).
        Put(buf, 0x3200, target);
        // Pointers-to-pointers up to a module root:
        Put(buf, 0x3100, 0x3200);
        Put(buf, 0x3000, 0x3100);
        Put(buf, ModuleBase + 0x40, 0x3000);   // static module root slot
        var view = new ByteArrayMemoryView(buf, ViewBase);

        var chains = PointerChainScanner.Scan(Module(), view, Regions(), target, new PointerScanConfig());

        Assert.NotNull(chains);
        Assert.NotEmpty(chains);
        var chain = chains[0];
        Assert.Equal(0x40L, chain.ModuleOffset);
        Assert.Equal(4, chain.Depth);
        Assert.Equal(target, chain.Target);
        // The emitted chain re-walks to the target on the same view (live validation).
        Assert.Equal(target, chain.ResolveTarget(view));
    }

    /// <summary>Test 2 — ranking: fewest deref hops first, then highest module offset.</summary>
    [Fact]
    public void RanksShallowestFirstThenHighestModuleOffset()
    {
        const long target = 0x5000;
        var buf = NewBuffer();
        // Depth-2 chain rooted at module+0x20.
        Put(buf, 0x4100, target);          // level-0 site
        Put(buf, 0x4000, 0x4100);          // level-1 site
        Put(buf, ModuleBase + 0x20, 0x4000); // level-2 module root
        // Two depth-1 chains rooted directly at module+0x40 and module+0x60.
        Put(buf, ModuleBase + 0x40, target);
        Put(buf, ModuleBase + 0x60, target);
        var view = new ByteArrayMemoryView(buf, ViewBase);

        var chains = PointerChainScanner.Scan(Module(), view, Regions(), target, new PointerScanConfig());

        Assert.NotNull(chains);
        Assert.Equal(3, chains.Count);
        // Depth-1 first, ordered by descending module offset; then the depth-2 chain.
        Assert.Equal(0x60, chains[0].ModuleOffset);
        Assert.Equal(1, chains[0].Depth);
        Assert.Equal(0x40, chains[1].ModuleOffset);
        Assert.Equal(1, chains[1].Depth);
        Assert.Equal(0x20, chains[2].ModuleOffset);
        Assert.Equal(3, chains[2].Depth);
        foreach (var c in chains)
        {
            Assert.Equal(target, c.ResolveTarget(view));
        }
    }

    /// <summary>Test 3 — a direct (level-0) module root yields a depth-1 chain.</summary>
    [Fact]
    public void LevelZeroModuleRoot_ProducesDepthOneChain()
    {
        const long target = 0x2600;
        var buf = NewBuffer();
        Put(buf, ModuleBase + 0x10, target); // static global directly points at T
        var view = new ByteArrayMemoryView(buf, ViewBase);

        var chains = PointerChainScanner.Scan(Module(), view, Regions(), target, new PointerScanConfig());

        Assert.Single(chains);
        Assert.Equal(0x10, chains[0].ModuleOffset);
        Assert.Equal(1, chains[0].Depth);
        Assert.Equal(target, chains[0].ResolveTarget(view));
    }

    /// <summary>Test 4 — an unreachable target returns an empty list, never throws.</summary>
    [Fact]
    public void UnreachableTarget_ReturnsEmpty()
    {
        const long target = 0x2ABC;
        var buf = NewBuffer();
        // A reachable-looking slot chain to a DIFFERENT address.
        Put(buf, 0x3200, 0x2FFF);
        Put(buf, 0x3100, 0x3200);
        Put(buf, ModuleBase + 0x40, 0x3100);
        var view = new ByteArrayMemoryView(buf, ViewBase);

        var chains = PointerChainScanner.Scan(Module(), view, Regions(), target, new PointerScanConfig());

        Assert.NotNull(chains);
        Assert.Empty(chains);
    }

    /// <summary>Test 5 — null/empty/invalid inputs return empty without throwing.</summary>
    [Fact]
    public void NullAndInvalidInputs_ReturnEmptyNoThrow()
    {
        var target = 0x2000L;
        var view = new ByteArrayMemoryView(NewBuffer(), ViewBase);
        Assert.Empty(PointerChainScanner.Scan(Module(), view, Array.Empty<MemoryRegion>(), target, null));
        Assert.Empty(PointerChainScanner.Scan(Module(), null, Regions(), target, null));
        Assert.Empty(PointerChainScanner.Scan(Module(), view, Regions(), 0L, null));      // non-positive target
        Assert.Empty(PointerChainScanner.Scan(default(ModuleImage), view, Regions(), target, null)); // empty module
    }

    /// <summary>Test 6 — a very small read budget still terminates without throwing.</summary>
    [Fact]
    public void BoundedReadCap_ReturnsWithoutThrowing()
    {
        var target = 0x2000L;
        var view = new ByteArrayMemoryView(NewBuffer(), ViewBase);
        var cfg = new PointerScanConfig { MaxReadBytes = 8 }; // one slot, then budget exhausted
        var chains = PointerChainScanner.Scan(Module(), view, Regions(), target, cfg);
        Assert.NotNull(chains);
        Assert.Empty(chains);
    }

    /// <summary>Test 7 — ModuleListParser turns native module-list text into ModuleImage values.</summary>
    [Fact]
    public void ModuleListParser_ParsesLinesAndSkipsMalformed()
    {
        const string text =
            "EliteDangerous64.exe 0x7FF600000000 0x200000\n" +
            "\n" +
            "not-a-module\n" +
            "bad 0x0 0x0\n" +
            "D3D12.dll 0x7FF700000000 0x2FB0000\r\n";
        var images = ModuleListParser.Parse(text);

        Assert.Equal(2, images.Count);
        Assert.Equal("EliteDangerous64.exe", images[0].Name);
        Assert.Equal(0x7FF600000000L, images[0].BaseAddress);
        Assert.Equal(0x200000L, images[0].Size);
        Assert.True(images[0].Contains(0x7FF600004000L));
        Assert.False(images[0].Contains(0x7FF600300000L));
        Assert.Equal("D3D12.dll", images[1].Name);
    }
}