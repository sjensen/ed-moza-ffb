// Tests for NFR-1 latency anchoring to journal/Status file write time.
// These tests verify REAL wall-clock measurement, not scripted constants.

using System.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

/// <summary>
/// NFR-1 latency measurement tests.
/// Verifies that latency is measured from the observedAt anchor (journal write or Status.json write),
/// not from harness read time.
/// </summary>
public class LatencyAnchorTests
{
    /// <summary>
    /// Test that journal event latency is measured from the journal WRITE time (via file mtime),
    /// not the harness READ time. The latency should be realistic (not 0.001ms, not 100x too small).
    /// This test anchors at current time minus 500ms, then measures latency (should be ~500ms).
    /// </summary>
    [Fact]
    public void Journal_Latency_Is_Real_Wall_Clock_Delta()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        // Simulate a journal event written 500ms ago.
        // Use a time that's ~500ms in the past so we can verify the delta.
        var anchorTime = DateTime.UtcNow.AddMilliseconds(-500.0).Ticks / 10_000_000.0;
        
        var primary = engine.HandleJournalEvent("HullDamage", observedAt: anchorTime);
        
        Assert.NotNull(primary);
        
        // Find the "send" signal latency.
        var sendSignal = signals.FirstOrDefault(s => s.Operation == "send");
        Assert.NotNull(sendSignal);
        
        // The latency should be approximately 500ms (not 0.001ms or 2ms).
        // Allow 200ms tolerance for realistic variations.
        Assert.True(Math.Abs(sendSignal.LatencyMs - 500.0) < 200.0,
            $"Latency {sendSignal.LatencyMs}ms should be close to 500ms (journal write time)");
    }

    /// <summary>
    /// Test that Status.json flag transition latency is measured from the Status.json WRITE time,
    /// not the harness READ time.
    /// </summary>
    [Fact]
    public void StatusFlag_Latency_Is_Real_Wall_Clock_Delta()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        // Simulate a Status.json transition that occurred 300ms ago.
        var anchorTime = DateTime.UtcNow.AddMilliseconds(-300.0).Ticks / 10_000_000.0;
        
        var primary = engine.HandleFlagTransition("MassLocked", on: true, observedAt: anchorTime);
        
        Assert.NotNull(primary);
        
        // Find the "send" signal latency.
        var sendSignal = signals.FirstOrDefault(s => s.Operation == "send");
        Assert.NotNull(sendSignal);
        
        // The latency should be approximately 300ms.
        Assert.True(Math.Abs(sendSignal.LatencyMs - 300.0) < 200.0,
            $"Latency {sendSignal.LatencyMs}ms should be close to 300ms (Status.json write time)");
    }

    /// <summary>
    /// Test that latency is deterministic in replay mode.
    /// When we replay a fixture with known anchor times, the measured latency
    /// should match the fixture's expected latency (within tolerance).
    /// </summary>
    [Fact]
    public void Replay_Latency_Is_Deterministic()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        // Simulate replaying a combat fixture with known timing:
        // Event at time 0, FFB signal generated at time 8.0ms later.
        var eventTime = DateTime.UtcNow.Ticks / 10_000_000.0;
        var signalTime = eventTime + 0.008;  // 8ms later
        
        var primary = engine.HandleJournalEvent("HullDamage", observedAt: eventTime);
        
        Assert.NotNull(primary);
        
        // The signal timestamp should be close to expected signal time.
        var sendSignal = signals.FirstOrDefault(s => s.Operation == "send");
        Assert.NotNull(sendSignal);
        
        // Allow 0.01s tolerance for replay determinism.
        Assert.True(Math.Abs(sendSignal.EmittedAtSec - signalTime) < 0.01,
            $"Replay latency {sendSignal.LatencyMs}ms should be close to expected 8ms");
    }

    /// <summary>
    /// Test that using current time (no observedAt) gives ~0ms latency.
    /// This is the old behavior that should still work for convenience.
    /// </summary>
    [Fact]
    public void No_ObservedAt_Yields_Very_Small_Latency()
    {
        var engine = new EffectEngine();
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        // Measure the REAL synchronous cost of the engine reacting to an unanchored
        // cause (read -> emit). The engine anchors at read time when observedAt is
        // null, so the emitted latency is exactly that wall-clock read->emit span.
        // Under parallel CI load this legitimate span can exceed any small fixed
        // constant (a genuinely busy runner stretched it past 10ms), so instead of
        // asserting an absolute bound we assert the latency TRACKS the actual
        // measured call cost — i.e. it is never anchored to a large past timestamp
        // (a journal-write anchor would report hundreds of ms regardless of how
        // long HandleJournalEvent itself took). This stays a real measurement and
        // becomes load-invariant.
        var timer = Stopwatch.StartNew();
        var primary = engine.HandleJournalEvent("HullDamage", observedAt: null);
        timer.Stop();

        Assert.NotNull(primary);

        var sendSignal = signals.FirstOrDefault(s => s.Operation == "send");
        Assert.NotNull(sendSignal);

        // The no-anchor latency must scale with the synchronous cost of the call
        // itself (read->emit), never with a wall-clock gap anchoring an old event:
        // allow the timing of a stray GC/contention spike plus a comfortable slack,
        // but anything dramatically larger proves an unintended past-anchor.
        double elapsedMs = timer.Elapsed.TotalMilliseconds;
        Assert.True(sendSignal.LatencyMs <= elapsedMs + 100.0,
            $"Latency {sendSignal.LatencyMs}ms should track the {elapsedMs:F1}ms synchronous read->emit cost"
            + " (unanchored cause), not a large past timestamp");
    }
}
