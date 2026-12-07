// Game-state as discovery evidence (task t_09fec095).
//
// The memory-struct discovery pass must read the journal-verified live game state AS
// PART OF the pass and score candidates against it — never guess it. The two ground-truth
// sources, both verified by the CHIEF to live under the ED Saved Games dir, are:
//   - Status.json  (live, rewrites ~every few seconds) — the preferred source.
//   - Journal.<UTC>.NN.log  — newest file; its LAST event is authoritative
//     (Shutdown / Docked / FSDJump / ...).
//
// Output is a FlightRegime the candidate scorer uses to hard-reject any candidate whose
// observed Speed provably contradicts the state:
//   AtRest (Docked / Landed / Flags:0) -> expect Speed ~0 (a frozen "Speed 1" wall or a
//       constant cruise speed during a stop window contradicts it and is rejected).
//   NormalSpace                          -> expect operator cruise (~346 m/s class).
//   Supercruise                          -> FSD; the motion-struct Speed "may not show
//       cruise", so no speed-based rejection is applied.
//   Unknown                              -> no telemetry could be read; never reject on
//       speed (honest: we did not "read these files", so we do not invent a verdict).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using EdMoza.Harness.Engine;

namespace EdMoza.Harness.LiveConnect;

/// <summary>The journal-verified flight regime a candidate's Speed is scored against.</summary>
public enum FlightRegime
{
    /// <summary>No telemetry could be read (missing/unparseable). Never reject on speed.</summary>
    Unknown,
    /// <summary>Docked / landed / Flags==0 — a stationary ship MUST decay toward Speed ~0.</summary>
    AtRest,
    /// <summary>Flying in normal space with FA on — expect operator cruise (~346 m/s class).</summary>
    NormalSpace,
    /// <summary>In FSD (supercruise) — the motion-struct Speed may not map to cruise.</summary>
    Supercruise,
}

/// <summary>A journal-verified game-state read: which regime is authoritative and WHY
/// (the exact source that drove it), so the pass logs evidence, never a silent guess.</summary>
public sealed record GameStateEvidence(FlightRegime Regime, string VerifiedBy, string Details)
{
    /// <summary>The honest "could not read any source" state — Unknown, no rejection.</summary>
    public static readonly GameStateEvidence None = new(FlightRegime.Unknown, "none", "no telemetry source read");
}

/// <summary>
/// Reads the live game state from Status.json + the newest journal tail. Stateless and
/// deliberately pure (take a dir, read the files, return evidence) so it is deterministically
/// testable against fixtures/temp dirs and safe to call every scan pass.
/// </summary>
public static class GameStateReader
{
    /// <summary>How far back into the newest journal we look for the authoritative last
    /// regime-defining event. A tail window (not the whole possibly-multi-MB file) keeps the
    /// per-pass read cheap; ~64 KB covers hundreds of events, far more than a session's last
    /// moments, and every event older than the window is by definition NOT the "last" one.</summary>
    private const int JournalTailBytes = 64 * 1024;

    /// <summary>Resolve the ED telemetry dir: explicit override, then env var, then the
    /// platform default (shared with the production bridge resolution).</summary>
    public static string? ResolveTelemetryDir(string? overrideDir)
        => LiveBridge.ResolveTelemetryDir(overrideDir);

    /// <summary>Derive the flight regime from a Status.json Flags bitfield (mirror of the
    /// M1-T2 bit naming). Order: Flags==0 and Docked/Landed are stationary -> AtRest;
    /// Supercruise -> Supercruise; otherwise the ship is flying -> NormalSpace.</summary>
    public static FlightRegime RegimeFromStatusFlags(long flags)
    {
        if (flags == 0) return FlightRegime.AtRest;   // Flags:0 -> expect Speed ~0 (requirement)
        var f = FlagBits.Expand(flags);
        if (f.TryGetValue("Docked", out bool docked) && docked) return FlightRegime.AtRest;
        if (f.TryGetValue("Landed", out bool landed) && landed) return FlightRegime.AtRest;
        if (f.TryGetValue("Supercruise", out bool super) && super) return FlightRegime.Supercruise;
        return FlightRegime.NormalSpace;
    }

    /// <summary>Map a journal event to the regime it ESTABLISHES. Returns <see cref="FlightRegime.Unknown"/>
    /// for events that do not pin the flight state (so a caller tracking "last regime-defining
    /// event" simply skips them). This is the ONLY place journal event names map to regimes,
    /// so the derivation is single-sourced and testable.</summary>
    public static FlightRegime RegimeFromJournalEvent(string? eventName)
    {
        return eventName switch
        {
            "Docked" or "Touchdown" or "ApproachingSettlement" => FlightRegime.AtRest,
            "FSDJump" or "SupercruiseEntry" or "StartJump" => FlightRegime.Supercruise,
            "SupercruiseExit" or "Undocked" or "Liftoff" => FlightRegime.NormalSpace,
            _ => FlightRegime.Unknown,
        };
    }

    /// <summary>Read the authoritative game state from a telemetry directory. Status.json
    /// (live) is preferred; the newest journal's last regime-defining event is the fallback.
    /// If neither yields a verdict, returns <see cref="GameStateEvidence.None"/> (Unknown).</summary>
    public static GameStateEvidence Read(string telemetryDir)
    {
        // 1) Status.json — live, updates ~every few seconds; the preferred source.
        string statusPath = Path.Combine(telemetryDir, "Status.json");
        if (File.Exists(statusPath) && TryReadStatusFlags(statusPath, out long flags))
        {
            var regime = RegimeFromStatusFlags(flags);
            return new GameStateEvidence(regime, $"Status.json Flags={flags}",
                $"Status.json Flags={flags} -> {regime}");
        }

        // 2) Journal tail — newest file, last regime-defining event is authoritative.
        string? journal = NewestJournal(telemetryDir);
        if (journal is not null)
        {
            var (regime, lastEvent) = ReadJournalTailRegime(journal);
            if (regime != FlightRegime.Unknown)
                return new GameStateEvidence(regime, $"Journal {lastEvent}",
                    $"journal tail {Path.GetFileName(journal)} (newest) last={lastEvent} -> {regime}");
        }

        // 3) Nothing readable -> Unknown, never a guess.
        return GameStateEvidence.None;
    }

    /// <summary>Parse the numeric "Flags" field out of a Status.json file. Returns false on
    /// any absence/malformation (torn write, edge case), never a partial guess.</summary>
    private static bool TryReadStatusFlags(string path, out long flags)
    {
        flags = 0;
        try
        {
            string text = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("Flags", out var f) || f.ValueKind != JsonValueKind.Number)
                return false;
            return f.TryGetInt64(out flags);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The newest (by last-write) Journal*.log in the dir.</summary>
    private static string? NewestJournal(string telemetryDir)
    {
        if (!Directory.Exists(telemetryDir))
            return null;
        IEnumerable<string> matches;
        try { matches = Directory.EnumerateFiles(telemetryDir, "Journal*.log"); }
        catch (Exception) { return null; }
        var list = matches.Where(p => File.Exists(p)).ToList();
        if (list.Count == 0) return null;
        return list
            .OrderByDescending(p => new FileInfo(p).LastWriteTimeUtc)
            .ThenByDescending(p => p, StringComparer.Ordinal)
            .First();
    }

    /// <summary>Walk the tail of a journal file and return the regime established by its
    /// LAST regime-defining event (the authoritative one), plus that event's name for the
    /// evidence log. Returns Unknown when the tail holds no regime-defining event.</summary>
    private static (FlightRegime Regime, string? LastEvent) ReadJournalTailRegime(string path)
    {
        string text = ReadTail(path, JournalTailBytes);
        if (text.Length == 0) return (FlightRegime.Unknown, null);

        FlightRegime last = FlightRegime.Unknown;
        string? lastName = null;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            // The first line may be truncated (we started mid-line at the tail window head);
            // that is the OLDEST event in the window and a parse failure there is harmless.
            if (!TryResolveEventRegime(line, out var regime)) continue;
            if (regime != FlightRegime.Unknown)
            {
                last = regime;
                lastName = line;   // keep the actual event text for the evidence log
            }
        }
        return (last, lastName);
    }

    private static string ReadTail(string path, int tailBytes)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return "";
            long len = fi.Length;
            long start = Math.Max(0, len - tailBytes);
            int wanted = (int)(len - start);
            var raw = new byte[wanted];
            int got;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(start, SeekOrigin.Begin);
                got = fs.Read(raw, 0, wanted);
            }
            if (got <= 0) return "";
            if (got < wanted)
                Array.Resize(ref raw, got);
            return Encoding.UTF8.GetString(raw);
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>Resolve ONE journal line's regime. Handles the event-name mapping plus
    /// the "Location" event whose "Docked" boolean field carries the state.</summary>
    private static bool TryResolveEventRegime(string line, out FlightRegime regime)
    {
        regime = FlightRegime.Unknown;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("event", out var ev) || ev.ValueKind != JsonValueKind.String)
                return false;
            string name = ev.GetString() ?? "";
            if (name == "Location")
            {
                // Location is regime-defining via its Docked boolean (not the event name).
                if (root.TryGetProperty("Docked", out var docked) &&
                    (docked.ValueKind == JsonValueKind.True ||
                     docked.ValueKind == JsonValueKind.False))
                    regime = docked.ValueKind == JsonValueKind.True
                        ? FlightRegime.AtRest
                        : FlightRegime.NormalSpace;
                return true;
            }
            regime = RegimeFromJournalEvent(name);
            return true;
        }
        catch (Exception)
        {
            return false;   // malformed/truncated line is not evidence
        }
    }
}

/// <summary>
/// Telemetry-dir override seam for the cached game-state poller. Injectable so a
/// test can supply its own temp dir; production resolves via the bridge default.
/// </summary>
public interface ICachedGameStateDir
{
    string? Resolve(string? overrideDir);
}

/// <summary>
/// Production telemetry-dir resolution (delegates to LiveBridge's shared resolution).
/// </summary>
public sealed class DefaultGameStateDir : ICachedGameStateDir
{
    public static readonly ICachedGameStateDir Instance = new DefaultGameStateDir();
    public string? Resolve(string? overrideDir) => GameStateReader.ResolveTelemetryDir(overrideDir);
}

/// <summary>
/// A short-TTL cache around <see cref="GameStateReader.Read(string)"/> so the production
/// 30 Hz memory-motion tick can poll the flight regime WITHOUT re-reading Status.json +
/// journal tail every tick (t_f8ea1ddd docked-nulling needs an up-to-date AtRest verdict,
/// but per-tick filesystem I/O at 30 Hz would be needless load). The verdict is re-read at
/// most once per TTL; between reads the cached regime is served. Statelessness of the pure
/// reader is preserved — this wrapper adds only recency. A missing/unreadable telemetry dir
/// yields <see cref="FlightRegime.Unknown"/> (honest, never a guessed verdict), and an elapsed
/// TTL always forces a fresh read (so a docked->undock transition is picked up promptly).
/// </summary>
public sealed class CachedGameStateReader
{
    private readonly ICachedGameStateDir _dirResolver;
    private readonly Func<double> _clock;
    private readonly double _ttlSec;
    private string? _dir;
    private double _readAt = double.NegativeInfinity;
    private FlightRegime _cached = FlightRegime.Unknown;

    public CachedGameStateReader(string? telemetryDir, Func<double>? clock = null,
        double ttlSec = 1.0, ICachedGameStateDir? dirResolver = null)
    {
        _dirResolver = dirResolver ?? DefaultGameStateDir.Instance;
        _clock = clock ?? (() => DateTime.UtcNow.Ticks / 10_000_000.0);
        _ttlSec = Math.Max(0.05, ttlSec);
        _dir = string.IsNullOrWhiteSpace(telemetryDir) ? null : telemetryDir;
    }

    /// <summary>The current cached flight regime; re-reads the telemetry dir when the
    /// TTL has elapsed (or if no dir has been resolved yet, resolves the platform default).</summary>
    public FlightRegime Current()
    {
        double now = _clock();
        string? dir = _dir;
        if (dir is null && _dirResolver is not null)
            dir = _dirResolver.Resolve(overrideDir: null);
        _dir = dir;
        if (now >= _readAt + _ttlSec)
        {
            _cached = dir is null ? FlightRegime.Unknown : GameStateReader.Read(dir).Regime;
            _readAt = now;
        }
        return _cached;
    }
}