// PHASE 6 — Version-gated cache wiring (t_b97cc78a). The PRODUCTION live path
// (HarnessHost.StartMemory -> RetryingMemorySource -> MotionMemSource ->
// MemoryMotionSource) must serve the known/direct chain as the primary read path and
// gate the recovery re-scan behind VersionGatedCache: ONLY (a new journal version AND
// the known offsets read NaN this tick), bounded once.
//
//   HarnessHost.StartMemory (gameVersion from config, versionGated=true)
//     -> RetryingMemorySource  (builds the VersionGatedCache at attach, seeded w/ the
//                               module-anchored chain)
//     -> MemoryMotionSource     (gate consulted on every sanity-reject: re-scan only if
//                               the gate permits it)
//
// The DISCOVERY tools (memscan / pointerscan, built directly in Program.cs) do NOT pass the
// gate, so they keep the legacy once-bounded recovery path — they are the "explicitly invoked"
// discovery exception the card allows.

using System;
using System.Collections.Generic;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.LiveConnect;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using Xunit;

namespace EdMoza.Harness.Tests;

public class VersionGateWiringTests
{
    // ---- synthetic live view: single-hop chains anchored at a fake module base ----

    private const long FakeBase = 0xB000;

    private sealed class BufferView : MemoryView
    {
        private readonly Dictionary<long, float> _floats = new();
        public BufferView Put(long addr, float v) { _floats[addr] = v; return this; }
        public long ReadPointer(long address) => 0L;
        public float ReadFloat(long address) => _floats.TryGetValue(address, out var v) ? v : 0.0f;
    }

    private sealed class BufProvider : MemoryViewProvider
    {
        public MemoryView? View { get; set; }
        public long Pid { get; set; } = 42;
        public MemoryView? Attach(string processName) => View;
        public long? ResolvePid(string processName) => View is not null ? Pid : null;
    }

    /// <summary>The bundled/known chain, version 4.4.1.0: Speed at base+0x10, Surge at
    /// base+0x20 — single-hop float reads (Base = fake module base, no deref).</summary>
    private static OffsetTable KnownTable()
        => new OffsetTable("wagnard-mit", "4.4.1.0", "Odyssey",
            new List<OffsetField>
            {
                new OffsetField("Speed", new long[] { 0x10 }, FakeBase),
                new OffsetField("Surge", new long[] { 0x20 }, FakeBase),
            });

    /// <summary>The recovered table a re-scan returns: Surge remapped to base+0x30 (reads the
    /// correct post-move float). Tag "runtime-detected" like a scanned set.</summary>
    private static OffsetTable RecoveredTable()
        => new OffsetTable("runtime-scanned", "4.4.1.1", "Odyssey",
            new List<OffsetField>
            {
                new OffsetField("Speed", new long[] { 0x10 }, FakeBase),
                new OffsetField("Surge", new long[] { 0x30 }, FakeBase),
            });

    /// <summary>Build the retrying source over the fixture view. <paramref name="loaderCalls"/>
    /// is a 1-element box that receives how many times the recovery loader actually ran
    /// (0 => the full re-scan NEVER fired).</summary>
    private static RetryingMemorySource BuildSource(BufferView view, string? gameVersion,
        bool versionGated, List<int> loaderCalls)
    {
        var provider = new BufProvider { View = view };
        var log = new EventLog();
        Func<MemoryView, Action<string>?, List<OffsetTable>> loader = (v, sink) =>
        {
            loaderCalls[0]++;
            return new List<OffsetTable> { RecoveredTable() };
        };
        return new RetryingMemorySource(provider, "EliteDangerous64", KnownTable(),
            () => VehicleMode.Ship, log, () => 1000.0, retryIntervalSec: 1.0,
            validateOffsets: true, refreshOffsets: loader,
            gameVersion: gameVersion, versionGated: versionGated);
    }

    private static MemorySample? Sample(RetryingMemorySource src, double t) => src.Sample(t);

    /// <summary>A moved-version fixture: the bundled Surge slot (base+0x20) reads an implausible
    /// garbage value (4800 G > 30 G sanity bound) -> reads NaN/unsane, so the known chain
    /// "reads NaN in flight". The recovered slot base+0x30 holds the real 0.05 G.</summary>
    private static BufferView MovedSurgeView()
    {
        var view = new BufferView();
        view.Put(FakeBase + 0x10, 500.0f);   // Speed: plausible
        view.Put(FakeBase + 0x20, 4800.0f);  // Surge: implausible (stale/moved offset) => !sane
        view.Put(FakeBase + 0x30, 0.05f);    // recovered Surge slot
        return view;
    }

    /// <summary>A point-release/NO-drift fixture: the bundled Surge slot reads LIVE (0.05 G),
    /// i.e. the offsets actually did NOT move (the this-morning live-verify case).</summary>
    private static BufferView LiveSurgeView()
    {
        var view = new BufferView();
        view.Put(FakeBase + 0x10, 500.0f);
        view.Put(FakeBase + 0x20, 0.05f);
        return view;
    }

    [Fact]
    public void NewVersion_And_NaN_Refreshes_Once_And_Persists()
    {
        // Production gate: journal version 4.4.1.1 drifted from the known 4.4.1.0 chain, and the
        // known Surge read is NaN/unsane -> the ONE bounded recovery re-scan fires, recovers the
        // mobile Surge, re-keys it under 4.4.1.1, and every later tick serves it without re-scanning.
        var calls = new List<int> { 0 };
        var src = BuildSource(MovedSurgeView(), gameVersion: "4.4.1.1", versionGated: true, calls);

        double t = 1000.0;
        double recovered = double.NaN;
        for (int i = 0; i < 5; i++)
        {
            var s = Sample(src, t); t += 0.1;
            Assert.True(src.Attached);
            Assert.NotNull(s);
            Assert.False(double.IsNaN(s!.Surge),
                $"moved Surge must be refreshed to a real float on tick {i}, never silently NaN");
            Assert.Equal(0.05, s.Surge, 4);
            recovered = s.Surge;
        }
        Assert.Equal(0.05, recovered, 4);
        // The full re-scan fired once, not per tick — no eager re-scan loop after recovery.
        Assert.Equal(1, calls[0]);
    }

    [Fact]
    public void SameVersion_TransientNaN_Never_Rescans_NoEagerLoop()
    {
        // Production gate: version matches the known chain (no new version) -> a transient NaN
        // read must NOT trigger a full re-scan, not even once. This is the "no eager re-scan"
        // guarantee the card demands (steady-cruise bit-identical pause / transient NaN).
        var calls = new List<int> { 0 };
        var src = BuildSource(MovedSurgeView(), gameVersion: "4.4.1.0", versionGated: true, calls);

        double t = 1000.0;
        for (int i = 0; i < 5; i++)
        {
            var s = Sample(src, t); t += 0.1;
            Assert.True(src.Attached);
            Assert.NotNull(s);
            Assert.True(double.IsNaN(s!.Surge),
                "same-version transient NaN must stay no-signal, never trigger a re-scan");
        }
        Assert.Equal(0, calls[0]);   // the scanner never ran -> no eager re-scan
    }

    [Fact]
    public void PointRelease_ChainReadsLive_No_Rescan_Even_On_Version_Drift()
    {
        // Production gate: journal 4.4.1.1 drifted from the known 4.4.1.0 key, BUT the known
        // chain reads LIVE (this-morning live-verify: 4.4.1.0 table read on 4.4.1.1, no drift).
        // A point release must NOT trigger a full re-scan when the chain still works.
        var calls = new List<int> { 0 };
        var src = BuildSource(LiveSurgeView(), gameVersion: "4.4.1.1", versionGated: true, calls);

        double t = 1000.0;
        for (int i = 0; i < 4; i++)
        {
            var s = Sample(src, t); t += 0.1;
            Assert.True(src.Attached);
            Assert.NotNull(s);
            Assert.Equal(0.05, s!.Surge, 4);   // known chain served live, no scan
        }
        Assert.Equal(0, calls[0]);
    }

    [Fact]
    public void Blank_Version_In_Production_Refrains_From_Autonomous_Rescan()
    {
        // Production gate + blank/unknown journal version ("assume latest"): not a confirmed new
        // version, so even a NaN read never triggers an autonomous re-scan (recovery is gated to
        // the explicit discovery tools). Reads stay no-signal, never garbage, never a scan loop.
        var calls = new List<int> { 0 };
        var src = BuildSource(MovedSurgeView(), gameVersion: "", versionGated: true, calls);

        double t = 1000.0;
        for (int i = 0; i < 4; i++)
        {
            var s = Sample(src, t); t += 0.1;
            Assert.True(src.Attached);
            Assert.NotNull(s);
            Assert.True(double.IsNaN(s!.Surge));
        }
        Assert.Equal(0, calls[0]);
    }

    [Fact]
    public void Discovery_Tool_Without_The_Gate_Keeps_Legacy_Bounded_Recovery()
    {
        // memscan/pointerscan (discovery tools) are "explicitly invoked" and do NOT pass the
        // gate: they keep the legacy once-bounded recovery on any NaN. Guard so the discovery
        // route still recovers (it is the operator's tool for locating a fresh chain).
        var calls = new List<int> { 0 };
        var src = BuildSource(MovedSurgeView(), gameVersion: null, versionGated: false, calls);

        var s = Sample(src, 1000.0);
        Assert.True(src.Attached);
        Assert.NotNull(s);
        Assert.False(double.IsNaN(s!.Surge));
        Assert.Equal(0.05, s.Surge, 4);
        Assert.Equal(1, calls[0]);   // discovery tool may run the one recovery scan
    }
}