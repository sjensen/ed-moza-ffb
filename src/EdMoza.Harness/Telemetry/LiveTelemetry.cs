// LIVE-diag telemetry (requirement 5a): tail Journal*.log + poll Status.json.
// Mirrors the M1-T2 reference behavior (journal tail + rotation; status Flags
// bitfield + write detection) so live mode shows real parsing while ED runs.
// Uses System.Text.Json, stdlib / BCL only — no external telemetry dependency,
// no network (FR-15, NFR-7).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EdMoza.Harness.Engine;

namespace EdMoza.Harness.Telemetry;

/// <summary>A parsed journal event.</summary>
/// <param name="EventName">The "event" field, e.g. "FSDJump".</param>
/// <param name="Json">The full raw entry dictionary.</param>
/// <param name="Source">Path of the journal file the line came from.</param>
/// <param name="LineNumber">Line number in the source file.</param>
/// <param name="TimestampSeconds">ED's journal timestamp field (seconds since epoch), or null if absent.</param>
public sealed record JournalEvent(string EventName, Dictionary<string, JsonElement> Json,
    string? Source, long LineNumber, double? TimestampSeconds = null)
{
    public static JournalEvent FromLine(string line, string? source, long lineNum)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        var dict = root.EnumerateObject()
                       .ToDictionary(kv => kv.Name, kv => kv.Value.Clone());
        string ev = dict.TryGetValue("event", out var e) && e.ValueKind == JsonValueKind.String
            ? e.GetString() ?? "" : "";
        // Parse ED journal timestamp (seconds-epoch) — may be ISO string (rare) or number.
        double? timestamp = null;
        if (dict.TryGetValue("timestamp", out var tsElem))
        {
            if (tsElem.ValueKind == JsonValueKind.Number)
            {
                // Numeric timestamp (seconds since epoch).
                timestamp = tsElem.TryGetDouble(out var d) ? d : null;
            }
            else if (tsElem.ValueKind == JsonValueKind.String)
            {
                // ISO 8601 timestamp string (e.g., "2026-09-23T22:07:31Z").
                // The wall-clock fields carry the UTC time; we must land on the SAME
                // absolute time base as EffectEngine.Now (DateTime.UtcNow.Ticks / 1e7).
                //
                // Do NOT parse the 'Z' with DateTimeStyles.AssumeUniversal here: this
                // runtime treats the trailing 'Z' as a zone designator and converts the
                // wall-clock into LOCAL time (e.g. -4h for America/New_York EDT). The
                // resulting .Ticks is ~4h behind UTC, which inflated NFR-1 journal latency
                // by the machine's TZ offset (the round-5 gate defect). Instead strip the
                // 'Z' and parse the remaining wall-clock fields with AssumeLocal, which
                // stores the fields verbatim: because the journal wall-clock IS UTC, its
                // .Ticks equals the UTC absolute base. Round-trip of a fresh UtcNow
                // string (whole-second format) lands within <1s of engine Now.
                var iso = tsElem.GetString();
                if (iso is not null)
                {
                    var cleaned = iso.EndsWith("Z")
                        ? iso.Substring(0, iso.Length - 1)   // drop the UTC designator
                        : iso;
                    if (DateTime.TryParseExact(cleaned,
                        @"yyyy-MM-ddTHH:mm:ss",
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeLocal,
                        out var dt))
                    {
                        timestamp = dt.Ticks / 10_000_000.0;  // UTC seconds on engine clock base.
                    }
                }
            }
        }
        return new JournalEvent(ev, dict, source, lineNum, timestamp);
    }

    /// <summary>W13-DEV (t_6bd03ec5): the live ED game build this event was written
    /// by. Fileheader carries the lower-case key <c>gameversion</c>; LoadGame carries
    /// <c>GameVersion</c>. Null when the event carries neither.</summary>
    public string? GameVersion()
    {
        if (Json.TryGetValue("gameversion", out var gv) && gv.ValueKind == JsonValueKind.String)
        {
            var s = gv.GetString();
            if (!string.IsNullOrWhiteSpace(s)) return s;
        }
        if (Json.TryGetValue("GameVersion", out var gv2) && gv2.ValueKind == JsonValueKind.String)
        {
            var s = gv2.GetString();
            if (!string.IsNullOrWhiteSpace(s)) return s;
        }
        return null;
    }

    /// <summary>ED journal timestamp (seconds since epoch) or fallback to file mtime.</summary>
    public double SourceTimestampSeconds()
    {
        return TimestampSeconds ?? EstimateSourceTimestamp();
    }

    /// <summary>
    /// t_90bac8f4: the engine's StartJump special-case needs the jump type
    /// (Hyperspace vs Supercruise) to decide whether the space-turbulence tunnel
    /// sway engages. Surfaced as the engine's <c>extra</c> dict — a plain string
    /// value so the engine does not depend on JsonElement — or null when the
    /// journal line carries no JumpType.
    /// </summary>
    public IReadOnlyDictionary<string, object>? JumpTypeExtra()
    {
        if (Json.TryGetValue("JumpType", out var jt) && jt.ValueKind == JsonValueKind.String)
            return new Dictionary<string, object> { ["JumpType"] = jt.GetString() ?? "" };
        return null;
    }

    private double EstimateSourceTimestamp()
    {
        // Fallback: use file mtime (not read time) for timestamp estimation
        if (string.IsNullOrEmpty(Source))
            return DateTime.UtcNow.AddHours(-1).Ticks / 10_000_000.0;

        try
        {
            var fi = new FileInfo(Source);
            return fi.LastWriteTimeUtc.Ticks / 10_000_000.0;
        }
        catch
        {
            return DateTime.UtcNow.AddHours(-1).Ticks / 10_000_000.0;
        }
    }
}

/// <summary>Caught and logged instead of aborting the tail (FR-14).</summary>
public sealed class JournalParseException : Exception
{
    public JournalParseException(string message) : base(message) { }
}

/// <summary>A Status.json flag transition event.</summary>
/// <param name="Flag">Canonical flag name (e.g. "Overheating").</param>
/// <param name="On">The new state (true = ON).</param>
/// <param name="ReadAtSec">Observed-at time in engine clock base (s): the
/// Status.json file WRITE (mtime) time for live mode, or scripted time in replay.</param>
public sealed record FlagTransition(string Flag, bool On, double ReadAtSec)
{
    public string Name => $"{Flag}:{(On ? "ON" : "OFF")}";
}

/// <summary>A parsed Status.json snapshot (flags + numeric fields).</summary>
public sealed record StatusSnapshot(Dictionary<string, bool> Flags,
    Dictionary<string, JsonElement> Raw, long FileMtimeNs, long FileSize,
    double ReadAtSec, bool HasValidFlags);

/// <summary>
/// A journal read watermark: which file the tailer has consumed up to a given
/// byte offset. Held across a Stop→Start cycle so a restarted bridge resumes
/// where it left off instead of re-draining the whole journal (which would
/// re-fire every already-processed cause as a duplicate signal).
/// </summary>
public sealed record TailPosition(string? Source, long Offset);

/// <summary>
/// Tails the newest Journal*.log, following rotation to new sessions. Streams
/// raw lines; parse per line. Adapts the reference edjournal tailer.
/// </summary>
public sealed class JournalTailer : IDisposable
{
    private readonly string _dir;
    private readonly string _glob;
    private TailPosition? _resumeFrom;
    private FileStream? _fh;
    private string? _fhPath;
    private long _offset;
    // Unemitted tail of the file: raw BYTES after the last '\n' (t_8e580db0).
    // The journal is written in fixed-size flushes, so a JSON line can arrive in
    // two writes; bytes here are kept until their terminating newline lands.
    // Bytes (not chars) because a flush boundary may split a UTF-8 codepoint.
    // Invariant: these bytes are the file range [_offset - _pending.Length, _offset).
    private byte[] _pending = Array.Empty<byte>();
    private double _lastMtime = -1;

    public JournalTailer(string logDir, string glob = "Journal*.log",
        TailPosition? resumeFrom = null)
    {
        _dir = logDir;
        _glob = glob;
        // Resume watermark from a previous run: lets a Stop→Start cycle continue
        // from the recorded byte offset instead of re-reading history from 0.
        _resumeFrom = resumeFrom;
    }

    public string? CurrentSource => _fhPath;

    /// <summary>Current read watermark; hand this to the next tailer to resume.
    /// Points at the first byte NOT yet delivered as a complete line, so a resume
    /// re-reads (and can complete) a buffered partial line instead of skipping it.</summary>
    public TailPosition Position() => new TailPosition(_fhPath, _offset - _pending.Length);

    /// <summary>
    /// t_de46df71: the journal event names resident in the file <paramref name="upTo"/>
    /// names, from the top of that file up to (and including) the byte offset it records.
    /// A restarting tailer resumes AFTER this watermark and never re-drains these lines,
    /// so they are the history lost to a fresh tracker on Start — replaying them through
    /// the state trackers' own HandleEvent is what lets a Stop->Start recover the SRV /
    /// on-planet mode instead of resetting to Ship. Returns an empty sequence when the
    /// named file is gone (the session rotated/ended — the new session starts fresh) or
    /// the offset is not meaningful. Malformed lines are skipped (FR-14).
    /// </summary>
    public static IEnumerable<string> EventNamesBefore(TailPosition upTo)
    {
        var names = new List<string>();
        if (upTo is null || string.IsNullOrEmpty(upTo.Source)) return names;
        FileInfo fi;
        try { fi = new FileInfo(upTo.Source); }
        catch (Exception) { return names; }
        if (!fi.Exists || fi.Length == 0 || upTo.Offset <= 0) return names;
        long limit = Math.Min(fi.Length, upTo.Offset);

        string text;
        try
        {
            var raw = new byte[limit];
            int got;
            using (var fs = new FileStream(upTo.Source, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(0, SeekOrigin.Begin);
                got = fs.Read(raw, 0, (int)limit);
            }
            if (got <= 0) return names;
            if (got < raw.Length) Array.Resize(ref raw, got);
            text = System.Text.Encoding.UTF8.GetString(raw);
        }
        catch (Exception)
        {
            return names;
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0) continue;
            try
            {
                var ev = JournalEvent.FromLine(line, upTo.Source, 0);
                if (!string.IsNullOrEmpty(ev.EventName)) names.Add(ev.EventName);
            }
            catch (Exception) { /* malformed line is not evidence */ }
        }
        return names;
    }

    /// <summary>Advance one poll step; return complete raw lines found.</summary>
    public List<string> Step()
    {
        var lines = new List<string>();
        var active = ActiveFile();
        if (active is null)
        {
            if (_fh is not null) Close();
            return lines;
        }

        if (_fh is null)
        {
            Open(active, StartOffset(active));
            Drain(lines);
            return lines;
        }

        if (_fhPath != active)
        {
            Open(active, startFrom: 0);
            Drain(lines);
            return lines;
        }

        var fi = new FileInfo(active);
        long size = fi.Exists ? fi.Length : 0;
        double mtime = fi.Exists ? fi.LastWriteTimeUtc.Ticks / 10_000_000.0 : _lastMtime;

        if (size < _offset || (size == _offset && _rewritten(mtime)))
        {
            // In-place truncation / same-size rewrite (t_8e580db0): reopening at 0
            // replayed every already-delivered line as fresh causes (duplicate
            // signals/FFB). Never re-emit bytes below the read watermark: resume at
            // the new end of file (or the old watermark if it is smaller — the
            // truncation is not destructive) and drop the buffered partial line,
            // which belonged to the superseded content.
            Open(active, Math.Min(size, _offset));
            Drain(lines);
            return lines;
        }

        _lastMtime = mtime;
        if (size > _offset)
        {
            Drain(lines);
        }
        return lines;
    }

    private bool _rewritten(double mtime) => _lastMtime >= 0 && mtime != _lastMtime;

    /// <summary>
    /// Byte offset to open a fresh tailer at. If a resume watermark names this exact
    /// file and the file still contains it (not truncated), resume there so nothing
    /// already consumed is re-drained; otherwise start at the top. The watermark is
    /// consumed on the first open — a later rotation to a new session starts at 0.
    /// </summary>
    private long StartOffset(string path)
    {
        if (_resumeFrom is not null && _resumeFrom.Source == path)
        {
            var resume = _resumeFrom;
            _resumeFrom = null;   // resume applies only to this initial open
            var fi = new FileInfo(path);
            if (fi.Exists && fi.Length >= resume.Offset)
                return resume.Offset;
        }
        return 0;
    }

    private string? ActiveFile()
    {
        var matches = Directory.Exists(_dir)
            ? Directory.EnumerateFiles(_dir, _glob)
                       .Where(p => File.Exists(p))
                       .ToList()
            : new List<string>();
        if (matches.Count == 0) return null;
        return matches
            .OrderByDescending(p => new FileInfo(p).LastWriteTimeUtc)
            .ThenByDescending(p => p, StringComparer.Ordinal)
            .First();
    }

    private void Open(string path, long startFrom)
    {
        Close();
        _fh = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (startFrom > 0) _fh.Seek(startFrom, SeekOrigin.Begin);
        _fhPath = path;
        _offset = startFrom;
        _pending = Array.Empty<byte>();
        _lastMtime = new FileInfo(path).LastWriteTimeUtc.Ticks / 10_000_000.0;
    }

    /// <summary>
    /// Read appended bytes and emit ONLY complete lines (t_8e580db0). The
    /// unterminated tail is kept in <see cref="_pending"/>; the read watermark
    /// (<see cref="_offset"/>) still advances to the physical read position, so
    /// the buffered bytes are re-read from <c>_offset - _pending.Length</c> when
    /// the line completes (no loss, no double count, no partial fragment).
    /// </summary>
    private void Drain(List<string> lines)
    {
        if (_fh is null) return;

        // Invariant: _pending holds the raw bytes of [_offset - _pending.Length, _offset).
        // Re-read FROM that start, so the read already includes the buffered tail —
        // pending must not be concatenated a second time, and re-decoding the raw
        // bytes (rather than a pre-decoded string) recovers a codepoint that a
        // previous flush split.
        long readStart = _offset - _pending.Length;
        if (readStart < 0) readStart = 0;   // defensive: never seek before the file
        if (_fh.Seek(readStart, SeekOrigin.Begin) != readStart) return;

        byte[] all;
        using (var ms = new MemoryStream())
        {
            _fh.CopyTo(ms);
            all = ms.ToArray();
        }
        _offset = _fh.Position;   // read watermark: past every byte read, tail included
        if (all.Length == 0)
        {
            _pending = Array.Empty<byte>();   // the buffered bytes are gone from the file
            return;
        }

        int lastNl = Array.LastIndexOf(all, (byte)'\n');
        if (lastNl < 0)
        {
            _pending = all;   // still mid-line: hold every byte until '\n' arrives
            return;
        }

        var complete = System.Text.Encoding.UTF8.GetString(all, 0, lastNl);
        _pending = all[(lastNl + 1)..];   // copy of the new unterminated tail

        foreach (var rawLine in complete.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;
            lines.Add(line);
        }
    }

    public void Dispose() => Close();

    private void Close()
    {
        _fh?.Dispose();
        _fh = null;
        _fhPath = null;
        _offset = 0;
        _pending = Array.Empty<byte>();
        _lastMtime = -1;
    }
}

/// <summary>
/// Polls Status.json, detects writes via (mtime_ns, size) fingerprint, parses
/// the Flags bitfield + numeric fields, and emits ON/OFF transitions for
/// tracked flags. Tolerates torn writes (never applies an invalid read).
/// </summary>
public sealed class StatusMonitor : IDisposable
{
    private readonly string _path;
    private (long mtimeNs, long size)? _lastFingerprint;
    private bool _needsReread;
    private double _lastFingerprintMtime;   // Status.json last-write time in engine clock base (s)
    private StatusSnapshot? _snapshot;
    private readonly List<Action<FlagTransition>> _transitionCallbacks = new();
    private readonly List<Action<StatusSnapshot>> _writeCallbacks = new();

    // EVENT-DRIVEN (t_277c3858): StatusMonitor is now a pure on-demand state
    // machine — the LiveBridge reactor calls PollOnce() the instant a
    // FileSystemWatcher event says Status.json was written (plus the fixed
    // internal fallback poll). There is deliberately no background poll loop
    // here anymore: scheduling cadence is the bridge's business, not the
    // monitor's, so ingest latency is bounded by the OS watcher, not a timer.
    public StatusMonitor(string path)
    {
        _path = path;
    }

    public StatusSnapshot? Snapshot => _snapshot;

    public void OnTransition(Action<FlagTransition> cb) => _transitionCallbacks.Add(cb);
    public void OnWrite(Action<StatusSnapshot> cb) => _writeCallbacks.Add(cb);

    /// <summary>Perform one poll cycle; returns emitted transitions.</summary>
    public List<FlagTransition> PollOnce()
    {
        var transitions = new List<FlagTransition>();
        var fi = new FileInfo(_path);
        if (!fi.Exists)
        {
            _needsReread = true;
            _lastFingerprint = null;
            return transitions;
        }

        var fp = (fi.LastWriteTimeUtc.Ticks, fi.Length);
        bool changed = fp != _lastFingerprint;
        if (!changed && !_needsReread) return transitions;

        string text;
        try { text = File.ReadAllText(_path); }
        catch (Exception) { _needsReread = true; _lastFingerprint = null; return transitions; }

        if (!TryParse(text, out var flags, out var raw))
        {
            _needsReread = true;
            return transitions;
        }

        _needsReread = false;
        _lastFingerprint = (fi.LastWriteTimeUtc.Ticks, fi.Length);
        // NFR-1 anchor: base Status observations on the file WRITE time (mtime),
        // not the harness READ time, so cause→send latency is honest.
        _lastFingerprintMtime = fi.LastWriteTimeUtc.Ticks / 10_000_000.0;
        var prev = _snapshot?.Flags;
        _snapshot = new StatusSnapshot(flags, raw, fp.Item1, fp.Item2,
            _lastFingerprintMtime, HasValidFlags: true);

        foreach (var cb in _writeCallbacks) cb(_snapshot);

        if (prev is null)
        {
            // Baseline: no transitions on first valid read.
        }
        else
        {
            transitions = Diff(prev, flags, _lastFingerprintMtime);
        }

        foreach (var tr in transitions)
            foreach (var cb in _transitionCallbacks) cb(tr);
        return transitions;
    }

    private static bool TryParse(string text, out Dictionary<string, bool> flags,
        out Dictionary<string, JsonElement> raw)
    {
        flags = new Dictionary<string, bool>();
        raw = new Dictionary<string, JsonElement>();
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            raw = root.EnumerateObject().ToDictionary(kv => kv.Name, kv => kv.Value.Clone());
            if (!raw.TryGetValue("Flags", out var f) || f.ValueKind != JsonValueKind.Number)
                return false;
            long bits;
            try { bits = f.GetInt64(); }
            catch (Exception) { return false; }
            flags = FlagBits.Expand(bits);
            // t_a5017a23: fold the Odyssey `Flags2` field (Glide Mode) alongside the
            // primary `Flags`. Flags2 is OPTIONAL — a Horizons/older Status.json that
            // omits it defaults to all-off (Explicit 0), never an error and never a
            // false "in glide". Names are unique across both fields, so they merge
            // into one dict safely. Expand2 is always merged so the merged dict has a
            // stable GlideMode key (false when Flags2 is absent) for clean Diffing.
            long bits2 = 0;
            if (raw.TryGetValue("Flags2", out var f2) && f2.ValueKind == JsonValueKind.Number)
            {
                try { bits2 = f2.GetInt64(); }
                catch (Exception) { bits2 = 0; }
            }
            foreach (var kv in FlagBits.Expand2(bits2)) flags[kv.Key] = kv.Value;
            // Reject if no tracked flag is representable (defensive).
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static List<FlagTransition> Diff(Dictionary<string, bool> prev,
        Dictionary<string, bool> current, double observedAt)
    {
        var result = new List<FlagTransition>();
        foreach (var name in FlagBits.AllNames)
        {
            bool old = prev.TryGetValue(name, out var p) && p;
            bool now = current.TryGetValue(name, out var c) && c;
            if (old != now)
                result.Add(new FlagTransition(name, now, observedAt));
        }
        return result;
    }

    public void Start()
    {
        // DELIBERATELY REMOVED (t_277c3858): StatusMonitor no longer owns a
        // background poll loop. The LiveBridge event-driven reactor drives
        // PollOnce() on FileSystemWatcher signals plus the fixed fallback
        // interval. Keeping a second timer here would reintroduce poll-bound
        // ingest latency. Callers must invoke PollOnce() themselves.
    }

    /// <summary>No-op: the monitor owns no background task to tear down. The
    /// LiveBridge reactor owns and awaits the ingest scheduler on Stop.</summary>
    public void Dispose()
    {
    }
}