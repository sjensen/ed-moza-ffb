// Terminal dashboard viewer (requirements 1–4): live latency value + bar,
// rolling sparkline, signal stream (cause → effect), and the event log.
// Renderers are pure (state → string) and unit-testable without a TTY.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Viewer;

/// <summary>Pure rendering helpers for the diagnostics dashboard.</summary>
public static class Dashboard
{
    /// <summary>Render a latency value as a filled bar against the desired scale.</summary>
    public static string LatencyBar(double ms, int width = 24)
    {
        double frac = Math.Clamp(ms / LatencyTracker.DesiredMs, 0.0, 1.0);
        int filled = (int)(frac * width);
        var bar = new string('#', filled) + new string('.', width - filled);
        string color = ms <= LatencyTracker.TargetMs ? "\x1b[32m"   // green
                     : ms <= LatencyTracker.DesiredMs ? "\x1b[33m"  // yellow
                     : "\x1b[31m";                                  // red
        return color + bar + "\x1b[0m";
    }

    /// <summary>Render recent latency samples as a block sparkline.</summary>
    public static string Sparkline(double[] samples, int width = 40)
    {
        if (samples.Length == 0) return "(no samples yet)";
        var window = samples.Skip(Math.Max(0, samples.Length - width)).ToArray();
        double lo = window.Min(), hi = window.Max();
        double span = (hi - lo) == 0 ? 1.0 : hi - lo;
        string bucket = "  ▁▂▃▄▅▆▇█";
        var sb = new StringBuilder();
        foreach (double v in window)
        {
            int idx = (int)((v - lo) / span * 7);
            sb.Append(bucket[Math.Clamp(idx, 0, 7)]);
        }
        return $"min {lo:F1}ms  {sb}  max {hi:F1}ms";
    }

    /// <summary>Header line with mode + counts.</summary>
    public static string Header(string mode, int signalCount)
        => $"ED-MOZA FFB diagnostics — mode: {mode}   signals={signalCount}";

    /// <summary>Latency panel lines.</summary>
    public static string[] LatencyPanel(LatencySummary p, double liveMs,
        double[] recentSamples, int width = 40)
    {
        return new[]
        {
            "LATENCY  (target ≤50ms, desired ≤100ms)",
            $"  live {liveMs,7:F2}ms {LatencyBar(liveMs)}",
            $"  p50  {p.P50 ?? 0:F2}ms   p95 {p.P95 ?? 0:F2}ms   mean {(p.Mean ?? 0):F2}ms   n={p.Count}",
            $"  {Sparkline(recentSamples, width)}",
        };
    }

    /// <summary>Signal stream lines (cause → effect).</summary>
    public static string[] SignalStream(IReadOnlyList<LogRecord> log, int limit = 12)
    {
        var signals = log.Where(r => r.Kind == "signal").ToList();
        var recent = signals.Skip(Math.Max(0, signals.Count - limit)).Reverse().ToList();
        var lines = new List<string> { $"SIGNAL STREAM  (cause -> effect, last {limit})" };
        if (recent.Count == 0)
        {
            lines.Add("  (no signals yet)");
            return lines.ToArray();
        }
        foreach (var r in recent)
        {
            var s = r.Signal!;
            string dur = s.DurationMs == 0 ? "cont" : $"{s.DurationMs}ms";
            lines.Add($"  {s.EmittedAtSec,8:F2}  {s.SourceName,-24} -> {s.EffectName,-16} "
                    + $"({s.EffectType,-8} mag={s.Magnitude:F2} {dur,-5} axis={s.Axis,-4} "
                    + $"block#{s.EffectBlock,2} cmdId={s.CommandId}) {s.LatencyMs,6:F1}ms");
        }
        return lines.ToArray();
    }

    /// <summary>Event log lines (causes + signals), optionally filtered.</summary>
    public static string[] EventLogView(IReadOnlyList<LogRecord> log,
        string? kind = null, string? source = null, int limit = 10)
    {
        var records = log
            .Where(r => kind is null || r.Kind == kind)
            .Where(r => source is null || r.Source == source)
            .ToList();
        var recent = records.Skip(Math.Max(0, records.Count - limit)).Reverse().ToList();
        var lines = new List<string> { "EVENT LOG" + (kind is null ? "" : $" [{kind}:cause+signal]") };
        if (recent.Count == 0) { lines.Add("  (empty)"); return lines.ToArray(); }
        foreach (var r in recent)
            lines.Add($"  [{FormatTs(r.TimestampSec)}] {r.Kind,-6} {r.Source,-20} {r.Detail}");
        return lines.ToArray();
    }

    private static string FormatTs(double sec)
    {
        var dt = DateTimeOffset.FromUnixTimeSeconds((long)sec);
        return dt.ToString("HH:mm:ss.fff");
    }

    /// <summary>Render the full frame as text (no ANSI).</summary>
    public static string RenderFrame(string mode, LatencySummary lat, double liveMs,
        double[] recentSamples, IReadOnlyList<LogRecord> log, int width = 40)
    {
        var parts = new List<string>
        {
            Header(mode, log.Count(r => r.Kind == "signal")),
            "",
        };
        parts.AddRange(LatencyPanel(lat, liveMs, recentSamples, width));
        parts.Add("");
        parts.AddRange(SignalStream(log));
        parts.Add("");
        parts.AddRange(EventLogView(log));
        return string.Join(Environment.NewLine, parts);
    }

    /// <summary>Strip ANSI escapes (for tests / non-TTY).</summary>
    public static string StripAnsi(string text)
        => System.Text.RegularExpressions.Regex.Replace(text, @"\x1b\[[0-9;]*m", "");
}