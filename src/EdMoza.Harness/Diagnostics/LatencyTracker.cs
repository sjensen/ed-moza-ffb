// Latency measurement (requirement 3): live value + rolling history + stats.
// Implements NFR-1 budgeting (≤100ms desired, ≤50ms target) and percentile
// math that the dashboard and unit tests rely on.

using System.Collections.Generic;
using System.Linq;

namespace EdMoza.Harness.Diagnostics;

/// <summary>Rolling latency samples + cheap descriptive statistics.</summary>
public sealed class LatencyTracker
{
    /// <summary>NFR-1: desired ≤100ms, target ≤50ms.</summary>
    public const double DesiredMs = 100.0;
    public const double TargetMs = 50.0;

    private readonly object _lock = new();
    private readonly List<double> _samples = new();
    private int _maxSamples;

    public LatencyTracker(int maxSamples = 2000) => _maxSamples = maxSamples;

    public int Count { get { lock (_lock) return _samples.Count; } }

    /// <summary>Record one cause→send latency sample (ms).</summary>
    public void Push(double latencyMs)
    {
        lock (_lock)
        {
            _samples.Add(latencyMs);
            if (_samples.Count > _maxSamples)
                _samples.RemoveRange(0, _samples.Count - _maxSamples);
        }
    }

    /// <summary>Most recent <paramref name="k"/> samples (for the sparkline).</summary>
    public double[] Recent(int k = 60)
    {
        lock (_lock) return _samples.Skip(System.Math.Max(0, _samples.Count - k)).ToArray();
    }

    /// <summary>A snapshot of all samples for external aggregation.</summary>
    public double[] All()
    {
        lock (_lock) return _samples.ToArray();
    }

    /// <summary>Min/p50/p95/max/mean over the recorded samples.</summary>
    public LatencySummary Summary()
    {
        double[] samples;
        lock (_lock) samples = _samples.ToArray();
        return ComputeSummary(samples);
    }

    public void Reset()
    {
        lock (_lock) _samples.Clear();
    }

    /// <summary>
    /// Pure, deterministic latency-summary math over a sample array. Exposed
    /// for unit testing independent of the tracker's threading.
    /// </summary>
    public static LatencySummary ComputeSummary(double[] samples)
    {
        if (samples.Length == 0)
            return new LatencySummary(0, null, null, null, null, null);
        var ordered = samples.OrderBy(x => x).ToArray();
        int n = ordered.Length;
        double Percentile(double p)
        {
            int idx = (int)System.Math.Ceiling(p * n) - 1;
            if (idx < 0) idx = 0;
            if (idx >= n) idx = n - 1;
            return ordered[idx];
        }
        return new LatencySummary(
            Count: n,
            Min: ordered[0],
            P50: Percentile(0.50),
            P95: Percentile(0.95),
            Max: ordered[n - 1],
            Mean: ordered.Average());
    }
}

/// <summary>Statistics over a latency sample set (ms).</summary>
/// <param name="Count">Number of samples.</param>
/// <param name="Min">Min latency (ms), null if no samples.</param>
/// <param name="P50">Median latency (ms).</param>
/// <param name="P95">95th percentile (ms).</param>
/// <param name="Max">Max latency (ms).</param>
/// <param name="Mean">Mean latency (ms).</param>
public sealed record LatencySummary(int Count, double? Min, double? P50,
    double? P95, double? Max, double? Mean);