using System.Globalization;

namespace EdMoza.Harness.Weapons;

/// <summary>
/// <c>edmoza-harness tapcapture</c> — W2 / PRD FR-W24: "record raw event streams with operator
/// markers into a replayable fixture".
///
/// Two modes, one format:
///   * LIVE — tail the tap log while the game runs; F9/F10 mark burst windows (RegisterHotKey, with
///     the ED conflict list honoured), F12 finishes, and a 3-2-1 audio cue tells the operator when
///     recording is live.
///   * IMPORT — take an already-recorded tap log plus the operator's marked windows
///     (<c>--mark from-to[:label]</c>, ms since the first event) and write the same container. This
///     is how a shipped fixture is produced offline: the marks are the operator's, the events are
///     the session's, and nothing is synthesized.
/// </summary>
public static class TapCaptureCommand
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            return Execute(args, stdout, stderr);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
                                       or UnauthorizedAccessException or FormatException)
        {
            stderr.WriteLine($"tapcapture: {e.Message}");
            return 2;
        }
    }

    private static int Execute(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            stdout.WriteLine(Usage);
            return 0;
        }

        var inspect = Arg(args, "--inspect");
        if (inspect is not null) return Inspect(inspect, stdout);

        var outPath = Arg(args, "--out");
        if (outPath is null)
        {
            stderr.WriteLine("tapcapture: --out <file.tapcap> is required");
            return 2;
        }

        var windows = new List<TapCaptureWindow>();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] != "--mark") continue;
            if (!TapCaptureImport.TryParseWindow(args[i + 1], out var w))
            {
                stderr.WriteLine($"tapcapture: bad --mark '{args[i + 1]}' (expected from-to[:label] in ms)");
                return 2;
            }
            windows.Add(w);
        }

        var journal = Arg(args, "--journal");
        var fit = journal is null ? null : TapCaptureJournal.LoadLatest(journal);
        var ship = Arg(args, "--ship") ?? fit?.Ship ?? "(unknown)";
        var fitText = fit is null
            ? (Arg(args, "--fit") ?? "(no journal Loadout found)")
            : $"{fit.Ship}|{fit.Summary}";
        var gameBuild = Arg(args, "--game-build") ?? "(unknown)";
        // Where the marks came from. A hotkey recording and an operator-declared import are both the
        // operator's; a mark derived from the event stream (scripts/build-tap-fixtures.py) must say so,
        // because presenting a derived window as an operator-confirmed boundary is exactly the audit
        // finding (t_8dd1cec9) this container exists to prevent.
        var markSource = Arg(args, "--mark-source") ?? "operator";
        if (markSource is not ("operator" or "hotkey" or "derived"))
        {
            stderr.WriteLine($"tapcapture: --mark-source must be operator, hotkey or derived (got '{markSource}')");
            return 2;
        }

        var source = Arg(args, "--source");
        // --source-label separates "file I read" from "provenance I print": an imported container
        // must name a path a reader can resolve from the repo, never the temporary input path and
        // never an absolute path from the importer's machine (audit t_8dd1cec9).
        var sourceLabel = Arg(args, "--source-label") ?? source ?? Arg(args, "--tap-dir");
        var session = new TapCaptureSession(
            SessionId: Arg(args, "--session") ?? Guid.NewGuid().ToString("N"),
            StartedUtc: DateTimeOffset.UtcNow,
            GameBuild: gameBuild,
            Ship: ship,
            Fit: fitText,
            Source: sourceLabel ?? "live",
            Note: Arg(args, "--note") ?? "");

        if (source is not null)
        {
            if (!File.Exists(source))
            {
                stderr.WriteLine($"tapcapture: source '{source}' not found");
                return 2;
            }
            // Import: the session started when its first recorded event did, so marks and the header
            // share one clock. --started restores the real session time from the operator's notes;
            // without it the file's write time is the only anchor the harness has, which is why the
            // header calls it out as the source date rather than pretending to know the minute.
            var first = ParseStarted(Arg(args, "--started")) ?? FirstEventWall(source);
            session = session with { StartedUtc = first ?? session.StartedUtc };
            // ended defaults to start + the last event's offset, so duration is derivable from the
            // header alone and never from when the import happened to run.
            TapCaptureImport.Run(source, outPath, session, windows, endedUtc: null, beep: stdout,
                markSource: markSource);
            return 0;
        }

        // Live: needs the tap installed and the game running.
        var tapDir = Arg(args, "--tap-dir") ?? DefaultTapDir();
        var tapLog = Path.Combine(tapDir, "tap.log");
        if (!File.Exists(tapLog))
        {
            stderr.WriteLine($"tapcapture: no tap log at '{tapLog}' - install the tap and start the game, " +
                             "or pass --source <recorded tap.log> to convert an existing session");
            return 2;
        }
        var seconds = int.TryParse(Arg(args, "--seconds"), out var s) ? s : 60;
        var beep = !args.Contains("--no-beep");
        var recorder = new TapCaptureRecorder(stdout, beep);
        recorder.Run(tapLog, outPath, session, seconds);
        return 0;
    }

    private static int Inspect(string path, TextWriter stdout)
    {
        if (!File.Exists(path))
        {
            stdout.WriteLine($"tapcapture: '{path}' not found");
            return 2;
        }
        var cap = TapCaptureFile.Read(path);
        stdout.WriteLine($"version     {cap.Version}");
        stdout.WriteLine($"session     {cap.SessionId}");
        stdout.WriteLine($"started     {cap.Started}");
        stdout.WriteLine($"game_build  {cap.GameBuild}");
        stdout.WriteLine($"ship        {cap.Ship}");
        stdout.WriteLine($"fit         {cap.Fit}");
        if (!string.IsNullOrWhiteSpace(cap.Note)) stdout.WriteLine($"note        {cap.Note}");
        stdout.WriteLine($"source      {cap.Source}");
        stdout.WriteLine($"hotkeys     {string.Join(' ', cap.Hotkeys)}");
        stdout.WriteLine($"events      {cap.Events}");
        stdout.WriteLine($"marks       {cap.Marks.Count}");
        foreach (var m in cap.Marks)
            stdout.WriteLine($"  {m.Kind,-12} {m.TickMs,8} ms  {m.Label}  ({m.Source})");
        return 0;
    }

    private static DateTimeOffset? ParseStarted(string? text)
        => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
            ? at
            : null;

    /// <summary>Wall clock of the first event. A tap log carries game ticks, not wall time, so the
    /// container needs one anchor for its header: the file's own creation/write time.</summary>
    private static DateTimeOffset? FirstEventWall(string path)
    {
        try { return new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero); }
        catch (IOException) { return null; }
    }

    private static string DefaultTapDir()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EDMozaTap");

    private static string? Arg(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    public const string Usage = """
tapcapture --out <file.tapcap> [options]

  LIVE (game running, tap installed)
    --tap-dir <dir>          tap directory (default: %LOCALAPPDATA%\EDMozaTap)
    --seconds N              recording length (default 60)
    --no-beep                silence the 3-2-1 audio cue
    Hotkeys: F9 start burst, F10 end burst, F12 finish. ED's default bindings (the whole
    alphanumeric block, Esc/Tab/Space/Enter, F1-F4) are refused by the harness.

  IMPORT (convert a recorded tap log, deterministically)
    --source <tap.log>       raw capture to convert
    --source-label <text>    provenance written to the header (default: --source). Use a path a
                             reader can resolve from the repo, never an absolute build path.
    --mark <from-to[:label]> burst window, ms since the first event (repeatable)
    --mark-source <s>        provenance of --mark windows: operator (declared), hotkey (recorded
                             live) or derived (computed from the event stream by a script)
    --note <text>            one-line provenance note written as a #note header line

  HEADER SOURCES
    --journal <dir|file>     read ship + hardpoint fit from the newest journal Loadout
    --fit <text>             fit summary when no journal was retained (free text, quoted)
    --started <ISO-8601>     session start time (default: the source file's write time)
    --ship <name>            override the ship
    --game-build <version>   game build string (e.g. "Elite Dangerous Odyssey 4.33")
    --session <id>           session id (default: new guid)
    --inspect <file.tapcap>  print a capture's header and marks, then exit
""";
}
