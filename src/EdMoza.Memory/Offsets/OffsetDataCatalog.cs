// Runtime catalog over the bundled community offset documents. Game updates are
// handled as a DATA fix-import: drop a newer EdMOZA_Offsets.xml (or MotionOffsets
// JSON) into the data folder and point the reader at its version tag — no code
// change or rebuild. Reading is strictly read-only (never writes to disk), which
// keeps every loader-based test residue-free by construction.

using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace EdMoza.Memory.Offsets;

/// <summary>Service policy for a (live game version, offset table version) pair — see
/// <see cref="OffsetDataCatalog.Classify"/>. Only <see cref="NoTable"/> refuses service.</summary>
public enum OffsetVersionMatch
{
    /// <summary>Exact build match (trailing zeros tolerated) — serve, verified.</summary>
    Match,
    /// <summary>Same major.minor.patch, only trailing segments differ — may serve with
    /// runtime per-field validation, unverified.</summary>
    PointDrift,
    /// <summary>No usable live version (blank/unparseable) — serve bundled, never guess.</summary>
    Unknown,
    /// <summary>No table exists for this live build — REFUSE service.</summary>
    NoTable,
}

public static class OffsetDataCatalog
{
    // The ED game build the VENDORED Wagnard set (Offsets/Data/*.xml) was measured
    // against. The community XML header carries only a date comment, no version — so
    // the tag lives here and is the authority for fix-imports. Bump this when a newer
    // XML is dropped in. (Tracks research §5/§8: version-tag the offset file.)
    internal const string BundledVersion = "4.5.0.2";
    internal const string BundledSource = "wagnard-mit";

    internal static string DataDir() => Path.Combine(AppContext.BaseDirectory, "Offsets", "Data");

    /// <summary>The ED game version the bundled pointer set was measured against.</summary>
    public static string BundledGameVersion() => BundledVersion;

    /// <summary>
    /// The engine's SINGLE source of the game-mode offset-section decision
    /// (t_4538c22b, phase-6 architecture). The bundled Wagnard XML carries one table per
    /// game mode (Horizons, Odyssey) with DIFFERENT root chains — serving the wrong
    /// section reads the wrong (dead/frozen) chain. EVERY read path — the memscan CLI
    /// route and the production <c>StartMemory</c>/UI route — must flow through this one
    /// selection so they can never diverge. Auto-prefers Odyssey (the current live mode);
    /// an explicit override selects that section. NEVER matches by "first table carrying
    /// the channel" (the old production bug: Horizons is first and has every channel, so
    /// StartMemory always picked it). Falls back to <c>tables[0]</c> only when no Odyssey
    /// (or the requested override) exists.</summary>
    /// <param name="section">Optional section override ("odyssey"/"horizons",
    /// case-insensitive). Null/blank => auto-prefer Odyssey.</param>
    public static OffsetTable? SelectGameModeTable(IReadOnlyList<OffsetTable>? tables, string? section = null)
    {
        if (tables is null || tables.Count == 0) return null;
        string? want = (section ?? "").ToLowerInvariant() switch
        {
            "horizons" => "Horizons",
            "odyssey" => "Odyssey",
            _ => null,
        };
        if (want is not null)
        {
            var byOverride = tables.FirstOrDefault(
                t => string.Equals(t.Section, want, StringComparison.OrdinalIgnoreCase));
            if (byOverride is not null) return byOverride;
            return tables[0];
        }
        var odyssey = tables.FirstOrDefault(
            t => string.Equals(t.Section, "Odyssey", StringComparison.OrdinalIgnoreCase));
        return odyssey ?? tables[0];
    }

    /// <summary>
    /// Load offset tables with version validation. Uses SmartOffsetLoader to
    /// attempt runtime offset refresh when the live process version differs from
    /// the bundled version.
    /// </summary>
    public static List<OffsetTable> LoadWithValidation(MemoryView? view = null)
    {
        // If we have a view for runtime validation, use it
        if (view != null)
        {
            return SmartOffsetLoader.LoadWithValidation(view, null);
        }
        return LoadWagnard();
    }

    /// <summary>True when <paramref name="liveGameVersion"/> may not be safely servable
    /// by the bundled pointer set WITHOUT runtime validation.
    ///
    /// Policy (2026-09-24 operator directive, corrected by the 4.4.1.1 live trace):
    /// ED auto-updates to `latest`, so an unspecified/blank GameVersion is treated as
    /// "latest" — assume the auto-updated player is current-enough and serve the bundled
    /// pointers. A version that PARSES but drifts from the bundled tag in ANY segment
    /// (including a point release like 4.4.1.1 vs the bundled 4.4.1.0) is flagged: a live
    /// trace proved a point release DID move the Surge base pointer, so the bundled set
    /// must not be blindly trusted — runtime per-field validation runs. Only unparseable
    /// /non-numeric tags never count as stale (serve the bundled set, per the never-guess
    /// rule). Whether a flagged version HARD-refuses service (a genuine major jump) versus
    /// proceeds with validation is a separate decision — see <see cref="IsMajorDrift"/>.</summary>
    public static bool TableStaleFor(string? liveGameVersion)
    {
        if (liveGameVersion == null || liveGameVersion.Length == 0) return false; // assume latest
        var a = ParseVersion(liveGameVersion);
        var b = ParseVersion(BundledVersion);
        if (a is null || b is null) return false;      // unparseable → never guess
        return !SameVersion(a, b);                     // ANY drift (incl. point) flags stale
    }

    /// <summary>
    /// THE single version-equality used by the version-matched offset picker (W13-DEV,
    /// t_6bd03ec5) and the staleness gate. Trailing-zero tolerant (4.5.0.2 == 4.5.0.2.0.0),
    /// and an unparseable tag never equals anything (never guess). Deliberately the ONE
    /// public comparison — the picker and <see cref="TableStaleFor"/> must never drift.
    /// </summary>
    public static bool VersionsEqual(string? a, string? b)
    {
        if (a is null || b is null) return false;
        var pa = ParseVersion(a);
        var pb = ParseVersion(b);
        if (pa is null || pb is null) return false;      // unparseable → never equal
        return SameVersion(pa, pb);
    }

    /// <summary>True only for a genuine MAJOR version jump (e.g. 4.x → 5.x) — the narrow
    /// case where the pointer set genuinely needs re-importing and service must hard-refuse
    /// (read as stale no-signal rather than guess garbage). A point/minor drift or blank
    /// version is NOT a major drift: it serves, with runtime per-field validation enabled so
    /// a moved field (like Surge in 4.4.1.1) is caught by misread, not by version.</summary>
    public static bool IsMajorDrift(string? liveGameVersion)
    {
        if (liveGameVersion == null || liveGameVersion.Length == 0) return false;
        int ma = MajorValue(liveGameVersion);
        int mb = MajorValue(BundledVersion);
        return ma >= 0 && mb >= 0 && ma != mb;
    }

    /// <summary>
    /// THE service policy for a (live game version, offset table version) pair — the ONE
    /// classification the host gate, the picker verdict and the diagnostics readout share
    /// (W13 rework t_eab859f7). The audit's failure class was that ONLY the config text box
    /// gated service: a live journal version with no matching table still got the stale
    /// bundled table and the live memory source was constructed anyway.
    /// <list type="bullet">
    /// <item><see cref="OffsetVersionMatch.Match"/> — same build tag (trailing zeros
    /// tolerated): serve, verified.</item>
    /// <item><see cref="OffsetVersionMatch.PointDrift"/> — same major.minor.patch, only
    /// trailing build segments differ (4.5.0.3 vs 4.5.0.2, 4.4.1.1 vs 4.4.1.0): MAY serve
    /// with runtime per-field validation, but is NOT verified — the operator/status must say
    /// so.</item>
    /// <item><see cref="OffsetVersionMatch.Unknown"/> — no usable live version (blank or
    /// unparseable): serve the bundled set per the never-guess rule (assume latest); NOT
    /// verified.</item>
    /// <item><see cref="OffsetVersionMatch.NoTable"/> — the live version differs in major,
    /// minor or patch: there is no table for this build. Service MUST be refused; loading a
    /// stale table would produce wrong forces.</item>
    /// </list>
    /// </summary>
    public static OffsetVersionMatch Classify(string? liveGameVersion, string? tableVersion)
    {
        if (string.IsNullOrWhiteSpace(liveGameVersion)) return OffsetVersionMatch.Unknown;
        var live = ParseVersion(liveGameVersion!.Trim());
        if (live is null) return OffsetVersionMatch.Unknown;     // unparseable → never guess
        var table = tableVersion is null ? null : ParseVersion(tableVersion.Trim());
        if (table is null) return OffsetVersionMatch.NoTable;    // no usable tag → no table
        if (SameVersion(live, table)) return OffsetVersionMatch.Match;
        // Same major.minor.patch ⇒ only trailing (point/build) segments moved.
        for (var i = 0; i < 3; i++)
        {
            var a = i < live.Length ? live[i] : 0;
            var b = i < table.Length ? table[i] : 0;
            if (a != b) return OffsetVersionMatch.NoTable;
        }
        return OffsetVersionMatch.PointDrift;
    }

    /// <summary>True when a table may be loaded under this classification. NoTable is the
    /// only refusal: there is no table at all for that build, so any table served would be
    /// stale and would produce wrong forces.</summary>
    public static bool WillServe(OffsetVersionMatch match) => match != OffsetVersionMatch.NoTable;

    /// <summary>True only for an exact build match — the only classification that may be
    /// reported to the operator as VERIFIED. Point drift and unknown both serve unverified.</summary>
    public static bool IsVerified(OffsetVersionMatch match) => match == OffsetVersionMatch.Match;

    /// <summary>The verdict string the picker logs and the diagnostics readout carries, so
    /// the two can never drift: match / point-drift / assume-latest / stale.</summary>
    public static string VerdictFor(OffsetVersionMatch match) => match switch
    {
        OffsetVersionMatch.Match => "match",
        OffsetVersionMatch.PointDrift => "point-drift",
        OffsetVersionMatch.Unknown => "assume-latest",
        _ => "stale",
    };

    /// <summary>Parse a dotted numeric build tag into its integer components, or null when
    /// the tag is not entirely numeric (so an unparseable tag is never a stale-flag).</summary>
    private static int[]? ParseVersion(string v)
    {
        var parts = v.Split('.');
        var res = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) return null;
            for (var j = 0; j < parts[i].Length; j++)
                if (parts[i][j] < '0' || parts[i][j] > '9') return null;
            if (!int.TryParse(parts[i], out res[i])) return null;
        }
        return res;
    }

    /// <summary>True when two parsed version vectors are equal, missing trailing segments
    /// counting as zero (so "4.4" and "4.4.0.0" compare equal, and differ from "4.4.1.0").</summary>
    private static bool SameVersion(int[] a, int[] b)
    {
        var len = Math.Max(a.Length, b.Length);
        for (var i = 0; i < len; i++)
        {
            var av = i < a.Length ? a[i] : 0;
            var bv = i < b.Length ? b[i] : 0;
            if (av != bv) return false;
        }
        return true;
    }

    /// <summary>The leading dotted integer (major) of a build tag, or -1 when non-numeric.</summary>
    private static int MajorValue(string v)
    {
        var dot = v.IndexOf('.');
        var head = dot < 0 ? v : v.Substring(0, dot);
        if (head.Length == 0) return -1;
        for (var i = 0; i < head.Length; i++)
            if (head[i] < '0' || head[i] > '9') return -1;   // non-numeric → unknown
        try { return int.Parse(head); } catch (Exception) { return -1; }
    }

    /// <summary>The bundled Wagnard XML path (MIT). Null if the asset is missing.</summary>
    public static string? WagnardXmlPath()
    {
        var p = Path.Combine(DataDir(), "EliteDangerous64_Offsets.xml");
        return File.Exists(p) ? p : null;
    }

    /// <summary>Load the bundled Wagnard tables, tagged with the catalog's measured
    /// game version. Supply <paramref name="gameVersion"/> only to override the tag
    /// (e.g. pre-import validation against a candidate set).</summary>
    public static List<OffsetTable> LoadWagnard(string? gameVersion = null, string source = BundledSource)
    {
        var path = WagnardXmlPath();
        if (path == null) return new List<OffsetTable>();
        return WagnardXmlOffsets.Load(File.ReadAllText(path), gameVersion ?? BundledVersion, source);
    }
}