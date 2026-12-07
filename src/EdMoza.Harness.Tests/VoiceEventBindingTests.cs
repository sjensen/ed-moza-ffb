// t_f2113616 (epic t_20e2567c V3): the voiceBindings config map — an event-or-flag
// transition key → a named voice id. A bound key REPLACES that event's flat (and
// multi-voice) effect with the named voice. Resolution precedence: voice binding →
// per-effect override → flat EffectSpec default. Suppression/overlap (MOZA takeover
// gates) and SRV-vs-ship gating apply identically to a bound cause. Legacy flat
// behavior is preserved until a voice is bound.
//
// These are ENGINE-level tests (the resolution seam). Config / ConfigMapper /
// HarnessHost wiring (the production-seeding fix) is covered by
// VoiceEventBindingUiTests.cs in EdMoza.AvaloniaUI.Tests.
//
// Wire discriminator: PlayVoice builds the EffectSpec with the VOICE id as its name,
// so every send/release of a bound voice carries EffectName == voiceId — a clean
// "this is the named voice, not the flat event" signal.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class VoiceEventBindingTests : IDisposable
{
    private readonly List<Signal> _signals = new();
    private readonly EffectEngine _engine;

    public VoiceEventBindingTests()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine = new EffectEngine();
        _engine.Subscribe(_signals.Add);
    }

    public void Dispose()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine.Reset();
    }

    private List<Signal> Snapshot() => _signals.ToList();
    private static List<Signal> Sends(IEnumerable<Signal> all)
        => all.Where(s => s.Operation == "send").ToList();

    private static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;

    private void Bind(params (string Key, string VoiceId)[] bindings)
    {
        _engine.SetVoiceBindings(bindings.ToDictionary(
            b => b.Key, b => b.VoiceId, StringComparer.OrdinalIgnoreCase));
        _engine.SetVoices(VoiceLibrary.Seed());
    }

    private bool WaitForEffectRelease(string effectName, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Snapshot().Any(s => s.Operation == "release" && s.EffectName == effectName))
                return true;
            Thread.Sleep(20);
        }
        return false;
    }

    // ---------------------------------------------------------- journal binding

    // Binding a journal event REPLACES the flat effect: the wire carries the bound
    // voice's phases (EffectName == voice id), and NOTHING from the flat MaterialCollected
    // recipe (square 0.25/60 thunk) reaches the wire.
    [Fact]
    public void Bound_Journal_Event_Plays_The_Named_Voice_Instead_Of_Flat()
    {
        Bind(("MaterialCollected", VoiceLibrary.Ids.LandingGearDown));

        _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        var sends = Sends(Snapshot());
        Assert.NotEmpty(sends);
        // Every send is the bound voice (name == voice id), none is the flat event.
        Assert.All(sends, s => Assert.Equal(VoiceLibrary.Ids.LandingGearDown, s.EffectName));
        Assert.DoesNotContain(sends, s => s.EffectName == "MaterialCollected");
        Assert.Equal(0, _engine.DroppedNoEffect);
    }

    // Resolution precedence: voice binding BEATS the per-effect override. Even with a
    // MaterialCollected override configured, the bound voice wins.
    [Fact]
    public void Voice_Binding_Beats_PerEffect_Override()
    {
        _engine.SetVoices(VoiceLibrary.Seed());
        _engine.SetVoiceBindings(new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase) { ["MaterialCollected"] = VoiceLibrary.Ids.LandingGearDown });
        _engine.SetEffectOverrides(new[] { new EffectSpec("MaterialCollected", "square", 0.99, 999, "y",
            Continuous: false, PeriodMs: WaveformPeriod.DefaultPeriodMs) });

        _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        var sends = Sends(Snapshot());
        Assert.NotEmpty(sends);
        Assert.All(sends, s => Assert.Equal(VoiceLibrary.Ids.LandingGearDown, s.EffectName));
        Assert.DoesNotContain(sends, s => s.Magnitude == 0.99); // the override never fired
        Assert.Equal(0, _engine.DroppedNoEffect);
    }

    // Suppression (MOZA takeover gate) applies identically to a bound cause: the bound
    // voice is dropped, exactly like the flat recipe would be.
    [Fact]
    public void Bound_Journal_Event_Still_Dropped_When_Suppressed()
    {
        Bind(("MaterialCollected", VoiceLibrary.Ids.LandingGearDown));
        _engine.SetSuppressedEffects(new[] { "MaterialCollected" });

        var result = _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        Assert.Null(result);
        Assert.Empty(Sends(Snapshot()));
        Assert.Equal(1, _engine.DroppedNoEffect);
    }

    // SRV-vs-ship gating applies identically: a bound SHIP-CLASS event (FSDJump) is
    // still dropped while in SRV; a bound non-ship-class event (MaterialCollected)
    // still fires for whatever vehicle scoops.
    [Fact]
    public void Bound_ShipClass_Event_Still_Dropped_In_Srv_But_NonShipClass_Fires()
    {
        var clock = new TestClock();
        var tracker = new VehicleModeTracker();
        var engine = new EffectEngine(clock.Invoke, () => tracker.Current);
        engine.Subscribe(_signals.Add);
        engine.SetVoices(VoiceLibrary.Seed());
        engine.SetVoiceBindings(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["FSDJump"] = VoiceLibrary.Ids.LandingGearDown,
            ["MaterialCollected"] = VoiceLibrary.Ids.LandingGearDown,
        });
        tracker.HandleEvent("LaunchSRV");
        Assert.Equal(VehicleMode.Srv, tracker.Current);

        // FSDJump IS ship-class -> dropped in SRV even though bound.
        Assert.Null(engine.HandleJournalEvent("FSDJump", observedAt: clock.Now));

        // MaterialCollected is NOT ship-class -> bound voice fires in SRV.
        engine.HandleJournalEvent("MaterialCollected", observedAt: clock.Now);

        var sends = Sends(Snapshot());
        Assert.Contains(sends, s => s.EffectName == VoiceLibrary.Ids.LandingGearDown);
        Assert.Equal(1, engine.DroppedNoEffect); // only the FSDJump drop
    }

    // Release hygiene: an FSDJump binding still releases a held charge + space-turbulence
    // sway BEFORE playing the voice — a bound FSDJump replaces the ramp kick, never the
    // charge release (or the charge block would stay engaged = stuck force).
    [Fact]
    public void Bound_FsdJump_Still_Releases_Held_Charge_And_Sway()
    {
        var clock = new TestClock();
        var engine = new EffectEngine(clock.Invoke);
        engine.Subscribe(_signals.Add);
        engine.SetVoices(VoiceLibrary.Seed());
        engine.SetVoiceBindings(new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase) { ["FSDJump"] = VoiceLibrary.Ids.LandingGearDown });

        // Engage the charge + sway via a hyperspace StartJump (unbound -> flat path).
        var startExtra = new Dictionary<string, object> { ["JumpType"] = "Hyperspace" };
        var engage = engine.HandleJournalEvent("StartJump", observedAt: clock.Now, extra: startExtra);
        Assert.NotNull(engage);
        // t_hyperspace_sway_defer: land the deferred tunnel sway so it is genuinely held
        // before the bound FSDJump arrival tests its release hygiene.
        clock.Now += EffectTuning.FsdEntryKickDelayMs / 1000.0;
        engine.TickDelayedOneShots();

        // Now the bound FSDJump: the charge/sway MUST release, THEN the voice plays.
        var result = engine.HandleJournalEvent("FSDJump", observedAt: clock.Now);
        Assert.NotNull(result);

        var all = Snapshot();
        // Charge + both sway axes released.
        Assert.Contains(all, s => s.Operation == "release" && s.EffectName == "__fsd_charge");
        Assert.Contains(all, s => s.Operation == "release" && s.EffectName == "__space_turbulence_x");
        Assert.Contains(all, s => s.Operation == "release" && s.EffectName == "__space_turbulence_y");
        // The bound voice reached the wire.
        Assert.Contains(Sends(all), s => s.EffectName == VoiceLibrary.Ids.LandingGearDown);
        Assert.Equal(0, engine.DroppedNoEffect);
    }

    // Unknown voice id in a binding resolves to nothing (PlayVoice refuses it) -> the
    // cause is still consumed (TotalCauses) but produces no effect, never the flat one.
    [Fact]
    public void Bound_Journal_Event_With_Unknown_Voice_Id_Is_Dropped()
    {
        Bind(("MaterialCollected", "no_such_voice"));

        var result = _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        Assert.Null(result);
        Assert.Empty(Sends(Snapshot()));
        Assert.Equal(1, _engine.DroppedNoEffect);
    }

    // Legacy flat behavior preserved until a voice is bound: an UNBOUND event keeps its
    // exact flat recipe even when OTHER events carry bindings.
    [Fact]
    public void Unbound_Event_Keeps_Flat_Recipe_When_Others_Are_Bound()
    {
        Bind(("FSDJump", VoiceLibrary.Ids.LandingGearDown)); // bind something ELSE

        _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        var sends = Sends(Snapshot());
        Assert.Contains(sends, s => s.EffectName == "MaterialCollected"); // flat plays
        Assert.Equal("square", sends[0].EffectType);
        Assert.Equal(0.25, sends[0].Magnitude, 3); // MaterialCollected phase1 THUNK
        Assert.DoesNotContain(sends, s => s.EffectName == VoiceLibrary.Ids.LandingGearDown);
    }

    // A bound event is ONE cause at the journal layer + ONE voice cause at PlayVoice —
    // the same "extra cause" convention the FSD charge seam already documents.
    [Fact]
    public void Bound_Journal_Event_Counts_As_Event_Cause_Plus_Voice_Cause()
    {
        Bind(("MaterialCollected", VoiceLibrary.Ids.LandingGearDown));

        _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        Assert.Equal(2, _engine.TotalCauses); // the event + the voice
    }

    // Full real-clock playback of a bound voice: the real cadence timer advances the
    // ENTIRE 4-phase cargo-collect timeline to its terminal release (guards the
    // "only phase 0 reaches the wire" bug class through the BINDING path).
    [Fact]
    public void RealRuntime_Bound_Journal_Event_Plays_Full_Timeline_And_Releases()
    {
        _engine.SetVoices(VoiceLibrary.Seed());
        _engine.SetVoiceBindings(new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase) { ["MaterialCollected"] = VoiceLibrary.Ids.CargoCollect });

        _engine.HandleJournalEvent("MaterialCollected", observedAt: Now());

        Assert.True(WaitForEffectRelease(VoiceLibrary.Ids.CargoCollect, 4500),
            "the bound cargo-collect voice must play its full 4-phase timeline and release");

        var sends = Sends(Snapshot());
        Assert.True(sends.Count >= 4, $"expected >=4 sends, got {sends.Count}");
        Assert.All(sends, s => Assert.Equal(VoiceLibrary.Ids.CargoCollect, s.EffectName));
        Assert.Equal("square", sends[0].EffectType);   // THUNK
        Assert.Equal("constant", sends[1].EffectType); // PAUSE
        Assert.Equal("triangle", sends[2].EffectType); // MOVE
        Assert.Equal("square", sends[3].EffectType);   // END CLICK
    }

    // ---------------------------------------------------------- flag binding

    // A status-flag transition key ("{flag}:ON"/"{flag}:OFF") bound to a voice plays
    // that voice on BOTH edges independently.
    [Fact]
    public void Bound_Flag_On_And_Off_Edges_Play_Their_Voices()
    {
        Bind(("Gear:ON", VoiceLibrary.Ids.LandingGearDown),
             ("Gear:OFF", VoiceLibrary.Ids.LandingGearUp));

        _engine.HandleFlagTransition("Gear", on: true, observedAt: Now());
        _engine.HandleFlagTransition("Gear", on: false, observedAt: Now());

        var sends = Sends(Snapshot());
        Assert.Contains(sends, s => s.EffectName == VoiceLibrary.Ids.LandingGearDown);
        Assert.Contains(sends, s => s.EffectName == VoiceLibrary.Ids.LandingGearUp);
        // The keys ride as the source name so the operator sees which edge fired.
        Assert.Contains(sends, s => s.SourceName == "Gear:ON");
        Assert.Contains(sends, s => s.SourceName == "Gear:OFF");
        Assert.Equal(0, _engine.DroppedNoEffect);
    }

    // Voice binding BEATS the Status Flag triggers section (a per-flag override): when
    // both a binding and a status trigger exist for the same flag, the binding wins.
    [Fact]
    public void Flag_Voice_Binding_Beats_StatusFlagTrigger()
    {
        Bind(("CargoScoop:ON", VoiceLibrary.Ids.LandingGearDown));
        _engine.SetStatusFlagTriggers(new[]
        {
            new StatusFlagTriggerSpec("CargoScoop",
                new EffectSpec("CargoScoop", "square", 0.9, 500, "y",
                    Continuous: false, PeriodMs: WaveformPeriod.DefaultPeriodMs),
                StatusFlagEdge.Set),
        });

        _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: Now());

        var sends = Sends(Snapshot());
        Assert.Contains(sends, s => s.EffectName == VoiceLibrary.Ids.LandingGearDown);
        Assert.DoesNotContain(sends, s => s.Magnitude == 0.9); // the trigger never fired
        Assert.Equal(0, _engine.DroppedNoEffect);
    }

    // Suppression applies identically to a bound flag: a suppressed flag drops the bound
    // voice too, but a held continuous block on OFF still releases (stuck-force guard).
    [Fact]
    public void Bound_Flag_Still_Dropped_When_Suppressed()
    {
        Bind(("CargoScoop:ON", VoiceLibrary.Ids.LandingGearDown));
        _engine.SetSuppressedEffects(new[] { "CargoScoop" });

        var result = _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: Now());

        Assert.Null(result);
        Assert.Empty(Sends(Snapshot()));
        Assert.Equal(1, _engine.DroppedNoEffect);
    }

    // A flag with NO binding keeps its flat/override behavior unchanged (legacy preserved).
    [Fact]
    public void Unbound_Flag_Keeps_Flat_Recipe_When_Others_Are_Bound()
    {
        Bind(("Gear:ON", VoiceLibrary.Ids.LandingGearDown)); // bind Gear only

        _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: Now());

        var sends = Sends(Snapshot());
        Assert.NotEmpty(sends);
        // CargoScoop:ON flat recipe (name == "CargoScoop") played, not the Gear voice.
        Assert.DoesNotContain(sends, s => s.EffectName == VoiceLibrary.Ids.LandingGearDown);
    }

    // Safety: a bound CONTINUOUS voice (the 2-track Lissajous) held on ON must release
    // when the OFF edge fires the same voice — the V2 re-fire-cancels-all-tracks gate
    // applies identically through the binding path (no stuck force, no stacking).
    [Fact]
    public void Bound_Continuous_Flag_Voice_Releases_On_Off_Edge_Refire()
    {
        Bind(("CargoScoop:ON", VoiceLibrary.Ids.HyperspaceSway),
             ("CargoScoop:OFF", VoiceLibrary.Ids.HyperspaceSway));

        _engine.HandleFlagTransition("CargoScoop", on: true, observedAt: Now());
        var afterOn = Snapshot();
        // The 2-track continuous voice engaged (send) but its terminal track holds.
        Assert.Contains(afterOn, s => s.EffectName == $"{VoiceLibrary.Ids.HyperspaceSway}#0"
            && s.Operation == "send");
        Assert.DoesNotContain(afterOn, s => s.EffectName.StartsWith(VoiceLibrary.Ids.HyperspaceSway)
            && s.Operation == "release");

        _engine.HandleFlagTransition("CargoScoop", on: false, observedAt: Now());

        // The re-fire cancelled every held track of the previous voice: the ON-edge
        // blocks released, fresh blocks engaged — no stacking, no stuck force.
        var afterOff = Snapshot();
        Assert.Contains(afterOff, s => s.EffectName.StartsWith(VoiceLibrary.Ids.HyperspaceSway)
            && s.Operation == "release");
        Assert.Contains(afterOff, s => s.EffectName == $"{VoiceLibrary.Ids.HyperspaceSway}#0"
            && s.Operation == "send");
        Assert.Equal(0, _engine.DroppedNoEffect);
    }

    private sealed class TestClock
    {
        public double Now = 100.0;
        public double Invoke() => Now;
    }
}
