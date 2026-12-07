// R3 per-tick liveness re-check (t_eb9164be, t_96bd1749). The scanner's one-shot
// live probe proves a candidate is being rewritten at SCAN time; this re-check verifies
// EVERY tick that the locked struct is still being read. It must NOT reject a live-steady
// struct: a docked ship or constant-cruise ship is legitimately bit-identical across ticks
// (value constancy is EXPECTED, not an error). Genuine stale/misaligned reads surface as
// NaN or out-of-domain values, which the SANITY gate rejects upstream — the liveness
// re-check never adds a false reject on top of a sane, constant read.<br>
// <br>
// Tests are offline: they drive the gate over a shared byte-array view, mutating the
// buffer between sampling ticks to simulate a constant / engine-driven in-game struct.
// A constant whole-struct must read gate=pass forever; only the sanity gate may reject.

using System.Collections.Generic;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using EdMoza.Memory.Reading;

namespace EdMoza.Memory.Tests;

public class LiveReGateTests
{
    [Fact]
    public void First_Tick_Is_Always_Live()
    {
        var gate = new LiveReGate();
        Assert.True(gate.Tick(Bits(1f, 2f, 3f, 4f, 5f, 6f, 7f)));
        Assert.Equal(0, gate.FrozenTicks);
    }

    [Fact]
    public void Changing_Bits_Keep_The_Struct_Live()
    {
        var gate = new LiveReGate();
        Assert.True(gate.Tick(Bits(1f, 2f, 3f, 4f, 5f, 6f, 7f)));
        Assert.True(gate.Tick(Bits(1.1f, 2f, 3f, 4f, 5f, 6f, 7f)));   // Speed jitter
        Assert.True(gate.Tick(Bits(1.2f, 2.1f, 3f, 4f, 5f, 6f, 7f)));  // Surge jitter
        Assert.True(gate.Tick(Bits(1.3f, 2.2f, 3.1f, 4f, 5f, 6f, 7f)));
        Assert.Equal(0, gate.FrozenTicks); // every changed bit reset the run
    }

    [Fact]
    public void Any_Single_Changed_Channel_Resets_The_Frozen_Run()
    {
        // Whole-struct liveness: ONE changed channel proves the engine is writing,
        // so a mostly-static-but-jittery live struct must never freeze.
        var gate = new LiveReGate();
        var a = Bits(1f, 2f, 3f, 4f, 5f, 6f, 7f);
        gate.Tick(a);            // sample 1
        gate.Tick(a);            // sample 2: identical -> frozen=1
        gate.Tick(a);            // sample 3: identical -> frozen=2
        // Now only Yaw changes; the run must reset, not escalate.
        var b = Bits(1f, 2f, 3f, 4f, 5f, 6f, 8f);
        Assert.True(gate.Tick(b));
        Assert.Equal(0, gate.FrozenTicks);
    }

    [Fact]
    public void Constant_Whole_Struct_Stays_Live_Never_Rejected()
    {
        // t_96bd1749 operator-confirmed false positive: a LIVE-STEADY struct (docked ship
        // or constant cruise) is bit-identical by design. Whole-struct constancy is EXPECTED,
        // not an error, so it must read gate=pass forever, never flip to reject.
        var gate = new LiveReGate();
        var a = Bits(1f, 2f, 3f, 4f, 5f, 6f, 7f);
        for (var t = 0; t < 20; t++)
            Assert.True(gate.Tick(a), $"tick {t}: constant live-steady struct must stay live");
        Assert.True(gate.FrozenTicks >= 3, "FrozenTicks is a diagnostic counter (saturates at the window), never a reject");
    }

    [Fact]
    public void Null_Or_Empty_Bits_Are_Treated_Live()
    {
        // Missing/channel-resolution failure should never nudge a struct toward frozen.
        var gate = new LiveReGate();
        Assert.True(gate.Tick(null!));
        Assert.True(gate.Tick(new int[0]));
        Assert.Equal(0, gate.FrozenTicks);
    }

    private static int[] Bits(params float[] values)
    {
        var bits = new int[values.Length];
        for (var i = 0; i < values.Length; i++)
            bits[i] = System.BitConverter.SingleToInt32Bits(values[i]);
        return bits;
    }
}

public class MemoryMotionSourceLiveGateTests
{
    private static readonly List<string> AllFields =
        new List<string>(EdMoza.Memory.Models.MemorySample.Fields);

    private static OffsetTable Table()
    {
        var fields = new List<OffsetField>();
        var i = 0;
        foreach (var name in AllFields)
            fields.Add(new OffsetField(name, new long[] { i++ * 0x80 }, 0x1000));
        return new OffsetTable("test", "4.4.1.0", "S", fields);
    }

    private static int IndexOf(string field) => AllFields.FindIndex(f => string.Equals(f, field, System.StringComparison.OrdinalIgnoreCase));

    private static void Encode(byte[] buf, string field, float value)
        => Float32.EncodeLe(buf, IndexOf(field) * 0x80, value);

    private static MemoryMotionSource Source(byte[] buf, LiveReGate? gate, SanityLimits? limits = null)
        => new MemoryMotionSource(new ByteArrayMemoryView(buf, 0x1000), Table(),
            VehicleMode.Ship, limits ?? SanityLimits.PlaceholderDefaults(), liveRegate: gate);

    [Fact]
    public void Constant_Plausible_Struct_Stays_Live_Never_NoSignal()
    {
        // t_96bd1749 operator-confirmed false positive: a whole-struct that stays bit-identical
        // across ticks is a live-steady ship (docked / constant cruise), NOT a stale read.
        // All values individually plausible and constant => the sample must keep reading
        // gate=pass with values flowing through, never flip to NaN no-signal.
        var buf = new byte[0x1000 + 0x1000];
        Encode(buf, "Speed", 150.0f);
        Encode(buf, "Surge", 0.0f);
        Encode(buf, "Sway", 0.0f);
        Encode(buf, "Heave", 0.0f);
        Encode(buf, "Roll", 0.0f);
        Encode(buf, "Pitch", 0.0f);
        Encode(buf, "Yaw", 0.0f);

        var source = Source(buf, new LiveReGate());

        for (var t = 0; t < 12; t++)
        {
            var s = source.Sample(t);      // buffer never mutated -> whole struct constant
            Assert.False(double.IsNaN(s.Speed), $"tick {t}: constant live-steady struct must not go no-signal");
            Assert.Equal(150.0, s.Speed, 5);
        }
    }

    [Fact]
    public void OutOfDomain_Constant_Struct_Still_Rejects_As_NoSignal_Via_Sanity()
    {
        // Re-scoped bulk: the liveness re-check no longer rejects a constant struct, but a
        // GENUINELY-dead read (out-of-domain garbage, e.g. a misaligned/dead chain that
        // reads a constant but implausible value) must STILL read no-signal. That is the
        // SANITY gate's job now — protection re-scoped to genuinely dead reads, never a
        // steady value. A constant implausible Speed (1e9) must reject to NaN across every
        // tick even though the whole struct is bit-identical and the liveness gate passes.
        var buf = new byte[0x1000 + 0x1000];
        Encode(buf, "Speed", 1e9f);   // out-of-domain -> sanity reject, constant across ticks
        Encode(buf, "Surge", 0.0f);

        var source = Source(buf, new LiveReGate());

        for (var t = 0; t < 12; t++)
        {
            var s = source.Sample(t);   // buffer never mutated -> constant whole-struct
            Assert.True(double.IsNaN(s.Speed), $"tick {t}: genuinely-dead constant read must stay no-signal");
        }
    }

    [Fact]
    public void NaN_Constant_Struct_Still_Rejects_As_NoSignal_Via_Sanity()
    {
        // A dead/unmapped chain reads NaN every tick — that is a genuinely unrecoverable
        // read and must reject regardless of the liveness gate. The re-gate must pass the
        // constant NaN struct (constancy isn't a reject signal) but the sanity gate must
        // still turn it into no-signal. Protection re-scoped, not removed.
        var buf = new byte[0x1000 + 0x1000];
        Encode(buf, "Speed", float.NaN);

        var source = Source(buf, new LiveReGate());

        for (var t = 0; t < 12; t++)
        {
            var s = source.Sample(t);
            Assert.True(double.IsNaN(s.Speed), $"tick {t}: genuinely-dead NaN read must stay no-signal");
        }
    }

    [Fact]
    public void Engine_Telemetry_Jitter_Keeps_The_Struct_Live()
    {
        // A real in-game struct jitters every frame; constant change must keep it
        // gate=pass across arbitrarily many ticks, and the values flow through.
        var buf = new byte[0x1000 + 0x1000];
        var source = Source(buf, new LiveReGate());

        double? last = null;
        for (var t = 0; t < 12; t++)
        {
            Encode(buf, "Speed", 100.0f + t * 0.1f);   // Speed sweeps each tick
            var s = source.Sample(t);
            if (last.HasValue) Assert.True(s.Speed > last.Value); // monotonic bump flowed through
            Assert.False(double.IsNaN(s.Speed));
            last = s.Speed;
        }
    }

    [Fact]
    public void Single_AtRest_Channel_With_Moving_Speed_Stays_Live()
    {
        // Whole-struct liveness is reset by ANY changed channel, so a legal ship
        // flying straight (lateral/rotational channels at rest=0) that only has
        // non-zero Speed must remain live.
        var buf = new byte[0x1000 + 0x1000];
        var source = Source(buf, new LiveReGate());

        for (var t = 0; t < 8; t++)
        {
            Encode(buf, "Speed", 60.0f + t);        // only Speed changes
            var s = source.Sample(t);
            Assert.False(double.IsNaN(s.Pitch), $"tick {t}: at-rest channel wrongly frozen");
            Assert.False(double.IsNaN(s.Speed));
            Assert.Equal(60.0 + t, s.Speed, 5);
        }
    }

    [Fact]
    public void Without_ReGate_No_Source_Frozen_Behaviour_Preserved()
    {
        // R3 must NOT change the standalone/reader path: when no LiveReGate is passed,
        // an identical buffer across ticks keeps passing (old behaviour), because the
        // whole-struct re-gate is deliberately opt-in per source.
        var buf = new byte[0x1000 + 0x1000];
        Encode(buf, "Speed", 150.0f);
        var source = Source(buf, null);

        for (var t = 0; t < 8; t++)
        {
            var s = source.Sample(t);          // buffer never mutated
            Assert.Equal(150.0, s.Speed, 5);   // stays plausible, never NaN
            Assert.Equal(150.0, s.Speed, 5);
        }
    }
}