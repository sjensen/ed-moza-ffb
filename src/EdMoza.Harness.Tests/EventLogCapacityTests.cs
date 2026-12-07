// DIAG live-log visibility: the EventLog must surface a LARGER backlog in its
// default configuration (so the Diagnostics Live Log, which drains the whole
// in-memory log, shows more event lines at once) while still bounding memory via
// its sliding window. The durable file already captures everything regardless.

using EdMoza.Harness.Diagnostics;

namespace EdMoza.Harness.Tests;

public class EventLogCapacityTests
{
    [Fact]
    public void Default_EventLog_Holds_A_Larger_Backlog_Than_Before()
    {
        var log = new EventLog();
        // Raised from the historical 2000 so a full ED feed keeps more visible lines.
        Assert.True(log.Capacity >= 4000,
            $"default capacity should retain a larger backlog, was {log.Capacity}");
    }

    [Fact]
    public void Sliding_Window_Keeps_The_Newest_Records_At_Capacity()
    {
        var log = new EventLog();
        var n = log.Capacity + 25;
        for (int i = 0; i < n; i++)
            log.AddCause($"Evt{i}", "journal event");

        Assert.Equal(log.Capacity, log.Count);

        var records = log.Records();
        var newest = string.Format("Evt{0}", n - 1);
        var eldestKept = string.Format("Evt{0}", n - log.Capacity);
        Assert.Equal(eldestKept, records[0].Source);
        Assert.Equal(newest, records[^1].Source);
    }

    [Fact]
    public void Explicit_Capacity_Is_Honoured()
    {
        var log = new EventLog(64);
        for (int i = 0; i < 100; i++)
            log.AddCause($"Evt{i}", "journal event");
        Assert.Equal(64, log.Count);
        Assert.Equal(64, log.Capacity);
    }

    [Fact]
    public void AppendedCount_Tracks_Total_Appends_Not_Just_Retained_Window()
    {
        // The monotonic high-water cursor is what lets a live-log drain keep
        // advancing once the sliding window is full (the freeze regression):
        // it must grow past capacity instead of following the trimmed Count.
        var log = new EventLog(64);
        for (int i = 0; i < 100; i++)
            log.AddCause($"Evt{i}", "journal event");
        Assert.Equal(100, log.AppendedCount); // high-water: all 100 appends
        Assert.Equal(64, log.Count);          // window still bounds what is retained
        log.Reset();
        Assert.Equal(0, log.AppendedCount);   // fresh stream after reset
    }
}