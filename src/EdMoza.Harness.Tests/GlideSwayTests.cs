// t_a5017a23: GLIDE SWAY FFB voice. MOZA has no glide force and glide is violent
// in-game; the operator wants a SUBTLE DIRECTIONAL SWAY on the stick during the
// glide descent — the hyperspace-turbulence character (low-frequency sway), NOT a
// hard bump, and NOT firing in normal supercruise or normal flight.
//
// Discriminator decision (the "hard problem" resolved): glide has NO clean journal
// event, but ED exposes an authoritative Odyssey Status flag — `Flags2` bit 12
// `Glide Mode` (FLIGHT-STATE-HAPTIC-REFERENCE.md S16) — set ONLY while the ship is
// actually in the glide descent. That flag is THE trigger: it is read live from
// Status.json alongside the existing `Flags` field and surfaced as a `GlideMode`
// flag transition into a dedicated GlideStateTracker. No altitude heuristic, no
// journal guess, no telemetry inference — so it cannot false-fire outside glide.
//
// The speed at which the sway is cued: engage a continuous oscillating voice on its
// own FFB block (like the Surge/translation voices), gated by GlideState.Gliding,
// with an attack/decay envelope so entry/exit eases instead of snapping.

using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Harness.Telemetry;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

// ------------------------------------------------------------------ discriminator
public class GlideStateTrackerTests
{
    [Fact]
    public void Default_Is_Unknown()
    {
        Assert.Equal(GlideState.Unknown, new GlideStateTracker().Current);
    }

    [Fact]
    public void GlideMode_ON_Enters_Gliding()
    {
        var t = new GlideStateTracker();
        t.HandleFlagTransition("GlideMode", on: true);
        Assert.Equal(GlideState.Gliding, t.Current);
    }

    [Fact]
    public void GlideMode_OFF_Leaves_Gliding()
    {
        var t = new GlideStateTracker();
        t.HandleFlagTransition("GlideMode", on: true);
        t.HandleFlagTransition("GlideMode", on: false);
        Assert.Equal(GlideState.NotGliding, t.Current);
    }

    [Fact]
    public void Unrelated_Flag_Never_Toggles_Glide()
    {
        // The glide is defined ONLY by the authoritative GlideMode flag — no other
        // Status flag or journal heuristic may put us "in glide" (no false fires).
        var t = new GlideStateTracker();
        t.HandleFlagTransition("Overheating", on: true);
        t.HandleFlagTransition("FsdCharging", on: true);
        t.HandleFlagTransition("Supercruise", on: true);
        Assert.Equal(GlideState.Unknown, t.Current);
        // A suppression must also never silently leave glide.
        t.HandleFlagTransition("GlideMode", on: true);
        t.HandleFlagTransition("Overheating", on: false);
        Assert.Equal(GlideState.Gliding, t.Current);
    }

    [Fact]
    public void Null_Is_Ignored()
    {
        var t = new GlideStateTracker();
        t.HandleFlagTransition(null!, on: true);
        t.HandleFlagTransition("", on: true);
        Assert.Equal(GlideState.Unknown, t.Current);
    }
}

public class GlideFlagBitsTests
{
    [Fact]
    public void Registry2_Defines_GlideMode_At_Bit_12()
    {
        // Odyssey Status.json `Flags2` bit 12 = Glide Mode (reference doc S16).
        var glide = FlagBits.Registry2.First(r2 => r2.Name == "GlideMode");
        Assert.Equal(12, glide.Bit);
    }

    [Fact]
    public void Expand2_Maps_Bit_12_To_GlideMode()
    {
        var flags = FlagBits.Expand2(1L << 12);
        Assert.True(flags["GlideMode"]);
        Assert.False(FlagBits.Expand2(0)["GlideMode"]);
    }

    [Fact]
    public void GlideMode_Name_Is_In_AllNames()
    {
        Assert.Contains("GlideMode", FlagBits.AllNames);
        // Flags and Flags2 names are globally unique (no collision when merged);
        // AllNames carries BOTH fields (t_b3e5a391 expanded the confirmed Flags2 set).
        Assert.Equal(FlagBits.Registry.Count + FlagBits.Registry2.Count, FlagBits.AllNames.Count);
    }
}

// --------------------------------------------------- status monitor Flags2 feed
public class StatusMonitorGlideModeTests
{
    private static string MakeDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-gs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void WriteStatus(string dir, long flags, long flags2)
    {
        var p = Path.Combine(dir, "Status.json");
        File.WriteAllText(p, $"{{\"event\":\"Status\",\"Flags\":{flags},\"Flags2\":{flags2}}}");
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddSeconds(1));
    }

    [Fact]
    public void Baseline_Read_With_GlideMode_On_Puts_It_In_Snapshot()
    {
        var dir = MakeDir();
        try
        {
            WriteStatus(dir, 0, 1L << 12);   // already mid-glide on first read
            var m = new StatusMonitor(Path.Combine(dir, "Status.json"));
            m.PollOnce();
            Assert.True(m.Snapshot!.Flags["GlideMode"]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void GlideMode_ON_OFF_Emits_Flag_Transitions()
    {
        var dir = MakeDir();
        try
        {
            string path = Path.Combine(dir, "Status.json");
            WriteStatus(dir, 0, 0);          // baseline: not gliding
            var m = new StatusMonitor(path);
            m.PollOnce();

            WriteStatus(dir, 0, 1L << 12);   // glide entry
            var on = m.PollOnce();
            Assert.Contains(on, tr => tr.Flag == "GlideMode" && tr.On);

            WriteStatus(dir, 0, 0);          // glide exit
            var off = m.PollOnce();
            Assert.Contains(off, tr => tr.Flag == "GlideMode" && !tr.On);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Missing_Flags2_Defaults_To_Not_Gliding()
    {
        // Horizons / older Status.json has no Flags2 field — must not error and
        // must not report glide (Expand2 defaults to all-off).
        var dir = MakeDir();
        try
        {
            string path = Path.Combine(dir, "Status.json");
            File.WriteAllText(path, "{\"event\":\"Status\",\"Flags\":1048576}");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(1));
            var m = new StatusMonitor(path);
            m.PollOnce();
            Assert.False(m.Snapshot!.Flags["GlideMode"]);

            // A full Flags-transition cycle still works with no Flags2 present.
            File.WriteAllText(path, "{\"event\":\"Status\",\"Flags\":1048576}");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            var noGlide = m.PollOnce();
            Assert.DoesNotContain(noGlide, tr => tr.Flag == "GlideMode");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

// ------------------------------------------------------------- sway generator
public class GlideSwayGeneratorTests
{
    [Fact]
    public void No_Force_In_Normal_Flight_Or_Supercruise()
    {
        // Gated: while NOT gliding (normal flight / supercruise / approach), the
        // sway must be exactly silent no matter how the clock advances.
        var g = new GlideSwayGenerator(GlideSwayConfig.Defaults());
        var clock = new StepClock(0.016);
        for (int i = 0; i < 500; i++)
            Assert.Equal(0.0, g.Step(GlideState.NotGliding, clock.Next()));
        Assert.Equal(0.0, g.Step(GlideState.Unknown, clock.Next()));
    }

    [Fact]
    public void Glide_Engages_A_Directional_Low_Freq_Sway()
    {
        // During glide the output ramps in, oscillates above a floor (never
        // releases), stays bounded by the amplitude, and swings in BOTH directions
        // (the "directional sway"), staying within the configured amplitude.
        var cfg = GlideSwayConfig.Defaults(); // Amplitude 0.30, 0.5 Hz
        var g = new GlideSwayGenerator(cfg);
        var clock = new StepClock(0.016);

        var samples = new List<double>();
        for (int i = 0; i < 350; i++)   // ~5.6s of glide -> several full cycles
            samples.Add(g.Step(GlideState.Gliding, clock.Next()));

        double max = samples.Max(x => System.Math.Abs(x));
        double minAbs = samples.Skip(80).Min(x => System.Math.Abs(x));   // after attack settles
        Assert.True(max > 0.20, $"sway must reach near the 0.30 amplitude; max={max:F3}");
        Assert.True(max <= cfg.Amplitude + 1e-9, $"bounded by amplitude; max={max:F3}");
        Assert.True(minAbs >= 0.015, $"sway must stay engaged (no zero-crossing release); min={minAbs:F4}");
        Assert.True(samples.Any(x => x < 0.0) && samples.Any(x => x > 0.0),
            "sway must reverse direction over the glide (directional, not a one-way pull)");

        // First engage tick is near-silent (attack), not a hard full-amplitude bump.
        Assert.True(System.Math.Abs(samples[0]) < 0.05, "entry must ease in, not snap to full force");
    }

    [Fact]
    public void Entry_Ramps_In_And_Exit_Decays_To_Silence()
    {
        var g = new GlideSwayGenerator(new GlideSwayConfig(
            Enabled: true, Amplitude: 0.30, FrequencyHz: 0.5, Axis: "y",
            AttackMs: 800, DecayMs: 600));
        var clock = new StepClock(0.050);

        // Enter glide, ramp up.
        var peak = 0.0;
        for (int i = 0; i < 60; i++)
            peak = System.Math.Max(peak, System.Math.Abs(g.Step(GlideState.Gliding, clock.Next())));
        Assert.True(peak > 0.25, "sustained glide must reach near full amplitude");

        // Leave glide -> must ease out to EXACT silence, then stay silent.
        double last = double.NaN;
        for (int i = 0; i < 80; i++)
            last = g.Step(GlideState.NotGliding, clock.Next());
        Assert.Equal(0.0, last);
        for (int i = 0; i < 50; i++)
            Assert.Equal(0.0, g.Step(GlideState.NotGliding, clock.Next()));
    }

    [Fact]
    public void Disabled_Config_Is_Always_Silent()
    {
        var g = new GlideSwayGenerator(new GlideSwayConfig(
            Enabled: false, Amplitude: 0.30, FrequencyHz: 0.5, Axis: "y",
            AttackMs: 0, DecayMs: 0));
        var clock = new StepClock(0.016);
        for (int i = 0; i < 50; i++)
            Assert.Equal(0.0, g.Step(GlideState.Gliding, clock.Next()));
    }

    [Fact]
    public void Output_Is_Bounded_To_Unit()
    {
        // Extreme amplitude must still clamp to [-1, 1].
        var g = new GlideSwayGenerator(new GlideSwayConfig(
            Enabled: true, Amplitude: 2.0, FrequencyHz: 0.5, Axis: "y",
            AttackMs: 0, DecayMs: 0));
        var clock = new StepClock(0.016);
        for (int i = 0; i < 120; i++)
        {
            double m = g.Step(GlideState.Gliding, clock.Next());
            Assert.True(m >= -1.0 && m <= 1.0, $"sway out of range: {m}");
        }
    }
}

// ------------------------------------------------- memory-bridge wiring (gated)
public class MemoryBridgeGlideSwayTests
{
    [Fact]
    public void Gliding_Tick_Engages_Its_Own_Sway_Block_And_Never_Releases()
    {
        var cfg = new MemoryRuntimeConfig(
            true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 1.0, 1.0, 1.0, 1.0, 0, 0),
            GlideSway: GlideSwayConfig.Defaults());
        var engine = new EffectEngine(() => 100.0);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var src = new ReplayMotionSource(new[] { MemoryWireFixtures.Sample(0.0, 0.0) });
        var log = new EventLog();
        var clock = new StepClock(0.016);

        GlideState glideState = GlideState.NotGliding;
        var bridge = new MemoryBridge(engine, log, src, cfg, () => clock.Next(),
            glideState: () => glideState);

        // Not gliding first.
        for (int i = 0; i < 10; i++) bridge.Tick();
        Assert.Empty(signals.Where(s => s.EffectName == "__glide_sway"));

        // Enter glide: the sway engages on its OWN block and holds (no release).
        glideState = GlideState.Gliding;
        for (int i = 0; i < 40; i++) bridge.Tick();
        Assert.Contains(signals, s => s.EffectName == "__glide_sway" && s.Operation == "start");
        Assert.Contains(signals, s => s.EffectName == "__glide_sway" && s.Operation == "send");
        Assert.DoesNotContain(signals, s => s.EffectName == "__glide_sway"
            && s.Operation == "release");
        // A separate source kind marks it as a translation voice, not the atmo/surge lane.
        var start = signals.First(s => s.EffectName == "__glide_sway" && s.Operation == "start");
        Assert.Equal("constant", start.EffectType);   // directional push, not a texture buzz
        bridge.Dispose();
    }

    [Fact]
    public void Leaving_Glide_Releases_The_Sway()
    {
        var cfg = new MemoryRuntimeConfig(
            true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 1.0, 1.0, 1.0, 1.0, 0, 0),
            GlideSway: GlideSwayConfig.Defaults());
        var engine = new EffectEngine(() => 100.0);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var src = new ReplayMotionSource(new[] { MemoryWireFixtures.Sample(0.0, 0.0) });
        var log = new EventLog();
        var clock = new StepClock(0.016);

        GlideState glideState = GlideState.Gliding;
        var bridge = new MemoryBridge(engine, log, src, cfg, () => clock.Next(),
            glideState: () => glideState);
        for (int i = 0; i < 40; i++) bridge.Tick();
        Assert.Contains(signals, s => s.EffectName == "__glide_sway" && s.Operation == "start");

        glideState = GlideState.NotGliding;
        for (int i = 0; i < 120; i++) bridge.Tick();   // outlive the decay envelope
        Assert.Contains(signals, s => s.EffectName == "__glide_sway" && s.Operation == "release");
        bridge.Dispose();
    }

    [Fact]
    public void No_Glide_Sway_When_Config_Absent()
    {
        // Null GlideSway config (backward compatible) -> the sway lane never emits.
        var cfg = new MemoryRuntimeConfig(
            true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: EdMoza.Harness.Engine.MotionTranslationConfig.Off());
        var engine = new EffectEngine(() => 100.0);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var src = new ReplayMotionSource(new[] { MemoryWireFixtures.Sample(0.0, 0.0) });
        var bridge = new MemoryBridge(engine, new EventLog(), src, cfg,
            () => 0.0, glideState: () => GlideState.Gliding);
        for (int i = 0; i < 40; i++) bridge.Tick();
        Assert.DoesNotContain(signals, s => s.EffectName == "__glide_sway");
        bridge.Dispose();
    }

    [Fact]
    public void Thrust_Voice_Still_Fires_While_Gliding()
    {
        // Regression: the glide sway must not suppress or displace the 360 thrust G-pull.
        // Drives an advancing clock + a scripted boost maneuver (surge spike) exactly
        // like the canonical translation test, while gliding, and asserts BOTH voices
        // engage on their own blocks.
        var cfg = new MemoryRuntimeConfig(
            true, "EliteDangerous64", "wagnard-xml", "", 30,
            MemoryForceConfig.Defaults(),
            Atmosphere: AtmosphereForceConfig.Off(),
            Translation: MotionTranslationConfig.Defaults(),
            GlideSway: GlideSwayConfig.Defaults());
        var engine = new EffectEngine(() => 100.0);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var samples = new List<MemorySample>();
        int tick = 0;
        for (int i = 0; i < 20; i++)   // cruise
            samples.Add(TranslationFixtures.Sample(tick++ * 0.016, surge: 0.05, sway: 0.02, heave: 0.01, speed: 200));
        for (int i = 0; i < 10; i++)   // boost spike
            samples.Add(TranslationFixtures.Sample(tick++ * 0.016, surge: 1.5, sway: 0.05, heave: 0.05, speed: 250));
        for (int i = 0; i < 20; i++)   // settle
            samples.Add(TranslationFixtures.Sample(tick++ * 0.016, surge: 0.04, sway: 0.01, heave: 0.0, speed: 180));
        var src = new ReplayMotionSource(samples);
        var bridgeClock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, new EventLog(), src, cfg,
            () => bridgeClock.Next(), glideState: () => GlideState.Gliding);
        for (int i = 0; i < samples.Count; i++) bridge.Tick();
        Assert.Contains(signals, s => s.EffectName == "__mem_thrust_y" && s.Operation == "start");
        Assert.Contains(signals, s => s.EffectName == "__glide_sway" && s.Operation == "start");
        bridge.Dispose();
    }
}