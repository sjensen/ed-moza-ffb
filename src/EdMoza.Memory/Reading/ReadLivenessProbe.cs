// ===========================================================================
//  FROZEN-READ liveness probe (t_a56ecb9e DO-FIRST)
//
//  The narrowing passes could not collapse to one winner, and the strongest
//  candidate read Speed=739.2..739.2 bit-identical. Before any further
//  discovery we must prove whether the READ LAYER itself is LIVE (each call
//  re-reads current process memory) or PINNED (a ReadBytes/span view re-serves
//  a snapshot taken once and never refreshes). A pinned layer would explain both
//  the persistent "Speed 1" frozen walls AND the stop-pass never showing decay,
//  and it would gate EVERY downstream finding, so it must be settled first.
//
//  The instrument: read a large writable span TWICE, a beat apart, and count
//  how many 4-byte words differ between the two reads. A running game rewrites
//  large heap regions every frame (physics, animation, clocks, net sync), so a
//  LIVE reader yields a non-zero change count somewhere in a big enough span;
//  a PINNED reader (a cached snapshot) yields ZERO changed words across EVERY
//  span and pass no matter how long we sample. The per-pass verdict is therefore
//  a direct, empirical LIVE-vs-PINNED answer independent of any single candidate.
//
//  We additionally re-probe the strongest discovered candidate base directly: if
//  the read layer is live but the candidate's constellation is a genuine frozen
//  constant, the span will still show changes elsewhere while that one base does
//  not — the "frozen candidate = real constant" conclusion is only trusted once
//  the span prove the reader is live.
//
//  Deliberately pure and headless-testable: given a bulk-capable MemoryView and
//  the regions to sample, the probe NEEDS no live process, so an in-memory
//  mutating "live" view and a static "frozen" view deterministically prove the
//  instrument fires LIVE on real churn and PINNED on a static buffer. The CLI
//  adapter (memscan --livecheck) then runs this same probe against the live
//  EliteDangerous64 process and reports the verdict.
// ===========================================================================

using System;
using System.Collections.Generic;
using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Reading;

/// <summary>
/// One LIVE-vs-PINNED measurement: two reads of the same span a beat apart,
/// with the count of 4-byte cells whose bytes differed between the reads.
/// </summary>
public sealed record LivenessPass
{
    /// <summary>Absolute virtual start of the sampled span.</summary>
    public long Start { get; init; }

    /// <summary>Number of bytes sampled (as many as the view returned).</summary>
    public int Bytes { get; init; }

    /// <summary>Number of 4-byte cells that differed between read #1 and read #2.</summary>
    public int ChangedWords { get; init; }

    /// <summary>Beat delay in ms between the two reads.</summary>
    public int BeatMs { get; init; }

    public bool AnyChange => ChangedWords > 0;
}

/// <summary>
/// Aggregate result of probing one or more spans: live iff at least one pass
/// observed any changed word. Honest "not sampled" when no span could be read.
/// </summary>
public sealed record LivenessResult
{
    public List<LivenessPass> Passes { get; } = new();
    public int PassCount => Passes.Count;
    public int TotalChangedWords;
    public int TotalSampledWords;
    public int LargestSampledBytes;

    /// <summary>True when the read layer demonstrably re-serves changing memory.</summary>
    public bool Live => PassCount > 0 && TotalChangedWords > 0;

    /// <summary>True when every readable span came back bit-identical over every pass.</summary>
    public bool Pinned => PassCount > 0 && TotalChangedWords == 0 && TotalSampledWords > 0;

    /// <summary>True when nothing could be sampled (attachment/region failure) — not a verdict.</summary>
    public bool NotSampled => PassCount == 0 || TotalSampledWords == 0;

    public string Verdict(string processName) => NotSampled
        ? $"liveness verdict=NOT-SAMPLED process={processName} (no readable span read — cannot prove either way)"
        : (Live
            ? $"liveness verdict=LIVE process={processName} changedWords={TotalChangedWords} in {TotalSampledWords} sampled words over {PassCount} pass(es)"
            : $"liveness verdict=PINNED process={processName} changedWords=0 across {TotalSampledWords} sampled words over {PassCount} pass(es)");
}

/// <summary>
/// The FROZEN-READ liveness instrument (t_a56ecb9e). A fully self-contained,
/// deterministic probe over the <see cref="IBulkReadableMemoryView"/> seam — no
/// live process required for the tests. The CLI adapter supplies the real
/// ProcessMemoryView + candidate bases; the unit tests supply mutating/static
/// byte views to prove the instrument's semantics.
/// </summary>
public sealed class ReadLivenessProbe
{
    private readonly IBulkReadableMemoryView _view;
    private readonly EdMoza.Memory.Offsets.MemoryView _scalarView;
    private readonly Action? _sleepMs;

    /// <summary>Sampled span bytes: large enough to hit churn, bounded WSL interop cost.
    /// The actual read for a region is <c>min(SampleSpanBytes, region length)</c>, so a
    /// small buffer still samples fully without failing.</summary>
    public int SampleSpanBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>Read one span this many words of 4-byte cells max (bounds the change scan).</summary>
    public int MaxCellsPerSpan { get; init; } = 2_000_000;

    /// <summary>Focus-candidate constellation span bytes (Speed + largest delta + float).
    /// Large enough to also catch surrounding churn, never bigger than the enclosing
    /// readable span.</summary>
    public int FocusSpanBytes => 0x300;

    public ReadLivenessProbe(
        EdMoza.Memory.Offsets.MemoryView view,
        Action? sleepMs = null)
    {
        _scalarView = view;
        if (!(view is IBulkReadableMemoryView bulk))
            throw new ArgumentException("ReadLivenessProbe requires a bulk-capable memory view", nameof(view));
        _view = bulk;
        _sleepMs = sleepMs;
    }

    /// <summary>
    /// Run one pass over a span: bulk-read <paramref name="length"/> bytes at
    /// <paramref name="start"/>, wait a beat, bulk-read again, count changed 4-byte
    /// cells. Returns null when the span cannot be read (unreadable/clipped) — the
    /// caller skips silently.
    /// </summary>
    public LivenessPass? RunPass(long start, int length, int beatMs)
    {
        if (length < 4) return null;
        var buf1 = _view.ReadBytes(start, length);
        if (buf1 is null || buf1.Length < 4) return null;
        Beat(beatMs);
        var buf2 = _view.ReadBytes(start, length);
        if (buf2 is null) return null;

        int cells = Math.Min(buf1.Length, buf2.Length) / 4;
        if (cells > MaxCellsPerSpan) cells = MaxCellsPerSpan;
        int changed = 0;
        for (int i = 0; i < cells; i++)
        {
            int o = i * 4;
            if (buf1[o] != buf2[o] || buf1[o + 1] != buf2[o + 1]
                || buf1[o + 2] != buf2[o + 2] || buf1[o + 3] != buf2[o + 3])
                changed++;
        }
        return new LivenessPass { Start = start, Bytes = buf1.Length, ChangedWords = changed, BeatMs = beatMs };
    }

    /// <summary>
    /// Probe a set of readable writable regions across <paramref name="passes"/>
    /// pass-separated by <paramref name="beatMs"/>. Each pass samples a sliding
    /// offset through the largest writable regions so continuous churn is caught
    /// even when a specific span is momentarily quiet. Also re-probes
    /// <paramref name="focusAddress"/> (the strongest candidate) each pass if &gt; 0.
    /// </summary>
    public LivenessResult Probe(
        IReadOnlyList<EdMoza.Memory.Offsets.MemoryRegion> regions,
        int passes,
        int beatMs,
        long focusAddress = 0)
    {
        var result = new LivenessResult();
        // Sample writable regions FIRST: a live game rewrites its data/heap regions
        // every frame, so genuine churn evidence lives there. Read-only regions (code,
        // .rdata) are skipped unless NOTHING is writable — at which point any change is
        // still proof the reader is live, but a writable-only probe is the strong form.
        const int minRegionBytes = 512 * 1024;      // 512 KB minimum for a churn-capable span
        var usable = new List<EdMoza.Memory.Offsets.MemoryRegion>();
        foreach (var r in regions)
            if (r.Writable && r.Length >= minRegionBytes) usable.Add(r);
        if (usable.Count == 0)
        {
            // Fall back (tests with tiny writable buffers, or a process with no big
            // writable region): any readable region at least 4KB is accepted so a
            // thrown-together region list still probes rather than bailing.
            foreach (var r in regions)
                if (r.Length >= 4096) usable.Add(r);
        }
        if (usable.Count == 0) return result;
        // Prefer the biggest regions: maximum surface for churn per pass.
        usable.Sort((a, b) => b.Length.CompareTo(a.Length));

        // The focus-address span is small (the constellation) but must stay within the
        // span of the region that contains it (a focus at a tiny synthetic base near the
        // region edge still reads).
        long focusSpan = FocusSpanBytes;

        for (int p = 0; p < passes; p++)
        {
            var region = usable[p % usable.Count];
            long regionLen = region.End - region.Start;
            int span = (int)Math.Min(SampleSpanBytes, Math.Max(0, regionLen));
            long maxStart = Math.Max(region.Start, region.End - span);
            long offset = (p / usable.Count) * (SampleSpanBytes / 4); // slide across passes
            long start = Math.Min(maxStart, region.Start + offset);
            if (start + span > region.End) start = maxStart;
            if (span < 4) continue;

            var pass = RunPass(start, span, beatMs);
            if (pass is null) continue;
            result.Passes.Add(pass);
            result.TotalChangedWords += pass.ChangedWords;
            result.TotalSampledWords += pass.Bytes / 4;
            if (pass.Bytes > result.LargestSampledBytes) result.LargestSampledBytes = pass.Bytes;

            // Re-probe the specific strongest candidate (whole constellation span).
            if (focusAddress > 0)
            {
                var focus = RunPass(focusAddress, (int)focusSpan, beatMs);
                if (focus is not null)
                {
                    result.Passes.Add(focus);
                    result.TotalChangedWords += focus.ChangedWords;
                    result.TotalSampledWords += focus.Bytes / 4;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Force a read of the SINGLE strongest candidate's Speed float now and return
    /// the raw float (defensive live check; used by the CLI to confirm the base is
    /// at least readable and to observe a single live value). NaN when the address
    /// reads a non-finite value (unreadable / garbage).
    /// </summary>
    public double ReadFloatAt(long address)
    {
        var v = _scalarView.ReadFloat(address);
        return double.IsFinite(v) ? v : double.NaN;
    }

    private void Beat(int beatMs)
    {
        if (_sleepMs is not null) { _sleepMs(); return; }
        if (beatMs > 0) System.Threading.Thread.Sleep(beatMs);
    }
}
