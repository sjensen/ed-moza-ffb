// V2 BUILD ACCEPTANCE TESTS (2026-10-16). This file locks in the OPERATOR-APPROVED
// v2 voices that shipped after engine wiring went green. Each test proves the
// delegated acceptance criterion from the v2 build brief against the LIVE engine
// seams (journal event -> signal, flag transition -> signal, glide flag -> both
// infinity voices, MemoryBridge -> regime-scaled thrust), NOT just the EffectMap
// lookups. Kept in one file so the v2 acceptance surface is reviewable at a glance.
//
// NO CJK in this file (repository-wide rule).

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class V2VoiceAcceptanceTests : IDisposable
{
    private readonly EffectEngine _engine = new();
    private readonly List<Signal> _signals = new();

    public V2VoiceAcceptanceTests()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine.Subscribe(_signals.Add);
    }

    public void Dispose() => EffectTuning.ClearRecordedDefaults();

    private IReadOnlyList<Signal> Sends(string effectName)
        => _signals.Where(s => s.Operation == "send" && s.EffectName == effectName).ToList();

    private IReadOnlyList<Signal> Sends()
        => _signals.Where(s => s.Operation == "send").ToList();

    // ------------------------------------------------ GLIDE two-voice figure-8
    // t_glide_inf: the GLIDE (GlideMode flag) reuses the SAME two-voice infinity
    // Lissajous (X=sint dirX9000 / Y=sin2t dirY0) as hyperspace, URGENT preset:
    // faster base period (600ms vs hyperspace ~1800) + harder 1.3x amplitude from
    // ResolveGlideSway. Engaged ON, both released on clear — whole figure, no split.
    [Fact]
    public void Glide_Flag_Engages_Both_Infinity_Voices_Urgent_Preset()
    {
        var cfg = EffectTuning.ResolveGlideSway();
        // TAMED (t_8170d4b5): 600ms cadence kept, but the glide amplitude is now a
        // GENTLE fraction of the base — NO longer the hard 1.3x "urgent" boost.
        Assert.True(cfg.Enabled);
        Assert.Equal(EffectTuning.GlideSwayBasePeriodMs, cfg.BasePeriodMs);   // 600 (cadence unchanged)
        Assert.True(EffectTuning.GlideSwayAmplitudeMultiplier < 1.3, "glide tamed below the old 1.3x");
        Assert.Equal(EffectTuning.GlideSwayMagnitude * EffectTuning.GlideSwayAmplitudeMultiplier,
            cfg.MagnitudeX, 3);
        Assert.Equal(EffectTuning.GlideSwayMagnitude * EffectTuning.GlideSwayAmplitudeMultiplier,
            cfg.MagnitudeY, 3);
        Assert.Equal("y", cfg.DoubledAxis);   // sideways-8, same as hyperspace

        _engine.HandleFlagTransition("GlideMode", on: true, observedAt: 0.0);

        var x = Sends("__glide_infinity_x");
        var y = Sends("__glide_infinity_y");
        Assert.Single(x);
        Assert.Single(y);
        // Two independent blocks (whole sideways-8, not a diagonal).
        Assert.NotEqual(x[0].EffectBlock, y[0].EffectBlock);
        Assert.Equal("sine", x[0].EffectType);
        Assert.Equal("sine", y[0].EffectType);
        Assert.Equal("x", x[0].Axis);
        Assert.Equal("y", y[0].Axis);
        // Directions: X lateral inward (9000), Y longitudinal forward (0).
        Assert.Equal(9000, x[0].DirectionX);
        Assert.Equal(0, y[0].DirectionY);
        // Urgent periods from ResolveGlideSway: X = base 600ms, Y = doubled 300ms.
        Assert.Equal(EffectTuning.GlideSwayBasePeriodMs, x[0].PeriodMs);
        Assert.Equal(EffectTuning.GlideSwayBasePeriodMs / 2, y[0].PeriodMs);
        // Harder amplitude multiplier applied on both voices.
        Assert.Equal(cfg.MagnitudeX, x[0].Magnitude, 3);
        Assert.Equal(cfg.MagnitudeY, y[0].Magnitude, 3);
        // Both continuous, held through the glide.
        Assert.Equal(60000, x[0].DurationMs);
        Assert.Equal(60000, y[0].DurationMs);
    }

    [Fact]
    public void Glide_Flag_Clear_Releases_Both_Infinity_Voices()
    {
        _engine.HandleFlagTransition("GlideMode", on: true, observedAt: 0.0);
        Assert.Single(Sends("__glide_infinity_x"));

        var rel = _engine.HandleFlagTransition("GlideMode", on: false, observedAt: 1.0);
        Assert.NotNull(rel);
        var releases = _signals.Where(s => s.Operation == "release").ToList();
        // BOTH voices released (whole figure, not a split).
        Assert.Equal(2, releases.Count);
        Assert.Contains(releases, s => s.EffectName == "__glide_infinity_x");
        Assert.Contains(releases, s => s.EffectName == "__glide_infinity_y");
    }

    [Fact]
    public void Glide_Sway_Is_Config_Editable_Without_Rebuild()
    {
        // ffb-save --glide-sway records an overlay that the engine prefers over the
        // compiled urgent preset (the post-deploy tuning path).
        EffectTuning.RecordGlideSway(new SpaceTurbulenceSwayConfig(
            Enabled: true, MagnitudeX: 0.31, MagnitudeY: 0.31,
            BasePeriodMs: 700, FrequencyRatio: 2.0, DoubledAxis: "y", PhaseUnits: 0));
        var cfg = EffectTuning.ResolveGlideSway();
        Assert.Equal(0.31, cfg.MagnitudeX, 3);
        Assert.Equal(700, cfg.BasePeriodMs);
    }

    // ------------------------------------------------ SUPERCRUISE hum (0.02 ~83Hz)
    [Fact]
    public void Supercruise_Flag_Engages_Continuous_Sine_Hum_0_02_Both_Period12()
    {
        // t_sc_hum FINAL: sine 0.02 / BOTH / period 12 (~83Hz), continuous.
        _engine.HandleFlagTransition("Supercruise", on: true, observedAt: 0.0);
        var send = Sends("Supercruise");
        Assert.Single(send);
        Assert.Equal("sine", send[0].EffectType);
        Assert.Equal(0.02, send[0].Magnitude, 3);
        Assert.Equal(EffectTuning.SupercruisePeriodMs, send[0].PeriodMs);   // 12 -> ~83Hz
        Assert.Equal(12, send[0].PeriodMs);
        Assert.Equal("both", send[0].Axis);
        Assert.Equal(0, send[0].DurationMs);   // continuous hold (renders via keep-alive)
    }

    // ------------------------------------------------ Combat impact pair (centered forward)
    [Fact]
    public void UnderAttack_Is_Single_Centered_Forward_Y_Jolt_0_15()
    {
        // t_combat_impact: shield-hit = SOFTER square 0.15/100ms, axis y dir(0,0).
        var start = _engine.HandleJournalEvent("UnderAttack", observedAt: 0.0);
        Assert.NotNull(start);
        var send = Sends().Single();
        Assert.Equal("square", send.EffectType);
        Assert.Equal(0.15, send.Magnitude, 3);
        Assert.Equal(100, send.DurationMs);
        Assert.Equal("y", send.Axis);
        Assert.Equal(0, send.DirectionX);   // centered
        Assert.Equal(0, send.DirectionY);   // forward
    }

    [Fact]
    public void HullDamage_Is_Single_Centered_Forward_Y_Jolt_0_51()
    {
        // t_combat_impact: hull hit = HARDER square 0.51/140ms, axis y dir(0,0).
        var start = _engine.HandleJournalEvent("HullDamage", observedAt: 0.0);
        Assert.NotNull(start);
        var send = Sends().Single();
        Assert.Equal("square", send.EffectType);
        Assert.Equal(0.51, send.Magnitude, 3);
        Assert.Equal(140, send.DurationMs);
        Assert.Equal("y", send.Axis);
        Assert.Equal(0, send.DirectionX);   // centered
        Assert.Equal(0, send.DirectionY);   // forward
    }

    [Theory]
    [InlineData("LaunchDrone")]
    public void LaunchEject_Thump_Fires_For_Quick_Ejects(string eventName)
    {
        // t_launch_eject: the quick single-eject item fires ONE forward square
        // thump 0.28/100ms dir(0,0). NOT LaunchFighter/LaunchSRV (multi-phase).
        // v3 correction: ONLY LaunchDrone is a REAL ED journal event — heat sinks
        // and probes emit no journal signal (verified against the journal spec +
        // real journals), so LaunchDrone (any limpet) is the sole trigger.
        _engine.HandleJournalEvent(eventName, observedAt: 0.0);
        var send = Sends().Single();
        Assert.Equal("square", send.EffectType);
        Assert.Equal(0.28, send.Magnitude, 3);
        Assert.Equal(100, send.DurationMs);
        Assert.Equal("y", send.Axis);
        Assert.Equal(0, send.DirectionX);
        Assert.Equal(0, send.DirectionY);
    }

    [Fact]
    public void LaunchEject_Thump_Does_Not_Fire_For_Phantom_Events()
    {
        // v3 correction: HeatSinkLaunched / ProbeLaunched are NOT real ED journal
        // events (no journal signal on heat-sink/probe launch). Ensure they are not
        // wired to the launch-eject thump.
        _engine.HandleJournalEvent("HeatSinkLaunched", observedAt: 0.0);
        _engine.HandleJournalEvent("ProbeLaunched", observedAt: 0.0);
        Assert.Empty(Sends());
    }

    // ------------------------------------------------ Fighter launch / retrieval multi-phase
    [Fact]
    public void FighterLaunch_Is_MultiPhase_5s_Deploy_With_Ending_Thump()
    {
        // t_fighter_seq 'nice': triangle 0.12/4500 -> PAUSE 1500 -> square 0.40/140.
        // Total ~6.1s, Y forward dir(0,0). (operator 2026-10-16: pause 500 -> 1500ms
        // so the end thump aligns with the in-game launch completion.)
        var phases = EffectTuning.FighterLaunchPhases();
        Assert.Equal(3, phases.Count);
        Assert.Equal("triangle", phases[0].EffectType);
        Assert.Equal(0.12, phases[0].Magnitude, 3);
        Assert.Equal(4500, phases[0].DurationMs);
        Assert.Equal(165, phases[0].PeriodMs);
        Assert.Equal("y", phases[0].Axis);
        Assert.Equal(0, phases[0].DirectionX);
        Assert.Equal(0, phases[0].DirectionY);
        // PAUSE
        Assert.Equal("constant", phases[1].EffectType);
        Assert.Equal(0.0, phases[1].Magnitude, 3);
        Assert.Equal(1500, phases[1].DurationMs);
        // Ending thump
        Assert.Equal("square", phases[2].EffectType);
        Assert.Equal(0.40, phases[2].Magnitude, 3);
        Assert.Equal(140, phases[2].DurationMs);
        // Total ~6.1s
        double total = phases.Sum(p => p.DurationMs);
        Assert.InRange(total, 6050, 6150);
    }

    [Fact]
    public void FighterRetrieve_Is_MultiPhase_5s_Dock_Light_Forward()
    {
        // t_fighter_seq retrieve: square 0.20/120 LIGHT thump -> PAUSE 700 ->
        // triangle 0.05/4500 gentle forward push. Total ~5.3s, Y forward dir(0,0).
        var phases = EffectTuning.FighterRetrievePhases();
        Assert.Equal(3, phases.Count);
        Assert.Equal("square", phases[0].EffectType);
        Assert.Equal(0.20, phases[0].Magnitude, 3);
        Assert.Equal(120, phases[0].DurationMs);
        Assert.Equal("constant", phases[1].EffectType);
        Assert.Equal(0.0, phases[1].Magnitude, 3);
        Assert.Equal(700, phases[1].DurationMs);
        Assert.Equal("triangle", phases[2].EffectType);
        Assert.Equal(0.05, phases[2].Magnitude, 3);
        Assert.Equal(4500, phases[2].DurationMs);
        Assert.Equal(165, phases[2].PeriodMs);
        double total = phases.Sum(p => p.DurationMs);
        Assert.InRange(total, 5250, 5350);
        // Lighter + forward push: all on Y forward.
        Assert.All(phases, p => Assert.Equal(0, p.DirectionY));
    }

    [Fact]
    public void LaunchFighter_Journal_Emits_Phased_Timeline_Not_Single_Block()
    {
        // The LaunchFighter journal event must carry its Phases (the engine's general
        // phase machinery plays them back-to-back on ONE block), so the ~5s deploy is
        // a timeline, not a single stale click.
        var spec = EffectTuning.PhasedSpec("LaunchFighter", "LaunchFighter", EffectTuning.FighterLaunchPhases());
        Assert.Equal(3, spec.Phases!.Count);
        Assert.Equal(4500, spec.Phases[0].DurationMs);
        Assert.Equal(1500, spec.Phases[1].DurationMs);   // operator 2026-10-16: 500 -> 1500
        Assert.Equal(140, spec.Phases[2].DurationMs);
    }

    // ------------------------------------------------ MemoryBridge supercruise thrust scale
    [Fact]
    public void Supercruise_Regime_Scaled_Thrust_Is_Softer_Than_NormalSpace()
    {
        // t_sc_thrust: in-system Supercruise gets the surge/thrust pull scaled ~0.6x;
        // Hyper FSDJump and NormalSpace stay FULL. Drive the SAME strong surge sample
        // through MemoryBridge with different gameState regime and compare the Y
        // (surge) thrust magnitude: supercruise must be clearly softer.
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120),
            Translation: MotionTranslationConfig.Thrust());

        var north = DriveThrust(cfg, () => FlightRegime.NormalSpace);
        var south = DriveThrust(cfg, () => FlightRegime.Supercruise);

        Assert.True(north > 0.0, "NormalSpace surge must drive a non-zero Y thrust");
        Assert.True(south > 0.0, "Supercruise surge must still drive a (softer) Y thrust");
        Assert.True(south < north, $"Supercruise Y={south:F4} must be softer than NormalSpace Y={north:F4}");
        // ~0.6 scale: south should be near 0.6x north (allow envelope settling tolerance).
        double ratio = south / north;
        Assert.InRange(ratio, 0.45, 0.75);
    }

    private static double DriveThrust(MemoryRuntimeConfig cfg, Func<FlightRegime> regime)
    {
        var engine = new EffectEngine(() => 100.0);
        var step = 0.016;
        double now = 0.0;
        var samples = new List<MemorySample>();
        for (var i = 0; i < 40; i++) samples.Add(MemoryWireFixtures.Sample((double)i, surge: 1.0));
        var src = new ReplayMotionSource(samples);
        var bridge = new MemoryBridge(engine, new EventLog(), src, cfg, () => now, gameState: regime);
        for (var i = 0; i < 30; i++) { bridge.Tick(); now += step; }
        var y = bridge.LastTranslation?.Voices.FirstOrDefault(v => v.EffectName == "__mem_thrust_y");
        bridge.Dispose();
        return y?.Magnitude ?? 0.0;
    }

    // ------------------------------------------------ Supercruise scale config editable
    [Fact]
    public void SupercruiseThrustScale_Is_Config_Editable_Default_0_6()
    {
        Assert.Equal(0.6, EffectTuning.ResolveSupercruiseThrustScale(), 3);
        EffectTuning.RecordSupercruiseThrustScale(0.45);
        Assert.Equal(0.45, EffectTuning.ResolveSupercruiseThrustScale(), 3);
    }

    // ------------------------------------------------ Overheat warning escalation cadence
    [Fact]
    public void Overheat_Warning_Engage_And_Gap_Accelerates_1600_To_75ms()
    {
        // t_overheat_warn 'I love it': the OVERHEATING flag drives a repeating buzz
        // whose ON/OFF gap ACCELERATES from slow (1600ms) to a tight flicker (75ms)
        // as heat climbs. Use a controllable clock so the elapsed-driven gap is exact.
        double nowSec = 0.0;
        var engine = new EffectEngine(clock: () => nowSec);
        var sends = new List<Signal>();
        engine.Subscribe(sends.Add);
        engine.HandleFlagTransition("Overheating", on: true, observedAt: 0.0);

        var send = sends.Where(s => s.Operation == "send" && s.EffectName == "Overheating").ToList();
        Assert.Single(send);
        Assert.Equal("square", send[0].EffectType);
        Assert.Equal(0.10, send[0].Magnitude, 3);
        Assert.Equal(120, send[0].DurationMs);                 // buzz-ON 120ms
        Assert.Equal(6, send[0].PeriodMs);                     // ~170Hz buzz

        // Gap starts SLOW (1600ms) at engage (same clock the engine anchored t0 to)...
        double gapEarly = engine.OverheatWarningGapAt(nowSec: 0.0);
        Assert.Equal(EffectTuning.OverheatWarningGapStartMs, (int)gapEarly);   // 1600
        Assert.True(gapEarly >= 1600, $"early gap must be slow (~1600), got {gapEarly}");
        // ...and TIGHTENS toward the fast flicker (~75ms) as heat climbs (~20s sweep).
        nowSec = 25.0;
        double gapLate = engine.OverheatWarningGapAt(nowSec: nowSec);
        Assert.True(gapLate < gapEarly, $"gap must accelerate (tighten), early={gapEarly} late={gapLate}");
        Assert.True(gapLate <= 75 + 5, $"late gap must approach ~75ms flicker, got {gapLate}");
    }

    [Fact]
    public void HeatDamage_Journal_Fires_Urgent_Rapid_Pulse_100ms_Buzz_15ms_Gap()
    {
        // t_overheat_damage: the HeatDamage journal event (fires only past ~100%
        // heat) is the URGENT layer — SAME 0.10 buzz as the warning but as a
        // barely-paused rapid pulse (100ms buzz / 15ms gaps), NOT the slow cadence.
        // (FireOverheatDamageBurst returns null by design; the sends carry the pulse.)
        _engine.HandleJournalEvent("HeatDamage", observedAt: 0.0);
        var sends = Sends().Where(s => s.Magnitude > 0).ToList();
        Assert.NotEmpty(sends);
        Assert.All(sends, s =>
        {
            Assert.Equal("square", s.EffectType);
            Assert.Equal(0.10, s.Magnitude, 3);
            Assert.Equal(100, s.DurationMs);       // urgent buzz-ON ~100ms (vs 120 warning)
            Assert.Equal(6, s.PeriodMs);           // ~170Hz
        });
    }

    // ------------------------------------------------ FSD cooldown tail (0.04, not rocking)
    [Fact]
    public void FsdCooldown_Tail_Is_Light_0_04_On_X()
    {
        // t_fsdcooldown tuned 2026-10-16: sine 0.04, axis X (0.09/0.055 too hot).
        var spec = EffectMap.ForFlag(18, on: true);
        Assert.NotNull(spec);
        Assert.Equal("sine", spec!.EffectType);
        Assert.Equal(0.04, spec.Magnitude, 3);
        Assert.Equal("x", spec.Axis);
        Assert.True(spec.Continuous);
    }
}