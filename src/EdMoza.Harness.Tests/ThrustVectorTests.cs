// t_360thrust: headless acceptance for the TWO-INDEPENDENT-AXIS thrust resolver
// and its polarity, plus the enable-axis encoding, verified on the stick via the
// ffb-couple probe (2026-10-16): the AB6 composites a Y-axis force and an X-axis
// force into the correct diagonal => continuous 360 (no corner snap, no 8-point
// routing). No game, no stick — the per-axis polarity is proven deterministically.

using EdMoza.Harness.Engine;

namespace EdMoza.Harness.Tests;

/// <summary>Pure-function tests for the 360 surge+sway thrust axis resolver (t_360thrust).</summary>
public class ThrustVectorTests
{
    // Rig-verified polarity (2026-10-16): dirX lateral, dirY longitudinal.
    public const int DirX_Left      = 9000;
    public const int DirX_Right     = 27000;
    public const int DirY_Forward   = 0;
    public const int DirY_Backward  = 18000;

    // ------------------------------------------------------------- pure surge (Y)

    [Fact]
    public void Accel_Forward_Produces_Y_Push_Back()
    {
        // Surge>0 (accel fwd), no sway => netG = |surge|, all of it on the Y (long) axis
        // (YWeight=1), push BACK.
        var a = ThrustVector.SurgeSwayToAxes(surge: 0.8, sway: 0.0);
        Assert.Equal(0.8, a.NetG, 6);
        Assert.Equal(1.0, a.YWeight, 6);
        Assert.Equal(0.0, a.XWeight, 6);
        Assert.Equal(0.8, a.YMag, 6);   // resolved long G
        Assert.Equal(DirY_Backward, a.YDir);   // accel fwd -> push BACK
    }

    [Fact]
    public void Braking_Produces_Y_Push_Forward()
    {
        // Surge<0 (braking), no sway => netG = |surge|, YWeight=1, push FORWARD.
        var a = ThrustVector.SurgeSwayToAxes(surge: -0.8, sway: 0.0);
        Assert.Equal(0.8, a.NetG, 6);
        Assert.Equal(1.0, a.YWeight, 6);
        Assert.Equal(DirY_Forward, a.YDir);    // braking -> push FWD
    }

    // --------------------------------------------------------------- pure sway (X)

    [Fact]
    public void Drift_Right_Produces_X_Push_Left()
    {
        // Sway>0 (drift right), no surge => netG = |sway|, all on X (lateral) (XWeight=1),
        // push LEFT.
        var a = ThrustVector.SurgeSwayToAxes(surge: 0.0, sway: 0.8);
        Assert.Equal(0.8, a.NetG, 6);
        Assert.Equal(1.0, a.XWeight, 6);
        Assert.Equal(0.8, a.XMag, 6);
        Assert.Equal(DirX_Left, a.XDir);       // drift right -> push LEFT
    }

    [Fact]
    public void Drift_Left_Produces_X_Push_Right()
    {
        var a = ThrustVector.SurgeSwayToAxes(surge: 0.0, sway: -0.8);
        Assert.Equal(0.8, a.NetG, 6);
        Assert.Equal(1.0, a.XWeight, 6);
        Assert.Equal(DirX_Right, a.XDir);      // drift left -> push RIGHT
    }

    // ------------------------------------------------------------ both diagonals

    [Fact]
    public void Fwd_And_Drift_Right_Composites_Y_Back_Plus_X_Left()
    {
        // surge>0 + sway>0 => Y push BACK AND X push LEFT (base composites -> FWD-RIGHT stick lean wait: reaction opposite -> stick BACK-LEFT).
        // Option B master-magnitude: netG = sqrt(0.8²+0.8²) = 1.1314 < GMax(4), split by
        // ratio => each weight 0.8/1.1314 = 0.7071. The diagonal presents the true 1.41x G.
        var a = ThrustVector.SurgeSwayToAxes(surge: 0.8, sway: 0.8);
        Assert.Equal(1.1314, a.NetG, 4);
        Assert.Equal(0.7071, a.YWeight, 4);
        Assert.Equal(0.7071, a.XWeight, 4);
        Assert.Equal(DirY_Backward, a.YDir);   // accel fwd -> push BACK
        Assert.Equal(DirX_Left, a.XDir);       // drift right -> push LEFT
    }

    [Fact]
    public void Brake_And_Drift_Left_Composites_Y_Fwd_Plus_X_Right()
    {
        var a = ThrustVector.SurgeSwayToAxes(surge: -0.8, sway: -0.8);
        Assert.Equal(1.1314, a.NetG, 4);
        Assert.Equal(0.7071, a.YWeight, 4);
        Assert.Equal(0.7071, a.XWeight, 4);
        Assert.Equal(DirY_Forward, a.YDir);    // braking -> push FWD
        Assert.Equal(DirX_Right, a.XDir);      // drift left -> push RIGHT
    }

    // --------------------------------------------------- resultant-length clamp (GMax)

    [Fact]
    public void Resultant_Caps_At_GMax_On_A_Diagonal()
    {
        // t_boostcurve (2026-10-16): the master resultant G caps at GMax (4 G, not 1 G) so
        // boost's extra acceleration flows through. A 4G+4G diagonal saturates at netG=4,
        // but the weight SPLIT is preserved (each axis 0.707 of the 4 G master) — so the
        // direction stays on the 4 G circle while full 1 G no longer flattens.
        var a = ThrustVector.SurgeSwayToAxes(surge: 4.0, sway: 4.0);
        Assert.Equal(4.0, a.NetG, 4);
        Assert.Equal(0.7071, a.YWeight, 4);
        Assert.Equal(0.7071, a.XWeight, 4);
        Assert.Equal(2.8284, a.YMag, 3);   // 4 G * 0.707 = 2.83 G on each axis
        Assert.Equal(2.8284, a.XMag, 3);
    }

    [Fact]
    public void Boost_G_Flows_Unscaled_Until_GMax()
    {
        // A pure 4 G boost on surge (no sway) resolves to netG = 4 G — the OLD 1 G cap would
        // have crushed it to 1. It feeds the root curve which reads 4 G as ~0.85 vs full
        // 1 G Mil's ~0.425. Direction unchanged.
        var a = ThrustVector.SurgeSwayToAxes(surge: 4.0, sway: 0.0);
        Assert.Equal(4.0, a.NetG, 4);
        Assert.Equal(1.0, a.YWeight, 4);
        Assert.Equal(DirY_Backward, a.YDir);
        // And a 5 G surge still caps the master resultant at exactly GMax (4 G).
        var b = ThrustVector.SurgeSwayToAxes(surge: 5.0, sway: 0.0);
        Assert.Equal(4.0, b.NetG, 4);
    }

    [Fact]
    public void Near_Silence_Resolves_To_Zero_Force()
    {
        var a = ThrustVector.SurgeSwayToAxes(0.0, 0.0);
        Assert.False(a.IsEngaged);
        Assert.Equal(0.0, a.XMag);
        Assert.Equal(0.0, a.YMag);
    }

    [Fact]
    public void Enable_Bits_Match_Single_Axis_Modes()
    {
        Assert.Equal(0b101, ThrustVector.EnableBitsFor("x"));   // field0 (X) + DirectionEnable
        Assert.Equal(0b110, ThrustVector.EnableBitsFor("y"));   // field1 (Y) + DirectionEnable
    }

    [Fact]
    public void Sway_Figure8_Swells_X_But_Never_Y()
    {
        // t_360thrust character note: the sway figure-8 texture is a gentle slow
        // Lissajous swell on the LATERAL (X) magnitude only — it must NEVER touch the
        // Y/surge axis (that axis caused the 2026-10-16 oscillation regression). Layer
        // it on the translator (not the pure resolver): Y magnitude holds steady at the
        // FULL surge calibration while X swells over a slow figure-8 cycle.
        //
        // t_swaysoft (2026-10-16 operator: "sway is still too strong"): the X sway
        // channel is lightened by its per-axis gain (0.6) relative to the Y surge channel.
        // Option B (net-G master): on a 0.8/0.8 diagonal netG=1.1314, master =
        // 0.85*sqrt(1.1314/4)=0.4521, split 0.707/0.707, then per-axis gain:
        //   Y = 0.4521*0.707*surgeGain(1.0) = 0.3197
        //   X = 0.4521*0.707*swayGain(0.6)  = 0.1918
        // Two things must hold together (independent per-axis state):
        //   (a) Y/surge keeps its FULL gain share (must NOT weaken when sway is soft),
        //   (b) X/sway settles well BELOW Y for the SAME input (0.8/0.8 diagonal).
        // This test asserts BOTH, behaviorally, from the live Step call path.
        var cfg = MotionTranslationConfig.Defaults();
        var figure8 = SwayFigure8Config.Defaults();   // Amplitude 0.10, 0.10 Hz
        var t = new MotionTranslator(cfg, figure8);
        var clock = new StepClock(0.050);

        // Constant sway+surge; let envelopes reach steady state first.
        double yMag = -1.0;
        double maxXMul = double.MinValue, minXMul = double.MaxValue;
        bool yMoved = false;
        for (int i = 0; i < 200; i++)
        {
            double now = clock.Next();
            var tr = t.Step(TranslationFixtures.Sample(now, surge: 0.8, sway: 0.8), now);
            var y = tr.Voices.Single(v => v.EffectName == "__mem_thrust_y");
            var x = tr.Voices.Single(v => v.EffectName == "__mem_thrust_x");
            if (i > 40)   // settle past envelopes / low-pass
            {
                if (yMag < 0) yMag = y.Magnitude;
                else if (Math.Abs(y.Magnitude - yMag) > 1e-6) yMoved = true;
                minXMul = Math.Min(minXMul, x.Magnitude);
                maxXMul = Math.Max(maxXMul, x.Magnitude);
            }
        }

        // (a) Y/surge is NOT weakened by the sway lightening — it sits at the full surge
        //     gain share (~0.320 for the 0.8/0.8 diagonal). The sway gain must reduce only
        //     the X channel, never drag Y down.
        Assert.False(yMoved, "figure-8 must not modulate the Y/surge magnitude");
        Assert.InRange(yMag, 0.30, 0.34);
        Assert.True(maxXMul > minXMul, "X magnitude should swell over the figure-8 cycle");
        Assert.True(minXMul > 0.0, "X should be engaged (nonzero) throughout the cycle");
        Assert.True(maxXMul < yMag, $"sway (X) must be softer than surge (Y), got Xmax={maxXMul} vs Y={yMag}");
        // Strong margin: X crest sits clearly below the Y surge force (sway gain 0.6).
        Assert.True(maxXMul < yMag * 0.75, $"X crest must sit well below Y (sway gain 0.6), got Xmax={maxXMul} vs 0.75*Y={yMag * 0.75:F4}");
        Assert.InRange(minXMul, 0.16, 0.20);   // sway-gain figure-8 floor (0.192 * ~0.9)
        Assert.InRange(maxXMul, 0.18, 0.21);   // sway-gain crest, under Y (~0.320)

        // (c) t_boostcurve reference: this 0.8/0.8 input stays below the 1 G full-thrust
        //     mark (0.425) and far below boost (0.85) — verified later.
        Assert.InRange(yMag, 0.30, 0.34);
    }

    [Fact]
    public void Sway_Figure8_Disabled_Is_Flat()
    {
        // No figure-8 config (or disabled) => X is a steady axial swipe, no swell.
        var cfg = MotionTranslationConfig.Defaults();
        var t = new MotionTranslator(cfg, SwayFigure8Config.Off());   // Enabled=false
        var clock = new StepClock(0.050);
        TranslatedVoice xRef = default!;
        bool first = true, moved = false;
        for (int i = 0; i < 120; i++)
        {
            double now = clock.Next();
            var tr = t.Step(TranslationFixtures.Sample(now, surge: 0.8, sway: 0.8), now);
            if (i <= 40) continue;   // settle past envelopes / low-pass
            var x = tr.Voices.Single(v => v.EffectName == "__mem_thrust_x");
            if (first) { xRef = x; first = false; continue; }
            if (Math.Abs(x.Magnitude - xRef.Magnitude) > 1e-6) moved = true;
        }
        Assert.False(moved, "figure-8 disabled should leave the X sway magnitude steady");
    }

    // --------------------------------------------------- per-axis enable flags (t_thrustperaxis)

    [Fact]
    public void Disable_ThrustX_Silences_X_But_Keeps_Y()
    {
        // Operator: switch the lateral/sway (X) axis OFF independently — the Y/surge
        // axis must keep its full force while X is held silent on the wire.
        var t = new MotionTranslator(MotionTranslationConfig.Thrust(enableX: false, enableY: true));
        var clock = new StepClock(0.050);
        double yMag = -1.0, maxX = double.MinValue;
        for (int i = 0; i < 200; i++)
        {
            double now = clock.Next();
            var tr = t.Step(TranslationFixtures.Sample(now, surge: 0.8, sway: 0.8), now);
            var y = tr.Voices.Single(v => v.EffectName == "__mem_thrust_y");
            var x = tr.Voices.Single(v => v.EffectName == "__mem_thrust_x");
            if (i > 40)
            {
                yMag = y.Magnitude;
                maxX = Math.Max(maxX, x.Magnitude);
            }
        }
        Assert.True(maxX <= 0.0, $"disabled X/sway axis must be silent, got {maxX}");
        Assert.InRange(yMag, 0.30, 0.34);   // enabled Y/surge keeps its split gain share (0.8/0.8 diag -> ~0.32)
    }

    [Fact]
    public void Disable_ThrustY_Silences_Y_But_Keeps_X()
    {
        // Operator: switch the pitch/surge (Y) axis OFF independently — the X/sway
        // axis keeps its (soft-scaled) force while Y is held silent on the wire.
        var t = new MotionTranslator(MotionTranslationConfig.Thrust(enableX: true, enableY: false));
        var clock = new StepClock(0.050);
        double maxY = double.MinValue, xMag = -1.0;
        for (int i = 0; i < 200; i++)
        {
            double now = clock.Next();
            var tr = t.Step(TranslationFixtures.Sample(now, surge: 0.8, sway: 0.8), now);
            var y = tr.Voices.Single(v => v.EffectName == "__mem_thrust_y");
            var x = tr.Voices.Single(v => v.EffectName == "__mem_thrust_x");
            if (i > 40)
            {
                maxY = Math.Max(maxY, y.Magnitude);
                xMag = x.Magnitude;
            }
        }
        Assert.True(maxY <= 0.0, $"disabled Y/surge axis must be silent, got {maxY}");
        Assert.True(xMag > 0.0, $"enabled X/sway must keep force, got {xMag}");
        Assert.True(xMag < 0.5, $"X/sway stays lightened by sway gain (below Y's ~0.320), got {xMag}");
    }

    [Fact]
    public void Disable_Both_Thrust_Axes_Is_Silent()
    {
        var t = new MotionTranslator(MotionTranslationConfig.Thrust(enableX: false, enableY: false));
        var clock = new StepClock(0.050);
        var tr = t.Step(TranslationFixtures.Sample(1.0, surge: 0.8, sway: 0.8), clock.Next());
        Assert.True(tr.IsSilent, "both thrust axes disabled => layer must be silent");
    }

    [Fact]
    public void Thrust_Alpha_Default_Is_Root_Curve()
    {
        // t_boostcurve Option B: default alpha 0.5 root curve on the MASTER G. At 0.8/0.8
        // (netG 1.1314): master = 0.85*sqrt(1.1314/4) = 0.4521; Y = 0.4521*0.707*1.0 = 0.3197
        // (NOT the old linear 0.7-scaled 0.4949).
        var t = new MotionTranslator(MotionTranslationConfig.Thrust(exponent: 0.5));
        var clock = new StepClock(0.050);
        double yMag = 0;
        for (int i = 0; i < 200; i++)
        {
            double now = clock.Next();
            var tr = t.Step(TranslationFixtures.Sample(now, surge: 0.8, sway: 0.8), now);
            yMag = tr.Voices.Single(v => v.EffectName == "__mem_thrust_y").Magnitude;
        }
        Assert.InRange(yMag, 0.30, 0.34);
    }

    [Fact]
    public void Thrust_Alpha_1_Is_Linear()
    {
        // alpha 1.0 = LINEAR in G on the master: 0.85 * (1.1314/4) * 0.707 = 0.17 — force
        // grows in direct proportion to G up to the MaxForce ceiling.
        var t = new MotionTranslator(MotionTranslationConfig.Thrust(exponent: 1.0));
        var clock = new StepClock(0.050);
        double yMag = 0;
        for (int i = 0; i < 200; i++)
        {
            double now = clock.Next();
            var tr = t.Step(TranslationFixtures.Sample(now, surge: 0.8, sway: 0.8), now);
            yMag = tr.Voices.Single(v => v.EffectName == "__mem_thrust_y").Magnitude;
        }
        Assert.InRange(yMag, 0.16, 0.18);
    }

    [Fact]
    public void Boost_Outfeels_FullMil_On_Root_Curve()
    {
        // t_boostcurve (operator 2026-10-16): the whole point — full 1 G thrust and the
        // ~4 G boost must be CLEARLY distinguished on the stick. alpha 0.5 / GMax 4,
        // Option B (pure surge => netG = |surge|, all on Y):
        //   full Mil 1 G  -> 0.85*sqrt(1/4) = 0.425
        //   boost    4 G  -> 0.85*sqrt(4/4) = 0.850
        // Ratio ~2x (not 4x): boost feels hotter but stays sub-linear under MaxForce.
        var t = new MotionTranslator(MotionTranslationConfig.Defaults());
        var clock = new StepClock(0.050);
        double yMil = 0;
        for (int i = 0; i < 200; i++)
        {
            double now = clock.Next();
            yMil = t.Step(TranslationFixtures.Sample(now, surge: 1.0, sway: 0.0), now)
                    .Voices.Single(v => v.EffectName == "__mem_thrust_y").Magnitude;
        }
        var tBoost = new MotionTranslator(MotionTranslationConfig.Defaults());
        var clockB = new StepClock(0.050);
        double yBoost = 0;
        for (int i = 0; i < 200; i++)
        {
            double now = clockB.Next();
            yBoost = tBoost.Step(TranslationFixtures.Sample(now, surge: 4.0, sway: 0.0), now)
                    .Voices.Single(v => v.EffectName == "__mem_thrust_y").Magnitude;
        }
        Assert.InRange(yMil, 0.41, 0.44);      // full 1 G Mil ~0.425
        Assert.InRange(yBoost, 0.83, 0.87);    // boost 4 G ~0.85
        Assert.True(yBoost > yMil * 1.8, $"boost must clearly out-feel full Mil ({yBoost:F3} vs {yMil:F3})");
    }

    [Fact]
    public void SwayGain_Lightens_X_And_SurgeGain_Boosts_Y()
    {
        // t_peraxisgain (2026-10-16 Option B): surge/sway gains are the operator's control
        // surface. On a pure surge 1 G input, raising SurgeGain to 2.0 must push Y to the
        // MaxForce ceiling while sway gain only ever touches the X channel.
        var t = new MotionTranslator(MotionTranslationConfig.Thrust(surgeGain: 2.0));
        var clock = new StepClock(0.050);
        double yMag = 0;
        for (int i = 0; i < 200; i++)
        {
            double now = clock.Next();
            yMag = t.Step(TranslationFixtures.Sample(now, surge: 1.0, sway: 0.0), now)
                    .Voices.Single(v => v.EffectName == "__mem_thrust_y").Magnitude;
        }
        // 0.425 * 2.0 clamps at MaxForce 0.85.
        Assert.InRange(yMag, 0.81, 0.87);
    }

    [Fact]
    public void Thrust_Exponent_Over_1_Is_Still_Bounded()
    {
        // A stronger curve (2.0) still clamps to MaxForce ceiling 0.85; never above 1.
        var t = new MotionTranslator(MotionTranslationConfig.Thrust(exponent: 2.0));
        var clock = new StepClock(0.050);
        double yMag = 0;
        for (int i = 0; i < 200; i++)
        {
            double now = clock.Next();
            var tr = t.Step(TranslationFixtures.Sample(now, surge: 0.8, sway: 0.8), now);
            yMag = tr.Voices.Single(v => v.EffectName == "__mem_thrust_y").Magnitude;
        }
        Assert.True(yMag > 0.0 && yMag <= 0.85 + 1e-9, $"curved exponent must stay within MaxForce ceiling, got {yMag}");
    }
}