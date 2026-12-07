// PHASE 6 — Version-gated cache (docs/OFFSET-DETERMINATION-PROCESS.md lines 131-134).
//
// Governing design (Scott, 2026-09-27, t_4538c22b + t_b97cc78a): the KNOWN bundled chain is the
// default/primary read path ALWAYS. The float-signature SCANNER is a recovery tool ONLY,
// triggered by exactly one narrow condition: a NEW game version installed AND the existing
// known offsets all read NaN in flight. It is never a per-sample discriminator and never feeds
// the UI Live Values / action setup.
//
// This class owns the Phase-6 decision + cache:
//   - the 7-axis table is cached keyed to the journal Fileheader.gameversion (the authoritative
//     key). Serve it on a matching version and SKIP the scan.
//   - the re-scan trigger is the conjunction (a new version is observed) AND (the known offsets
//     read NaN in flight), and it is bounded to ONE successful recovery scan per source lifetime.
//   - a point release (4.4.1.0 -> 4.4.1.1) whose chain a live trace proved still reads true is
//     NOT re-scanned: the version key differs, but the read is live, so the AND fails. Only a
//     chain that actually drifts to NaN under a new version consumes the one recovery shot.
//   - a blank/unspecified journal version is "assume latest", NOT a confirmed new version ->
//     no autonomous re-scan fires (recovery is gated to explicit discovery tools: memscan /
//     pointerscan). "Never garbage, never an eager scan."
//
// Ownership: this is attach-lifetime state (built once per live attach, after the module base
// anchor is resolved). It is driven from the single sampling tick thread (MemoryMotionSource.
// Field), which matches the single-threaded ownership convention of MotionRefreshState — no lock.

using System;
using System.Collections.Generic;

namespace EdMoza.Memory.Offsets;

/// <summary>
/// Phase-6 version-gated offset cache + re-scan trigger. The bundled/known chain is the
/// primary read path; the only autonomous re-scan is bounded to ONE, and it fires ONLY when a
/// new journal game-version is observed AND the known offsets read NaN in flight.
/// </summary>
public sealed class VersionGatedCache
{
    private readonly Dictionary<string, OffsetTable> _keyed = new();
    private readonly string _liveVersion;   // authoritative cache key = journal Fileheader.gameversion
    private OffsetTable _current;
    private string _keyedVersion;           // version the currently-served chain is verified under
    private bool _rescanned;

    /// <summary>Construct with the primary (bundled/verified, module-anchored) chain and the
    /// live journal game-version that is the authoritative cache key.</summary>
    public VersionGatedCache(OffsetTable primary, string? liveGameVersion)
    {
        if (primary is null) throw new ArgumentNullException(nameof(primary));
        _liveVersion = (liveGameVersion ?? "").Trim();
        _current = primary;
        _keyedVersion = primary.GameVersion;
        _keyed[KeyOf(primary.GameVersion)] = primary;
    }

    /// <summary>The table currently in service (starts as the known/primary chain).</summary>
    public OffsetTable Current => _current;

    /// <summary>The authoritative version key (journal Fileheader.gameversion).</summary>
    public string LiveVersion => _liveVersion;

    /// <summary>True once the single bounded recovery re-scan has fired (diagnostic).</summary>
    public bool Rescanned => _rescanned;

    /// <summary>True when a NEW version is observable: the live journal version is non-blank
    /// AND differs from the version the served chain is keyed under. A point release is a real
    /// key difference; blank is NOT a confirmed new version.</summary>
    public bool VersionDrift
        => _liveVersion.Length > 0 && !VersionEquals(_keyedVersion, _liveVersion);

    /// <summary>Serve the table cached for the observed version, or the current/known chain
    /// when no entry matches. On a matching version this SKIPS any scan (Phase 6).</summary>
    public OffsetTable Resolve()
    {
        if (_keyed.TryGetValue(KeyOf(_liveVersion), out var t) && t is not null)
            _current = t;
        return _current;
    }

    /// <summary>
    /// The ONE narrow re-scan trigger (Phase 6): permit the bounded recovery scan only when a
    /// NEW version is observed AND the known offsets read NaN in flight. A live read (a point
    /// release whose chain still works) or a same-version transient NaN never permits a scan,
    /// and neither consumes the single-shot bound — so a later genuine drift+NaN still gets the
    /// one recovery. The first permitted call consumes the bound (at most one per source lifetime).
    /// </summary>
    /// <param name="nanInFlight">True when the known offsets read NaN/implausible this tick.</param>
    public bool AllowRecoveryRescan(bool nanInFlight)
    {
        if (_rescanned) return false;          // bounded: at most one recovery scan
        if (!nanInFlight) return false;        // offsets read live -> point-release no-scan (don't consume)
        if (!VersionDrift) return false;       // no confirmed new version -> transient NaN -> no scan (don't consume)
        _rescanned = true;
        return true;
    }

    /// <summary>Cache a successfully recovered/re-scanned table under the observed live version
    /// and make it current, so matching-version reads serve it directly (skip the scan) and stop
    /// flagging drift.</summary>
    public void CacheRecovered(OffsetTable recovered)
    {
        if (recovered is null) return;
        _current = recovered;
        _keyed[KeyOf(_liveVersion)] = recovered;
        _keyedVersion = _liveVersion.Length > 0 ? _liveVersion : recovered.GameVersion;
    }

    private static bool VersionEquals(string a, string b)
        => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string KeyOf(string v) => string.IsNullOrWhiteSpace(v) ? "" : v.Trim();
}