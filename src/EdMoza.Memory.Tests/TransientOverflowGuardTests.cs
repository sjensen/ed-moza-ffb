// Tests for TransientOverflowGuard (t_16559c14), the extreme-maneuver NaN suppressor.
//
// Observation #16 (operator, live SRV test 2026-09-27): during a crazy maneuver an
// anchored channel's transient value can momentarily exceed the representable range
// and read non-finite / NaN (or a huge-but-finite value that blows past the sanity
// bound). Without a guard that implausible read is REJECTED-AS-NaN -> the tick records
// NO value and the raw surface can present a NaN/"no value" (and, worse, a huge finite
// value would have conditioned up toward a full-force FFB spike). The guard must:
//   * suppress an implausible read of an ANCHORED, PREVIOUSLY-SANE channel into a
//     CLEAN HOLD of the last REAL value (never fabricated, bounded, never a NaN spike);
//   * DISTINGUISH the legitimate NaN states — a dead chain (resolvedAddr<=0, no-session)
//     and a persistent (supercruise / really-stopped) pocket — by falling back to
//     no-signal once the hold window exhausts;
//   * leave a channel that has NEVER read sane at no-signal (constant-garbage from
//     attach is preserved as no-signal, matching the existing quiet-garbage gate).

using EdMoza.Memory.Reading;

namespace EdMoza.Memory.Tests;

public class TransientOverflowGuardTests
{
    private const long Anchored = 0x1000;   // any > 0 resolved float address
    private const long Dead = 0;            // resolvedAddr<=0 -> unreachable struct

    // ---- sane/baseline handling ------------------------------------------------

    [Fact]
    public void Sane_Read_Establishes_Baseline_And_Passes()
    {
        var g = new TransientOverflowGuard();
        Assert.False(g.ForRead("Roll", Anchored, true, 0.5, out _, out var reason));
        Assert.Equal("pass", reason);
    }

    [Fact]
    public void OverflowNaN_Transient_Holds_Last_Sane_Value_Not_Nan()
    {
        var g = new TransientOverflowGuard();
        g.ForRead("Roll", Anchored, true, 0.5, out _, out _);   // baseline 0.5

        bool held = g.ForRead("Roll", Anchored, false, double.NaN, out var value, out var reason);

        Assert.True(held, "a transient overflow NaN on an anchored sane channel must hold");
        Assert.Equal(0.5, value);
        Assert.Equal("hold", reason);
        Assert.False(double.IsNaN(value));
    }

    [Fact]
    public void PositiveInfinity_Overflow_Transient_Is_Held()
    {
        var g = new TransientOverflowGuard();
        g.ForRead("Surge", Anchored, true, 0.2, out _, out _);

        Assert.True(g.ForRead("Surge", Anchored, false, double.PositiveInfinity, out var v, out _));
        Assert.Equal(0.2, v);
    }

    [Fact]
    public void Extreme_But_Finite_OutOfDomain_Transient_Is_Held()
    {
        // A huge-but-finite value that blows the sanity bound: must NOT pass through
        // (it would condition up toward a full-force spike) and must NOT read NaN.
        var g = new TransientOverflowGuard();
        g.ForRead("Surge", Anchored, true, 1.0, out _, out _);

        Assert.True(g.ForRead("Surge", Anchored, false, 1e300, out var v, out _));
        Assert.Equal(1.0, v);
    }

    [Fact]
    public void Hold_Releases_And_Baseline_Updates_When_Sane_Resumes()
    {
        var g = new TransientOverflowGuard();
        g.ForRead("Yaw", Anchored, true, 0.6, out _, out _);
        Assert.True(g.ForRead("Yaw", Anchored, false, double.NaN, out _, out _));  // hold 0.6

        g.ForRead("Yaw", Anchored, true, 2.5, out _, out _);   // sane resumes, new baseline
        Assert.True(g.ForRead("Yaw", Anchored, false, double.NaN, out var v, out _));
        Assert.Equal(2.5, v, 9);   // holds the NEW last-sane, not the stale 0.6
    }

    [Fact]
    public void Held_Value_Is_The_Last_Real_Sane_Exactly_Never_Fabricated()
    {
        var g = new TransientOverflowGuard();
        g.ForRead("Speed", Anchored, true, 346.123456789, out _, out _);

        Assert.True(g.ForRead("Speed", Anchored, false, double.NaN, out var v, out _));
        Assert.Equal(346.123456789, v);   // bit-identical, never rounded/fabricated
    }

    // ---- DISTINGUISHING legitimate NaN states (acceptance) -----------------------

    [Fact]
    public void Persistent_Implausible_Beyond_HoldTicks_Falls_Back_To_NoSignal()
    {
        var g = new TransientOverflowGuard();
        g.ForRead("Roll", Anchored, true, 0.5, out _, out _);

        // Drive 4 implausible ticks in a row (HoldTicks window): first 4 are held...
        for (int i = 1; i <= TransientOverflowGuard.HoldTicks; i++)
            Assert.True(g.ForRead("Roll", Anchored, false, double.NaN, out _, out _),
                $"tick {i} must hold (within window)");

        // ...the next is persistent -> legitimate no-signal, NOT a fabricated hold.
        bool held = g.ForRead("Roll", Anchored, false, double.NaN, out _, out var reason);
        Assert.False(held);
        Assert.Equal("no-signal", reason);

        // And the baseline is exhausted: a later implausible read stays no-signal.
        Assert.False(g.ForRead("Roll", Anchored, false, double.NaN, out _, out var r2));
        Assert.Equal("no-signal", r2);
    }

    [Fact]
    public void DeadChain_Is_Structural_NoSignal_And_Consumes_No_Hold_Time()
    {
        var g = new TransientOverflowGuard();
        g.ForRead("Roll", Anchored, true, 0.5, out _, out _);

        // Many dead-chain ("no-session" / collapsed-deref) reads: each is structural
        // no-signal immediately and must NOT eat into the hold window.
        for (int i = 0; i < 10; i++)
        {
            Assert.False(g.ForRead("Roll", Dead, false, double.NaN, out _, out var reason));
            Assert.Equal("dead-chain", reason);
        }

        // Re-anchor + a brief real transient still holds: dead reads never consumed
        // the transient's suppression budget.
        Assert.True(g.ForRead("Roll", Anchored, false, double.NaN, out var v, out _));
        Assert.Equal(0.5, v);
    }

    [Fact]
    public void Never_Sane_Channel_Remains_NoSignal_Not_Hold()
    {
        // A struct that has never read sane (constant NaN/garbage from attach) must
        // stay no-signal — never a fabricated/held value (t_3ff243e9 quiet-garbage).
        var g = new TransientOverflowGuard();
        for (int i = 0; i < 5; i++)
        {
            Assert.False(g.ForRead("Heave", Anchored, false, double.NaN, out _, out var reason));
            Assert.Equal("no-signal", reason);
        }
    }

    [Fact]
    public void Channels_Are_Isolated()
    {
        var g = new TransientOverflowGuard();
        g.ForRead("Roll", Anchored, true, 0.5, out _, out _);

        // An overflow on one channel must not disturb another channel's state.
        Assert.False(g.ForRead("Pitch", Anchored, false, double.NaN, out _, out var reason));
        Assert.Equal("no-signal", reason);   // Pitch has no baseline

        // Roll still holds its own baseline.
        Assert.True(g.ForRead("Roll", Anchored, false, double.NaN, out var v, out _));
        Assert.Equal(0.5, v);
    }
}