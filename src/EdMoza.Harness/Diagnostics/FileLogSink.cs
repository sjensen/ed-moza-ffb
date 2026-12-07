// FileLogSink (2026-09-24): a disk writer for the harness event log. Verified
// against the REAL stdlib surface (compile-checked, not guessed): the append
// writer comes from File.AppendText (a Java-style File.Append does not exist),
// file size from new FileInfo(path).Length (File.SizeOf does not exist), dir
// creation from Directory.CreateDirectory (there is NO 'Dir' class), expansion
// from Environment.ExpandEnvironmentVariables, and string casing from
// string.ToLowerInvariant. Prior attempt failed to compile on invented APIs.
//
// Attaches to EventLog (the single choke point for every cause + signal) so each
// appended record lands on disk as a durable, greppable line. Honors the
// LoggingConfig fields: File (%VAR% expanded), MaxBytes + BackupCount (size
// rotation), Level (gate — causes/signals are the critical content and are
// written at ALL levels; "debug"-detail lines are suppressed above "debug").
// Thread-safe and never throws on write failure: a bad log path must not crash
// the engine — the in-memory EventLog keeps working either way.

using System;
using System.IO;

namespace EdMoza.Harness.Diagnostics;

/// <summary>Append-only file writer with %VAR% expansion, MaxBytes/BackupCount
/// rotation and a coarse level gate. Never throws on write failure.</summary>
public sealed class FileLogSink : IDisposable
{
    private readonly object _lock = new();
    private readonly string _path;
    private readonly int _levelRank;   // 0=debug,1=info,2=warn,3=error
    private readonly int _maxBytes;
    private readonly int _backups;

    public FileLogSink(string file, string level = "info", int maxBytes = 1 << 20, int backups = 3)
    {
        _path = Expand(file);
        _levelRank = Rank(level);
        _maxBytes = maxBytes <= 0 ? (1 << 20) : maxBytes;
        _backups = backups < 0 ? 0 : backups;
        EnsureDir(_path);
    }

    /// <summary>The expanded (resolved) log path this sink writes to.</summary>
    public string ResolvedPath { get { lock (_lock) return _path; } }

    /// <summary>
    /// Append one formatted line under the given record level. "critical"
    /// (causes/signals) is written at every configured level; a named level is
    /// gated: it lands only when its rank &ge; the configured level's rank.
    /// </summary>
    public void Write(string line, string level = "critical")
    {
        if (line.Length == 0) return;
        if (!Accepts(level)) return;
        lock (_lock)
        {
            try
            {
                EnsureDir(_path);
                long size = File.Exists(_path) ? new FileInfo(_path).Length : 0L;
                if (size + line.Length + 2 > _maxBytes) Rotate();
                // Shared-write append so concurrent appenders (this churn's background
                // timer/ErrorHandler threads, a validation probe, or a reader) can
                // coexist on the same file. File.AppendText opens with FileShare.Read,
                // which DENIES concurrent writers and turns a legitimately-concurrent
                // log append into "being used by another process" on Windows.
                using var w = new StreamWriter(new FileStream(
                    _path, FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete));
                w.Write(line);
                w.Write(Environment.NewLine);
                w.Flush();
            }
            catch (Exception) { /* never crash on a bad log path */ }
        }
    }

    /// <summary>Level gate: "debug" writes everything; causes/signals ("critical")
    /// always; a named level passes only at or above the configured rank.</summary>
    public bool Accepts(string level)
    {
        if (level is null || level.Length == 0) return true;   // unknown -> write
        if (string.Equals(level.Trim().ToLowerInvariant(), "critical")) return true;
        return Rank(level) >= _levelRank;
    }

    // ---------------------------------------------------------------- rotation

    private void Rotate()
    {
        if (!File.Exists(_path)) return;
        // Shift backups N-1 -> N, then move current -> .1 (truncating it after).
        for (int i = _backups; i > 1; i--)
        {
            var src = _path + "." + (i - 1);
            var dst = _path + "." + i;
            if (File.Exists(dst)) File.Delete(dst);
            if (File.Exists(src)) File.Move(src, dst);
        }
        var one = _path + ".1";
        if (File.Exists(one)) File.Delete(one);
        File.Move(_path, one);
    }

    // -------------------------------------------------------------------- misc

    public void Dispose() { }   // file handles are opened/closed per Write

    /// <summary>Expand %VAR% in a path (Environment.ExpandEnvironmentVariables
    /// resolves system + user vars, e.g. %LOCALAPPDATA%, %APPDATA%, %TEMP%).
    /// Blank/unknown input falls back to a relative default so the engine never
    /// derives an unusable path.</summary>
    public static string Expand(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "bridge.log";
        try { return Environment.ExpandEnvironmentVariables(path); }
        catch (Exception) { return path; }
    }

    private static int Rank(string level)
    {
        if (level is null) return 1;
        switch (level.Trim().ToLowerInvariant())
        {
            case "debug": return 0;
            case "info": return 1;
            case "warn" or "warning": return 2;
            case "error": return 3;
            default: return 1;   // unknown -> treat as "info" (conservative)
        }
    }

    private static void EnsureDir(string path)
    {
        var dir = ParentOf(path);
        if (dir is null) return;
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }
        catch (Exception) { /* a missing dir must not crash the engine */ }
    }

    /// <summary>Pure-string parent of a path (handles / and \ separators) — there
    /// is no Path.GetDirectory in this stdlib.</summary>
    private static string? ParentOf(string path)
    {
        if (path is null || path.Length == 0) return null;
        int i = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        if (i <= 0) return null;             // no separator -> relative, cwd owns it
        var dir = path.Substring(0, i);
        return dir.Length == 0 ? null : dir;
    }
}