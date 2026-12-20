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