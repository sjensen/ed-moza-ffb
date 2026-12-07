// v3.5 ED auto-detect + auto-connect: answer the two headless "is Elite
// Dangerous connectable?" questions the GUI's auto-connect supervisor polls.
// Both are deliberately stateless, never-throwing predicates so a background
// retry loop can call them freely without surfacing an exception out of a
// timer callback.
//
// Detection reuses the EXISTING seams — it does not reinvent:
//   * "is the ED process running?"  -> the SAME process-name -> pid resolution
//     (WinAPI toolhelp on Windows / /proc on Unix) the live process-memory path
//     uses (ProcessMemory.ResolvePid), so auto-detect sees the SAME running game
//     the engine's memory reader would attach to.
//   * "is the journal live?"         -> the SAME telemetry-dir resolution
//     (LiveBridge.ResolveTelemetryDir: config override -> env var -> platform
//     default) the live engine uses at Start, then the newest Journal*.log must
//     exist and be non-empty. Single resolution means auto-detect asks about the
//     exact directory the harness will bind.

using System;
using System.IO;
using System.Linq;
using EdMoza.Memory.Offsets;

namespace EdMoza.Harness.LiveConnect;

/// <summary>
/// Headless, stateless, never-throwing ED-connectability predicates for the
/// <c>v3.5</c> auto-connect supervisor. Each predicate wraps an existing seam
/// already in the tree so the auto-detect reports the same game the live
/// engine would actually bind to.
/// </summary>
public static class EdDetector
{
    /// <summary>The Elite Dangerous game process image name (also the memory
    /// reader's configured process name).</summary>
    public const string EliteProcessName = "EliteDangerous64";

    /// <summary>True when a live ED process resolves. <paramref name="pidResolver"/>
    /// is the headless test seam (defaults to the real OS enumeration that the
    /// live memory path uses); never throws — a failed probe reads "not running".</summary>
    public static bool IsEliteDangerousRunning(Func<long>? pidResolver = null)
    {
        try
        {
            pidResolver ??= () => ProcessMemory.ResolvePid(EliteProcessName);
            return pidResolver() > 0;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Resolve the telemetry directory EXACTLY as the live engine will
    /// (<see cref="LiveBridge.ResolveTelemetryDir"/>): config override, then
    /// <c>EDMOZA_TELEMETRY_DIR</c>, then the platform default. Null when
    /// unresolvable. A single resolution source keeps auto-detect's journal
    /// question aligned with the directory the harness binds at Start.</summary>
    public static string? ResolveTelemetryDir(string? overrideDir)
        => LiveBridge.ResolveTelemetryDir(overrideDir);

    /// <summary>Path of the newest non-empty <c>Journal*.log</c> under the
    /// resolved telemetry dir, or null when none. Mirrors the live bridge's own
    /// "newest active journal" notion (file exists AND non-empty).</summary>
    public static string? LiveJournalPath(string? telemetryDir)
        => LiveJournalPathUnder(ResolveTelemetryDir(telemetryDir));

    /// <summary>True when a live (present + non-empty) journal is findable at the
    /// resolved telemetry dir — the "ED is writing telemetry" half of connectable.</summary>
    public static bool LiveJournalPresent(string? telemetryDir)
        => LiveJournalPath(telemetryDir) is not null;

    /// <summary>Body of <see cref="LiveJournalPath"/> against an already-resolved
    /// directory string (kept separate so tests can probe a concrete dir without
    /// depending on the config/env resolution).</summary>
    internal static string? LiveJournalPathUnder(string? dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
            return Directory.EnumerateFiles(dir, "Journal*.log")
                .Where(p =>
                {
                    try { return new FileInfo(p) is { Exists: true } fi && fi.Length > 0; }
                    catch (Exception) { return false; }
                })
                .OrderByDescending(p =>
                {
                    try { return new FileInfo(p).LastWriteTimeUtc; }
                    catch (Exception) { return DateTime.MinValue; }
                })
                .ThenByDescending(p => p, StringComparer.Ordinal)
                .FirstOrDefault();
        }
        catch (Exception) { return null; }
    }
}