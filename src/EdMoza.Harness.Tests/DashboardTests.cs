// Tests for the dashboard renderers (pure, no TTY required).

using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Viewer;

namespace EdMoza.Harness.Tests;

public class DashboardTests
{
    [Fact]
    public void LatencyBar_Colors_By_Budget()
    {
        var green = Dashboard.LatencyBar(LatencyTracker.TargetMs);
        Assert.Contains("\x1b[32m", green);
        var yellow = Dashboard.LatencyBar((LatencyTracker.TargetMs + LatencyTracker.DesiredMs) / 2);
        Assert.Contains("\x1b[33m", yellow);
        var red = Dashboard.LatencyBar(LatencyTracker.DesiredMs + 1);
        Assert.Contains("\x1b[31m", red);
    }

    [Fact]
    public void Sparkline_Handles_Flat_And_Empty()
    {
        Assert.Equal("(no samples yet)", Dashboard.Sparkline(Array.Empty<double>()));
        // Flat series does not divide by zero.
        var flat = Dashboard.Sparkline(new[] { 5.0, 5.0, 5.0 });
        Assert.Contains("min 5.0", flat);
        Assert.Contains("max 5.0", flat);
    }

    [Fact]
    public void RenderFrame_Includes_All_Panels()
    {
        var log = new EventLog();
        log.AddCause("FSDJump", "jump arrival");
        var s = Dashboard.RenderFrame("replay",
            LatencyTracker.ComputeSummary(new[] { 12.0 }), 12.0,
            new[] { 12.0 }, log.Records());
        s = Dashboard.StripAnsi(s);
        Assert.Contains("mode: replay", s);
        Assert.Contains("LATENCY", s);
        Assert.Contains("SIGNAL STREAM", s);
        Assert.Contains("EVENT LOG", s);
        Assert.Contains("FSDJump", s);
    }
}