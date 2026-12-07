// M3-MEM-WIRE + t_c58e1c60 + t_360thrust: headless acceptance tests for the MOZA FFB
// translation layer — the unified 360 surge+sway THRUST voice expressed as TWO
// INDEPENDENT AXIS FORCES (Y=surge forward/back, X=sway left/right) that the AB6
// composites into the correct diagonal (ffb-couple verified 2026-10-16). Driven
// through the SAME zero-hardware ReplayMotionSource + StepClock conventions as
// MemoryWireTests. No game, no stick.
//
// Custom multi-voice configs (Surge/Sway/Heave channels) are still supported by the
// per-channel conditioning path; the DEFAULT recipe is the single unified thrust voice.

using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

/// <summary>Shared multi-axis sample builder for the translation-layer tests.</summary>
public class TranslationFixtures
{
    public static MemorySample Sample(double t, double surge = 0.0, double sway = 0.0,
        double heave = 0.0, double speed = 0.0)
        => new MemorySample(t, VehicleMode.Ship, speed, surge, sway, heave, 0.0, 0.0, 0.0);
}

/// <summary>The translation config + translator: the unified 360 thrust voice (t_360thrust).</summary>
public class MotionTranslatorTests
{
    private static MotionTranslationConfig Cfg()
        => MotionTranslationConfig.Defaults();

    // The thrust voice expands to TWO axis forces on separate blocks.
    private static TranslatedVoice Y(MotionTranslation tr)
        => tr.Voices.Single(v => v.EffectName == "__mem_thrust_y");
    private static TranslatedVoice X(MotionTranslation tr)
        => tr.Voices.Single(v => v.EffectName == "__mem_thrust_x");

    private static MotionTranslator Translator(MotionTranslationConfig? cfg = null)
        => new(cfg ?? Cfg());

    [Fact]
    public void Defaults_Is_A_Single_Unified_Thrust_Voice()
    {
        var cfg = Cfg();
        Assert.True(cfg.Enabled);
        Assert.Single(cfg.Voices);
        var voice = cfg.Voices[0];
        Assert.Equal("Thrust", voice.Channel);
        Assert.Equal("constant", voice.EffectType);   // constant G-pull per axis
        Assert.Equal("both", voice.Axis);
        Assert.Equal("__mem_thrust", voice.EffectName);
        // Surge calibration: MagnitudeScale 0.7 / MaxForce 0.85 (proven high-accel
        // punch on the stick); 0.15 G per-axis gate keeps idle flight silent.
        Assert.Equal(0.15, voice.Threshold);
        Assert.Equal(0.7, voice.MagnitudeScale);
        Assert.Equal(0.85, voice.MaxForce);
        // Single source: the legacy separate heave / surge / sway sines are GONE.
        Assert.DoesNotContain(cfg.Voices, v => v.Channel == "Heave");
        Assert.DoesNotContain(cfg.Voices, v => v.Channel == "Surge");
        Assert.DoesNotContain(cfg.Voices, v => v.Channel == "Sway");
    }

    [Fact]
    public void Disabled_Layer_Returns_Empty()
    {
        var t = Translator(MotionTranslationConfig.Off());
        var tr = t.Step(TranslationFixtures.Sample(1.0, surge: 2.0, sway: 1.0), 1.0);
        Assert.Empty(tr.Voices);
        Assert.True(tr.IsSilent);
    }

    [Fact]
    public void Below_Threshold_Is_Silent()
    {
        // Per-axis gate 0.15 G — idle drift must not engage the stick.
        var t = Translator();
        var tr = t.Step(TranslationFixtures.Sample(1.0, surge: 0.05, sway: 0.05), 1.0);
        Assert.True(Y(tr).IsSilent);
        Assert.True(X(tr).IsSilent);
        Assert.True(tr.IsSilent);
    }

    [Fact]
    public void NaN_Channel_And_No_Signal_Are_Silent()
    {
        var t = Translator();
        var nan = t.Step(TranslationFixtures.Sample(1.0, surge: 0.0 / 0.0, sway: 0.0 / 0.0), 1.0);
        Assert.True(nan.IsSilent);
        Assert.True(t.Step(null, 1.0).IsSilent);
    }

    [Fact]
    public void Thrust_Produces_Smooth_Sustained_Push_Bounded_To_Ceiling()
    {
        var cfg = Cfg();
        var c = Translator(cfg);
        var clock = new StepClock(0.016);
        // surge=3 => Y axis magnitude scaled 0.7 & capped 0.85; sway=0 => X silent.
        TranslatedVoice v = Y(c.Step(TranslationFixtures.Sample(1.0, surge: 3.0), clock.Next()));
        for (int i = 0; i < 40; i++)
            v = Y(c.Step(TranslationFixtures.Sample(1.0, surge: 3.0), clock.Next()));
        Assert.True(v.Engaged);
        Assert.Equal("constant", v.EffectType);
        Assert.True(v.Magnitude > 0.0);
        Assert.True(v.Magnitude <= cfg.Voices[0].MaxForce + 1e-9);
    }

    [Fact]
    public void Thrust_Extreme_Input_Never_Exceeds_Cap_Per_Axis()
    {
        // surge=100, sway=100 => each axis clamps to its own 1 G => scaled 5.0* => cap 0.40.
        var cfg = new MotionTranslationConfig(true, 1.0, new[]
        {
            new TranslationVoiceConfig(true, "Thrust", "constant", "both", 0.0, 5.0, 0.40, 1.0, 1.0, 1.0, 50, 100),
        });
        var c = Translator(cfg);
        var clock = new StepClock(0.016);
        TranslatedVoice v = Y(c.Step(TranslationFixtures.Sample(1.0, surge: 100.0, sway: 100.0), clock.Next()));
        for (int i = 0; i < 60; i++)
            v = Y(c.Step(TranslationFixtures.Sample(1.0, surge: 100.0, sway: 100.0), clock.Next()));
        Assert.True(v.Magnitude <= 0.40 + 1e-9);
        Assert.True(v.Magnitude >= 0.0);
    }

    [Fact]
    public void Y_Axis_Follows_Surge_Polarity_And_X_Axis_Follows_Sway()
    {
        var c = Translator();
        var clock = new StepClock(0.016);
        for (int i = 0; i < 5; i++)   // allow envelopes to settle
            _ = c.Step(TranslationFixtures.Sample(1.0, surge: 0.8, sway: 0.8), clock.Next());
        var tr = c.Step(TranslationFixtures.Sample(1.0, surge: 0.8, sway: 0.8), clock.Next());
        var y = Y(tr);
        var x = X(tr);
        // Y (surge): accel fwd -> push BACK(18000); axis "y", single-Y enable.
        Assert.Equal("y", y.Axis);
        Assert.Equal(18000, y.DirectionY);
        Assert.Equal(0, y.DirectionX);
        Assert.Equal(ThrustVector.EnableAxisY, ThrustVector.EnableBitsFor(y.Axis));
        // X (sway): drift right -> push LEFT(9000); axis "x", single-X enable.
        Assert.Equal("x", x.Axis);
        Assert.Equal(9000, x.DirectionX);
        Assert.Equal(0, x.DirectionY);
        Assert.Equal(ThrustVector.EnableAxisX, ThrustVector.EnableBitsFor(x.Axis));
        // Both axes engaged simultaneously = a composite diagonal (continuous 360).
        Assert.True(y.Engaged);
        Assert.True(x.Engaged);
    }

    [Fact]
    public void Braking_Drives_Y_Forward_And_Drift_Left_Drives_X_Right()
    {
        var c = Translator();
        var clock = new StepClock(0.016);
        for (int i = 0; i < 5; i++)
            _ = c.Step(TranslationFixtures.Sample(1.0, surge: -0.8, sway: -0.8), clock.Next());
        var tr = c.Step(TranslationFixtures.Sample(1.0, surge: -0.8, sway: -0.8), clock.Next());
        Assert.Equal(0, Y(tr).DirectionY);      // braking -> push FWD
        Assert.Equal(27000, X(tr).DirectionX);  // drift left -> push RIGHT
    }

    [Fact]
    public void Master_Gain_Scales_Thrust_And_Keeps_Bounded()
    {
        var full = Translator(new MotionTranslationConfig(true, 1.0, MotionTranslationConfig.Defaults().Voices));
        var half = Translator(new MotionTranslationConfig(true, 0.5, MotionTranslationConfig.Defaults().Voices));
        var clock = new StepClock(0.016);
        TranslatedVoice f = Y(full.Step(TranslationFixtures.Sample(1.0, surge: 2.0), clock.Next()));
        TranslatedVoice h = Y(half.Step(TranslationFixtures.Sample(1.0, surge: 2.0), clock.Next()));
        for (int i = 0; i < 40; i++)
        {
            f = Y(full.Step(TranslationFixtures.Sample(1.0, surge: 2.0), clock.Next()));
            h = Y(half.Step(TranslationFixtures.Sample(1.0, surge: 2.0), clock.Next()));
        }
        Assert.True(h.Magnitude < f.Magnitude);
        Assert.True(h.Magnitude <= 0.50 + 1e-9);   // ~half the 0.85 ceiling
    }

    [Fact]
    public void Envelope_Attack_Ramps_In_From_Zero()
    {
        var cfg = new MotionTranslationConfig(true, 1.0, new[]
        {
            new TranslationVoiceConfig(true, "Thrust", "constant", "both", 0.0, 1.0, 0.40, 1.0, 1.0, 0.30, 600, 100),
        });
        var c = Translator(cfg);
        var clock = new StepClock(0.016);
        TranslatedVoice v0 = Y(c.Step(TranslationFixtures.Sample(1.0, surge: 3.0), clock.Next()));
        Assert.True(v0.Magnitude < 0.05, $"first engaged sample should ramp, got {v0.Magnitude}");
        TranslatedVoice v = v0;
        for (int i = 0; i < 60; i++)
            v = Y(c.Step(TranslationFixtures.Sample(1.0, surge: 3.0), clock.Next()));
        Assert.True(v.Magnitude > v0.Magnitude);
        Assert.True(v.Magnitude <= 0.40 + 1e-9);
    }

    [Fact]
    public void Quiet_Channel_Decays_To_Silence_And_Never_Goes_Negative()
    {
        var t = Translator();
        var clock = new StepClock(0.016);
        TranslatedVoice v = Y(t.Step(TranslationFixtures.Sample(1.0, surge: 2.0), clock.Next()));
        for (int i = 0; i < 30; i++)
            v = Y(t.Step(TranslationFixtures.Sample(1.0, surge: 2.0), clock.Next()));
        Assert.True(v.Engaged);
        for (int i = 0; i < 80; i++)
            v = Y(t.Step(TranslationFixtures.Sample(1.0, surge: 0.0), clock.Next()));
        Assert.True(v.IsSilent);
        Assert.True(v.Magnitude == 0.0);
        Assert.True(v.Magnitude >= 0.0);
    }

    [Fact]
    public void Reset_Clears_Envelope_State()
    {
        var t = Translator();
        var clock = new StepClock(0.016);
        for (int i = 0; i < 30; i++)
            t.Step(TranslationFixtures.Sample(1.0, surge: 2.0, sway: 0.5), clock.Next());
        t.Reset();
        var tr = t.Step(TranslationFixtures.Sample(1.0, surge: 2.0), clock.Next());
        Assert.True(Y(tr).Magnitude < 0.2);   // fresh envelope ramps again
        Assert.True(X(tr).Magnitude < 0.2);
    }

    [Fact]
    public void Disabled_Voice_Is_Silent()
    {
        var voices = new[]
        {
            new TranslationVoiceConfig(false, "Thrust", "constant", "both", 0.0, 1.0, 0.40, 1.0, 1.0, 1.0, 0, 0),
        };
        var t = Translator(new MotionTranslationConfig(true, 1.0, voices));
        var clock = new StepClock(0.016);
        var tr = t.Step(TranslationFixtures.Sample(1.0, surge: 2.0, sway: 0.5), clock.Next());
        Assert.True(Y(tr).IsSilent);
        Assert.True(X(tr).IsSilent);
    }
}

/// <summary>The engine emitter: the thrust axis voices carry their direction (t_360thrust).</summary>
public class EffectEngineTranslationTests
{
    private static EffectEngine Engine() => new(() => 100.0);

    [Fact]
    public void HandleTranslationForce_Emits_Register_And_Start_With_Voice_Type()
    {
        var e = Engine();
        var sigs = new List<Signal>();
        e.Subscribe(s => sigs.Add(s));
        var start = e.HandleTranslationForce("__mem_thrust_y", "constant", 0.4, "y", "__mem_thrust_y", 100.0);
        Assert.NotNull(start);
        Assert.Equal("start", start!.Operation);
        Assert.Equal("constant", start.EffectType);
        Assert.Equal("__mem_thrust_y", start.EffectName);
        Assert.Contains(sigs, s => s.Operation == "register");
        Assert.Equal(3, e.TotalSignals);
    }

    [Fact]
    public void Send_Signal_Carries_The_PerAxis_Direction_Corner()
    {
        // The wire send for the Y thrust axis must carry its directionY (surge polarity).
        var e = Engine();
        var sigs = new List<Signal>();
        e.Subscribe(s => sigs.Add(s));
        e.HandleTranslationForce("__mem_thrust_y", "constant", 0.4, "y", "__mem_thrust_y", 100.0,
            directionX: 0, directionY: 18000);
        var send = sigs.First(s => s.Operation == "send" && s.EffectName == "__mem_thrust_y");
        Assert.Equal(18000, send.DirectionY);
        Assert.Equal(0, send.DirectionX);
    }

    [Fact]
    public void Each_Axis_Voice_Is_Its_Own_Block_No_Double_Fire()
    {
        // Y and X thrust voices are distinct logical ids => distinct blocks.
        var e = Engine();
        e.HandleTranslationForce("__mem_thrust_y", "constant", 0.4, "y", "__mem_thrust_y", 100.0);
        e.HandleTranslationForce("__mem_thrust_x", "constant", 0.3, "x", "__mem_thrust_x", 100.0);
        var blocks = e.ActiveBlocks();
        Assert.Equal(2, blocks.Count);
        Assert.NotEqual(blocks["__mem_thrust_y"], blocks["__mem_thrust_x"]);
    }

    [Fact]
    public void Release_Emits_Release_For_The_Voice_Block()
    {
        var e = Engine();
        var sigs = new List<Signal>();
        e.Subscribe(s => sigs.Add(s));
        e.HandleTranslationForce("__mem_thrust_y", "constant", 0.4, "y", "__mem_thrust_y", 100.0);
        var rel = e.HandleTranslationForce("__mem_thrust_y", "constant", 0.0, "y", "__mem_thrust_y", 100.0);
        Assert.NotNull(rel);
        Assert.Equal("release", rel!.Operation);
        Assert.Equal(0.0, rel.Magnitude);
        Assert.Empty(e.ActiveBlocks());
        Assert.Contains(sigs, s => s.Operation == "start" && s.EffectName == "__mem_thrust_y");
        Assert.Contains(sigs, s => s.Operation == "release" && s.EffectName == "__mem_thrust_y");
    }
}

/// <summary>Full bridge: replay captured telemetry through translation -> engine (t_360thrust).</summary>
public class MemoryBridgeTranslationTests
{
    private static MemoryRuntimeConfig Config(bool translationArmed = true)
        => new(
            true, "EliteDangerous64", "wagnard-xml", "", 30,
            MemoryForceConfig.Defaults(),
            SurvivorBases: null,
            Atmosphere: AtmosphereForceConfig.Off(),
            Translation: translationArmed ? MotionTranslationConfig.Defaults() : null);

    [Fact]
    public void Captured_Flight_Produces_Bounded_Well_Conditioned_Thrust()
    {
        // Scripted 'captured flight': cruise (low G) -> boost (surge spike) ->
        // banked turn (surge+sway) -> settle. MUST stay bounded [0,1], NaN-free,
        // and engage BOTH thrust axis voices without double-firing blocks.
        var engine = new EffectEngine(() => 100.0);
        var sigs = new List<Signal>();
        engine.Subscribe(s => sigs.Add(s));

        var samples = new List<MemorySample>();
        int tick = 0;
        for (int i = 0; i < 40; i++)  // cruise, gentle
            samples.Add(TranslationFixtures.Sample(tick++ * 0.016, surge: 0.05, sway: 0.02, heave: 0.01, speed: 200));
        for (int i = 0; i < 30; i++)  // boost / acceleration
            samples.Add(TranslationFixtures.Sample(tick++ * 0.016, surge: 1.5, sway: 0.05, heave: 0.05, speed: 250));
        for (int i = 0; i < 30; i++)  // hard banking
            samples.Add(TranslationFixtures.Sample(tick++ * 0.016, surge: 0.8, sway: 1.2, heave: 0.9, speed: 240));
        for (int i = 0; i < 40; i++)  // settle back to gentle cruise
            samples.Add(TranslationFixtures.Sample(tick++ * 0.016, surge: 0.04, sway: 0.01, heave: 0.0, speed: 180));

        var src = new ReplayMotionSource(samples);
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, log, src, Config(translationArmed: true), () => clock.Next());

        int count = samples.Count;
        for (int i = 0; i < count; i++) bridge.Tick();

        // Every emitted magnitude is bounded [0,1] & finite.
        foreach (var s in sigs)
        {
            Assert.True(s.Magnitude >= 0.0 && s.Magnitude <= 1.0, $"out-of-range mag {s.Magnitude} on {s.Operation} {s.EffectName}");
            Assert.False(double.IsNaN(s.Magnitude));
            Assert.False(double.IsInfinity(s.Magnitude));
        }

        // Both thrust axis voices engaged; NO legacy surge/sway/heave voices.
        var thrustYEngaged = sigs.Any(s => s.EffectName == "__mem_thrust_y" && s.Operation == "start");
        var thrustXEngaged = sigs.Any(s => s.EffectName == "__mem_thrust_x" && s.Operation == "start");
        Assert.True(thrustYEngaged, "thrust Y (surge) voice never engaged during the flight");
        Assert.True(thrustXEngaged, "thrust X (sway) voice never engaged during the flight");
        Assert.Empty(sigs.Where(s => s.EffectName.StartsWith("__mem_surge") || s.EffectName.StartsWith("__mem_sway") || s.EffectName.StartsWith("__mem_heave")));
        Assert.Equal("constant", sigs.First(s => s.EffectName == "__mem_thrust_y").EffectType);
        Assert.Equal("constant", sigs.First(s => s.EffectName == "__mem_thrust_x").EffectType);

        // Ceiling: boost/FSD output full punch, capped at 0.85 per axis.
        Assert.True(sigs.Where(s => s.EffectName.StartsWith("__mem_thrust") && s.Magnitude > 0).All(s => s.Magnitude <= 0.85 + 1e-9));

        // The multi-axis readout is populated (Y + X) and bounded.
        var last = bridge.LastTranslation;
        Assert.True(last.Voices.Count >= 2);
        Assert.True(last.Voices.All(v => v.Magnitude <= 1.0));

        bridge.Dispose();
    }

    [Fact]
    public void No_Translation_Config_Preserves_Single_Channel_Damper_Path()
    {
        var engine = new EffectEngine(() => 100.0);
        var src = new ReplayMotionSource(new[]
        {
            TranslationFixtures.Sample(0.0, surge: 1.0),
            TranslationFixtures.Sample(0.016, surge: 1.0),
            TranslationFixtures.Sample(0.032, surge: 1.0),
        });
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, log, src, Config(translationArmed: false), () => clock.Next());
        for (int i = 0; i < 3; i++) bridge.Tick();
        Assert.Empty(engine.ActiveBlocks().Keys.Where(k => k.StartsWith("__mem_thrust")));
        Assert.Empty(bridge.LastTranslation.Voices);
        bridge.Dispose();
    }

    [Fact]
    public void Docked_Game_State_Nulls_Translation_Before_Conditioning()
    {
        // t_f8ea1ddd gate applies to the translation layer too: a provable AtRest verdict
        // nulls the sample, so a frozen non-zero leaf cannot drive a constant G-pull.
        var engine = new EffectEngine(() => 100.0);
        var sigs = new List<Signal>();
        engine.Subscribe(s => sigs.Add(s));
        var src = new ReplayMotionSource(new[]
        {
            TranslationFixtures.Sample(0.0, surge: 3.0),
            TranslationFixtures.Sample(0.016, surge: 3.0),
        });
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = new MemoryBridge(engine, log, src, Config(true), () => clock.Next(),
            gameState: () => FlightRegime.AtRest);
        for (int i = 0; i < 2; i++) bridge.Tick();
        Assert.DoesNotContain(sigs, s => s.EffectName.StartsWith("__mem_thrust") && s.Operation == "start");
        bridge.Dispose();
    }
}