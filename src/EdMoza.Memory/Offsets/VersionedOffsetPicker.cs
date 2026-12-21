// W13-DEV (t_6bd03ec5): the version-matched offset picker — the operator's
// requirement "whenever started check the ED ver and look for a matching offset".
// Selection order (first match wins): (a) a table whose version tag equals the
// live version from the offsets dir beside the exe; (b) a table cached under the
// local-app-data offsets cache; (c) the bundled table (always present, always the
// fallback). When NO table matches, a BOUNDED fetch (one attempt per version per
// session) may fetch a matching table from the pinned upstream, cache it, and —
// only after it re-reads live with sane values — adopt it. A downloaded table
// that reads dead/NaN is discarded, never kept, and never replaces a working
// bundled table. Every path is delegation-tested with fake fetchers: this class
// never performs network I/O itself and must never throw.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EdMoza.Memory.Offsets;

/// <summary>Where a selected table came from (first match wins in this order).</summary>
public enum OffsetSourceKind
{
    /// <summary>(a) An offsets-dir doc whose root version attribute equals the live version.</summary>
    DataDir,
    /// <summary>(b) A version-keyed doc under the local-app-data offsets cache.</summary>
    Cache,
    /// <summary>(c) The bundled table (ships with the repo, always the fallback).</summary>
    Bundled,
}

/// <summary>A resolved selection: the candidate tables, where they came from, the
/// table's version tag, and the verdict (<c>match</c> / <c>stale</c> /
/// <c>assume-latest</c> when no live version was known).</summary>
public sealed record OffsetPick(
    IReadOnlyList<OffsetTable> Tables,
    OffsetSourceKind Source,
    string TableVersion,
    string Verdict);

/// <summary>
/// The fetch seam for version-matched offsets. Implementations return the raw XML
/// text of a table document for the requested game version, or null when the
/// version is unknown / offline / timed out. The contract: NEVER throw — a fetch
/// failure is a null return, never an exception escaping. The suite implements
/// fakes; the production implementation is WagnardOffsetsFetcher.
/// </summary>
public interface IOffsetFetcher
{
    /// <summary>Raw XML text of a table doc for <paramref name="liveGameVersion"/>,
    /// or null when it cannot be obtained (offline, timeout, unknown version).</summary>
    string? Fetch(string liveGameVersion);
}

/// <summary>
/// Selects a version-matched offset table: data-dir (beside the exe) → local-app-data
/// cache → bundled fallback; plus the bounded, verify-before-adopt fetch path.
/// Selection is read-only against the offsets dir; the ONLY write is the version-keyed
/// cache file a *verified* fetched table lands in — never the install dir, never the
/// bundled table.
/// </summary>
public sealed class VersionedOffsetPicker
{
    private readonly string _offsetsDir;
    private readonly string _cacheRoot;
    private readonly IOffsetFetcher? _fetcher;
    private readonly Action<string>? _log;
    private readonly HashSet<string> _attemptedFetches = new(StringComparer.Ordinal);

    public VersionedOffsetPicker(
        string? offsetsDir = null,
        string? cacheRoot = null,
        IOffsetFetcher? fetcher = null,
        Action<string>? log = null)
    {
        _offsetsDir = offsetsDir ?? OffsetDataCatalog.DataDir();
        _cacheRoot = cacheRoot
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EDMozaBridge", "offsets");
        _fetcher = fetcher;
        _log = log;
    }

    /// <summary>The cache file name a verified fetched table lands under (version-keyed).</summary>
    internal const string CacheFileName = "EliteDangerous64_Offsets.xml";

    /// <summary>
    /// Select a table for the live game version following (a) → (b) → (c). A blank /
    /// unknown live version never triggers a fetch: it serves the bundled table with a
    /// "assume-latest" verdict (no evidence to the contrary). Logs exactly ONE verdict
    /// line: <c>offsets live=… table=… verdict=…</c>.
    /// </summary>
    public OffsetPick Select(string? liveGameVersion)
    {
        var live = Normalize(liveGameVersion);
        if (live.Length == 0)
        {
            var bundled = BundledTables();
            _log?.Invoke($"offsets live=(unknown) table={bundled.Tag} verdict=assume-latest");
            return bundled.Pick("assume-latest");
        }

        // (a) a table whose version tag equals the live version, from the offsets dir.
        var dataDir = PickFromDataDir(live);
        if (dataDir is not null)
        {
            _log?.Invoke($"offsets live={live} table={dataDir.TableVersion} verdict=match");
            return dataDir;
        }

        // (b) a table cached under %LOCALAPPDATA%\EDMozaBridge\offsets\<version>\.
        var cache = PickFromCache(live);
        if (cache is not null)
        {
            _log?.Invoke($"offsets live={live} table={cache.TableVersion} verdict=match");
            return cache;
        }

        // (c) the bundled table — always present, always the fallback.
        var fallback = BundledTables();
        // W13 rework (t_eab859f7): the verdict comes from the ONE service classification
        // (match / point-drift / stale). "point-drift" means a same-major.minor.patch build
        // whose trailing segment moved — it may be served with runtime per-field validation
        // but is UNVERIFIED; "stale" means there is no table for this build at all and the
        // caller MUST refuse service instead of loading it.
        var verdict = OffsetDataCatalog.VerdictFor(
            OffsetDataCatalog.Classify(live, fallback.Tag));
        _log?.Invoke($"offsets live={live} table={fallback.Tag} verdict={verdict}");
        return fallback.Pick(verdict);
    }

    /// <summary>
    /// When the live version has no matching table, fetch one (bounded: at most ONE
    /// attempt per version per picker session), verify it re-reads live with sane
    /// values, and only then cache + adopt it. Outcomes, each logged exactly once:
    /// <list type="bullet">
    /// <item>no fetcher (autoUpdateOffsets=false) → null, "disabled" line;</item>
    /// <item>offline / timeout / malformed XML → null, one "fetch failed" line;</item>
    /// <item>verify unavailable (no live ED process yet) → null, "cannot verify / not adopted";</item>
    /// <item>verify = dead/NaN → null, one "discarded" line, nothing cached;</item>
    /// <item>verify = sane → adopted, cached, "adopted" line, returns the pick.</item>
    /// </list>
    /// Never throws and never hangs — the fetcher contract is null-return on failure.
    /// </summary>
    public OffsetPick? FetchAndAdopt(string liveGameVersion, Func<OffsetTable, bool?>? verifySane)
    {
        try
        {
            if (_fetcher is null)
            {
                _log?.Invoke($"offsets fetch disabled for live={liveGameVersion} (autoUpdateOffsets=false)");
                return null;
            }
            // Bounded: one attempt per version per session. A previous attempt (any
            // outcome) for THIS version suppresses every later one.
            if (!_attemptedFetches.Add(liveGameVersion)) return null;

            string? xml;
            try { xml = _fetcher.Fetch(liveGameVersion); }
            catch (Exception ex)
            {
                _log?.Invoke($"offsets fetch failed for live={liveGameVersion} (fetch error: {ex.Message})");
                return null;
            }
            if (string.IsNullOrWhiteSpace(xml))
            {
                _log?.Invoke($"offsets fetch failed for live={liveGameVersion} (offline or not found)");
                return null;
            }

            List<OffsetTable> tables;
            try { tables = WagnardXmlOffsets.Load(xml, liveGameVersion, "wagnard-fetch"); }
            catch (Exception)
            {
                _log?.Invoke($"offsets fetch failed for live={liveGameVersion} (malformed XML)");
                return null;
            }
            if (tables.Count == 0)
            {
                _log?.Invoke($"offsets fetch failed for live={liveGameVersion} (no parseable tables)");
                return null;
            }
            // Single-sourced game-mode section decision (t_4538c22b) — the fetch path
            // flows through the SAME selector the host and the memscan CLI use.
            var preferred = OffsetDataCatalog.SelectGameModeTable(tables);
            if (preferred is null)
            {
                _log?.Invoke($"offsets fetch failed for live={liveGameVersion} (no game-mode section)");
                return null;
            }

            bool? sane = null;
            if (verifySane is not null)
            {
                try { sane = verifySane(preferred); }
                catch (Exception) { sane = false; }   // read failure = dead, never guess
            }
            if (sane is null)
            {
                _log?.Invoke($"offsets fetch for live={liveGameVersion} cannot verify live read (no ED process yet) — not adopted");
                return null;
            }
            if (!sane.Value)
            {
                _log?.Invoke($"offsets fetched table for live={liveGameVersion} reads dead/NaN — discarded (bundled stays served)");
                return null;
            }

            // Verified live: cache under <cacheRoot>/<version>/ (self-describing doc)
            // and adopt. Never the install dir, never the bundled file.
            try
            {
                var dir = Path.Combine(_cacheRoot, liveGameVersion);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, CacheFileName),
                    WagnardXmlOffsets.WithVersionAttribute(xml, liveGameVersion));
            }
            catch (Exception ex)
            {
                _log?.Invoke($"offsets fetch for live={liveGameVersion} verified but cache write failed ({ex.Message}) — not adopted");
                return null;
            }

            _log?.Invoke($"offsets fetched live={liveGameVersion} table={liveGameVersion} (cached, verified sane) — not applied to a running source; loads on the next memory start");
            return new OffsetPick(tables, OffsetSourceKind.Cache, liveGameVersion, "match");
        }
        catch (Exception ex)
        {
            _log?.Invoke($"offsets fetch failed for live={liveGameVersion} (error: {ex.Message})");
            return null;
        }
    }

    // ---------- internals ----------

    private static string Normalize(string? v) => (v ?? string.Empty).Trim();

    private OffsetPick? PickFromDataDir(string live)
    {
        try
        {
            if (!Directory.Exists(_offsetsDir)) return null;
            // Deterministic ordinal scan; the FIRST version-matched doc wins.
            foreach (var file in Directory.EnumerateFiles(_offsetsDir, "*.xml")
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                string text;
                try { text = File.ReadAllText(file); }
                catch (Exception) { continue; }          // unreadable doc → skip, never throw
                var tag = WagnardXmlOffsets.ReadVersionAttribute(text);
                if (string.IsNullOrWhiteSpace(tag)) continue;   // doc without a tag ≠ match
                if (!OffsetDataCatalog.VersionsEqual(tag, live)) continue;
                var tables = WagnardXmlOffsets.Load(text, tag, "data-dir:" + Path.GetFileName(file));
                return new OffsetPick(tables, OffsetSourceKind.DataDir, tag, "match");
            }
        }
        catch (Exception) { }                            // scan must never throw
        return null;
    }

    private OffsetPick? PickFromCache(string live)
    {
        try
        {
            var file = Path.Combine(_cacheRoot, live, CacheFileName);
            if (!File.Exists(file)) return null;
            var text = File.ReadAllText(file);
            var tag = WagnardXmlOffsets.ReadVersionAttribute(text) ?? live;
            var tables = WagnardXmlOffsets.Load(text, tag, "cache:" + live);
            return new OffsetPick(tables, OffsetSourceKind.Cache, tag, "match");
        }
        catch (Exception) { return null; }               // corrupt cache entry → fall through
    }

    private BundledTableSet BundledTables()
    {
        var tables = OffsetDataCatalog.LoadWagnard();
        return new BundledTableSet(tables, OffsetDataCatalog.BundledGameVersion());
    }

    private sealed record BundledTableSet(IReadOnlyList<OffsetTable> Tables, string Tag)
    {
        public OffsetPick Pick(string verdict) => new(Tables, OffsetSourceKind.Bundled, Tag, verdict);
    }
}
