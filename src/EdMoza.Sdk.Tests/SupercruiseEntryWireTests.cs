// t_sc_entry_fix (2026-10-20): end-to-end DirectionY-on-wire assertion for the supercruise
// entry kick. The fixed supercruise jump must put EXACTLY TWO ramps (605) on the wire across
// the whole hop: the SupercruiseEntry kick (DirectionY=18000 REAR) and the SupercruiseExit
// kick (DirectionY=0 FORWARD). The raw Status "fsdJump" flag is routed through voice bindings
// (matching the live config); its ON edge at StartJump was the spurious 'early forward push'
// and its OFF trailing ramp was the spurious 3rd fire — both MUST NOT reach the wire.
// Drives the real engine -> SignalToCommand.Write path, then inspects the exact FfbRamp
// argument order (block, start, end, duration, enableAxis, dirX, dirY).

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Write;

namespace EdMoza.Sdk.Tests;

public class SupercruiseEntryWireTests
{
    private static IReadOnlyDictionary<string, object> Jump(string type)
        => new Dictionary<string, object> { ["JumpType"] = type };

    private static Voice RampVoice(string id)
        => new(id, "auto", new[]
        {
            new VoiceTrack(new[]
            {
                new VoiceStep("ramp", 0.85, 600, Axis: "y", DirY: 0),
            }),
        });

    [Fact]
    public void Supercruise_Jump_Puts_Only_Entry_REAR_And_Exit_Forward_On_Wire()
    {
        // Run the full supercruise jump through the real engine (charge + suppressed
        // fsdJump ON/OFF flag ramps + the single SupercruiseEntry kick + the single exit
        // kick), then push every emitted signal through the same SignalToCommand the live
        // write path uses and find the ramp(s) on the wire.
        var engine = new EffectEngine(fsdChargeSweepInterval: TimeSpan.Zero,
            fsdCooldownSweepInterval: TimeSpan.Zero, oneShotDelayCadence: TimeSpan.Zero);
        // The live config routes the raw fsdJump Status flag through ramp voices (forward).
        // If the shield ever leaks, these would add forward 605 ramps to the wire.
        engine.SetVoiceBindings(new Dictionary<string, string>
        {
            ["fsdJump:ON"] = "fsdjump_on",
            ["fsdJump:OFF"] = "fsdjump_off",
        });
        engine.SetVoices(new Dictionary<string, Voice>
        {
            ["fsdjump_on"] = RampVoice("fsdjump_on"),
            ["fsdjump_off"] = RampVoice("fsdjump_off"),
        });

        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        // t_fsdflag_lead_race (2026-10-20): LIVE ordering — the Status "fsdJump:ON" edge is
        // delivered BEFORE the journal StartJump arms the shield (~2ms gap, build 7072f76
        // wire trace `ADC 605 [27 0 27852 600 6 0 0]` = forward at StartJump). It must NOT
        // reach the wire as a forward 605 ramp; the journal deck owns the entry.
        engine.HandleFlagTransition("fsdJump", on: true, observedAt: 0.0);       // spurious forward push -> suppressed even before arming
        engine.HandleJournalEvent("StartJump", observedAt: 0.02, extra: Jump("Supercruise"));
        engine.HandleJournalEvent("FSDJump", observedAt: 0.5, extra: Jump("Supercruise"));
        engine.HandleJournalEvent("SupercruiseEntry", observedAt: 1.0);
        engine.HandleFlagTransition("fsdJump", on: false, observedAt: 1.5);      // spurious trailing ramp -> suppressed
        engine.HandleJournalEvent("SupercruiseExit", observedAt: 2.0);

        var writer = new SignalToCommand();
        var rampWires = signals
            .Where(s => s.Operation == "send")
            .Select(s => writer.Translate(s))
            .Where(c => c.CommandId == FfbCommandIds.Ramp)   // 605
            .ToList();

        // EXACTLY TWO ramps on the wire for the whole supercruise hop: entry REAR + exit
        // FORWARD. No StartJump forward push; no spurious fsdJump flag ramps; no FSDJump fire.
        Assert.Equal(2, rampWires.Count);

        // FfbRamp argument order: block, start, end, duration, enableAxis, dirX, dirY — so the
        // LAST two are the direction corners and index 6 is DirectionY, index 5 is X.
        var rampInts = rampWires.Select(w => w.Ints().ToList()).ToList();
        Assert.All(rampInts, ints => Assert.Equal(7, ints.Count));

        // First ramp = SupercruiseEntry: REAR reaches the base (was dropped to 0/forward).
        var entry = rampInts[0];
        Assert.Equal(18000L, entry[6]);   // REAR
        Assert.Equal(0L, entry[5]);       // centered X

        // Second ramp = SupercruiseExit: FORWARD (the leave), opposite of the entry.
        var exit = rampInts[1];
        Assert.Equal(0L, exit[6]);        // FORWARD
        Assert.Equal(0L, exit[5]);
    }
}