using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EdMoza.Harness.Weapons;

/// <summary>
/// The <c>.tapcap</c> capture format (W2, PRD FR-W24 / FR-W25).
///
/// A <c>.tapcap</c> is NOT a raw <c>tap.log</c> copy. It is a session container, because a bag of
/// <c>ev</c> lines cannot answer the questions a cue map row has to answer: which game build was
/// this, which ship, which fit, and which window was the operator actually shooting in? The shipped
/// fixtures used to be byte copies of tap.log — 9,796 lines all starting with <c>ev</c>, no session
/// id, no ship, no markers — so no cue-map row could be justified from them (audit t_8dd1cec9).
///
/// Layout (line oriented, all keys lower snake, values space-free unless quoted):
/// <code>
/// #tapcap v1
/// #session id=&lt;guid&gt; started=&lt;ISO-8601 UTC&gt; game_build=&lt;v&gt; ship=&lt;id&gt; source=&lt;path|live&gt;
/// #fit "&lt;journal Loadout summary, or (none)&gt;"
/// #hotkeys mark=F9 end=F10 finish=F12
/// #mark tick=&lt;ms since session start&gt; wall=&lt;HH:mm:ss.fff&gt; kind=burst-start|burst-end label=&lt;x&gt; source=hotkey|operator
/// ev seq=... tick=... id=... obj=... kind=...
/// #end events=&lt;n&gt; marks=&lt;n&gt; ended=&lt;ISO-8601 UTC&gt;
/// </code>
///
/// Readers that only understand <c>ev</c> lines (Replay.TryParseLine) keep working unchanged: every
/// other line is ignored by the parser, so an old capture and a tapcap replay through the same code.
/// </summary>
public sealed class TapCaptureFile
{
    public required string Version { get; init; }

    public string SessionId { get; init; } = "";

    public string Started { get; init; } = "";

    public string GameBuild { get; init; } = "";

    public string Ship { get; init; } = "";

    public string Fit { get; init; } = "";

    public string Source { get; init; } = "";

    /// <summary>Free-text provenance/derivation note (the <c>#note</c> line). Purely informational:
    /// readers ignore it, but it is what tells a later reader whether marks were hotkey-recorded,
    /// operator-declared, or derived from the event stream.</summary>
    public string Note { get; init; } = "";

    public IReadOnlyList<string> Hotkeys { get; init; } = Array.Empty<string>();

    public IReadOnlyList<TapCaptureMark> Marks { get; init; } = Array.Empty<TapCaptureMark>();

    /// <summary>Number of <c>ev</c> lines in the file.</summary>
    public int Events { get; init; }

    public static TapCaptureFile Read(string path) => Parse(File.ReadAllLines(path));

    /// <summary>Parse a tapcap from lines. Never throws on unexpected lines: unknown lines are kept as
    /// events only when they parse as tap events, so a future header addition cannot break a reader.</summary>
    public static TapCaptureFile Parse(IEnumerable<string> lines)
    {
        var all = lines.ToArray();
        string version = "";
        var session = new Dictionary<string, string>(StringComparer.Ordinal);
        string fit = "";
        string note = "";
        var hotkeys = new List<string>();
        var marks = new List<TapCaptureMark>();
        int events = 0;

        foreach (var raw in all)
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("#tapcap", StringComparison.Ordinal))
            {
                version = line["#tapcap".Length..].Trim();
                continue;
            }
            if (line.StartsWith("#session ", StringComparison.Ordinal))
            {
                foreach (var kv in TapCaptureFormat.KeyValues(line["#session ".Length..])) session[kv.Key] = kv.Value;
                continue;
            }
            if (line.StartsWith("#fit ", StringComparison.Ordinal))
            {
                fit = TapCaptureFormat.Unquote(line["#fit ".Length..].Trim());
                continue;
            }
            if (line.StartsWith("#note ", StringComparison.Ordinal))
            {
                note = TapCaptureFormat.Unquote(line["#note ".Length..].Trim());
                continue;
            }
            if (line.StartsWith("#hotkeys ", StringComparison.Ordinal))
            {
                hotkeys.AddRange(line["#hotkeys ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                continue;
            }
            if (line.StartsWith("#mark ", StringComparison.Ordinal) &&
                TapCaptureFormat.TryParseMark(line, out var mark))
            {
                marks.Add(mark);
                continue;
            }
            if (line.StartsWith("ev ", StringComparison.Ordinal)) events++;
        }

        return new TapCaptureFile
        {
            Version = version,
            SessionId = session.GetValueOrDefault("id", ""),
            Started = session.GetValueOrDefault("started", ""),
            GameBuild = session.GetValueOrDefault("game_build", ""),
            Ship = session.GetValueOrDefault("ship", ""),
            Source = TapCaptureFormat.Unquote(session.GetValueOrDefault("source", "")),
            Note = note,
            Fit = fit,
            Hotkeys = hotkeys,
            Marks = marks,
            Events = events,
        };
    }
}

/// <summary>One operator-marked window inside a capture: a burst the operator declared they were firing.</summary>
public readonly record struct TapCaptureMark(
    long TickMs,
    string Wall,
    string Kind,      // burst-start | burst-end
    string Label,
    string Source);   // hotkey (recorded live) | operator (declared at import)

/// <summary>Mark window in milliseconds SINCE the session start (the first captured tick).</summary>
public readonly record struct TapCaptureWindow(long FromMs, long ToMs, string Label);

internal static class TapCaptureFormat
{
    public const string Magic = "#tapcap v1";

    private static readonly Regex MarkLine = new(
        @"^#mark\s+tick=(?<tick>\d+)\s+wall=(?<wall>\S*)\s+kind=(?<kind>\S+)\s+label=(?<label>\S+)\s+source=(?<source>\S+)$",
        RegexOptions.Compiled);

    public static string San(string value)
    {
        var flat = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return flat.Length == 0 ? "" : Quote(flat);
    }

    public static string Quote(string value) => "\"" + value.Replace("\"", "'") + "\"";

    public static string Unquote(string value)
        => value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;

    public static string Wall(DateTimeOffset at) => at.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

    /// <summary>Split <c>key=value</c> pairs, honouring double quotes so a value may contain spaces
    /// ("Elite Dangerous Odyssey 4.33"). A naive split on spaces silently truncates the game build
    /// to "Elite", which then looks like a real capture with a broken header.</summary>
    public static IEnumerable<KeyValuePair<string, string>> KeyValues(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && text[i] == ' ') i++;
            if (i >= text.Length) break;
            int eq = text.IndexOf('=', i);
            if (eq < 0) break;
            var key = text[i..eq];
            i = eq + 1;
            string value;
            if (i < text.Length && text[i] == '"')
            {
                int close = text.IndexOf('"', i + 1);
                if (close < 0) close = text.Length;
                value = text[(i + 1)..close];
                i = Math.Min(close + 1, text.Length);
            }
            else
            {
                int end = text.IndexOf(' ', i);
                if (end < 0) end = text.Length;
                value = text[i..end];
                i = end;
            }
            yield return new KeyValuePair<string, string>(key, value);
        }
    }

    public static bool TryParseMark(string line, out TapCaptureMark mark)
    {
        var m = MarkLine.Match(line);
        if (!m.Success)
        {
            mark = default;
            return false;
        }
        mark = new TapCaptureMark(
            long.Parse(m.Groups["tick"].Value, CultureInfo.InvariantCulture),
            m.Groups["wall"].Value,
            m.Groups["kind"].Value,
            m.Groups["label"].Value,
            m.Groups["source"].Value);
        return true;
    }
}

/// <summary>What a capture session records about itself, straight from the journal + the caller.</summary>
public sealed record TapCaptureSession(
    string SessionId,
    DateTimeOffset StartedUtc,
    string GameBuild,
    string Ship,
    string Fit,
    string Source,
    string Note = "");

/// <summary>
/// Writes a <c>.tapcap</c>. Used by the live recorder (hotkey marks) and by the importer (operator
/// marks declared up front), so a recorded session and a re-imported one share one writer and can
/// never drift into two formats.
/// </summary>
public sealed class TapCaptureWriter : IDisposable
{
    private readonly TextWriter _out;
    private readonly TapCaptureSession _session;
    private readonly StringBuilder _marksWritten = new();
    private int _events;
    private int _marks;
    private bool _closed;

    public TapCaptureWriter(TextWriter output, TapCaptureSession session, IReadOnlyList<string>? hotkeys = null)
    {
        _out = output;
        _session = session;
        _out.NewLine = "\n";
        _out.WriteLine(TapCaptureFormat.Magic);
        _out.WriteLine(
            $"#session id={_session.SessionId}" +
            $" started={_session.StartedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}" +
            $" game_build={TapCaptureFormat.San(_session.GameBuild)}" +
            $" ship={TapCaptureFormat.San(_session.Ship)}" +
            $" source={TapCaptureFormat.San(_session.Source)}");
        _out.WriteLine($"#fit {TapCaptureFormat.San(_session.Fit)}");
        if (!string.IsNullOrWhiteSpace(_session.Note))
            _out.WriteLine($"#note {TapCaptureFormat.San(_session.Note)}");
        if (hotkeys is { Count: > 0 })
            _out.WriteLine("#hotkeys " + string.Join(' ', hotkeys));
    }

    public int Events => _events;

    public int Marks => _marks;

    /// <summary>Copy one raw tap line. Anything that is not an <c>ev</c> line is dropped: a capture
    /// container must not inherit whatever noise the live log carried.</summary>
    public void WriteEvent(string rawLine)
    {
        if (!rawLine.StartsWith("ev ", StringComparison.Ordinal)) return;
        _out.WriteLine(rawLine.TrimEnd('\r'));
        _events++;
    }

    public void WriteMark(long tickMs, string kind, string label, DateTimeOffset at, string source)
    {
        _out.WriteLine(
            $"#mark tick={tickMs} wall={TapCaptureFormat.Wall(at)} kind={kind}" +
            $" label={SanLabel(label)} source={source}");
        _marks++;
        _marksWritten.Append(kind).Append(' ');
    }

    public void Finish(DateTimeOffset endedUtc)
    {
        if (_closed) return;
        _closed = true;
        _out.WriteLine(
            $"#end events={_events} marks={_marks}" +
            $" ended={endedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}");
        _out.Flush();
    }

    public void Dispose() => Finish(DateTimeOffset.UtcNow);

    private static string SanLabel(string label)
    {
        var flat = label.Replace(' ', '-').Replace('\r', '-').Replace('\n', '-').Trim();
        return flat.Length == 0 ? "unlabeled" : flat;
    }
}

/// <summary>
/// The importer: turn a recorded raw tap log plus the operator's marked windows into a
/// <c>.tapcap</c>. Marks are interleaved into the event stream at their own tick, so a reader can
/// slice a burst without guessing from timestamps.
/// </summary>
public static class TapCaptureImport
{
    /// <summary>Import <paramref name="sourcePath"/> to <paramref name="outPath"/>.
    /// <paramref name="windows"/> are milliseconds since the first captured tick. Returns the number
    /// of marks written.</summary>
    public static int Run(
        string sourcePath,
        string outPath,
        TapCaptureSession session,
        IReadOnlyList<TapCaptureWindow> windows,
        DateTimeOffset? endedUtc = null,
        TextWriter? beep = null,
        string markSource = "operator")
    {
        var events = new List<(string Line, long Tick)>();
        long firstTick = 0;
        foreach (var raw in File.ReadLines(sourcePath))
        {
            var line = raw.TrimEnd('\r');
            if (!line.StartsWith("ev ", StringComparison.Ordinal)) continue;
            if (!TryTick(line, out var tick)) continue;
            if (events.Count == 0) firstTick = tick;
            events.Add((line, tick - firstTick));   // tick is normalised to ms since session start
        }
        if (events.Count == 0)
            throw new InvalidDataException($"{sourcePath}: no tap events found (nothing to import)");

        var ordered = windows
            .SelectMany(w => new[]
            {
                (Tick: Math.Max(0, w.FromMs), Kind: "burst-start", w.Label),
                (Tick: Math.Max(0, w.ToMs), Kind: "burst-end", w.Label),
            })
            .OrderBy(m => m.Tick)
            .ToList();

        var dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var stream = new StreamWriter(outPath, append: false, new UTF8Encoding(false));
        using var writer = new TapCaptureWriter(stream, session,
            hotkeys: new[] { "mark=F9", "end=F10", "finish=F12" });

        int next = 0;
        foreach (var (line, tick) in events)
        {
            while (next < ordered.Count && ordered[next].Tick <= tick)
            {
                var m = ordered[next++];
                writer.WriteMark(m.Tick, m.Kind, m.Label,
                    session.StartedUtc.AddMilliseconds(m.Tick), markSource);
            }
            writer.WriteEvent(line);
        }
        while (next < ordered.Count)
        {
            var m = ordered[next++];
            writer.WriteMark(m.Tick, m.Kind, m.Label, session.StartedUtc.AddMilliseconds(m.Tick), markSource);
        }

        writer.Finish(endedUtc ?? session.StartedUtc.AddMilliseconds(events[^1].Tick));
        beep?.WriteLine($"tapcapture: {events.Count} events, {writer.Marks} marks -> {outPath}");
        return writer.Marks;
    }

    /// <summary>Parse <c>--mark from-to[:label]</c>, values in ms since session start.</summary>
    public static bool TryParseWindow(string spec, out TapCaptureWindow window)
    {
        window = default;
        var label = "burst";
        int colon = spec.IndexOf(':');
        var range = spec;
        if (colon > 0)
        {
            label = spec[(colon + 1)..];
            range = spec[..colon];
        }
        int dash = range.IndexOf('-');
        if (dash <= 0) return false;
        if (!long.TryParse(range[..dash], NumberStyles.Integer, CultureInfo.InvariantCulture, out var from)) return false;
        if (!long.TryParse(range[(dash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var to)) return false;
        if (to <= from) return false;
        window = new TapCaptureWindow(from, to, string.IsNullOrWhiteSpace(label) ? "burst" : label);
        return true;
    }

    private static bool TryTick(string evLine, out long tick)
    {
        tick = 0;
        int at = evLine.IndexOf("tick=", StringComparison.Ordinal);
        if (at < 0) return false;
        int start = at + "tick=".Length;
        int end = start;
        while (end < evLine.Length && char.IsDigit(evLine[end])) end++;
        return end > start && long.TryParse(evLine[start..end], NumberStyles.Integer,
            CultureInfo.InvariantCulture, out tick);
    }
}

/// <summary>
/// Journal side of the header: ship + fit come from the game's own Loadout event, never from a flag
/// the operator could get wrong. Reads the NEWEST <c>Journal*.log</c> and takes its last Loadout.
/// </summary>
public static class TapCaptureJournal
{
    public sealed record Fit(string Ship, string Summary);

    public static Fit? LoadLatest(string journalDirOrFile)
    {
        string? file = journalDirOrFile;
        if (Directory.Exists(journalDirOrFile))
        {
            file = Directory.EnumerateFiles(journalDirOrFile, "Journal*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        if (file is null || !File.Exists(file)) return null;

        Fit? latest = null;
        try
        {
            foreach (var line in File.ReadLines(file))
            {
                if (!line.Contains("\"Loadout\"", StringComparison.Ordinal)) continue;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var ship = root.TryGetProperty("Ship", out var s) ? s.GetString() ?? "" : "";
                var modules = new List<string>();
                if (root.TryGetProperty("Modules", out var mods) && mods.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in mods.EnumerateArray())
                    {
                        var slot = m.TryGetProperty("Slot", out var sl) ? sl.GetString() ?? "" : "";
                        var item = m.TryGetProperty("Item", out var it) ? it.GetString() ?? "" : "";
                        if (slot.Contains("Hardpoint", StringComparison.OrdinalIgnoreCase))
                            modules.Add($"{slot}={item}");
                    }
                }
                latest = new Fit(ship, modules.Count == 0 ? "(no hardpoints)" : string.Join(';', modules));
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;   // a half-written journal must never abort a capture
        }
        return latest;
    }
}
