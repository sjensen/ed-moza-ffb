// PHASE 6 — Version-gated cache (docs/OFFSET-DETERMINATION-PROCESS.md lines 131-134).
// The KNOWN bundled chain is the default/primary read path ALWAYS; the float-signature
// SCANNER is a recovery tool ONLY, triggered by exactly one narrow condition (a NEW game
// version installed AND the existing known offsets all read NaN in flight), bounded once.
// This unit test isolates the DECISION — the re-scan trigger + the version-keyed cache —
// away from any memory view, so the governing predicate is airtight on its own.
//
// Open item resolution (this card): the trigger is NOT "major only" and NOT bare version-
// drift. A point release (4.4.1.0 -> 4.4.1.1) is a real key difference, but the live-verified
// chain read this morning proves the offsets did NOT move — so a point-release chain that
// still reads LIVE must NOT be re-scanned. Only the conjunction (new version AND NaN) permits
// the one bounded recovery scan. The journal Fileheader.gameversion is the authoritative key.

using System;
using System.Collections.Generic;
using EdMoza.Memory.Offsets;
using Xunit;

namespace EdMoza.Memory.Tests;

public class VersionGatedCacheTests
{
    private static OffsetTable Table(string version) => new OffsetTable("synth", version, "Odyssey",
        new System.Collections.Generic.List<OffsetField> { new OffsetField("Speed", new long[] { 0x10 }) });

    [Fact]
    public void Known_Chain_Is_The_Primary_Read_Path_Always()
    {
        // The bundled/verified table is served first, before any scan, regardless of the
        // observed live version. Serving it is the "serve on matching version / primary"
        // default — the scanner never sits ahead of it.
        var primary = Table("4.4.1.0");
        var cache = new VersionGatedCache(primary, liveGameVersion: "4.4.1.1");
        Assert.Same(primary, cache.Current);
        Assert.Equal("4.4.1.0", cache.Current.GameVersion);
        Assert.Equal("4.4.1.1", cache.LiveVersion);   // authoritative key = journal gameversion
    }

    [Fact]
    public void PointRelease_ChainReadsLive_Must_Not_Rescan()
    {
        // The card's hard requirement: a point release (4.4.1.0 -> 4.4.1.1) whose chain a
        // live trace proved still reads true (served live this morning) must NOT trigger a
        // full re-scan. Version key differs, but the offsets read fine -> NO rescan.
        var cache = new VersionGatedCache(Table("4.4.1.0"), liveGameVersion: "4.4.1.1");
        Assert.True(cache.VersionDrift, "a point release is a real version-key difference (authoritative key)");
        Assert.False(cache.AllowRecoveryRescan(nanInFlight: false),
            "offsets read live in flight -> no re-scan, even though the key drifted");
    }

    [Fact]
    public void SameVersion_TransientNaN_Must_Not_Rescan_NoLoop()
    {
        // A transient NaN on the SAME version is not version drift: re-scanning it would
        // be the eager loop this card exists to kill. Never permits, and never consumes
        // the one-shot bound.
        var cache = new VersionGatedCache(Table("4.4.1.0"), liveGameVersion: "4.4.1.0");
        Assert.False(cache.VersionDrift);
        Assert.False(cache.AllowRecoveryRescan(nanInFlight: true));
        Assert.False(cache.AllowRecoveryRescan(nanInFlight: true), "same-version NaN must never permit a re-scan");
    }

    [Fact]
    public void NewVersion_And_NaN_Rescans_Once_And_Is_Bounded()
    {
        // The ONE narrow condition: a new version installed AND the known offsets read NaN
        // in flight. Permits exactly one recovery scan, then is bounded.
        var cache = new VersionGatedCache(Table("4.4.1.0"), liveGameVersion: "4.4.1.1");
        Assert.True(cache.AllowRecoveryRescan(nanInFlight: true), "new version + NaN -> recovery re-scan permitted");
        Assert.False(cache.AllowRecoveryRescan(nanInFlight: true), "bounded: at most one recovery scan");
        Assert.True(cache.Rescanned);
    }

    [Fact]
    public void Blocked_Read_Does_Not_Consume_The_One_Recovery_Shot()
    {
        // A blocked call (point-release chain live, or same-version NaN) must NOT burn the
        // single recovery shot: a later genuine drift + NaN still gets it.
        var cache = new VersionGatedCache(Table("4.4.1.0"), liveGameVersion: "4.4.1.1");
        Assert.False(cache.AllowRecoveryRescan(nanInFlight: false)); // point-release live: blocked, not consumed
        Assert.False(cache.Rescanned);
        Assert.True(cache.AllowRecoveryRescan(nanInFlight: true),
            "a blocked read must not consume the bounded recovery for a later genuine drift");
    }

    [Fact]
    public void Recovered_Table_Is_Keyed_And_Served_On_Matching_Version()
    {
        // "cache the 7-axis table keyed to gameversion. Serve it on matching version and
        // SKIP the scan." After a recovery the table is cached under the observed version,
        // becomes current, and matching-version reads serve it directly and stop flagging drift.
        var cache = new VersionGatedCache(Table("4.4.1.0"), liveGameVersion: "4.4.1.1");
        Assert.True(cache.AllowRecoveryRescan(nanInFlight: true));
        var recovered = Table("runtime-detected");
        cache.CacheRecovered(recovered);

        Assert.Same(recovered, cache.Current);
        Assert.False(cache.VersionDrift,
            "re-keyed under the observed version -> matching-version reads stop flagging drift");
        Assert.False(cache.AllowRecoveryRescan(nanInFlight: true), "bounded: no re-scan after recovery");
        Assert.Same(recovered, cache.Resolve()); // serve the cached table on the matching version (skip the scan)
    }

    [Fact]
    public void Blank_LiveVersion_Is_Not_A_Confirmed_NewVersion_No_Rescan()
    {
        // A blank/unspecified journal version is "assume latest" per the operator policy —
        // NOT a confirmed new version — so an autonomous re-scan never fires (recovery is
        // gated to explicit discovery tools). Never garbage, never an eager scan.
        var cache = new VersionGatedCache(Table("4.4.1.0"), liveGameVersion: "");
        Assert.False(cache.VersionDrift);
        Assert.False(cache.AllowRecoveryRescan(nanInFlight: true));
        Assert.False(cache.AllowRecoveryRescan(nanInFlight: true));
    }
}