// t_8170d4b5 — JetConeBoost must fire the SAME voice as GLIDE — the glide sway FFB
// (the t_glide_inf / t_a5017a23 infinity figure-8 recipe) — delivered as a BOUNDED,
// auto-releasing burst (a one-shot journal event has no OFF partner, so it must never
// hold a continuous block — the V4 stuck-force trap). The burst derives from
// EffectTuning.ResolveGlideSway() (the SAME authoritative, now-TAMED glide recipe the
// flag-seam infinity uses), so the two coupled changes share one feel unit:
// tame glide = tame JetConeBoost.
//
// Engine-level tests (the journal seam). Config/VoiceLibrary wiring is covered by the
// AvaloniaUI.NamedVoiceModelTests + the VoiceEventBindingUiTests suites.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class JetConeBoostGlideSwayTests : IDisposable
{
    private readonly EffectEngine _engine = new();
    private readonly List<Signal> _signals = new();

    public JetConeBoostGlideSwayTests()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine.Subscribe(_signals.Add);
    }

    public void Dispose() => EffectTuning.ClearRecordedDefaults();

    private IReadOnlyList<Signal> Sends(string effectName)
        => _signals.Where(s => s.Operation == "send" && s.EffectName == effectName).ToList();

    private IReadOnlyList<Signal> Sends() => _signals.Where(s => s.Operation == "send").ToList();

    // --------------------------------------------------------- taming the glide

    [Fact]
    public void Glide_Recipe_Is_Tamed_For_A_Calmer_Sway()
    {
        // Operator: the glide is too intense. THE single authoritative lever is the
        // glide sway recipe on ResolveGlideSway. Tamed it must be strictly below the
        // old hard 1.3x boost, and the effective X/Y magnitude (base x multiplier)
        // must sit clearly under the old ~0.22 (and the operator's cited 0.110).
        var cfg = EffectTuning.ResolveGlideSway();
        Assert.True(EffectTuning.GlideSwayAmplitudeMultiplier < 1.3, "reduced, not harder");
        Assert.True(cfg.MagnitudeX < 0.16, $"calmer than the prior basis, got {cfg.MagnitudeX}");
        Assert.Equal(cfg.MagnitudeX, cfg.MagnitudeY, 3);
        Assert.Equal(600, cfg.BasePeriodMs);   // cadence kept (operator cited 600ms base)
    }

    // ------------------------------------------------- JetConeBoost -> glide voice

    // JetConeBoost is now MAPPED: firing it engages the glide-sway voiced behavior
    // as a TWO-voice finite burst (the figure, not a split single).
    [Fact]
    public void JetConeBoost_Fires_A_Finite_Two_Voice_Glide_Sway_Burst()
    {
        var sendsBefore = Sends().Count;
        var start = _engine.HandleJournalEvent("JetConeBoost", observedAt: 0.0);
        Assert.NotNull(start);

        var sends = Sends();
        Assert.Equal(2, sends.Count - sendsBefore);   // TWO voices — the figure
        Assert.Equal(0, _engine.DroppedNoEffect);

        var x = Sends("__glide_sway_burst_x");
        var y = Sends("__glide_sway_burst_y");
        Assert.Single(x);
        Assert.Single(y);
        Assert.NotEqual(x[0].EffectBlock, y[0].EffectBlock);   // independent blocks (figure-8)

        var cfg = EffectTuning.ResolveGlideSway();
        Assert.Equal("sine", x[0].EffectType);
        Assert.Equal("sine", y[0].EffectType);
        Assert.Equal("x", x[0].Axis);
        Assert.Equal("y", y[0].Axis);
        // Same geometry as glide: X lateral inward, Y longitudinal forward.
        Assert.Equal(ThrustVector.DirX_Left, x[0].DirectionX);
        Assert.Equal(ThrustVector.DirY_Forward, y[0].DirectionY);
        // Same (now-tamed) recipe values.
        Assert.Equal(cfg.MagnitudeFor("x"), x[0].Magnitude, 3);
        Assert.Equal(cfg.MagnitudeFor("y"), y[0].Magnitude, 3);
        Assert.Equal(cfg.PeriodFor("x"), x[0].PeriodMs);
        Assert.Equal(cfg.PeriodFor("y"), y[0].PeriodMs);
    }

    // A one-shot with no OFF partner must be a BOUNDED burst that auto-releases (the
    // fixed operator-set 15s hold), never a 60000ms continuous hold (V4 stuck-force trap).
    [Fact]
    public void JetConeBoost_Burst_Is_Bounded_And_Auto_Releasing()
    {
        _engine.HandleJournalEvent("JetConeBoost", observedAt: 0.0);
        foreach (var s in Sends())
        {
            Assert.False(s.DurationMs >= 60000, "burst must NOT be a continuous hold");
            Assert.Equal(15000, s.DurationMs);                     // operator-set 15s fixed hold
            Assert.False(s.DurationMs == 0, "finite, auto-releasing");
        }
    }

    // JetConeBoost is a SHIP-class journal event -> dropped (never fires) while in SRV,
    // exactly like every other ship event a dismissed ship would emit.
    [Fact]
    public void JetConeBoost_Is_ShipClass_So_Dropped_In_Srv()
    {
        var clock = new TestClock();
        var tracker = new VehicleModeTracker();
        var engine = new EffectEngine(clock.Invoke, () => tracker.Current);
        engine.Subscribe(_signals.Add);
        tracker.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, tracker.Current);

        Assert.Null(engine.HandleJournalEvent("JetConeBoost", observedAt: clock.Now));
        Assert.Equal(1, engine.DroppedNoEffect);
        Assert.Empty(Sends());
    }

    // A config voice binding JetConeBoost -> glide_sway resolves the named voice instead
    // of the engine-seam burst; both are the same finite glide-sway voice. The named
    // glide_sway voice is a 2-TRACK burst, so its wire tracks carry "{voiceId}#N".
    [Fact]
    public void JetConeBoost_Binding_Reuses_The_Named_Glide_Sway_Voice()
    {
        _engine.SetVoices(VoiceLibrary.Seed());
        _engine.SetVoiceBindings(new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase)
        {
            ["JetConeBoost"] = VoiceLibrary.Ids.GlideSway,
        });

        var start = _engine.HandleJournalEvent("JetConeBoost", observedAt: 0.0);
        Assert.NotNull(start);
        var sends = Sends();
        Assert.NotEmpty(sends);
        Assert.All(sends, s => Assert.StartsWith(VoiceLibrary.Ids.GlideSway + "#", s.EffectName));
        Assert.Equal(0, _engine.DroppedNoEffect);
    }

    private sealed class TestClock
    {
        public double Now = 100.0;
        public double Invoke() => Now;
    }
}