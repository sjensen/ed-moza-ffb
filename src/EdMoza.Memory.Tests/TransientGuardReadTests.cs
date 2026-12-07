// Integration tests: the TransientOverflowGuard wired into the read layer
// (MemoryMotionSource.Field, t_16559c14). A transient extreme-maneuver NaN on an
// anchored, previously-sane channel must come out as a BOUNDED CLEAN HOLD (the last
// real value) — never an unhandled NaN and never a huge-passed-through value —
// while legitimate no-signal states (dead / never-sane chains) stay NaN.

using System.Collections.Generic;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using EdMoza.Memory.Reading;

namespace EdMoza.Memory.Tests;

public class TransientGuardReadTests
{
    private const long Base = 0x1000;

    private static OffsetField SpeedAt(long off) => new OffsetField("Speed", new long[] { off }, Base);
    private static OffsetTable TableWith(List<OffsetField> fields) =>
        new OffsetTable("test", "4.4.1.0", "S", fields);

    [Fact]
    public void OverflowNaN_Field_Emits_Hold_Of_Last_Sane_Not_NaN()
    {
        var buf = new byte[Base + 0x400];
        Float32.EncodeLe(buf, 0x20, 100.0f);
        var table = TableWith(new List<OffsetField> { SpeedAt(0x20) });

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), table,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            validateOffsets: false, refreshOffsets: null, shared: null, diagnosticLog: null,
            liveRegate: null, versionGate: null, transient: new TransientOverflowGuard());

        // 1) sane baseline
        Assert.Equal(100.0, source.Sample(0.0).Speed, 5);

        // 2) transient overflow NaN -> clean hold, never NaN, never passed through.
        Float32.EncodeLe(buf, 0x20, float.NaN);
        double held = source.Sample(1.0).Speed;
        Assert.False(double.IsNaN(held), "overflow NaN must be suppressed, not surfaced");
        Assert.Equal(100.0, held, 5);

        // 3) sane resumes -> real value, baseline updates.
        Float32.EncodeLe(buf, 0x20, 130.0f);
        Assert.Equal(130.0, source.Sample(2.0).Speed, 5);
    }

    [Fact]
    public void Extreme_Finite_Beyond_Bound_Became_Held_Bounded_Number()
    {
        var buf = new byte[Base + 0x400];
        Float32.EncodeLe(buf, 0x20, 40.0f);      // sane Speed baseline
        var table = TableWith(new List<OffsetField> { SpeedAt(0x20) });

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), table,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            validateOffsets: false, refreshOffsets: null, shared: null, diagnosticLog: null,
            liveRegate: null, versionGate: null, transient: new TransientOverflowGuard());

        Assert.Equal(40.0, source.Sample(0.0).Speed, 5);

        // An extreme-but-REAL transient that blows past the sanity bound (Speed max
        // 3000 placeholder) must come out as a bounded hold of 40, NOT a 1e9 pass-through
        // (which the conditioner would ramp to a full-force spike) and NOT NaN.
        Float32.EncodeLe(buf, 0x20, float.MaxValue);
        double v = source.Sample(1.0).Speed;
        Assert.True(double.IsFinite(v));
        Assert.Equal(40.0, v, 5);
    }

    [Fact]
    public void Dead_Chain_Never_Sane_Stays_NoSignal_Nan()
    {
        // A chain that reads NaN forever (resolved, but never sane — a dead/misaligned
        // struct) must stay no-signal NaN even with a guard: no baseline ever forms.
        var buf = new byte[Base + 0x400];
        Float32.EncodeLe(buf, 0x20, float.NaN);
        var table = TableWith(new List<OffsetField> { SpeedAt(0x20) });

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), table,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            validateOffsets: false, refreshOffsets: null, shared: null, diagnosticLog: null,
            liveRegate: null, versionGate: null, transient: new TransientOverflowGuard());

        for (int i = 0; i < 6; i++)
            Assert.True(double.IsNaN(source.Sample(i).Speed));
    }

    [Fact]
    public void Missing_Chain_Field_Remains_Nan_Unaffected_By_Guard()
    {
        // A channel with NO offset at all is structurally unavailable (legit NaN, e.g.
        // the no-session / absent-field class) and must stay NaN regardless of the guard.
        var buf = new byte[Base + 0x400];
        Float32.EncodeLe(buf, 0x20, 100.0f);
        var table = TableWith(new List<OffsetField> { SpeedAt(0x20) });

        var source = new MemoryMotionSource(new ByteArrayMemoryView(buf, Base), table,
            VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            validateOffsets: false, refreshOffsets: null, shared: null, diagnosticLog: null,
            liveRegate: null, versionGate: null, transient: new TransientOverflowGuard());

        var sample = source.Sample(0.0);
        Assert.Equal(100.0, sample.Speed, 5);
        Assert.True(double.IsNaN(sample.Roll), "an absent channel must stay legitimately NaN");
    }
}