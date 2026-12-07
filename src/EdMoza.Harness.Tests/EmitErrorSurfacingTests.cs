// Tests for t_f255ee6e: a subscribed callback that throws during Emit must be
// SURFACED (stderr + ErrorHandler), not silently swallowed. A silently swallowed
// hardware write is exactly the "live bridge writes nothing while ffb-test works"
// symptom we chased.

using System;
using System.Collections.Generic;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class EmitErrorSurfacingTests
{
    /// <summary>
    /// Simulates the real live failure mode: the subscriber chain
    /// SignalRouter.OnSignal → AdapterSink.Send → MozaSdkAdapter.SendSync throws
    /// (device gate/timeout/state), and Emit must not let that failure vanish.
    /// The throwing subscriber must not crash the emit, but its exception must be
    /// forwarded to the ErrorHandler with the offending signal.
    /// </summary>
    [Fact]
    public void Throwing_Subscriber_Is_Surfaced_Not_Swallowed()
    {
        var engine = new EffectEngine();

        Exception? surfaced = null;
        Signal? surfacedSignal = null;
        engine.ErrorHandler = (ex, sig) => { surfaced = ex; surfacedSignal = sig; };

        // The productive subscriber in the live bridge (writes to the base).
        engine.Subscribe(_ => throw new InvalidOperationException("simulated live-write failure"));

        var cause = engine.HandleJournalEvent("HullDamage");

        // The cause still produces a signal and the emit completes (no crash).
        Assert.NotNull(cause);
        Assert.True(engine.TotalSignals >= 1, "emit should have completed despite the throwing subscriber");

        // The failure is surfaced — not swallowed.
        Assert.NotNull(surfaced);
        var ex = Assert.IsType<InvalidOperationException>(surfaced);
        Assert.Equal("simulated live-write failure", ex.Message);
        Assert.NotNull(surfacedSignal);
        Assert.Equal(cause.SourceName, surfacedSignal.SourceName);
    }

    /// <summary>
    /// A failing error sink must NOT mask the original failure, and must not crash the
    /// tail either — surfacing a write error is best-effort by design.
    /// </summary>
    [Fact]
    public void Emit_Survives_A_Throwing_ErrorHandler_And_Still_Emits()
    {
        var engine = new EffectEngine();
        engine.ErrorHandler = (_, _) => throw new InvalidOperationException("error sink broke");

        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        var cause = engine.HandleJournalEvent("HullDamage");

        Assert.NotNull(cause);
        Assert.NotEmpty(signals);
        Assert.True(engine.TotalSignals >= 1);
    }

    /// <summary>
    /// A single throwing subscriber does not prevent OTHER subscribers from
    /// receiving the same signal (the pre-fix per-callback isolation is preserved).
    /// </summary>
    [Fact]
    public void Throwing_Subscriber_Does_Not_Block_Other_Subscribers()
    {
        var engine = new EffectEngine();
        Exception? surfaced = null;
        engine.ErrorHandler = (ex, _) => surfaced = ex;

        var received = new List<Signal>();
        engine.Subscribe(_ => throw new InvalidOperationException("boom"));
        engine.Subscribe(received.Add);

        engine.HandleJournalEvent("HullDamage");

        Assert.NotNull(surfaced);
        Assert.NotEmpty(received);
    }

    /// <summary>
    /// Verifies that when a subscriber throws, the exception is logged to stderr.
    /// </summary>
    [Fact]
    public void Throwing_Subscriber_Logs_To_Stderr()
    {
        var engine = new EffectEngine();
        var errorWriter = new System.IO.StringWriter();
        var originalError = Console.Error;

        try
        {
            Console.SetError(errorWriter);
            engine.Subscribe(s => throw new Exception("Subscriber failure!"));
            
            engine.HandleJournalEvent("FSDJump");

            var logOutput = errorWriter.ToString();
            Assert.Contains("[FFB:emit] subscriber threw on", logOutput);
            Assert.Contains("Subscriber failure", logOutput);
        }
        finally
        {
            Console.SetError(originalError);
        }
    }
}
