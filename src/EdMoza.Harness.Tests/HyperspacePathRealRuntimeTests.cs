// t_98b0798b — HYPERSPACE-PATH REAL-RUNTIME BUG REGRESSION.
//
// Operator-audited flight session (2026-12-02): on the HYPERSPACE path only,
// (1) the FSD-charge buzz never released after a hyperspace FSDJump (3/3 jumps —
//     every SUPERCRUISE charge released, every HYPERSPACE charge started and was
//     never stopped), and (2) the hyperspace tunnel sway never engaged.
//
// These tests build the PRODUCTION-default engine (REAL wall clock via UtcNow +
// REAL 10ms one-shot cadence timer) and drive a real HYPERSPACE StartJump ->
// (real-time witchspace landfall) -> FSDJump sequence, asserting:
//   (a) the __fsd_charge voice receives an explicit release at/near FSDJump, and
//   (b) __space_turbulence_x / __space_turbulence_y engage on tunnel entry (via
//       the REAL delay timer — NOT synchronously at StartJump, which is the
//       t_hyperspace_sway_defer contract) and BOTH release on arrival.
// This mirrors VoiceSequenceRealRuntimeTests: the fake-clock seam has hidden this
// exact class of bug before, so these run on the real engine with real elapsed
// time and no manual TickDelayedOneShots driving. A synchronous/immediate sway
// (pre-defer builds) FAILS the engage-timing assertion, so the test discriminates
// the fix.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class HyperspacePathRealRuntimeTests : IDisposable
{
    private const string FsdCharge = "__fsd_charge";
    private const string SwayX = "__space_turbulence_x";
    private const string SwayY = "__space_turbulence_y";

    private readonly ConcurrentQueue<Signal> _signals = new();
    private readonly EffectEngine _engine;

    public HyperspacePathRealRuntimeTests()
    {
        EffectTuning.ClearRecordedDefaults();
        // PRODUCTION default engine: REAL clock (UtcNow) + REAL 10ms cadence timer.
        _engine = new EffectEngine();
        _engine.Subscribe(_signals.Enqueue);
    }

    public void Dispose()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine.Reset();
    }

    private List<Signal> Snapshot() => _signals.ToList();

    private static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;

    private static IReadOnlyDictionary<string, object> HyperspaceExtra()
        => new Dictionary<string, object> { ["JumpType"] = "Hyperspace" };

    private bool WaitFor(Func<Signal, bool> match, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Snapshot().Any(match)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    private bool HasSwayBlock()
        => Snapshot().Any(s => s.Operation == "send"
            && (s.EffectName == SwayX || s.EffectName == SwayY));

    private bool WaitForSwayEngage(int timeoutMs)
        => WaitFor(s => s.Operation == "send" && (s.EffectName == SwayX || s.EffectName == SwayY), timeoutMs);

    private bool WaitForRelease(string effect, int timeoutMs)
        => WaitFor(s => s.Operation == "release" && s.EffectName == effect, timeoutMs);

    /// <summary>
    /// (a)+(b): a HYPERSPACE StartJump must charge immediately, the tunnel sway must
    /// engage only on witchspace ENTRY (~FsdEntryKickDelayMs later) via the REAL delay
    /// timer (definitely NOT synchronously at StartJump), and FSDJump arrival must
    /// explicitly release BOTH the charge and both sway channels. Nothing may be left
    /// forcing the stick (t_stuckforce contract).
    /// </summary>
    [Fact]
    public void Hyperspace_StartJump_Charge_Immediate_Sway_Engages_On_Entry_And_FSDJump_Releases_All()
    {
        // 1. StartJump(Hyperspace): the charge engages immediately (it IS the spool feel)...
        _engine.HandleJournalEvent("StartJump", observedAt: Now(), extra: HyperspaceExtra());

        bool chargeEngaged = WaitFor(s => s.Operation == "start" && s.EffectName == FsdCharge, 2000);
        Assert.True(chargeEngaged, "the FSD-charge voice must engage immediately on StartJump(Hyperspace)");
        Assert.Contains(FsdCharge, Snapshot().Select(s => s.EffectName));

        // 2. t_hyperspace_sway_defer contract: the sway must NOT land synchronously at
        //    StartJump. It defers to witchspace ENTRY (~FsdEntryKickDelayMs later). A build
        //    that engages the sway immediately at StartJump (pre-2026-10-27) FAILS here.
        double deferWindowMs = Math.Max(60, EffectTuning.FsdEntryKickDelayMs * 0.45);
        Thread.Sleep((int)deferWindowMs);
        Assert.False(HasSwayBlock(),
            $"the tunnel sway must NOT engage synchronously at StartJump ({EffectTuning.FsdEntryKickDelayMs / 1000.0}s of REAL witchspace entry defer delay expected)");

        // 3. Tunnel entry (real ~FsdEntryKickDelayMs=5s later): the sway must land via the
        //    REAL delay timer — no manual TickDelayedOneShots driving.
        int entryWindowMs = EffectTuning.FsdEntryKickDelayMs + 4000;   // ~5s + margin
        Assert.True(WaitForSwayEngage(entryWindowMs),
            $"the turbulence sway must engage on tunnel entry (~{EffectTuning.FsdEntryKickDelayMs}ms after StartJump) via the REAL timer");
        var engaged = Snapshot();
        Assert.Contains(engaged, s => s.Operation == "send" && s.EffectName == SwayX);
        Assert.Contains(engaged, s => s.Operation == "send" && s.EffectName == SwayY);

        // 4. FSDJump arrival: must explicitly release the held charge AND both sway channels.
        _engine.HandleJournalEvent("FSDJump", observedAt: Now());

        Assert.True(WaitForRelease(FsdCharge, 2500),
            "the FSD-charge voice must receive an explicit release at/near FSDJump arrival — DEFECT 1 guard");
        Assert.True(WaitForRelease(SwayX, 2500),
            "the X sway channel must be released on FSDJump arrival");
        Assert.True(WaitForRelease(SwayY, 2500),
            "the Y sway channel must be released on FSDJump arrival");
    }

    /// <summary>
    /// DEFECT 1's exact failure mode (t_stuckforce): an overlap-SUPPRESSED FSDJump
    /// arrival (MOZA fires the jump natively, so FSDJump sits in the suppression set)
    /// must STILL release the held charge AND both held sway channels. Pre-fix
    /// (282f29e), the IsSuppressed gate dropped FSDJump with a bare `return null`,
    /// so the charge/sway stayed forced until process restart (the operator session:
    /// "charge survived jumps, only process restart stopped it"). Real engine + real
    /// timer: sway must engage on entry before the suppressed arrival, then release.
    /// </summary>
    [Fact]
    public void Suppressed_Hyperspace_FSDJump_RealTimer_Still_Releases_Charge_And_Sway()
    {
        // StartJump(Hyperspace): charge engages now, sway defers to entry (~5s real).
        _engine.HandleJournalEvent("StartJump", observedAt: Now(), extra: HyperspaceExtra());
        Assert.True(WaitFor(s => s.Operation == "start" && s.EffectName == FsdCharge, 2000),
            "charge must engage on StartJump(Hyperspace)");

        // Real tunnel entry: sway lands via the REAL delay timer.
        int entryWindowMs = EffectTuning.FsdEntryKickDelayMs + 4000;
        Assert.True(WaitForSwayEngage(entryWindowMs),
            "sway must engage on tunnel entry before the suppressed arrival");

        // FSDJump arrives but is overlap-suppressed (MOZA native) — the release is STILL owed.
        _engine.SetSuppressedEffects(new[] { "FSDJump" });
        _engine.HandleJournalEvent("FSDJump", observedAt: Now());

        Assert.True(WaitForRelease(FsdCharge, 2500),
            "DEFECT 1: a suppressed hyperspace FSDJump must still release the held charge");
        Assert.True(WaitForRelease(SwayX, 2500),
            "a suppressed hyperspace FSDJump must still release the X sway");
        Assert.True(WaitForRelease(SwayY, 2500),
            "a suppressed hyperspace FSDJump must still release the Y sway");
    }

    /// <summary>
    /// The sway (both channels) must engage at ~witchspace entry and no sway may land
    /// as a stale signal AFTER the FSDJump has already released everything (the deferred
    /// engage is cancelled on arrival — t_hyperspace_sway_defer contract).
    /// </summary>
    [Fact]
    public void FSDJump_Releases_Sway_And_No_Sway_Lands_Stale_After_Arrival()
    {
        _engine.HandleJournalEvent("StartJump", observedAt: Now(), extra: HyperspaceExtra());
        int entryWindowMs = EffectTuning.FsdEntryKickDelayMs + 4000;
        Assert.True(WaitForSwayEngage(entryWindowMs),
            "sway must engage on tunnel entry before FSDJump arrives");

        // Count sway sends BEFORE arrival so a post-release re-engage is detectable.
        int swaySendsBefore = Snapshot().Count(s => s.Operation == "send"
            && (s.EffectName == SwayX || s.EffectName == SwayY));

        _engine.HandleJournalEvent("FSDJump", observedAt: Now());
        Assert.True(WaitForRelease(FsdCharge, 2500), "charge must release at FSDJump");
        Assert.True(WaitForRelease(SwayX, 2500), "X sway must release at FSDJump");
        Assert.True(WaitForRelease(SwayY, 2500), "Y sway must release at FSDJump");

        // After a short settle window, no NEW sway engage/send may appear (block stays free).
        Thread.Sleep(150);
        int swaySendsAfter = Snapshot().Count(s => s.Operation == "send"
            && (s.EffectName == SwayX || s.EffectName == SwayY));
        Assert.True(swaySendsAfter <= swaySendsBefore,
            "no stale sway 'send' may land after the FSDJump has released it");
    }
}