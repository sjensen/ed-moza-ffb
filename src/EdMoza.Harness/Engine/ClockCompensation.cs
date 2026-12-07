// Clock-rebellion compensator (t_clockcomp).
//
// ED stamps every journal event with precise Zulu time from Frontier's servers.
// The Windows clock drifts 5-10s+ from true Zulu between weekly W32Time syncs, so
// a journal event can look "not yet happened or already dead" relative to the
// engine clock, and cause->send latency/freshness math goes wrong. A live session
// measured a median journal-minus-engine offset of -9.6s (range -7..-14.6s).
//
// This class MEASURES the offset between journal Zulu and the local (engine) clock
// at journal intake, keeps a robust median-over-window estimate, exposes it for
// Diagnostics, and provides CompensatedNow() so freshness/latency comparisons are
// evaluated against the drift-corrected clock. It NEVER retimes physical effect
// scheduling (StartDelayMs, durations, cadence) — only comparisons between a
// journal Zulu stamp and "now" are compensated.
//
// Off-switch: the compensator is disabled by default (Enabled=false) so behavior is
// byte-identical to today until explicitly enabled. It also does NOTHING when the
// measured offset is ~0 (below MinActiveOffsetSeconds) or before warmup completes —
// an accurate clock produces the exact same output as no compensator.

using System;
using System.Collections.Generic;
using System.Linq;

namespace EdMoza.Harness.Engine;

/// <summary>Trust level of the engine clock relative to Frontier journal Zulu.</summary>
public enum ClockOffsetStatus
{
    /// <summary>No reliable measurement yet (not enabled / below warmup).</summary>
    Unobserved,
    /// <summary>|offset| &lt; OkThresholdSeconds — clock accurate, no compensation.</summary>
    Ok,
    /// <summary>|offset| in [OkThreshold, CriticalThreshold) — measurable drift.</summary>
    Warn,
    /// <summary>|offset| ≥ CriticalThresholdSeconds — clock cannot be trusted.</summary>
    Critical,
}

/// <summary>
/// Measures and compensates the drift between ED journal Zulu time and the engine's
/// Windows clock. Thread-safe. See file header for the full design.
/// </summary>
public sealed class ClockCompensation
{
    /// <summary>Default |offset| below which the clock is considered accurate (s).</summary>
    public const double DefaultOkThresholdSeconds = 1.0;
    /// <summary>Default |offset| above which the clock is considered untrustworthy (s).</summary>
    public const double DefaultCriticalThresholdSeconds = 2.5;
    /// <summary>Default |offset| at which the sync-to-time.windows.com warning fires (s).</summary>
    public const double DefaultAlertThresholdSeconds = 2.0;
    /// <summary>Minimum samples before an estimate is trusted.</summary>
    public const int DefaultWarmupSamples = 5;
    /// <summary>Median window size (odd for a clean middle sample).</summary>
    public const int DefaultWindowSamples = 15;
    /// <summary>|offset| must exceed this (s) before any compensation applies —
    /// a ~0 offset must not alter behavior (the off-switch guard).</summary>
    public const double MinActiveOffsetSeconds = 0.05;

    private readonly object _lock = new();
    private readonly List<double> _offsets = new();
    private double _lastAlertedAbs;

    /// <summary>|offset| below which the clock is OK (s).</summary>
    public double OkThresholdSeconds { get; }
    /// <summary>|offset| above which the clock is Critical (s).</summary>
    public double CriticalThresholdSeconds { get; }
    /// <summary>|offset| at which a warning log fires (s).</summary>
    public double AlertThresholdSeconds { get; }
    /// <summary>Samples required before an estimate is trusted.</summary>
    public int WarmupSamples { get; }
    /// <summary>Rolling median window size.</summary>
    public int WindowSamples { get; }
    /// <summary>Master switch. Off (default) => compensator is a complete no-op.</summary>
    public bool Enabled { get; set; }

    /// <summary>Raised when the offset estimate crosses the alert threshold (log it).</summary>
    public event Action<string>? Alerted;

    public ClockCompensation(
        double okThresholdSeconds = DefaultOkThresholdSeconds,
        double criticalThresholdSeconds = DefaultCriticalThresholdSeconds,
        double alertThresholdSeconds = DefaultAlertThresholdSeconds,
        int warmupSamples = DefaultWarmupSamples,
        int windowSamples = DefaultWindowSamples)
    {
        OkThresholdSeconds = okThresholdSeconds;
        CriticalThresholdSeconds = criticalThresholdSeconds;
        AlertThresholdSeconds = alertThresholdSeconds;
        WarmupSamples = warmupSamples;
        WindowSamples = windowSamples <= 0 ? DefaultWindowSamples : (windowSamples | 1); // force odd
        _lastAlertedAbs = double.NegativeInfinity;
    }

    /// <summary>Number of offset samples recorded so far.</summary>
    public int SampleCount { get { lock (_lock) return _offsets.Count; } }

    /// <summary>Robust (median) estimate of the journal-Zulu-minus-local offset, in
    /// seconds. 0 before warmup or when disabled — a no-op for an unmeasured clock.</summary>
    public double OffsetSeconds { get { lock (_lock) return MedianLocked(); } }

    /// <summary>True when the compensator actually shifts "now" (enabled, warmed up,
    /// and |offset| above the ~0 floor). When false, CompensatedNow is the identity —
    /// exact today-behavior.</summary>
    public bool IsActive
    {
        get
        {
            lock (_lock)
            {
                return Enabled
                    && _offsets.Count >= WarmupSamples
                    && Math.Abs(MedianLocked()) >= MinActiveOffsetSeconds;
            }
        }
    }

    /// <summary>Current trust status: Unobserved until warmup, then Ok/Warn/Critical
    /// by the offset thresholds. Unobserved and Ok both mean "no compensation".</summary>
    public ClockOffsetStatus Status
    {
        get
        {
            lock (_lock)
            {
                if (!Enabled || _offsets.Count < WarmupSamples) return ClockOffsetStatus.Unobserved;
                double abs = Math.Abs(MedianLocked());
                if (abs >= CriticalThresholdSeconds) return ClockOffsetStatus.Critical;
                if (abs >= OkThresholdSeconds) return ClockOffsetStatus.Warn;
                return ClockOffsetStatus.Ok;
            }
        }
    }

    /// <summary>
    /// Feed one offset measurement: offset = journalZulu - localClock. Called at journal
    /// intake where both the journal Zulu stamp and a reliable local clock are available.
    /// Maintains a median over a rolling window (robust to outlier event latencies), and
    /// fires the alert when |offset| crosses the alert threshold.
    /// </summary>
    public void Observe(double journalZuluSeconds, double localClockSeconds)
    {
        if (!Enabled) return;
        double offset = journalZuluSeconds - localClockSeconds;
        lock (_lock)
        {
            _offsets.Add(offset);
            if (_offsets.Count > WindowSamples)
                _offsets.RemoveRange(0, _offsets.Count - WindowSamples);
            if (_offsets.Count < WarmupSamples) return;

            double abs = Math.Abs(MedianLocked());
            if (abs >= AlertThresholdSeconds && abs > _lastAlertedAbs)
            {
                _lastAlertedAbs = abs;
                string fix = "Windows clock drifted - sync to time.windows.com";
                Alerted?.Invoke($"CLOCK OFFSET {MedianLocked():F2}s (journal Zulu vs local) - {fix}");
            }
            else if (abs < AlertThresholdSeconds)
            {
                _lastAlertedAbs = double.NegativeInfinity; // re-arm when it crosses again
            }
        }
    }

    /// <summary>
    /// The "now" that freshness/latency math should compare journal stamps against:
    /// the local engine clock shifted by the estimated offset when active, else the raw
    /// clock unchanged. Physical effect scheduling must keep using the RAW clock.
    /// </summary>
    public double CompensatedNow(double rawNowSeconds)
        => IsActive ? rawNowSeconds + OffsetSeconds : rawNowSeconds;

    /// <summary>Human-readable diagnostics readout (e.g. "-9.60s (Critical)").</summary>
    public string Readout
    {
        get
        {
            var s = Status;
            if (s == ClockOffsetStatus.Unobserved) return "not measured";
            return $"{MedianLocked():F2}s ({s})";
        }
    }

    private double MedianLocked()
    {
        if (_offsets.Count == 0) return 0.0;
        var sorted = _offsets.OrderBy(x => x).ToArray();
        return sorted[sorted.Length / 2];
    }
}