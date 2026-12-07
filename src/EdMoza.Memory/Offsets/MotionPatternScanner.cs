// Runtime process-memory scanner that locates motion field offsets by matching
// the KNOWN FLOAT LAYOUT of the motion struct (pointer-independent). Works by
// scanning the readable regions of the attached process for the seven canonical
// channels at their stable relative deltas from the Speed float — the same
// layout community research derives (the vendored XML's Offset_4 set), NOT a
// version-locked root slot. Where the bundled/anchored paths key on a root
// pointer that a game patch can move (t_3ff243e9: game 4.4.1.1 moves every
// bundled chain to address 0 -> NaN), a float-signature scan keys on the
// struct's own values, which are version-independent by construction.
//
// Every candidate address the scan tries is reported through ScanTrace so the
// reader can log it (R1 diagnostic-first): each candidate tried + its value,
// and the recovered winner. An empty region set (cannot read the process)
// yields honest no-recovery, never a invented table.

using System;
using System.Collections.Generic;

namespace EdMoza.Memory.Offsets;

/// <summary>Configuration for the motion pattern scanner.</summary>
public sealed class ScanConfig
{
    /// <summary>Initial Speed expectation (non-zero in flight) used to seed the
    /// signed-float search. Once scanning, the scan accepts any plausible Speed.</summary>
    public double ExpectedSpeed { get; set; }

    /// <summary>Reference value near the Surge field to help locate it (e.g., known constant from game).</summary>
    public float SurgeReferenceValue { get; set; }

    /// <summary>
    /// Optional readable regions to scan (pointer-independent float-signature
    /// path). When set and non-empty, the scan enumerates these regions for a
    /// plausible motion struct by its float layout — it does NOT walk any version
    /// -locked pointer and does NOT need an anchor address. Live attach provides
    /// this via <see cref="ProcessRegions.ReadableOf"/>. When absent/empty the
    /// legacy anchor/synthetic paths run instead (kept for the buffer-based tests).
    /// </summary>
    public IReadOnlyList<MemoryRegion>? ReadableRegions { get; set; }

    /// <summary>
    /// A KNOWN-GOOD absolute virtual address in the live process to anchor the
    /// scan around (t_d06f1838): the resolved float address of a motion field
    /// that still reads plausibly. When <see cref="ReadableRegions"/> is present
    /// this is unused (the signature scan is pointer-independent); it remains for
    /// the anchored buffer-test path and as a fast-path hint.
    /// </summary>
    public long AnchorAddress { get; set; }

    /// <summary>Max scan address range (bytes) before giving up (protects against runaway loops).</summary>
    public long MaxScanRange { get; set; } = 1024 * 1024; // 1 MB default

    /// <summary>
    /// Minimum writable region size (bytes) for a region to be eligible as a struct
    /// home. Small writable sections (static data, per-module buffers of tens of
    /// KB) hold FROZEN constants that read exactly like motion — the live probe found
    /// Speed=1.889 fixed across a 100% throttle maneuver (flight assist decays real
    /// speed to ~0), i.e. a static value that never changes (t_3ff243e9). Real game
    /// state lives in large heap allocations. Set to 0 to disable the gate.
    /// </summary>
    public long MinWritableRegionBytes { get; set; } = 1 * 1024 * 1024; // 1 MB default

    /// <summary>
    /// Cap on the number of 4-byte float words probed across the whole signature
    /// scan (one-shot recovery, throttled ~1/s: every tick the reader only
    /// refreshes when a field rejects, so the scan is bounded but must span the
    /// big game heaps — the live process has writable regions up to ~1.6 GB).
    /// A too-small cap (the old 400k) exits inside a 1.6 MB slice of the first
    /// large heap and never reaches the real struct (t_3ff243e9). Kept a config
    /// so tests bound it tightly.
    /// </summary>
    public long MaxScanWords { get; set; } = 20_000_000; // 80 MB of float words

    /// <summary>True if a match near the expected location is required (more strict validation).</summary>
    public bool RequireProximity { get; set; } = true;

    /// <summary>
    /// Live-memory liveness probe (t_3ff243e9): wait this many ms between two reads
    /// of a candidate's Speed. A FROZEN constant (static buffer, even inside a large
    /// allocation) reads bit-identical every time and is rejected to continue the
    /// scan; a real motion struct is rewritten every frame and its Speed differs.
    /// 0 disables the probe (default; enables the static byte-buffer test path).
    /// Live process attach enables it via the loader so only real, frame-written
    /// memory wins.
    /// </summary>
    public int LivenessProbeDelayMs { get; set; } = 0;

    /// <summary>
    /// Upper bound on how many candidate Speed-bases a single scan may collect before
    /// giving up the search. Collecting ALL structural matches (not just the first) is
    /// what lets the reader discriminate between a live struct and a frozen wall by
    /// tracking the whole set across the capture (t_eb9164be): the wall's Speed is
    /// frozen, the real struct responds to the operator's inputs. A hard cap keeps a
    /// pathological region from producing an unbounded candidate set.
    /// </summary>
    public int MaxCandidates { get; set; } = 256;

    /// <summary>
    /// Mode-aware motion-channel float offsets relative to the Speed float base, in
    /// the canonical order {Surge, Sway, Heave, Pitch, Roll, Yaw} (t_96bd1749). When
    /// non-null, the scanner uses THESE deltas for its structural signature — the game
    /// mode's actual struct layout — instead of the bundled Horizons defaults. E:D 4.4.x
    /// changed the struct layout between game modes: Odyssey sits at Speed leaf 0x650
    /// with deltas Surge +0x2A0, Sway +0x298, Heave +0x29C, Pitch +0x2B8, Roll +0x2C0,
    /// Yaw +0x2BC, while Horizons (Speed 0x3C0-family) uses {0x270, 0x268, 0x26C, 0x288,
    /// 0x290, 0x28C}. Scanning Odyssey memory with the Horizons deltas matches arbitrary
    /// float clusters (the live run picked a garbage "pitchMax=2.66E+32" winner). The
    /// live harness derives these from the SELECTED offset-table section (each channel's
    /// final offset minus Speed's final offset) and feeds them in; a test may pass them
    /// explicitly. Null = the bundled Horizons layout (back-compat default).
    /// </summary>
    public long[]? ChannelDeltas { get; set; }

    public ScanConfig(double expectedSpeed, float surgeRef)
    {
        ExpectedSpeed = expectedSpeed;
        SurgeReferenceValue = surgeRef;
    }
}

/// <summary>One candidate address probed during a signature scan (R1: the reader
/// logs every candidate tried + its value, then the recovered winner). Chain is
/// the synthetic single-offset chain the candidate's Speed float anchors.</summary>
public sealed record ScanCandidate(long Address, float Speed, bool IsWinner)
{
    public override string ToString() =>
        $"0x{Address:X}=Speed {Speed:G4}{(IsWinner ? " [HIT]" : "")}";
}

/// <summary>Recorder of every candidate probed by a scan, so the reader can log
/// the runtime-location track (R1). Append is thread-tolerant; the ordered lists
/// are snapshotted on enumeration.</summary>
public sealed class ScanTrace
{
    private readonly object _lock = new();
    private readonly List<ScanCandidate> _candidates = new();
    private ScanCandidate? _winner;

    public void AddCandidate(long address, float speed, bool isWinner)
    {
        lock (_lock)
        {
            _candidates.Add(new ScanCandidate(address, speed, isWinner));
            if (isWinner) _winner = _candidates[_candidates.Count - 1];
        }
    }

    public int CandidateCount { get { lock (_lock) return _candidates.Count; } }

    public IReadOnlyList<ScanCandidate> Candidates
    {
        get { lock (_lock) return _candidates.ToArray(); }
    }

    public ScanCandidate? Winner { get { lock (_lock) return _winner; } }

    /// <summary>One-line summary of the runtime-location track for the log.</summary>
    public override string ToString()
    {
        lock (_lock)
        {
            return _winner is null
                ? $"scan candidates={_candidates.Count} no-hit"
                : $"scan candidates={_candidates.Count} winner={_winner.Address:X}=Speed {_winner.Speed:G4}";
        }
    }
}

/// <summary>Scanner for locating motion field offsets at runtime.</summary>
public static class MotionPatternScanner
{
    // Canonical motion fields and their known float-offset deltas FROM THE SPEED
    // BASE. Derived from the VENDORED Wagnard XML (EliteDangerous64_Offsets.xml,
    // Horizons): every motion field shares the chain prefix 04206C48->8->368->4B8
    // and differs only in the final float offset — Speed=150, Sway=3B8, Heave=3BC,
    // Surge=3C0, Pitch=3D8, Roll=3E0, Yaw=3DC. Because the scanner locates the
    // SPEED FLOAT address and re-derives each other field as a delta FROM it, each
    // delta is (field_final_offset - Speed_final_offset):
    //   Surge 0x3C0-0x150=0x270, Sway 0x3B8-0x150=0x268, Heave 0x3BC-0x150=0x26C,
    //   Pitch 0x3D8-0x150=0x288, Roll 0x3E0-0x150=0x290, Yaw 0x3DC-0x150=0x28C.
    // This is the KNOWN FLOAT LAYOUT of the struct — the genuine, version-independent
    // signature. (The historical constant set {3C0,C,10,28,30,2C} did NOT match the
    // vendored layout and let the scan match arbitrary float clusters — the live
    // self-verification caught Speed=2/Pitch=32 at the module base, a false hit.)
    private static readonly string[] FieldNames = new string[] { "Surge", "Sway", "Heave", "Pitch", "Roll", "Yaw" };
    private static readonly long[] FieldDeltas = new long[] { 0x270, 0x268, 0x26C, 0x288, 0x290, 0x28C };

    /// <summary>The relative float offsets of the six motion channels from the Speed
    /// float base — the operator-confirmed 7-float constellation (Speed +0x000,
    /// Sway +0x268, Heave +0x26C, Surge +0x270, Pitch +0x288, Yaw +0x28C, Roll +0x290).
    /// Public so a consumer can read the whole constellation at any candidate base
    /// for multi-tick discrimination (t_eb9164be).</summary>
    public static readonly long[] MotionChannelDeltas = FieldDeltas;
    public static readonly string[] MotionChannelNames = FieldNames;

    /// <summary>Resolve the effective motion-channel deltas for a config (t_96bd1749):
    /// the mode-aware set carried on <see cref="ScanConfig.ChannelDeltas"/> when supplied,
    /// else the bundled Horizons layout. Exposed so a consumer (e.g. MotionCandidateTracker)
    /// derives its channel positions and struct span from the SAME layout the scanner used.</summary>
    public static long[] EffectiveDeltasFor(ScanConfig? config) => EffectiveDeltas(config);

    /// <summary>
    /// Scan process memory for motion field offsets by matching byte patterns.
    /// Returns null if scanning fails or no valid offsets are found. Diagnostics
    /// about the runtime-location (every candidate tried + the winner) are recorded
    /// on <paramref name="trace"/> when supplied.
    /// </summary>
    public static OffsetTable? ScanForFields(MemoryView? view, ScanConfig? config, ScanTrace? trace = null)
    {
        if (view is null) return null;
        if (config is null) return null;

        try
        {
            // Strategy: locate the Speed float by SIGNATURE — either by scanning the
            // supplied readable regions (pointer-independent) or, failing that, by the
            // legacy anchored/search path that buffer tests rely on.
            var speedField = config.ReadableRegions is { Count: > 0 }
                ? ScanSpeedFieldBySignature(view, config, trace)
                : ScanSpeedField(view, config, trace);
            if (speedField == null) return null;

            // The Speed chain anchors the rest: every other field is the Speed base plus a
            // known relative delta, expressed as a single-offset chain (no intermediate deref).
            var speedBase = speedField.Base;
            var fields = new List<OffsetField>();
            fields.Add(speedField);

            // Mode-aware channel deltas (t_96bd1749): use the SELECTED game-mode layout
            // (config.ChannelDeltas) so the derived channel offsets match the real struct —
            // scanning Odyssey with the Horizons deltas was matching arbitrary float clusters.
            var effDeltas = EffectiveDeltas(config);

            // SRV fields have a different base (detected by zero speed when we expect SRV).
            var srvField = ScanSRVFieldsIfPresent(view, config, speedField, effDeltas);
            if (srvField != null) fields.Add(srvField);

            // Add the canonical fields with their relative deltas from the Speed base.
            for (var i = 0; i < effDeltas.Length; i++)
            {
                fields.Add(new OffsetField(FieldNames[i], new long[] { effDeltas[i] }, speedBase));
            }

            return new OffsetTable("runtime-scanned", "runtime-detected", "auto", fields);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Collect EVERY structural Speed-base candidate in the readable regions — not
    /// just the first that passes liveness (t_eb9164be). Each element is the float
    /// address whose seven deltas read as a plausible motion struct. The caller
    /// tracks the WHOLE set across a capture and discriminates by response to the
    /// operator's inputs (stop -> Speed~0, boost -> Surge/G, yaw -> Yaw): a frozen
    /// wall keeps reading a constant; the real struct responds. A bounded walk via
    /// the bulk path with NO liveness sleep — the discriminator is the multi-tick
    /// tracking, not a one-shot probe. Returns an empty list when nothing matches.
    /// </summary>
    public static List<long> ScanSignalCandidates(MemoryView view, ScanConfig config)
    {
        var found = new List<long>();
        var regions = config.ReadableRegions;
        if (regions is null || regions.Count == 0) return found;
        if (!(view is IBulkReadableMemoryView)) return found;

        long scanned = 0;
        var deltas = EffectiveDeltas(config);
        foreach (var region in regions)
        {
            if (!region.Writable) continue;
            if (config.MinWritableRegionBytes > 0 && region.Length < config.MinWritableRegionBytes) continue;

            long end = region.End > 0 ? region.End : region.Start + region.Length;
            long lastFloatStart = end - MaxStructSpanBytes;
            if (lastFloatStart < region.Start) continue;

            long chunkStart = region.Start;
            while (chunkStart <= lastFloatStart)
            {
                if (found.Count >= config.MaxCandidates) return found;
                if (scanned > config.MaxScanWords) return found;

                long remaining = end - chunkStart;
                int want = (int)Math.Min(4 * 1024 * 1024 + MaxStructSpanBytes, Math.Max(0, remaining));
                if (want < MaxStructSpanBytes + 4) break;
                var buf = ((IBulkReadableMemoryView)view).ReadBytes(chunkStart, want);
                if (buf is null || buf.Length <= MaxStructSpanBytes)
                {
                    chunkStart += Math.Max(MaxStructSpanBytes, want);
                    continue;
                }

                int bufLastFloat = (int)Math.Min(buf.Length - MaxStructSpanBytes,
                    (int)(lastFloatStart - chunkStart));
                for (int off = 0; off <= bufLastFloat; off += 4)
                {
                    if (scanned++ > config.MaxScanWords) return found;
                    long addr = chunkStart + off;
                    float speed = Float32.DecodeLe(buf, off);
                    if (!AcceptSpeed(speed)) continue;
                    if (!StructuralHitFromBuffer(buf, off, deltas)) continue;
                    if (IsConstantWall(buf, off, deltas)) continue;   // freeze signature, not the struct
                    {
                        // collect (dedup harmless; addresses are unique per walk)
                        found.Add(addr);
                        if (found.Count >= config.MaxCandidates) return found;
                    }
                }
                chunkStart += 4 * 1024 * 1024;
            }
        }
        return found;
    }

    private const int MaxStructSpanBytes = 0x2C0 + 4;

    /// <summary>Resolve the scan's effective motion-channel deltas (t_96bd1749): a
    /// mode-aware set from <see cref="ScanConfig.ChannelDeltas"/> when supplied, else the
    /// bundled Horizons layout. Every structural-helper call site resolves these once so
    /// the whole signature (match, span, liveness, derived fields) uses ONE layout.</summary>
    private static long[] EffectiveDeltas(ScanConfig? config)
    {
        if (config is not null && config.ChannelDeltas is { } d && d.Length > 0) return d;
        return FieldDeltas;
    }

    /// <summary>Overall plausible-range check used by the legacy path.</summary>
    private static bool IsPlausibleMotionValue(float value)
    {
        return double.IsFinite(value) && Math.Abs(value) < 1000.0;
    }

    /// <summary>
    /// POINTER-INDEPENDENT Speed location: walk the readable regions of the live
    /// process, float-aligned, and accept the first address whose surrounding
    /// seven channels read as a plausible motion struct — Speed plausible and
    /// positive, and the Surge/Sway/Heave/Pitch/Roll/Yaw deltas all plausible
    /// motion magnitudes. This matches the struct's KNOWN FLOAT LAYOUT, never a
    /// version-locked root slot, so a game patch that moves the root pointer
    /// cannot break it (t_3ff243e9). Every candidate probed is recorded on the
    /// trace; the winner is flagged.
    /// </summary>
    private static OffsetField? ScanSpeedFieldBySignature(
        MemoryView view,
        ScanConfig config,
        ScanTrace? trace)
    {
        long scanned = 0;
        var regions = config.ReadableRegions;
        // Mode-aware layout (t_96bd1749): resolve the effective channel deltas once so the
        // signature span and channel positions track the SELECTED game mode, never a stale
        // Horizons-only layout.
        var deltas = EffectiveDeltas(config);
        long maxDelta = 0;
        for (var i = 0; i < deltas.Length; i++) maxDelta = Math.Max(maxDelta, deltas[i]);
        foreach (var region in regions!)
        {
            // A live motion struct is WRITTEN every frame, so it can only live in
            // a writable (heap/data) region. Read-only regions — the executable
            // image, tool sections — are not a struct home; their arbitrary floats
            // read like spurious signatures and must never qualify (t_3ff243e9
            // live run: the scan matched a float in the r-- PE image at the module
            // base). Root cause of the pre-fix false winners.
            if (!region.Writable) continue;

            // And it must be a LARGE heap region. Small writable sections (static
            // data of tens of KB) hold FROZEN constants that read like motion but
            // never change; the live probe saw Speed=1.889 fixed across a 100%
            // throttle maneuver (real speed decays to ~0 with flight assist on).
            // Per-frame game state is allocated in large heaps (the live process's
            // largest writable region is ~1.6 GB). T_3ff243e9 live finding.
            if (config.MinWritableRegionBytes > 0 && region.Length < config.MinWritableRegionBytes)
                continue;

            long end = region.End > 0 ? region.End : region.Start + region.Length;
            long lastFloatStart = end - maxDelta - 4; // struct max delta behind end must fit

            // FAST PATH (t_eb9164be core): when the view can bulk-read, pull each
            // region in bounded chunks with ONE call per chunk and scan the byte
            // buffer in-memory. The per-float path issues one WinAPI ReadProcessMemory
            // (alloc -> syscall -> parse -> free) for EVERY 4-byte word; over the WSL
            // interop boundary a full pass over the ~1.6 GB heap was the runtime cost
            // that let live `memscan` runs hang mid-scan. Chunked bulk read + in-memory
            // float decode collapses that to a handful of syscalls while keeping the
            // exact same AcceptSpeed/StructuralHit/Liveness gating (fallback below).
            if (view is IBulkReadableMemoryView)
            {
                var hit = ScanRegionBulk(view, region.Start, end, lastFloatStart,
                    config, trace, ref scanned);
                if (hit is not null) return hit;
                continue; // bulk path consumed the whole region
            }

            // SLOW LEGACY PATH (non-bulk views: synthetic/buffer tests, older fakes).
            for (long addr = region.Start; addr <= lastFloatStart
                && addr + maxDelta + 4 < end; addr += 4)
            {
                if (scanned++ > config.MaxScanWords) break; // hard cap; a capped scan is honest, not infinite

                var speed = view.ReadFloat(addr);
                if (!AcceptSpeed(speed)) continue;

                // Confirming the full struct layout: every surrounding delta must read as a
                // plausible motion magnitude. This is the FLOAT SIGNATURE — the cluster of
                // seven in-domain floats at the known relative positions — that distinguishes
                // a real motion struct from a lone plausible float in unrelated memory.
                if (!StructuralHit(view, addr, deltas)) continue;

                // LIVENESS: a genuine in-flight struct is rewritten every frame, so a second
                // read a short interval later differs (Speed jitters with the sim). A frozen
                // constant — a static buffer, even inside a large allocation — reads the same
                // bits every time. If enabled, reject bit-identical (frozen) hits and keep
                // scanning past them (t_3ff243e9 live: every prior winner was a constant).
                if (config.LivenessProbeDelayMs > 0 && !IsLive(view, addr, config.LivenessProbeDelayMs, deltas))
                {
                    trace?.AddCandidate(addr, speed, isWinner: false);
                    continue;
                }

                trace?.AddCandidate(addr, speed, isWinner: true);
                return new OffsetField("Speed", new long[] { 0 }, addr);
            }
        }
        return null;
    }

    /// <summary>
    /// Bulk signature scan over one region via <see cref="IBulkReadableMemoryView"/>.
    /// Pulls the region in bounded chunks (one call per chunk), decodes floats straight
    /// from the byte buffer, and applies the SAME AcceptSpeed / StructuralHit / liveness
    /// gating as the per-float path — but with the reads collapsing to in-memory buffer
    /// work instead of per-word WinAPI syscalls. Wall-of-constant clusters (each of the
    /// seven cells byte-identical) are rejected before the liveness sleep, because with
    /// the deferred lax <c>speed &gt;= 1.0</c> bar a region full of value=1 pages would
    /// otherwise hit the 120 ms liveness sleep for ~every word and stall the scan — the
    /// freeze signature, not the real struct (t_eb9164be). Preserves the loop's scanned
    /// budget via <paramref name="scanned"/> so MaxScanWords still bounds total work.
    /// </summary>
    private static OffsetField? ScanRegionBulk(MemoryView memoryView,
        long regionStart, long end, long lastFloatStart, ScanConfig config,
        ScanTrace? trace, ref long scanned)
    {
        // The caller already proved the view is bulk-capable; re-cast so the buffer reads
        // and the liveness probe share one object (and IsLive keeps its MemoryView type).
        var bulk = (IBulkReadableMemoryView)memoryView;
        // Mode-aware layout (t_96bd1749): resolve the deltas once and derive the struct
        // span from the LARGEST delta (Roll is the widest in both layouts — 0x290 Horizons,
        // 0x2C0 Odyssey). A pipeline using the Horizons span against Odyssey memory would
        // clip the widest channel and mis-scan; the span must track the active layout.
        var deltas = EffectiveDeltas(config);
        long maxDelta = 0;
        for (var i = 0; i < deltas.Length; i++) maxDelta = Math.Max(maxDelta, deltas[i]);
        // Chunk size: large enough that one syscall moves real volume, small enough that
        // a chunk straddling a mapped/unmapped boundary is rare and cheap to retry.
        const int ChunkBytes = 4 * 1024 * 1024;
        // Max float span of the struct beyond Speed (largest FieldDelta) + a float.
        int MaxStructSpan = (int)maxDelta + 4;

        long chunkStart = regionStart;
        while (chunkStart <= lastFloatStart)
        {
            long remaining = end - chunkStart;
            int want = (int)Math.Min(ChunkBytes + MaxStructSpan, remaining);
            if (want < MaxStructSpan + 4)
            {
                // Not enough room for any candidate whose full struct fits in memory.
                if (chunkStart + MaxStructSpan >= end) break;
                want = (int)(end - chunkStart);
            }
            var buf = bulk.ReadBytes(chunkStart, want);
            if (buf is null || buf.Length <= MaxStructSpan)
            {
                // Unreadable tail or a chunk that got clipped at a page boundary; advance
                // so we don't spin on the same address forever.
                long step = Math.Max(MaxStructSpan, want);
                chunkStart += step;
                continue;
            }

            // Scan candidates whose ENTIRE struct (speed + all deltas + the trailing 4
            // byte float) is inside this chunk, so every decode is fully in-buffer.
            int bufLastFloat = (int)Math.Min(buf.Length - MaxStructSpan,
                (int)(lastFloatStart - chunkStart));
            for (int off = 0; off <= bufLastFloat; off += 4)
            {
                long addr = chunkStart + off;
                if (scanned++ > config.MaxScanWords) return null; // honest cap, not infinite

                var speed = Float32.DecodeLe(buf, off);
                if (!AcceptSpeed(speed)) continue;

                if (!StructuralHitFromBuffer(buf, off, deltas)) continue;

                // Constant-wall rejection before any liveness sleep: at the deferred lax
                // Speed bar a page of value=1 floats reads as structurally-plausible motion
                // at a thousand addresses; the operator's freeze signature is a cluster whose
                // cells do not move. Reject all-seven-cells-identical clusters here, cheaply,
                // instead of paying the 120 ms liveness probe per word (t_eb9164be).
                if (IsConstantWall(buf, off, deltas)) { trace?.AddCandidate(addr, speed, isWinner: false); continue; }

                if (config.LivenessProbeDelayMs > 0 && !IsLive(memoryView, addr, config.LivenessProbeDelayMs, deltas))
                {
                    trace?.AddCandidate(addr, speed, isWinner: false);
                    continue;
                }

                trace?.AddCandidate(addr, speed, isWinner: true);
                return new OffsetField("Speed", new long[] { 0 }, addr);
            }

            // Advance to the next non-overlapping chunk. We read (ChunkBytes+MaxStructSpan)
            // so a candidate whose struct straddles the chunk boundary is fully in-buffer
            // at the END of this chunk (its speed cell is within ChunkBytes of chunkStart).
            chunkStart += ChunkBytes;
        }
        return null;
    }

    /// <summary>StructuralHit evaluated against an in-memory float buffer instead of a
    /// live view: read each delta channel straight from the bytes at <paramref name="off"/>.
    /// Identical domain gates and signal-floor rule as <see cref="StructuralHit"/>.</summary>
    private static bool StructuralHitFromBuffer(byte[] buf, int off, long[] deltas)
    {
        bool anySignal = false;
        for (var i = 0; i < deltas.Length; i++)
        {
            var v = Float32.DecodeLe(buf, off + (int)deltas[i]);
            if (!Limits.Plausible(SignatureFieldNames[i], v)) return false;
            if (Math.Abs(v) >= SignalFloor) anySignal = true;
        }
        return anySignal;
    }

    /// <summary>True when all seven float cells of the struct at <paramref name="off"/>
    /// are byte-identical — the freeze/constant-wall signature (a page of value=1, or any
    /// NUL-run) that must not qualify as a live motion struct. Cheap in-buffer pre-check
    /// run BEFORE the (slow) liveness probe so frozen clusters don't pay per-word sleeps.</summary>
    private static bool IsConstantWall(byte[] buf, int off, long[] deltas)
    {
        // Compare raw LE bytes of every cell to the speed cell's raw bytes.
        var b0 = buf[off]; var b1 = buf[off + 1]; var b2 = buf[off + 2]; var b3 = buf[off + 3];
        for (var i = 0; i < deltas.Length; i++)
        {
            int o = off + (int)deltas[i];
            if (buf[o] != b0 || buf[o + 1] != b1 || buf[o + 2] != b2 || buf[o + 3] != b3)
                return false;
        }
        return true;
    }

    /// <summary>A Speed-like float: finite, in-domain, and a MEANINGFUL forward
    /// magnitude — not denormal/noise. The locating field anchors the whole struct
    /// labelling, so a live-process read of 1e-38 (a zeroed/near-zero page, as the
    /// module base reads) must NOT qualify: a real motion struct in flight carries
    /// a physically plausible speed (>= ~0.5 m/s), and the signature exists to tell
    /// a real struct apart from float noise. A parked ship reads Speed=0, which is
    /// structurally indistinguishable from every zeroed page, so the scan honestly
    /// (and only) recovers while the struct carries its Speed signal.</summary>
    private static bool AcceptSpeed(float speed)
    {
        if (!IsPlausibleMotionValue(speed)) return false;
        return speed >= 1.0f && speed <= 10000.0f;
    }

    /// <summary>Liveness probe: true when the struct at <paramref name="addr"/> is being
    /// REWRITTEN every frame — not just its Speed cell. Reads the full seven-channel
    /// signature twice <paramref name="delayMs"/> apart and requires BOTH:
    ///   1. Speed differs between reads AND stays non-negative (a frozen constant — even
    ///      inside a large heap — is bit-identical and rejected; a cell that flips sign
    ///      is oscillating noise, not a speed field); AND
    ///   2. at least one of the six channel neighbors ALSO differs between reads.
    /// A genuine in-flight motion struct is one contiguous allocation the sim writes each
    /// frame, so its Speed AND at least one channel neighbor move within the window (a
    /// constant-velocity cruise still lets acceleration jitter; the threshold is deliberately
    /// 1, not more, so a real stable-straight-line struct is not over-rejected). A live
    /// single cell whose neighbors are ALL frozen — t_3ff243e9 round-2: the locked struct
    /// read Speed sweeping +2.7..-7.3 while Surge sat bit-identical -0.985758 for ~18 s
    /// alongside a frozen full channel wall — is a false winner, the exact signature this
    /// probe rejects. Speed-only liveness passed that lock; whole-struct liveness does not.</summary>
    private static bool IsLive(MemoryView view, long addr, int delayMs, long[] deltas)
    {
        float s1 = view.ReadFloat(addr);
        var ch1 = new float[deltas.Length];
        for (var i = 0; i < deltas.Length; i++) ch1[i] = view.ReadFloat(addr + deltas[i]);

        Thread.Sleep(delayMs);

        float s2 = view.ReadFloat(addr);
        if (BitConverter.SingleToInt32Bits(s1) == BitConverter.SingleToInt32Bits(s2)) return false;
        if (s1 < 0.0f || s2 < 0.0f) return false;

        int changedChannels = 0;
        for (var i = 0; i < deltas.Length; i++)
        {
            float ch2 = view.ReadFloat(addr + deltas[i]);
            if (BitConverter.SingleToInt32Bits(ch1[i]) != BitConverter.SingleToInt32Bits(ch2))
                changedChannels++;
        }
        return changedChannels >= 1;
    }

    /// <summary>True when all six delta channels around <paramref name="addr"/>
    /// read as plausible motion magnitudes — the struct's float signature — AND
    /// the cluster carries real signal: at least one channel is well above the
    /// float-noise floor (a lone denormal like 1e-41 is NOT signal; the module
    /// base page reads as a wall of near-zero floats and must not match). A
    /// motion struct in flight has at least one channel with meaningful G/rad/s
    /// magnitude; a completely-quiet struct is indistinguishable from empty
    /// memory and is honestly not matched.</summary>
    private static readonly float SignalFloor = 1e-6f;

    /// <summary>Per-field physical magnitude gates for the signature. A motion
    /// struct's delta channels are bounded by the same domains the reader gate
    /// enforces (SanityLimits defaults): thrust axes in G, orientation in rad/s.
    /// Using the PHYSICAL bound instead of a loose <1000 rejects spurious matches
    /// whose channels are numerically finite but physically absurd (roll=-420,
    /// pitch=562 rad/s — game data is far smaller; those were the first writable
    /// winners). Field order matches <see cref="FieldDeltas"/>.</summary>
    private static readonly SanityLimits Limits = SanityLimits.PlaceholderDefaults();

    private static readonly string[] SignatureFieldNames =
        { "Surge", "Sway", "Heave", "Pitch", "Roll", "Yaw" };

    private static bool StructuralHit(MemoryView view, long addr, long[] deltas)
    {
        bool anySignal = false;
        for (var i = 0; i < deltas.Length; i++)
        {
            var v = view.ReadFloat(addr + deltas[i]);
            // Channel MUST be within its physical domain gate (G / rad/s), not
            // merely < 1000 — a real motion struct is a cluster of SMALL motions.
            if (!Limits.Plausible(SignatureFieldNames[i], v)) return false;
            if (Math.Abs(v) >= SignalFloor) anySignal = true;
        }
        return anySignal;
    }

    /// <summary>Scan for the Speed field. Two paths:
    /// <list>
    /// <item>ANCHORED (live, <see cref="ScanConfig.AnchorAddress"/> &gt; 0): the caller
    /// supplies the resolved float address of a motion field that still reads plausibly,
    /// so no constant search is needed or meaningful — validate the anchor and anchor the
    /// struct there. This is the ONLY path that works against a real OS process mapper,
    /// where virtual address 0 (the old <c>view.ReadPointer(0)</c> anchor) is the unmapped
    /// null page and bails immediately (t_d06f1838).</item>
    /// <item>LEGACY synthetic (no anchor): search forward from the view-reported base for
    /// the expected Speed constant, confirming with adjacent Roll/Pitch. Kept for the
    /// buffer-based tests whose views fake a base at address 0.</item></list></summary>
    private static OffsetField? ScanSpeedField(MemoryView view, ScanConfig config, ScanTrace? trace)
    {
        // Anchored live path: trust the caller's working-field float address as the
        // Speed float, but only if it passes the same motion-plausibility bar the
        // legacy search applies — a caller-supplied anchor for an already-stale read
        // must not be silently trusted.
        if (config.AnchorAddress > 0)
        {
            var anchored = view.ReadFloat(config.AnchorAddress);
            // The anchor is about to be labelled "Speed" and every other field is
            // re-derived as a delta FROM it, so the anchored value must pass the
            // SAME Speed bar the legacy search applies (line: `speed > 0`) and the
            // loader's final validation (`speed > 0.0`) — not merely "some finite
            // float". A caller that resolves the anchor onto a NON-Speed field's
            // address (t_434fc24d: Speed stale while Roll read finite) must be
            // refused here, never relabelled Speed: shifting every derived delta by
            // (field-Speed) would fabricate silently-wrong-but-finite motion. The
            // authoritative guard is SmartOffsetLoader only ever supplying a genuine
            // Speed anchor; this finite-plus-positive bar is the scanner's own
            // defense on top.
            if (!IsPlausibleMotionValue(anchored) || !(anchored > 0.0f)) return null;
            trace?.AddCandidate(config.AnchorAddress, anchored, isWinner: true);
            return new OffsetField("Speed", new long[] { 0 }, config.AnchorAddress);
        }

        // Legacy synthetic path: the view reports a base at address 0 (a real process
        // never does). Scan forward from it, float-aligned (4-byte steps), for the
        // expected Speed value and confirm the adjacent Roll/Pitch are plausible motion.
        long scanBase = view.ReadPointer(0);
        if (scanBase <= 0) return null;

        long scanAddr = scanBase;
        // Both counters advance so a non-matching scan terminates after MaxScanRange
        // reads (never runs to the end of address space). 4-byte alignment is required
        // to land on float32 slots; a full-range byte stumble is slower and lands on
        // the wrong reads anyway.
        for (long i = 0; i < config.MaxScanRange && scanAddr <= long.MaxValue - 128; scanAddr += 4, i++)
        {
            var speed = view.ReadFloat(scanAddr);
            if (Math.Abs(speed - config.ExpectedSpeed) < 1.0 && speed > 0) // Allow larger tolerance
            {
                // Found candidate; verify adjacent fields have plausible values.
                // Roll/Pitch sit at their XML-relative deltas from the Speed float
                // (0x3E0-0x150=0x290 and 0x3D8-0x150=0x288) — the corrected layout.
                var roll = view.ReadFloat(scanAddr + 0x290);
                var pitch = view.ReadFloat(scanAddr + 0x288);

                // Check if these look like motion fields (not all zeros, not all NaN)
                if (IsPlausibleMotionValue(speed) && IsPlausibleMotionValue(roll) && IsPlausibleMotionValue(pitch))
                {
                    trace?.AddCandidate(scanAddr, speed, isWinner: true);
                    // Build the chain anchored at the found address: a single offset of zero
                    // (read the float right at the Speed base), consistent with the unified rule.
                    return new OffsetField("Speed", new long[] { 0 }, scanAddr);
                }
                trace?.AddCandidate(scanAddr, speed, isWinner: false);
            }
        }

        return null;
    }

    /// <summary>Scan for SRV fields if they differ from ship fields (SRV speed is often zero).</summary>
    private static OffsetField? ScanSRVFieldsIfPresent(MemoryView view, ScanConfig config, OffsetField shipSpeed,
        long[] deltas)
    {
        // If Speed is zero, we might be in SRV. Check for SRV-specific offsets.
        // SRV fields typically have different base addresses than ship fields.
        // Strategy: Look for a different base with non-zero fields.

        var srvScanAddr = shipSpeed.Base - 0x40000; // Try scanning backwards from ship base
        var scanAddr = srvScanAddr;

        for (long i = 0; i < config.MaxScanRange && scanAddr <= long.MaxValue - 128; scanAddr += 4096, i++)
        {
            var speed = view.ReadFloat(scanAddr);
            var roll = deltas.Length > 4 ? view.ReadFloat(scanAddr + deltas[4]) : view.ReadFloat(scanAddr + 0x290);
            var pitch = deltas.Length > 3 ? view.ReadFloat(scanAddr + deltas[3]) : view.ReadFloat(scanAddr + 0x288);

            // SRV has different motion characteristics; look for distinct patterns
            if (speed < 1.0 && IsPlausibleMotionValue(roll) && IsPlausibleMotionValue(pitch))
            {
                return new OffsetField("SRV_Speed", new long[] { 0 }, scanAddr);
            }
        }

        return null;
    }
}