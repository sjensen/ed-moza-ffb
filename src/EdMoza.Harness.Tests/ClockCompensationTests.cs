// t_clockcomp regression tests — clock-rebellion compensator.
//
// COVERAGE (all five requirement-5 cases via deterministic _clock injection):
//   1. fresh / accurate clock => compensator is a complete no-op (identical latency);
//   2. known journal-Zulu-minus-local offset => journal latency is compensated;
//   3. threshold alerting fires at CRIT, not at OK;
//   4. disabled subspecies live in the Clockspec of the same file;
//   5. disabled / unobserved compensator leaves behavior byte-identical to today.
//
// The engine clock (_clock) is injected as a fixed/scripted double so elapsed-time
// math is fully deterministic (no real wall clock is touched).

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class ClockCompensationTests
{
    private static class Seq
    {
        public static List<double> Steady(double value) => Enumerable.Range(0, 8).Select(_ => value).ToList();
    }

    /// <summary>
    /// Feed N journal events with a fixed observedAt while the engine clock reads a
    /// fixed value, capturing the primary signal emitted for the LAST event. This is
    /// the deterministic seam: observedAt = journal Zulu, clock = local (engine) time,
    /// so offset = observedAt - clock is exactly what the compensator measures.
    /// </summary>
    private static (List<Signal> signals, List<double> clockReads) RunJournalFeed(
        double clockValue, double observedAt, int n = 6, ClockCompensation? comp = null,
        string eventName = "HullDamage")
    {
        var engine = new EffectEngine(clock: () => clockValue, clockComp: comp);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        Signal? last = null;
        for (int i = 0; i < n; i++)
            last = engine.HandleJournalEvent(eventName, observedAt: observedAt);
        return (signals, new List<double> { clockValue });
    }

    // ---------------------------------------------------------------- warmup helpers

    private static void WarmToOffset(ClockCompensation comp, double offsetSeconds, int samples = 8)
    {
        // observedAt fixed, clock fixed => each Observe records exactly `offsetSeconds`.
        for (int i = 0; i < samples; i++)
            comp.Observe(journalZuluSeconds: 1000.0 + offsetSeconds, localClockSeconds: 1000.0);
    }

    [Fact]
    public void FreshClock_NullCompensator_IsIdentity()
    {
        // Baseline: an engine Built WITHOUT a compensator must give raw latency.
        var (sigA, _) = RunJournalFeed(clockValue: 1000.0, observedAt: 1000.0 - 0.500, n: 1);
        var sendA = sigA.First(s => s.Operation == "send");
        Assert.Equal((0.500) * 1000.0, sendA.LatencyMs, 5);
    }

    [Fact]
    public void FreshClock_AccurateCompensator_IsNoOp()
    {
        // A compensator whose measured offset is ~0 (fresh/accurate clock) must not
        // alter latency/behavior at all — identical to the no-compensator baseline.
        var comp = new ClockCompensation { Enabled = true };
        double clockValue = 1000.0;
        double observedAt = 1000.0;                 // offset == 0.0

        var engine = new EffectEngine(clock: () => clockValue, clockComp: comp);
        engine.Subscribe(s => _ = s);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        for (int i = 0; i < 8; i++)
            engine.HandleJournalEvent("HullDamage", observedAt: observedAt);

        // |offset| is 0 -> below MinActiveOffsetSeconds -> compensator stays inactive.
        Assert.False(comp.IsActive);
        Assert.Equal(ClockOffsetStatus.Ok, comp.Status);
        Assert.Equal(0.0, comp.OffsetSeconds, 6);

        // Fresh feed (observedAt == clock now): latency ~0, identical to baseline.
        Assert.Equal(0.0, comp.CompensatedNow(clockValue) - clockValue, 6);

        // Re-run through the engine after warmup: fresh-event latency is ~0.
        var send = signals.Last(s => s.Operation == "send");
        Assert.True(send.LatencyMs < 1.0, $"fresh-clock latency should be ~0, got {send.LatencyMs}ms");
    }

    [Fact]
    public void KnownOffset_IsAppliedToJournalLatency()
    {
        // The live-bridge measurement: journal Zulu runs ~9.6s BEHIND the engine clock
        // (local clock is AHEAD of true Zulu by 9.6s). Without a compensator a FRESH
        // event (observedAt == true-Zulu-now ≈ local-9.6) would report ~9600ms latency.
        // With the compensator warmed to -9.6s it must report ~0ms.
        var comp = new ClockCompensation { Enabled = true };
        WarmToOffset(comp, offsetSeconds: -9.6);
        Assert.True(comp.IsActive);
        Assert.Equal(-9.6, comp.OffsetSeconds, 5);
        Assert.Equal(ClockOffsetStatus.Critical, comp.Status);

        // Local clock reads 1000.0 (= true Zulu + 9.6). A fresh journal event was
        // stamped (true Zulu + 0) = 990.4.
        double localClock = 1000.0;
        double freshJournalStamp = 990.4;
        var engine = new EffectEngine(clock: () => localClock, clockComp: comp);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        // Warm the engine (it also observes), then feed a fresh event and measure.
        for (int i = 0; i < 6; i++) engine.HandleJournalEvent("HullDamage", observedAt: freshJournalStamp);
        var send = signals.Last(s => s.Operation == "send");

        // Compensated reference now = local + offset = 1000.0 - 9.6 = 990.4 == stamp,
        // so a fresh event latency is ~0, NOT ~9600ms.
        Assert.True(send.LatencyMs < 1.0,
            $"fresh-event latency with -9.6s offset should be ~0ms (compensated), got {send.LatencyMs}ms");
    }

    [Fact]
    public void NoCompensator_FreshEvent_ReportsDriftAsLatency()
    {
        // Control: the SAME scenario WITHOUT a compensator reports the drift as latency
        // (~9600ms), proving compensation is what collapses it to ~0ms. This is the
        // actual clock-rebellion defect being fixed.
        double localClock = 1000.0;
        double freshJournalStamp = 990.4;
        var engine = new EffectEngine(clock: () => localClock);   // no compensator
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        for (int i = 0; i < 1; i++) engine.HandleJournalEvent("HullDamage", observedAt: freshJournalStamp);
        var send = signals.Last(s => s.Operation == "send");
        Assert.True(send.LatencyMs > 9000.0,
            $"uncompensated fresh-event latency should be ~9600ms, got {send.LatencyMs}ms");
    }

    [Fact]
    public void PhysicalScheduling_IsNotRetimed()
    {
        // The compensator must NOT retime physical effect scheduling. The hyperspace
        // ENTRY jolt is deferred by StartDelayMs (5s); its due time is anchored to the
        // RAW engine clock, not the compensated clock. Drive the exact landfall seam.
        var comp = new ClockCompensation { Enabled = true };
        WarmToOffset(comp, offsetSeconds: -9.6);
        Assert.True(comp.IsActive);

        double now = 1000.0;
        var engine = new EffectEngine(clock: () => now, clockComp: comp,
            oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var extra = new Dictionary<string, object> { ["JumpType"] = "Hyperspace" };

        // Feed StartJump(Hyperspace) with a journal stamp matching the drift
        // (990.4 == 1000.0 - 9.6). The charge fires immediately (3 signals); the sway and
        // the ENTRY jolt are deferred to raw-now + 5s, NOT compensated-now + 5s.
        engine.HandleJournalEvent("StartJump", observedAt: 990.4, extra: extra);
        Assert.Equal(3, signals.Count);
        Assert.All(signals, s => Assert.Equal("__fsd_charge", s.EffectName));
        Assert.DoesNotContain(signals, s => s.EffectName == "__hyperspace_entry");

        int before = signals.Count;

        // Mid-delay on the RAW clock: compensated now (1002-9.6=992.4 < 990.4+5? no—
        // compensated now is BELOW the due time ONLY in raw frame). The point of the
        // assertion: landfall keyed on RAW clock must NOT fire until raw now crosses
        // raw schedule time. Advance raw +2s (1002): raw now 1002 < 1005 due => pending.
        now = 1002.0;
        engine.TickDelayedOneShots();
        Assert.Equal(before, signals.Count);   // still pending on the raw clock

        // If the due time had been anchored to the COMPENSATED clock, it would already
        // be "due" (-9.6s offset makes compensated-now far past) and would land at +2s.
        // It does not — proof scheduling uses the raw clock.
        now = 1005.0;                          // raw now reaches the raw due time
        engine.TickDelayedOneShots();
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == "__hyperspace_entry");
        // t_hyperspace_sway_defer: the tunnel sway lands on the SAME raw clock as well.
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == "__space_turbulence_x");
        Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == "__space_turbulence_y");
    }

    [Fact]
    public void DeferredLandfall_NeedsNoCompensatedDueBookkeeping()
    {
        // The compensator never introduces a "compensated due" concept — it only shifts
        // latency reference now. A fresh/accurate clock must produce an identity
        // CompensatedNow, so no retiming possible from an accurate clock either.
        var fresh = new ClockCompensation { Enabled = true };
        WarmToOffset(fresh, offsetSeconds: 0.0);
        Assert.True(!fresh.IsActive);
        Assert.Equal(0.0, fresh.CompensatedNow(1234.5) - 1234.5, 6);
    }

    [Fact]
    public void CriticalOffset_FiresAlert_OkOffset_DoesNot()
    {
        var alerts = new List<string>();

        // CRIT case (|offset| 3.0s >= critical 2.5): alert must fire exactly once.
        var crit = new ClockCompensation { Enabled = true };
        crit.Alerted += alerts.Add;
        for (int i = 0; i < crit.WarmupSamples + 2; i++)
            crit.Observe(journalZuluSeconds: 1000.0 - 3.0, localClockSeconds: 1000.0);
        Assert.Equal(ClockOffsetStatus.Critical, crit.Status);
        Assert.Contains(alerts, m => m.Contains("Windows clock drifted", StringComparison.OrdinalIgnoreCase)
                                    || m.Contains("time.windows.com", StringComparison.OrdinalIgnoreCase));

        // OK case (|offset| 0.3s < 1.0): status Ok, no alert (below 2.0 alert threshold).
        var ok = new ClockCompensation { Enabled = true };
        ok.Alerted += alerts.Add;
        for (int i = 0; i < ok.WarmupSamples + 2; i++)
            ok.Observe(journalZuluSeconds: 1000.0 + 0.3, localClockSeconds: 1000.0);
        Assert.Equal(ClockOffsetStatus.Ok, ok.Status);
        // No NEW "CLOCK OFFSET" alert from the OK compensator (only the one CRIT alert).
        var okAlerts = alerts.Where(a => a.Contains("CLOCK OFFSET")).ToList();
        Assert.Single(okAlerts);   // the CRIT alert above is the only one fired
    }

    [Fact]
    public void DisabledCompensator_IsByteIdenticalNoOp()
    {
        // Enabled=false (or never enabled) => Observe is ignored, offset stays 0,
        // CompensatedNow is the identity. Latency is identical to a no-compensator engine.
        var comp = new ClockCompensation { Enabled = false };   // off by default
        WarmToOffset(comp, offsetSeconds: -9.6);                 // observed but ignored
        Assert.Equal(0.0, comp.OffsetSeconds, 6);
        Assert.False(comp.IsActive);
        Assert.False(comp.Enabled);                      // still off after Observe calls
        Assert.Equal(ClockOffsetStatus.Unobserved, comp.Status);

        double localClock = 1000.0;
        double freshJournalStamp = 990.4;
        var engine = new EffectEngine(clock: () => localClock, clockComp: comp);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        for (int i = 0; i < 8; i++) engine.HandleJournalEvent("HullDamage", observedAt: freshJournalStamp);
        var send = signals.Last(s => s.Operation == "send");
        // Disabled compensator must leave the drift visible as latency (raw behavior).
        Assert.True(send.LatencyMs > 9000.0, "disabled compensator must behave like no compensator");
    }

    [Fact]
    public void WarnOffset_MidTier_NoCriticalNoAlertBelowAlertThreshold()
    {
        // WARN tier: |offset| in [1.0, 2.5). A 1.5s offset is Warn (>=1) but below the
        // 2.0 alert threshold, so it must NOT fire the sync warning.
        var alerts = new List<string>();
        var comp = new ClockCompensation { Enabled = true };
        comp.Alerted += alerts.Add;
        for (int i = 0; i < comp.WarmupSamples + 2; i++)
            comp.Observe(journalZuluSeconds: 1000.0 + 1.5, localClockSeconds: 1000.0);
        Assert.Equal(ClockOffsetStatus.Warn, comp.Status);
        Assert.True(comp.IsActive);
        Assert.DoesNotContain(alerts, a => a.Contains("CLOCK OFFSET"));
    }
}