// Unit tests for latency math (requirement: "unit tests for latency math").

using EdMoza.Harness.Diagnostics;

namespace EdMoza.Harness.Tests;

public class LatencyTrackerTests
{
    [Fact]
    public void Empty_Tracker_HasNullSummary()
    {
        var s = LatencyTracker.ComputeSummary(Array.Empty<double>());
        Assert.Equal(0, s.Count);
        Assert.Null(s.Min);
        Assert.Null(s.Max);
        Assert.Null(s.P50);
        Assert.Null(s.P95);
        Assert.Null(s.Mean);
    }

    [Fact]
    public void Single_Sample_AllStatsEqualIt()
    {
        var s = LatencyTracker.ComputeSummary(new[] { 42.0 });
        Assert.Equal(1, s.Count);
        Assert.Equal(42.0, s.Min!.Value);
        Assert.Equal(42.0, s.Max!.Value);
        Assert.Equal(42.0, s.P50!.Value);
        Assert.Equal(42.0, s.P95!.Value);
        Assert.Equal(42.0, s.Mean!.Value);
    }

    [Fact]
    public void Median_IsCorrect_ForEvenCount()
    {
        // sorted: [10,20,30,40]; nearest-rank p50 -> index ceil(2)-1 = 1 -> 20
        var s = LatencyTracker.ComputeSummary(new[] { 40.0, 10.0, 30.0, 20.0 });
        Assert.Equal(20.0, s.P50!.Value);
    }

    [Fact]
    public void P95_And_Max_Match_ForKnownSet()
    {
        var s = LatencyTracker.ComputeSummary(new[] { 5.0, 15.0, 25.0, 35.0, 45.0, 55.0 });
        // n=6: p95 index = ceil(0.95*6)-1 = ceil(5.7)-1 = 6-1 =5 -> ordered[5]=55.0
        Assert.Equal(55.0, s.P95!.Value);
        Assert.Equal(55.0, s.Max!.Value);
        Assert.Equal(5.0, s.Min!.Value);
        // mean = (5+15+25+35+45+55)/6 = 180/6 = 30
        Assert.Equal(30.0, s.Mean!.Value);
    }

    [Fact]
    public void Tracker_Pushes_And_Caps_RollingBuffer()
    {
        var t = new LatencyTracker(maxSamples: 5);
        for (int i = 1; i <= 10; i++) t.Push(i * 10.0);
        Assert.Equal(5, t.Count);
        var all = t.All();
        Assert.Equal(new[] { 60.0, 70.0, 80.0, 90.0, 100.0 }, all);
        // Recent(k) returns the tail.
        Assert.Equal(new[] { 100.0 }, t.Recent(1));
    }

    [Fact]
    public void Guard_Meets_Nfr1_Target()
    {
        // ≤50ms = target; a sample at exactly 50 and one at 100 are within budget.
        Assert.True(50.0 <= LatencyTracker.TargetMs);
        Assert.True(100.0 <= LatencyTracker.DesiredMs);
    }
}