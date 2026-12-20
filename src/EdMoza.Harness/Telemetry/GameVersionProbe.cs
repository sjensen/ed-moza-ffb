// W13-DEV (t_6bd03ec5): startup probe for the LIVE ED game version, read from the
// newest journal's Fileheader without ever opening the game process. Journals are
// written constantly by ED and are opened with read/write/delete sharing so the
// probe never collides with a running game or the LiveBridge tailer.

using System;
using System.IO;
using System.Linq;

namespace EdMoza.Harness.Telemetry;

/// <summary>Reads the live game version from the newest ED journal's Fileheader
/// (or a near-head LoadGame). Never throws; null when no journal is readable.</summary>
public static class GameVersionProbe
{
    /// <summary>Scan the telemetry dir for "Journal*.log", pick the newest by last
    /// write time, and return its Fileheader gameversion. Null when the dir is
    /// missing/empty/unreadable. The probe never blocks on a locked tail file:
    /// journals are opened with FileShare.ReadWrite | FileShare.Delete, matching
    /// the tailer.</summary>
    public static string? FromNewestJournal(string? telemetryDir)
    {
        if (string.IsNullOrWhiteSpace(telemetryDir) || !Directory.Exists(telemetryDir)) return null;
        try
        {
            var newest = Directory.EnumerateFiles(telemetryDir, "Journal*.log")
                .Where(f => File.Exists(f))
                .OrderByDescending(f => new FileInfo(f).LastWriteTimeUtc)
                .ThenByDescending(f => f, StringComparer.Ordinal)
                .FirstOrDefault();
            if (newest is null) return null;
            // Only the head of the newest journal: Fileheader is ED's first event.
            using var fs = new FileStream(newest, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            for (var i = 0; i < 32; i++)
            {
                var line = reader.ReadLine();
                if (line is null) break;
                try
                {
                    var ev = JournalEvent.FromLine(line, newest, 0);
                    if (ev is null) continue;
                    if (ev.EventName is not ("Fileheader" or "LoadGame")) continue;
                    var gv = ev.GameVersion();
                    if (gv is not null) return gv;
                }
                catch (Exception) { /* malformed line → skip */ }
            }
        }
        catch (Exception) { /* unreadable dir → probe is best-effort */ }
        return null;
    }
}
