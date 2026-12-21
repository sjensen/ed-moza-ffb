using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EdMoza.Harness.Weapons;

/// <summary>
/// Operator marking for a live capture (W2, PRD FR-W24): the operator presses a key the moment a
/// burst starts and again when it ends, and the capture records which window they were shooting in.
/// Hotkeys are the ONLY reliable burst boundary — the tap stream has no idea when a trigger was
/// pulled, and inferring bursts from gaps is exactly the guessing the map's evidence rule forbids.
///
/// ED CONFLICTS (documented, not discovered by breaking the operator's game): Elite Dangerous's
/// default keyboard map binds the whole alphanumeric block (W/A/S/D throttle and yaw, Q/E lateral,
/// R/F target cycling, G gear, H lights, J FSD, L/M/U maps, X full stop, 0-9 throttle presets) plus
/// Escape, Tab, Space and Enter. Binding any of those would steal a flight control mid-capture, so
/// this harness refuses them and marks on F9/F10, finishing on F12. F1-F4 are skipped too: capture
/// overlays commonly squat on them, and a hotkey that another process already owns fails silently.
/// </summary>
public static class TapCaptureHotkeys
{
    public const int DefaultMarkKey = 0x78;    // VK_F9  - start a burst window
    public const int DefaultEndKey = 0x79;     // VK_F10 - end the burst window
    public const int DefaultFinishKey = 0x7B;  // VK_F12 - finish the capture

    /// <summary>The conflict list, one string per key family, shown by <c>tapcapture --hotkeys</c>.</summary>
    public static readonly IReadOnlyList<string> EdConflicts = new[]
    {
        "A-Z   ED flight/targeting/panel bindings (WASD, QE, RF, G, H, J, L, M, U, X, ...)",
        "0-9   ED throttle presets and panel digits",
        "Esc   ED game menu",
        "Tab   ED next-fire-group / UI focus",
        "Space ED boost",
        "Enter ED comms / menu confirm",
        "F1-F4 often claimed by capture overlays (a hotkey another process owns fails silently)",
    };

    /// <summary>True when the harness is willing to bind this virtual-key code.</summary>
    public static bool IsBindable(int virtualKey)
    {
        if (virtualKey is >= 0x30 and <= 0x39) return false;   // digits
        if (virtualKey is >= 0x41 and <= 0x5A) return false;   // letters
        if (virtualKey is >= 0x70 and <= 0x73) return false;   // F1-F4 (overlays)
        return virtualKey switch
        {
            0x08 or 0x09 or 0x0D or 0x1B or 0x20 => false,     // backspace, tab, enter, escape, space
            >= 0x74 and <= 0x87 => true,                        // F5-F24
            _ => false,                                          // anything else is not a mark key
        };
    }

    public static string Name(int virtualKey) => virtualKey switch
    {
        DefaultMarkKey => "F9",
        DefaultEndKey => "F10",
        DefaultFinishKey => "F12",
        _ => $"VK:{virtualKey:X2}",
    };

    public static bool TryRegister(int id, int virtualKey)
    {
        if (!OperatingSystem.IsWindows() || !IsBindable(virtualKey)) return false;
        return Native.RegisterHotKey(IntPtr.Zero, id, ModNoRepeat, (uint)virtualKey);
    }

    public static void Unregister(int id)
    {
        if (OperatingSystem.IsWindows()) Native.UnregisterHotKey(IntPtr.Zero, id);
    }

    /// <summary>Block until a registered hotkey fires or the timeout elapses. Returns the hotkey id,
    /// or 0 on timeout. On non-Windows there is no message queue, so it simply sleeps out the timeout
    /// (a live capture on Linux is not a supported configuration - the tap is a Windows DLL).</summary>
    public static int WaitForHotkey(int timeoutMs)
    {
        if (!OperatingSystem.IsWindows())
        {
            Thread.Sleep(timeoutMs);
            return 0;
        }
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, Native.PmRemove) && msg.message == Native.WmHotkey)
                return (int)msg.wParam;
            Thread.Sleep(5);
        }
        return 0;
    }

    /// <summary>The 3-2-1 audio cue. A capture that starts without warning misses the first burst, so
    /// the operator hears the countdown and knows the moment recording is live.</summary>
    public static void Countdown(TextWriter console, bool beep, int seconds = 3)
    {
        for (int i = seconds; i > 0; i--)
        {
            console.WriteLine($"tapcapture: recording starts in {i}...");
            Beep(beep, 700 + i * 60, 120);
        }
        console.WriteLine("tapcapture: GO - press the mark key when a burst starts, again when it ends");
        Beep(beep, 1200, 220);
    }

    public static void Beep(bool enabled, int hz, int ms)
    {
        if (!enabled || !OperatingSystem.IsWindows()) return;
        try { Console.Beep(hz, ms); }
        catch (Exception) { /* audio is a convenience, never a blocker */ }
    }

    private const uint ModNoRepeat = 0x4000;

    private static class Native
    {
        public const uint WmHotkey = 0x0312;
        public const uint PmRemove = 0x0001;

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin,
            uint wMsgFilterMax, uint wRemoveMsg);
    }
}

/// <summary>
/// Live capture: tail the tap log the game is writing and stamp operator marks from the hotkeys.
/// Everything it writes goes through <see cref="TapCaptureWriter"/>, so a live capture and an
/// imported one are the same format.
/// </summary>
public sealed class TapCaptureRecorder
{
    private readonly TextWriter _console;
    private readonly bool _beep;
    private readonly Func<int> _waitForHotkey;
    private readonly Func<long> _nowTicks;
    private readonly Action<bool, int, int> _beepFn;

    public TapCaptureRecorder(
        TextWriter console,
        bool beep = true,
        Func<int>? waitForHotkey = null,
        Func<long>? nowTicks = null,
        Action<bool, int, int>? beepFn = null)
    {
        _console = console;
        _beep = beep;
        _waitForHotkey = waitForHotkey ?? (() => TapCaptureHotkeys.WaitForHotkey(100));
        _nowTicks = nowTicks ?? (() => Environment.TickCount64);
        _beepFn = beepFn ?? new Action<bool, int, int>((on, hz, ms) => TapCaptureHotkeys.Beep(on, hz, ms));
    }

    public sealed record Result(int Events, int Marks, long LastTickMs);

    /// <summary>
    /// Record for <paramref name="seconds"/> from <paramref name="tapLogPath"/>. The mark key opens a
    /// burst window, the end key closes it, the finish key stops early. Returns what was written.
    /// </summary>
    public Result Run(string tapLogPath, string outPath, TapCaptureSession session,
        int seconds, int markKey = TapCaptureHotkeys.DefaultMarkKey,
        int endKey = TapCaptureHotkeys.DefaultEndKey,
        int finishKey = TapCaptureHotkeys.DefaultFinishKey)
    {
        TapCaptureHotkeys.Countdown(_console, _beep);

        int idMark = 1, idEnd = 2, idFinish = 3;
        bool markOk = TapCaptureHotkeys.TryRegister(idMark, markKey);
        bool endOk = TapCaptureHotkeys.TryRegister(idEnd, endKey);
        bool finishOk = TapCaptureHotkeys.TryRegister(idFinish, finishKey);
        if (OperatingSystem.IsWindows() && !(markOk && endOk))
            _console.WriteLine("tapcapture: WARNING hotkeys unavailable (another process owns them) - " +
                               "the capture will record events but no operator marks");

        var dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var startedAt = DateTimeOffset.UtcNow;
        long t0 = _nowTicks();
        long offset = File.Exists(tapLogPath) ? new FileInfo(tapLogPath).Length : 0;
        int marks = 0, events = 0;
        bool open = false;
        string label = "burst";
        long lastTick = 0;

        try
        {
            using var stream = new StreamWriter(outPath, append: false, System.Text.Encoding.UTF8);
            using var writer = new TapCaptureWriter(stream, session, hotkeys: new[]
            {
                $"mark={TapCaptureHotkeys.Name(markKey)}",
                $"end={TapCaptureHotkeys.Name(endKey)}",
                $"finish={TapCaptureHotkeys.Name(finishKey)}",
            });

            var deadline = startedAt.AddSeconds(seconds);
            while (DateTimeOffset.UtcNow < deadline)
            {
                int hotkey = _waitForHotkey();
                long nowTick = _nowTicks() - t0;

                if (File.Exists(tapLogPath)) PumpNewLines(tapLogPath, ref offset, writer, ref events, ref lastTick);

                if (hotkey == idFinish) break;
                if (hotkey == idMark && !open)
                {
                    open = true;
                    label = $"burst{marks / 2 + 1}";
                    writer.WriteMark(nowTick, "burst-start", label, startedAt.AddMilliseconds(nowTick), "hotkey");
                    marks++;
                    _beepFn(_beep, 900, 60);
                    _console.WriteLine($"tapcapture: mark burst-start at {nowTick} ms");
                }
                else if (hotkey == idEnd && open)
                {
                    open = false;
                    writer.WriteMark(nowTick, "burst-end", label, startedAt.AddMilliseconds(nowTick), "hotkey");
                    marks++;
                    _beepFn(_beep, 500, 60);
                    _console.WriteLine($"tapcapture: mark burst-end at {nowTick} ms");
                }
            }

            // Close an open window so the fixture never ends mid-burst.
            if (open)
            {
                long nowTick = _nowTicks() - t0;
                writer.WriteMark(nowTick, "burst-end", label, startedAt.AddMilliseconds(nowTick), "hotkey");
                marks++;
            }

            PumpNewLines(tapLogPath, ref offset, writer, ref events, ref lastTick);
            writer.Finish(DateTimeOffset.UtcNow);
            _console.WriteLine($"tapcapture: {events} events, {marks} marks -> {outPath}");
            return new Result(events, marks, lastTick);
        }
        finally
        {
            if (markOk) TapCaptureHotkeys.Unregister(idMark);
            if (endOk) TapCaptureHotkeys.Unregister(idEnd);
            if (finishOk) TapCaptureHotkeys.Unregister(idFinish);
        }
    }

    /// <summary>Append the bytes written since the last offset, splitting on complete lines only so a
    /// half-written event is picked up on the next pass.</summary>
    private static void PumpNewLines(string path, ref long offset, TapCaptureWriter writer,
        ref int events, ref long lastTick)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length < offset) offset = 0;   // the tap restarted and truncated the file
        if (fs.Length == offset) return;

        fs.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(fs, System.Text.Encoding.UTF8);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            writer.WriteEvent(line);
            events++;
            int at = line.IndexOf("tick=", StringComparison.Ordinal);
            if (at >= 0 && long.TryParse(line[(at + 5)..].Split(' ')[0], out var tick)) lastTick = tick;
        }
        offset = fs.Position;
    }
}
