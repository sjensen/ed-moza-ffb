// Sanity gating — the M3-MEM-RESEARCH-1 §8 response to the ecosystem's quiet-garbage
// problem. A stale offset or struct-layout drift reads as a wrong-but-plausible float
// with NO error signal (Memory.dll silently returns 0; nothing throws). The cataloged
// mitigations: banner every read "(value, valid)", never substitute 0, and gate on
// value plausibility so garbage becomes "no signal" (NaN) instead of a false motion.
//
// Bounds here are the §10 DESIGNATED placeholder ranges to be calibrated against
// captured in-game data in M3-MEM-PROTO-2 — the gate shape is the proto-1 deliverable.
//
// Tests are offline; they exercise the gate over a synthetic view and a MemorySample.

using System.Collections.Generic;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using EdMoza.Memory.Reading;

namespace EdMoza.Memory.Tests;

public class SanityLimitsTests
{
    [Fact]
    public void In_Range_Values_Are_Plausible()
    {
        var limits = SanityLimits.PlaceholderDefaults();
        Assert.True(limits.Plausible("Speed", 250.0));     // m/s
        Assert.True(limits.Plausible("Surge", 1.2));       // G
        Assert.True(limits.Plausible("Sway", -0.8));
        Assert.True(limits.Plausible("Heave", 0.0));
        Assert.True(limits.Plausible("Roll", 0.5));        // rotational rate
    }

    [Fact]
    public void Implausible_Values_Are_Rejected()
    {
        var limits = SanityLimits.PlaceholderDefaults();
        Assert.False(limits.Plausible("Speed", 1e9));      // stale-pointer garbage
        Assert.False(limits.Plausible("Surge", 250.0));    // beyond any vehicle G
        Assert.False(limits.Plausible("Yaw", -1e6));
    }

    [Fact]
    public void Domain_Bounds_Are_Field_Specific()
    {
        // Speed is m/s-scale; thrust axes are G-scale; rotation is rate-scale.
        var limits = new SanityLimits(3000.0, 30.0, 100.0);
        Assert.True(limits.Plausible("Speed", 900.0));
        Assert.False(limits.Plausible("Speed", 9000.0));
        Assert.True(limits.Plausible("Heave", 25.0));
        Assert.False(limits.Plausible("Heave", 250.0));
        Assert.True(limits.Plausible("Pitch", 45.0));
        Assert.False(limits.Plausible("Pitch", 450.0));
    }

    [Fact]
    public void NaN_Is_Never_Plausible()
    {
        var limits = SanityLimits.PlaceholderDefaults();
        Assert.False(limits.Plausible("Speed", double.NaN));
    }

    [Fact]
    public void Unknown_Field_Is_Treated_As_Plausible_By_Default()
    {
        // We only gate canonical motion fields; anything else passes through.
        var limits = SanityLimits.PlaceholderDefaults();
        Assert.True(limits.Plausible("Unknown", 123456.0));
    }

    [Fact]
    public void Speed_Sign_Floor_Rejects_Negative_As_Wrong_Lock()
    {
        // t_3ff243e9 round-2: the locked "struct" read Speed sweeping +2.7 -> -7.33
        // gate=pass. A real forward Speed is never negative, so a negative read must
        // reject (no-signal) instead of reporting impossible telemetry as valid. Zero
        // (parked / at-rest) and positive remain plausible.
        var limits = SanityLimits.PlaceholderDefaults();
        Assert.False(limits.Plausible("Speed", -7.33));
        Assert.False(limits.Plausible("Speed", -0.001));
        Assert.True(limits.Plausible("Speed", 0.0));
        Assert.True(limits.Plausible("Speed", 4.09));
        Assert.True(limits.Plausible("Speed", 346.0));
    }

    [Fact]
    public void Speed_Bound_Description_Carries_The_Zero_Floor()
    {
        var limits = SanityLimits.PlaceholderDefaults();
        Assert.Contains("0..3000", limits.DescribeBound("Speed"));
    }
}

public class MemoryMotionSourceGatingTests
{
    private static readonly List<string> AllFields =
        new List<string>(EdMoza.Memory.Models.MemorySample.Fields);

    /// <summary>Build a table where every canonical field is a one-hop offset chain
    /// at 0xNN, reading the float stored at that buffer offset (Base-relative).</summary>
    private static OffsetTable Table()
    {
        var fields = new List<OffsetField>();
        var i = 0;
        foreach (var name in AllFields)
            fields.Add(new OffsetField(name, new long[] { i++ * 0x80 }, 0x1000));
        return new OffsetTable("test", "4.4.1.0", "S", fields);
    }

    /// <summary>Encode a value at the given field index's slot and sample the motion
    /// source with the DEFAULT (gated) limits.</summary>
    private static MemorySample SampleWith(byte[] buf, double value, string field, SanityLimits limits)
    {
        var idx = IndexOf(field);
        Float32.EncodeLe(buf, idx * 0x80, (float)value);
        return new MemoryMotionSource(new ByteArrayMemoryView(buf, 0x1000), Table(), VehicleMode.Ship, limits)
            .Sample(0.0);
    }

    private static int IndexOf(string field) => AllFields.FindIndex(f => string.Equals(f, field, System.StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Gated_Path_Passes_Plausible_Values_Through()
    {
        var buf = new byte[0x1000 + 0x1000];
        var sample = SampleWith(buf, 150.0, "Speed", SanityLimits.PlaceholderDefaults());
        Assert.Equal(150.0, sample.Speed, 5);
    }

    [Fact]
    public void Gated_Path_Turns_Implausible_Value_Into_NaN_Not_Zero()
    {
        var buf = new byte[0x1000 + 0x1000];
        // All other channels 0 (plausible); only Speed is garbage.
        var sample = SampleWith(buf, 1e9, "Speed", SanityLimits.PlaceholderDefaults());
        Assert.True(double.IsNaN(sample.Speed));
        Assert.Equal(0.0, sample.Surge, 5); // other channels untouched, plausible zero
    }

    [Fact]
    public void Ungated_Path_Keeps_Raw_Value_For_Callers_Who_Route_Around_Gate()
    {
        // A consumer that supplies a wide-open gate gets the raw value (no silent
        // clamping) — gating is opt-in per source, values are never fabricated.
        var wide = new SanityLimits(DoubleMax(), DoubleMax(), DoubleMax());
        Assert.Equal(1e9, SampleWith(new byte[0x1000 + 0x1000], 1e9, "Speed", wide).Speed, 5);
    }

    private static double DoubleMax() => double.MaxValue;

    [Fact]
    public void All_Zero_Read_Does_Not_Flip_Vehicle_Mode()
    {
        // RESEARCH §4.2 anti-pattern: ashupp used zero-sum (all axes == 0 ⇒ SRV),
        // which silently mis-modes on menu/foot/pause/stale reads. Our reader never
        // infers mode from values — the caller injects it (journal-driven). All-zero
        // here stays Ship, with all channels plausibly 0.
        var buf = new byte[0x1000 + 0x1000];
        var sample = new MemoryMotionSource(new ByteArrayMemoryView(buf, 0x1000), Table(), VehicleMode.Ship, SanityLimits.PlaceholderDefaults())
            .Sample(1.0);
        Assert.Equal(VehicleMode.Ship, sample.Mode);
        Assert.Equal(0.0, sample.Speed, 5);
        Assert.Equal(0.0, sample.Surge, 5);
    }
}