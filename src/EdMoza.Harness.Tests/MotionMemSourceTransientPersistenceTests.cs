// Live-path wiring test (t_16559c14): the over-transient guard's baseline must
// SURVIVE the production per-tick reader rebuild. The live path constructs a NEW
// MemoryMotionSource on every sampling tick (MotionMemSource.Sample -> new
// MemoryMotionSource); if the last-sane baseline lived on that per-tick object it
// would reset every tick and the hold would never engage. So MotionMemSource owns the
// TransientOverflowGuard attach-lifetime and forwards it into each fresh reader. This
// test drives the REAL MotionMemSource over three ticks with a mutable buffer:
//   tick1: Speed reads sane  -> baseline established
//   tick2: buffer panned to overflow NaN -> the (fresh reader's) read must come out
//          as a CLEAN HOLD of 100, never NaN
//   tick3: buffer back to a new sane value -> reads it.

using System.Collections.Generic;
using EdMoza.Harness.LiveConnect;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;

namespace EdMoza.Harness.Tests;

public class MotionMemSourceTransientPersistenceTests
{
    private const long Base = 0x1000;

    [Fact]
    public void Live_Baseline_Survives_PerTick_Reader_Rebuild_And_Holds_OverflowNaN()
    {
        var buf = new byte[Base + 0x400];
        Float32.EncodeLe(buf, 0x20, 100.0f);
        var table = new OffsetTable("t", "4.4.1.0", "S",
            new List<OffsetField> { new OffsetField("Speed", new long[] { 0x20 }, Base) });

        // MotionMemSource is attach-lifetime and rebuilds the reader each SAMPLE.
        var src = new MotionMemSource(
            new ByteArrayMemoryView(buf, Base), table,
            () => VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            validateOffsets: false);

        // tick1: sane -> baseline.
        var s1 = src.Sample(1.0);
        Assert.NotNull(s1);
        Assert.Equal(100.0, s1!.Speed, 5);

        // tick2: buffer panned to overflow NaN -> must come out as a HOLD of 100,
        // proving the guard's baseline persisted across the reader rebuild.
        Float32.EncodeLe(buf, 0x20, float.NaN);
        var s2 = src.Sample(2.0);
        Assert.NotNull(s2);
        Assert.False(double.IsNaN(s2!.Speed), "overflow NaN must be suppressed to a hold");
        Assert.Equal(100.0, s2.Speed, 5);

        // tick3: sane resumes -> real new value (baseline updates).
        Float32.EncodeLe(buf, 0x20, 120.0f);
        var s3 = src.Sample(3.0);
        Assert.NotNull(s3);
        Assert.Equal(120.0, s3!.Speed, 5);
    }

    [Fact]
    public void Live_Persistent_Dead_Chain_Stays_NoSignal_Nan()
    {
        var buf = new byte[Base + 0x400];
        Float32.EncodeLe(buf, 0x20, float.NaN);   // never sane from attach
        var table = new OffsetTable("t", "4.4.1.0", "S",
            new List<OffsetField> { new OffsetField("Speed", new long[] { 0x20 }, Base) });

        var src = new MotionMemSource(
            new ByteArrayMemoryView(buf, Base), table,
            () => VehicleMode.Ship, SanityLimits.PlaceholderDefaults(),
            validateOffsets: false);

        for (int i = 0; i < 6; i++)
        {
            var sample = src.Sample(i + 1.0);
            Assert.NotNull(sample);
            Assert.True(double.IsNaN(sample!.Speed), "a never-sane channel must stay no-signal NaN");
        }
    }
}