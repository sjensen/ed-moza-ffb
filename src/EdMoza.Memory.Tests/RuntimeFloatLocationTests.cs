// t_3ff243e9 — version-agnostic runtime float location. The fix must locate the
// motion struct by FLOAT SIGNATURE over the process's readable regions, not by
// walking version-locked bundled pointers. Root-cause model (empirically proven by
// the R1 live probe): on game build 4.4.1.1 every bundled Horizons/Odyssey chain
// (rooted at a moved slot) collapses to address 0 -> NaN. The prior anchor-based
// recovery (t_d06f1838 / t_434fc24d) REQUIRED a working bundled field to anchor on,
// but with the whole pointer set dead there is no such field — so recovery was
// structurally impossible. A float-signature scan keys on the struct's OWN values
// (Speed + the six relative deltas), which a version bump cannot move.

using System;
using System.Collections.Generic;
using Xunit;

namespace EdMoza.Memory.Tests;

public class RuntimeFloatLocationTests
{
    // A REAL-process-shaped view: virtual address 0 is the unmapped null page and
    // out-of-range reads return 0 / 0.0f (the stale-pointer marker). Reads are at
    // absolute addresses, exactly like the live ProcessMemoryView.
    public sealed class RealProcessView : EdMoza.Memory.Offsets.MemoryView
    {
        private readonly float[] _valueMemory;
        private readonly long _base;

        public RealProcessView(float[] valueMemory, long baseAddress)
        {
            _valueMemory = valueMemory;
            _base = baseAddress;
        }

        public long ReadPointer(long address)
        {
            if (address == 0) return 0L;
            if (address < _base || address >= _base + _valueMemory.Length) return 0L;
            var offset = (int)(address - _base);
            if (offset >= _valueMemory.Length) return 0L;
            var v = _valueMemory[offset];
            return (long)BitConverter.ToUInt64(BitConverter.GetBytes((ulong)v), 0);
        }

        public float ReadFloat(long address)
        {
            if (address == 0) return 0.0f;
            if (address < _base || address >= _base + _valueMemory.Length) return 0.0f;
            var offset = (int)(address - _base);
            if (offset >= _valueMemory.Length) return 0.0f;
            return _valueMemory[offset];
        }
    }

    private const long StructBase = 0x7F45_0000_0000L;
    private const long HeapBase = 0x7F45_1000_0000L;

    /// <summary>A live-process-shaped buffer with a motion struct at StructBase and
    /// a large unrelated readable heap that does NOT contain a struct signature.</summary>
    private static RealProcessView ProcessWithMotionStruct()
    {
        // The struct: Speed at base, then the six deltas (matching FieldDeltas —
        // the XML-relative layout: each final offset minus Speed's 0x150):
        // Surge 0x270, Sway 0x268, Heave 0x26C, Pitch 0x288, Roll 0x290, Yaw 0x28C.
        // The heap is readable but carries plausible-but-structless noise.
        var m = new float[0x4000];
        m[0] = 800.0f;         // Speed
        m[0x270] = 0.05f;      // Surge (in-domain accel)
        m[0x268] = -0.2f;      // Sway
        m[0x26C] = 0.1f;       // Heave
        m[0x288] = 0.4f;       // Pitch
        m[0x290] = 2.1f;       // Roll
        m[0x28C] = -0.7f;      // Yaw
        return new RealProcessView(m, StructBase);
    }

    private static List<EdMoza.Memory.Offsets.MemoryRegion> Regions(
        params (long start, long length, bool writable)[] rs)
    {
        var l = new List<EdMoza.Memory.Offsets.MemoryRegion>();
        foreach (var (start, length, writable) in rs)
            l.Add(new EdMoza.Memory.Offsets.MemoryRegion(start, length, writable));
        return l;
    }

    // ---- ProcMapsParser: pure /proc/maps reader

    [Fact]
    public void ProcMapsParser_Reads_R_Regions_And_Skips_NonReadable()
    {
        var content =
            "55f0-55f1 r-xp 00000000 00:00 0 /bin/true\n" +
            "55f1-55f2 r--p 00000000 00:00 0 /bin/true\n" +
            "55f2-55f3 --xp 00000000 00:00 0 [anon]\n" +
            "7ffc-7fff rw-p 00000000 00:00 0 [stack]\n";
        var regions = EdMoza.Memory.Offsets.ProcMapsParser.ParseReadable(content);

        // r-xp, r--p and rw-p are readable; --xp (no 'r') is skipped.
        Assert.Equal(3, regions.Count);
        Assert.Contains(regions, r => r.Start == 0x55f1 && r.Length == 1);
        Assert.Contains(regions, r => r.Start == 0x7ffc && r.Length == 3);
    }

    [Fact]
    public void ProcMapsParser_Handles_Empty_And_Garbage_Input()
    {
        Assert.Empty(EdMoza.Memory.Offsets.ProcMapsParser.ParseReadable(""));
        Assert.Empty(EdMoza.Memory.Offsets.ProcMapsParser.ParseReadable(null!));
        Assert.Empty(EdMoza.Memory.Offsets.ProcMapsParser.ParseReadable("not a maps line"));
        Assert.Empty(EdMoza.Memory.Offsets.ProcMapsParser.ParseReadable("abcd-efgh r--p 0 0 0\n"));
    }

    [Fact]
    public void ProcMapsParser_Parses_WindowsVirtualQuery_Emissions()
    {
        // Regression (t_3ff243e9 live probe): WinVirtualQuery.EnumerateVirtualRegions
        // emitted "0x..-0x.. r--" which the parser rejected (0 regions despite 2242
        // readable lines) -> the pointer-independent scan could never engage on live
        // Windows. The emitter now writes bare-hex /proc/maps format; the parser is
        // ALSO defensive against a 0x/0X prefix. Both spellings must parse.
        var bare =
            "699A0000-699A1000 r-- 00000000 00:00 0\n" +
            "69A16000-69A2C000 rw- 00000000 00:00 0\n" +
            "7FF90000-7FF90004 --x 00000000 00:00 0\n";
        var prefixed =
            "0x699A0000-0x699A1000 r-- 00000000 00:00 0\n" +
            "0X69A16000-0X69A2C000 rw- 00000000 00:00 0\n";

        var fromBare = EdMoza.Memory.Offsets.ProcMapsParser.ParseReadable(bare);
        var fromPrefixed = EdMoza.Memory.Offsets.ProcMapsParser.ParseReadable(prefixed);

        Assert.Equal(2, fromBare.Count);   // r-- and rw- readable; --x not
        Assert.Contains(fromBare, r => r.Start == 0x699A0000 && r.Length == 0x1000 && !r.Writable);
        Assert.Contains(fromBare, r => r.Start == 0x69A16000 && r.Length == 0x16000 && r.Writable);
        Assert.Equal(2, fromPrefixed.Count);
        Assert.Contains(fromPrefixed, r => r.Start == 0x699A0000 && r.Length == 0x1000 && !r.Writable);
        Assert.Contains(fromPrefixed, r => r.Start == 0x69A16000 && r.Writable);
    }

    // ---- Pointer-independent signature scan

    [Fact]
    public void Region_Signature_Scan_Locates_The_Struct_Without_Any_Pointer()
    {
        // The card's core: locate the motion struct by FLOAT SIGNATURE over readable
        // regions. No bound address, no bundled chain, no anchor — just a region to
        // scan and the struct's own values.
        var view = ProcessWithMotionStruct();
        var regions = Regions((HeapBase, 0x1000, true), (StructBase, 0x4000, true)); // heap (no hit) then struct
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800.0f, surgeRef: 0.0f);
        config.MinWritableRegionBytes = 0; // pure-signature test: regions are small fixtures
        config.ReadableRegions = regions;

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.NotNull(result);
        Assert.Equal("runtime-scanned", result.Source);
        var speedField = result.Find("Speed");
        Assert.NotNull(speedField);
        Assert.Equal(StructBase, speedField.Base);
        var srv = result.Find("Speed");
        Assert.NotNull(srv);

        // Surge recovered at the known delta from the found Speed base.
        var surgeField = result.Find("Surge");
        Assert.NotNull(surgeField);
        var surge = EdMoza.Memory.Offsets.ChainWalker.Read(surgeField, view);
        Assert.True(Math.Abs(surge - 0.05) < 1e-3);
    }

    [Fact]
    public void Region_Signature_Scan_Rejects_An_AllZero_Region()
    {
        // A zeroed page is NOT a motion struct (no signal in any delta) — the scan
        // must refuse it rather than fabricate a table from an indifferent buffer.
        var m = new float[0x4000]; // all zeros — plausible Speed AND zeroed deltas
        m[0] = 0.0f;
        var view = new RealProcessView(m, StructBase);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500f, surgeRef: 0f);
        config.MinWritableRegionBytes = 0; // signature-rejection test: small fixture region
        config.ReadableRegions = Regions((StructBase, 0x4000, true));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.Null(result);
    }

    [Fact]
    public void Region_Signature_Scan_Rejects_Structless_Noise()
    {
        // Readable regions whose floats are plausible in isolation but NOT a full
        // struct signature (missing/implausible deltas) must not match.
        var m = new float[0x4000];
        m[0] = 800.0f;                 // plausible Speed
        m[0x290] = 1e9f;               // Roll implausibly huge -> signature breaks
        var view = new RealProcessView(m, StructBase);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        config.MinWritableRegionBytes = 0; // signature-rejection test: small fixture region
        config.ReadableRegions = Regions((StructBase, 0x4000, true));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.Null(result);
    }

    [Fact]
    public void Region_Signature_Scan_Rejects_StructIn_A_ReadOnly_Region()
    {
        // LIVE regression (t_3ff243e9 writeup): the first "successful" live scan
        // matched Speed=5.42 at 0x699A2A48 inside the READ-ONLY PE image (r--,
        // offset 0x0) — an executable mapping's arbitrary floats read exactly like
        // a motion struct but are never written. A live motion struct is updated
        // every frame, so it can only live in a WRITABLE region; a read-only image
        // must never qualify, else every deploy matches the module base.
        var view = ProcessWithMotionStruct(); // real struct values, incl. Speed
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        // Same struct, same values — but reported as read-only (the PE image):
        config.MinWritableRegionBytes = 0; // isolate the read-only rule from the size gate
        config.ReadableRegions = Regions((StructBase, 0x4000, false));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.Null(result); // read-only image is NOT a struct home
    }

    [Fact]
    public void Region_Signature_Scan_Rejects_A_Frozen_Constant_In_A_Small_Writable_Section()
    {
        // LIVE regression (t_3ff243e9 writeup): the scan matched Speed=1.889 fixed
        // across a 100%-throttle maneuver — a FROZEN constant in a ~20 KB writable
        // static-data section at 0x18008E77C, not the live struct (real speed decays
        // toward 0 with flight assist on; a real struct's speed would have MOVED).
        // Per-frame game state lives in large heaps (live process has writable
        // regions up to ~1.6 GB); a small writable section is a static buffer, never
        // a struct home. The size gate rejects it.
        var view = ProcessWithMotionStruct(); // a perfectly valid struct signature
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        config.MinWritableRegionBytes = 1 * 1024 * 1024; // 1 MB heap gate (default)
        // Struct values live in a tiny 20 KB writable region (like the frozen constant):
        config.ReadableRegions = Regions((StructBase, 20 * 1024, true));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.Null(result); // too small to be a game heap -> not a struct home
    }

    [Fact]
    public void Region_Signature_Scan_Finds_Struct_When_The_Same_Region_Is_A_Large_Heap()
    {
        // Control: the IDENTICAL struct/signature in a large (>= 1 MB) writable heap
        // MUST be located — proves the frozen-constant rejection is about heap size,
        // not the signature.
        var view = ProcessWithMotionStruct();
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        config.MinWritableRegionBytes = 1 * 1024 * 1024;
        config.ReadableRegions = Regions((StructBase, 4 * 1024 * 1024, true));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.NotNull(result);
        Assert.Equal(StructBase, result.Find("Speed")!.Base);
    }

    [Fact]
    public void Region_Signature_Scan_Finds_Struct_When_The_Same_Region_Is_Writable()
    {
        // Control for the read-only rule: identical struct/values but the region is
        // writable -> the scan MUST locate it (proves the rejection above is about
        // region writability, not the signature).
        var view = ProcessWithMotionStruct();
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        config.MinWritableRegionBytes = 0; // control test: signature, not size gate
        config.ReadableRegions = Regions((StructBase, 0x4000, true));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.NotNull(result);
        Assert.Equal(StructBase, result.Find("Speed")!.Base);
    }

    [Fact]
    public void Region_Signature_Scan_Rejects_A_Frozen_Struct_When_Liveness_Probe_Is_On()
    {
        // The t_3ff243e9 live failure: even a large writable region can hold a FROZEN
        // constant that reads exactly like the motion struct (the operator flew at
        // 33 then 346 m/s while the winner pinned an immutable Speed=1.0). A genuine
        // in-flight struct is rewritten EVERY frame, so its Speed changes between two
        // reads. This view is a static array (frozen bits always) — with the probe on
        // the scan must NOT fabricate a table from it.
        var view = ProcessWithMotionStruct(); // a perfect signature, but frozen
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        config.MinWritableRegionBytes = 0;
        config.LivenessProbeDelayMs = 1;     // probe on: any frozen hit must be rejected
        config.ReadableRegions = Regions((StructBase, 0x4000, true));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.Null(result); // static buffer = not live, not a struct home
    }

    [Fact]
    public void Region_Signature_Scan_Accepts_When_Liveness_Probe_Is_Off()
    {
        // Control: the IDENTICAL frozen view IS located when the probe is disabled
        // (the synthetic/buffer path) — proving the rejection above comes from the
        // liveness gate, not from the signature or the size gate.
        var view = ProcessWithMotionStruct();
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        config.MinWritableRegionBytes = 0;
        config.LivenessProbeDelayMs = 0;     // probe off (default)
        config.ReadableRegions = Regions((StructBase, 0x4000, true));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.NotNull(result);
        Assert.Equal(StructBase, result.Find("Speed")!.Base);

        // SCOTT-DIRECTIVE (chain-gives-all-axes): once the anchor (Speed) float address
        // is resolved, the OTHER SIX Horizons vectors share the same chain prefix
        // (04206C48->8->368->4B8) and differ only in the final float offset — Speed=0x150,
        // Sway=0x3B8, Heave=0x3BC, Surge=0x3C0, Pitch=0x3D8, Yaw=0x3DC, Roll=0x3E0 — so
        // each is the Speed base plus a fixed relative delta. Verify the scanned table
        // derives ALL SEVEN axes from the single located anchor, not just the Speed field:
        // every channel field shares the anchor base and carries the relative delta as its
        // single-offset chain (ChainWalker.FloatAddress == anchorBase + delta).
        Assert.NotNull(result.Find("Surge"));
        Assert.Equal(StructBase, result.Find("Surge")!.Base);
        Assert.Equal(0x270, result.Find("Surge")!.Offsets[0]);  // 0x3C0 - 0x150
        Assert.Equal(0x268, result.Find("Sway")!.Offsets[0]);   // 0x3B8 - 0x150
        Assert.Equal(0x26C, result.Find("Heave")!.Offsets[0]);  // 0x3BC - 0x150
        Assert.Equal(0x288, result.Find("Pitch")!.Offsets[0]);  // 0x3D8 - 0x150
        Assert.Equal(0x28C, result.Find("Yaw")!.Offsets[0]);    // 0x3DC - 0x150
        Assert.Equal(0x290, result.Find("Roll")!.Offsets[0]);   // 0x3E0 - 0x150
        Assert.Single(result.Find("Surge")!.Offsets);  // single-offset derived chain
    }

    [Fact]
    public void Region_Signature_Scan_Rejects_Live_Speed_With_Frozen_Channel_Neighbors()
    {
        // t_3ff243e9 round-2 live: the locked struct read Speed sweeping +2.7 -> -7.33
        // while Surge sat bit-identical -0.985758 for ~18s — a live SINGLE cell whose
        // channel neighbors are frozen is a false winner. The whole-struct liveness probe
        // must reject it: Speed differs between reads, but NONE of the six delta-channel
        // neighbors change. (The round-1 probe checked Speed only and passed this lock.)
        var view = LiveSpeedFrozenNeighborsView();
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500f, surgeRef: 0f);
        config.MinWritableRegionBytes = 0;
        config.LivenessProbeDelayMs = 1;     // probe on: frozen-neighbor struct must be rejected
        config.ReadableRegions = Regions((StructBase, 0x4000, true));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.Null(result);
    }

    /// <summary>A view whose Speed cell changes value (positive) between reads — so it
    /// PASSES a Speed-only liveness probe — but whose six delta-channel neighbors are
    /// FROZEN bits-identical. This is the round-2 false-winner shape: a live scalar with
    /// a static surrounding byte pattern.</summary>
    private static EdMoza.Memory.Offsets.MemoryView LiveSpeedFrozenNeighborsView()
    {
        var m = new float[0x4000];
        m[0] = 800.0f;         // Speed: changes to a new positive value on next read
        m[0x270] = -0.985758f; // Surge (frozen)
        m[0x268] = 0.0f;       // Sway (frozen)
        m[0x26C] = 0.0f;       // Heave (frozen)
        m[0x288] = 1.0f;       // Pitch (frozen)
        m[0x290] = 0.0f;       // Roll (frozen)
        m[0x28C] = 0.0f;       // Yaw (frozen)
        return new LiveSpeedFrozenView(new RealProcessView(m, StructBase), StructBase);
    }

    /// <summary>Wraps a view: each read of the Speed cell returns an increasing positive
    /// value (live) while every channel neighbor stays frozen. Speed-liveness would pass;
    /// whole-struct liveness must reject (no channel changes).</summary>
    private sealed class LiveSpeedFrozenView : EdMoza.Memory.Offsets.MemoryView
    {
        private readonly EdMoza.Memory.Offsets.MemoryView _inner;
        private readonly long _speedAddr;
        private int _reads;

        public LiveSpeedFrozenView(EdMoza.Memory.Offsets.MemoryView inner, long structBase)
        {
            _inner = inner;
            _speedAddr = structBase;
        }

        public long ReadPointer(long address) => _inner.ReadPointer(address);

        public float ReadFloat(long address)
        {
            if (address == _speedAddr) return 800.0f + (++_reads); // 801, 802, ...
            return _inner.ReadFloat(address);
        }
    }

    [Fact]
    public void Region_Signature_Scan_Rejects_When_Liveness_Read_Flips_Sign()
    {
        // t_3ff243e9 live: the located "Speed" sometimes read NEGATIVE on re-read
        // (-2.3, -5.0 m/s). A scalar Speed can never be negative — a cell that
        // passes the gate (>=1.0) then goes negative within the probe window is
        // oscillating noise, not a speed field. The liveness probe must reject it.
        var view = FlipSignView();
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        config.MinWritableRegionBytes = 0;
        config.LivenessProbeDelayMs = 1;     // probe on: sign-flip must be rejected
        config.ReadableRegions = Regions((StructBase, 0x4000, true));

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.Null(result);
    }

    /// <summary>A view whose Speed cell reads a positive value once (passing the
    /// scan gate) and then a negative value on the liveness re-read — the live
    /// oscillating-noise case. All structural channels are the real struct's.</summary>
    private static EdMoza.Memory.Offsets.MemoryView FlipSignView()
    {
        var m = new float[0x4000];
        m[0] = 800.0f;         // Speed: first read passes the gate
        m[0x270] = 0.05f;      // Surge
        m[0x268] = -0.2f;      // Sway
        m[0x26C] = 0.1f;       // Heave
        m[0x288] = 0.4f;       // Pitch
        m[0x290] = 2.1f;       // Roll
        m[0x28C] = -0.7f;      // Yaw
        var baseView = new RealProcessView(m, StructBase);
        // First read of the Speed cell returns the real (positive) value; every
        // SECOND read of that cell flips negative — exactly the live oscillating
        // noise that passed the gate once then dives below zero.
        return new FlippingView(baseView, StructBase);
    }

    /// <summary>Wraps a view: the SECOND read of the struct's Speed cell returns
    /// a negative value — a cell that passes the scan gate then oscillates below
    /// zero on re-read (the live noise signature, t_3ff243e9).</summary>
    private sealed class FlippingView : EdMoza.Memory.Offsets.MemoryView
    {
        private readonly EdMoza.Memory.Offsets.MemoryView _inner;
        private readonly long _speedAddr;
        private bool _flipped;

        public FlippingView(EdMoza.Memory.Offsets.MemoryView inner, long structBase)
        {
            _inner = inner;
            _speedAddr = structBase;
        }

        public long ReadPointer(long address) => _inner.ReadPointer(address);

        public float ReadFloat(long address)
        {
            if (address == _speedAddr)
            {
                if (_flipped) return -5.0f;
                _flipped = true;
            }
            return _inner.ReadFloat(address);
        }
    }

    [Fact]
    public void Region_Signature_Scan_With_No_Regions_Is_Honest_No_Recovery()
    {
        var view = ProcessWithMotionStruct();
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        config.ReadableRegions = new List<EdMoza.Memory.Offsets.MemoryRegion>();

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.Null(result);
    }

    [Fact]
    public void Region_Signature_Scan_Reports_Candidates_And_Winner_On_Trace()
    {
        // R1: every candidate tried is recorded on the trace; the recovered struct is
        // flagged as the winner, so the reader can log the whole location track.
        var view = ProcessWithMotionStruct();
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800f, surgeRef: 0f);
        config.MinWritableRegionBytes = 0; // signature+trace test: small fixture regions
        config.ReadableRegions = Regions((StructBase, 0x4000, true));
        var trace = new EdMoza.Memory.Offsets.ScanTrace();

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config, trace);

        Assert.NotNull(result);
        Assert.True(trace.CandidateCount > 0);       // the scan tried candidates
        Assert.NotNull(trace.Winner);
        Assert.Equal(StructBase, trace.Winner.Address); // the winner is the struct base
    }

    [Fact]
    public void ScanTrace_No_Hit_Is_Empty_And_Honest()
    {
        var trace = new EdMoza.Memory.Offsets.ScanTrace();
        Assert.Equal(0, trace.CandidateCount);
        Assert.Null(trace.Winner);
        Assert.Contains("no-hit", trace.ToString());
    }

    [Fact]
    public void LogScanTrace_Routes_Every_Candidate_And_Winner_Through_The_Sink()
    {
        // R1 (round-2 review, Defect 2): ScanTrace was Console-only before; the per-candidate
        // location track never reached bridge.log. When a sink is supplied (the R1 diagnostic
        // sink that writes the `mem` lines), EVERY candidate addr+value (hit/miss) and the
        // recovered winner must flow through it.
        var trace = new EdMoza.Memory.Offsets.ScanTrace();
        trace.AddCandidate(0x1000, 1.234f, isWinner: false);
        trace.AddCandidate(0x2000, float.NaN, isWinner: false);
        trace.AddCandidate(0x3000, 800.0f, isWinner: true);

        var lines = new List<string>();
        EdMoza.Memory.Offsets.OffsetLogger.LogScanTrace(trace, lines.Add);

        Assert.Contains(lines, l => l.Contains("scan candidate @0x1000") && l.Contains("hit") == false);
        Assert.Contains(lines, l => l.Contains("scan candidate @0x2000") && l.Contains("value=NaN"));
        Assert.Contains(lines, l => l.Contains("scan candidate @0x3000") && l.Contains("hit"));
        Assert.Contains(lines, l => l.Contains("scan winner @0x3000"));
    }

    // ---- Loader-level: the live path routes through readable-region enumeration.

    [Fact]
    public void SmartOffsetLoader_Uses_Regions_When_View_Is_A_Real_Process_View()
    {
        // SmartOffsetLoader.ReadableRegionsOf only returns regions for a
        // ProcessMemoryView (real attach). Synthetic buffer views yield an empty set —
        // the anchored/legacy path is used instead. This guards the live wiring without
        // touching an OS process.
        var buffer = ProcessWithMotionStruct();
        var regions = EdMoza.Memory.Offsets.SmartOffsetLoader.ReadableRegionsOf(buffer);
        Assert.Empty(regions); // a synthetic MemoryView is not a ProcessMemoryView
    }

    // ---- R1 per-field diagnostic line from the reader

    [Fact]
    public void MemoryMotionSource_Emits_PerField_Diagnostics()
    {
        // R1: the reader logs, per field, the chain walked, the resolved float address,
        // the RAW value before gating, the sanity gate decision + bound, and refresh
        // state. This line is the diagnostic-first evidence shipped in bridge.log.
        var view = ProcessWithMotionStruct();
        var table = new EdMoza.Memory.Offsets.OffsetTable(
            "runtime-scanned", "runtime-detected", "auto",
            new System.Collections.Generic.List<EdMoza.Memory.Offsets.OffsetField>
            {
                new EdMoza.Memory.Offsets.OffsetField("Speed", new long[] { 0 }, StructBase),
                new EdMoza.Memory.Offsets.OffsetField("Surge", new long[] { 0x3C0 }, StructBase),
            });

        var lines = new List<string>();
        var source = new EdMoza.Memory.Reading.MemoryMotionSource(
            view, table, diagnosticLog: lines.Add);

        source.Sample(0.0);

        Assert.Contains(lines, l => l.Contains("field=Speed") && l.Contains("raw=800") && l.Contains("gate=pass"));
        Assert.Contains(lines, l => l.Contains("field=Surge") && l.Contains("addr=0x") && l.Contains("gate=pass"));
    }

    [Fact]
    public void MemoryMotionSource_Diag_Shows_Refresh_Fired_And_Rejected_Raw()
    {
        // A stale Surge (raw NaN) with validateOffsets triggers refresh; the diagnostic
        // line must surface refresh=FIRED and the rejected (gated) raw value.
        var m = new float[0x4000];   // STALE array
        m[0] = 800.0f;               // Speed OK
        m[0x3C0] = float.NaN;        // bundled Surge slot reads NaN -> triggers refresh
        m[0x3D0] = 0.09f;            // the RECOVERED Surge slot (a shifted layout)
        var staleView = new RealProcessView(m, StructBase);
        var table = new EdMoza.Memory.Offsets.OffsetTable(
            "bundled", "4.4.1.0", "Horizons",
            new System.Collections.Generic.List<EdMoza.Memory.Offsets.OffsetField>
            {
                new EdMoza.Memory.Offsets.OffsetField("Speed", new long[] { 0 }, StructBase),
                new EdMoza.Memory.Offsets.OffsetField("Surge", new long[] { 0x3C0 }, StructBase),
            });

        var lines = new List<string>();
        // The refresh recovers Surge at a SHIFTED slot (Speed+0x3D0) in the same live
        // view — the real recovery, where the re-read after the swap hits a live value.
        var fixTable = new EdMoza.Memory.Offsets.OffsetTable(
            "runtime-scanned", "runtime-detected", "auto",
            new System.Collections.Generic.List<EdMoza.Memory.Offsets.OffsetField>
            {
                new EdMoza.Memory.Offsets.OffsetField("Speed", new long[] { 0 }, StructBase),
                new EdMoza.Memory.Offsets.OffsetField("Surge", new long[] { 0x3D0 }, StructBase),
            });

        var source = new EdMoza.Memory.Reading.MemoryMotionSource(
            staleView, table,
            validateOffsets: true,
            refreshOffsets: (v, _) => new System.Collections.Generic.List<EdMoza.Memory.Offsets.OffsetTable> { fixTable },
            diagnosticLog: lines.Add);

        var sample = source.Sample(0.0);

        // The refresh fired (stale first read), the swap recovered a finite Surge.
        Assert.Contains(lines, l => l.Contains("field=Surge") && l.Contains("refresh=FIRED"));
        Assert.Contains(lines, l => l.Contains("field=Surge") && l.Contains("raw=NaN") && l.Contains("gate=reject"));
        Assert.False(double.IsNaN(sample.Surge));
        Assert.True(Math.Abs(sample.Surge - 0.09) < 1e-3);
    }
}