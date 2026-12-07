// t_sc_entry_fix (2026-10-20, operator-settled UNIFIED FSD rule):
//   ENTER (supercruise + hyperspace): exactly ONE rearward ramp (DirectionY=18000 REAR), no delay.
//   LEAVE (supercruise exit + hyperspace arrival): exactly ONE forward ramp (DirectionY=0 FORWARD).
//   No spurious/double/stacked fires at either transition.
// A SUPERCRUISE jump previously stacked THREE ramps on entry (FSDJump-on-StartJump +
// SupercruiseEntry + a trailing FSDJump on fsdJump:OFF), and the SupercruiseEntry kick's
// REAR direction was flattened to FORWARD by a stale direction-less config override
// (direction [0,0]).
// t_fsd_jump_unified (2026-10-20, operator FINAL): BOTH jump types get exactly
// 'one on enter, one on leave'. Both used to leak spurious ramps from the raw Status
// fsdJump flag — supercruise's StartJump "fsdJump:ON" (the early forward push) and trailing
// "fsdJump:OFF"; hyperspace's StartJump "fsdJump:ON" (extra forward) AND trailing
// "fsdJump:OFF" (a duplicate-arrival forward), for up to TWO spurious ramps on top of the
// wanted deck. These tests pin the fix: supercruise entry = exactly ONE REAR ramp (no
// StartJump forward push, no FSDJump/double fire, no delay), exit = exactly ONE forward ramp;
// hyperspace = exactly TWO total (REAR deferred entry + FORWARD arrival), no StartJump
// forward, no duplicate arrival — protected from regression.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Tests;

public class SupercruiseEntryFfbTests
{
    private const string EntryName = "SupercruiseEntry";
    private const string ExitName = "SupercruiseExit";
    private const string ChargeName = "__fsd_charge";

    private static IReadOnlyDictionary<string, object> Jump(string type)
        => new Dictionary<string, object> { ["JumpType"] = type };

    private static (EffectEngine engine, List<Signal> signals) Rig()
    {
        var engine = new EffectEngine(
            fsdChargeSweepInterval: TimeSpan.Zero,
            fsdCooldownSweepInterval: TimeSpan.Zero,
            oneShotDelayCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        return (engine, signals);
    }

    private static Voice RampVoice(string id = "trailing_fsd_jump")
        => new(id, "auto", new[]
        {
            new VoiceTrack(new[]
            {
                new VoiceStep("ramp", 0.85, 600, Axis: "y", DirY: 0),
            }),
        });

    private static IReadOnlyList<Signal> RampSends(IEnumerable<Signal> signals)
        => signals.Where(s => s.Operation == "send" && s.EffectType == "ramp").ToList();

    [Fact]
    public void Supercruise_Jump_Fires_Exactly_One_REAR_Entry_Ramp_No_FSDJump_No_Delay()
    {
        // The operator's full supercruise jump, in journal order:
        //   StartJump(Supercruise)   -> charge buzz only (no ramp); the raw Status
        //                              fsdJump:ON ramp ('early forward push') is suppressed
        //   FSDJump(Supercruise)     -> MUST NOT fire the FSDJump arrival ramp (was the spurious bump)
        //   SupercruiseEntry         -> THE single wanted entry ramp (REAR 18000)
        //   trailing Status fsdJump:OFF (bound to a ramp voice) -> MUST NOT fire (was the 3rd bump)
        var (engine, signals) = Rig();
        engine.SetVoiceBindings(new Dictionary<string, string>
        {
            ["fsdJump:ON"] = "fsdjump_on",
            ["fsdJump:OFF"] = "trailing_fsd_jump",
        });
        engine.SetVoices(new Dictionary<string, Voice>
        {
            ["fsdjump_on"] = RampVoice("fsdjump_on"),
            ["trailing_fsd_jump"] = RampVoice(),
        });

        engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Supercruise"));
        // t_fsd_jump_unified: the Status "fsdJump:ON" at StartJump is the spurious 'early
        // forward push' — it MUST be dropped while the jump is in-flight (no StartJump ramp).
        var fsdJumpOn = engine.HandleFlagTransition("fsdJump", on: true, observedAt: 0.05);
        Assert.Null(fsdJumpOn);
        var fsdJump = engine.HandleJournalEvent("FSDJump", observedAt: 0.5, extra: Jump("Supercruise"));

        // FSDJump must be suppressed entirely on a supercruise jump (release only, no kick, no primary).
        Assert.Null(fsdJump);
        Assert.Empty(engine.ActiveBlocks());   // charge released, no held sway

        // The ONE wanted entry ramp fires synchronously (no deferred delay) at SupercruiseEntry.
        var entryStart = engine.HandleJournalEvent(EntryName, observedAt: 1.0);
        Assert.NotNull(entryStart);
        Assert.Equal("start", entryStart!.Operation);

        // The trailing fsdJump:OFF must be dropped while in the supercruise jump.
        var trailing = engine.HandleFlagTransition("fsdJump", on: false, observedAt: 2.0);
        Assert.Null(trailing);

        // Exactly ONE ramp send across the WHOLE supercruise jump: the SupercruiseEntry kick.
        var ramps = RampSends(signals);
        Assert.Single(ramps);
        var kick = ramps[0];

        // It is the SupercruiseEntry kick: REAR direction, Y axis, ramp, no delay (fired now).
        Assert.Equal(EntryName, kick.EffectName);
        Assert.Equal(18000, kick.DirectionY);   // REAR reaches the engine signal (→ wire)
        Assert.Equal(0, kick.DirectionX);
        Assert.Equal("ramp", kick.EffectType);
        Assert.Equal("y", kick.Axis);
        Assert.Equal(EffectTuning.FsdEntryKickMagnitude, kick.Magnitude);
        Assert.Equal(EffectTuning.FsdEntryKickDurationMs, kick.DurationMs);
        // NO FSDJump ramp ever emitted (the two spurious fires are gone).
        Assert.DoesNotContain(ramps, r => r.EffectName == "FSDJump");
        // The entry fired immediately: no delayed fire was scheduled, so nothing is pending.
        Assert.Contains(signals, s => s.Operation == "start" && s.EffectName == EntryName);
    }

    [Fact]
    public void Supercruise_Entry_Forces_REAR_Over_Stale_Forward_Override_With_No_Delay()
    {
        // Direction-drop root cause: the live config saved a SupercruiseEntry override with
        // direction [0,0] (broadly "no direction"), which flattened the kick to FORWARD.
        // The unified rule fixes the entry direction to REAR unconditionally while still
        // honoring an override's magnitude/type/duration — and NEVER delays supercruise entry.
        var (engine, signals) = Rig();
        engine.SetEffectOverrides(new[]
        {
            new EffectSpec(EntryName, "ramp", 0.9, 700, "y", DirectionY: 0, StartDelayMs: 0),
        });

        var start = engine.HandleJournalEvent(EntryName, observedAt: 0.0);
        Assert.NotNull(start);

        var ramps = RampSends(signals);
        Assert.Single(ramps);
        var kick = ramps[0];
        Assert.Equal(0.9, kick.Magnitude);      // override magnitude honored
        Assert.Equal(700, kick.DurationMs);     // override duration honored
        Assert.Equal(18000, kick.DirectionY);   // REAR FORCED — the override's forward [0,0] cannot clobber
        Assert.Equal(0, kick.DirectionX);
        // No delay: registered+started synchronously (the ramp send is already emitted).
        Assert.Contains(signals, s => s.Operation == "start" && s.EffectName == EntryName);
    }

    [Fact]
    public void SupercruiseExit_Remains_Single_Forward_Ramp_And_Clears_Supercruise_State()
    {
        // Supercruise EXIT is unchanged intent: ONE forward ramp (dirY 0) on SupercruiseExit —
        // no rear flip — and it clears the supercruise-jump state so a later fsdJump:OFF is not
        // spuriously suppressed (the suppression is supercruise-entry-scoped).
        var (engine, signals) = Rig();
        engine.SetVoiceBindings(new Dictionary<string, string> { ["fsdJump:OFF"] = "trailing_fsd_jump" });
        engine.SetVoices(new Dictionary<string, Voice> { ["trailing_fsd_jump"] = RampVoice() });

        engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Supercruise"));
        engine.HandleJournalEvent(EntryName, observedAt: 1.0);
        signals.Clear();

        var exitStart = engine.HandleJournalEvent(ExitName, observedAt: 2.0);
        Assert.NotNull(exitStart);

        var ramps = RampSends(signals);
        Assert.Single(ramps);                   // exactly one exit ramp, no stacking
        var exitKick = ramps[0];
        Assert.Equal(ExitName, exitKick.EffectName);
        Assert.Equal(0, exitKick.DirectionY);   // FORWARD (opposite of the REAR entry)
        Assert.Equal("ramp", exitKick.EffectType);

        // State cleared by the exit: a trailing fsdJump:OFF now plays its bound voice again.
        signals.Clear();
        var trailing = engine.HandleFlagTransition("fsdJump", on: false, observedAt: 3.0);
        Assert.NotNull(trailing);
        Assert.NotEmpty(RampSends(signals));
    }

    [Fact]
    public void Hyperspace_Jump_Stays_Exactly_Two_Total_Entry_REAR_Plus_Arrival()
    {
        // PROTECT HYPERSPACE FROM REGRESSION: the operator's settled rule keeps hyperspace at
        // exactly TWO total ramps — the entry jolt (REAR) on StartJump and the arrival kick on
        // FSDJump. The supercruise suppression must never leak into hyperspace fire counts.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero,
            fsdChargeSweepInterval: TimeSpan.Zero);

        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);

        engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Hyperspace"));
        Assert.Empty(RampSends(signals));       // entry jolt deferred, no ramp yet

        // t_27ed2bd6 fsd-kick (merged): the hyperspace ENTRY jolt is deferred FsdEntryKickDelayMs
        // (5000, decoupled from the FSDJump end kick which fires immediately). Advance past it
        // before landing the entry; the arrival kick below is a separate, immediate send.
        now += EffectTuning.FsdEntryKickDelayMs / 1000.0;
        engine.TickDelayedOneShots();           // land the hyperspace-ENTRY jolt
        var afterEntry = RampSends(signals);
        Assert.Single(afterEntry);
        Assert.Equal("__hyperspace_entry", afterEntry[0].EffectName);
        Assert.Equal(18000, afterEntry[0].DirectionY);   // REAR on the hyperspace entry

        signals.Clear();
        engine.HandleJournalEvent("FSDJump", observedAt: now, extra: Jump("Hyperspace"));
        now += 3.0;
        engine.TickDelayedOneShots();           // land the hyperspace ARRIVAL kick
        var afterArrival = RampSends(signals);
        Assert.Single(afterArrival);
        Assert.Equal("FSDJump", afterArrival[0].EffectName);

        // Total across the hyperspace jump = exactly TWO ramp sends (entry + arrival).
        Assert.Equal(2, afterEntry.Count + afterArrival.Count);
    }

    [Fact]
    public void Hyperspace_Unified_No_StartJump_Forward_No_Duplicate_Arrival_Kills_fsdJump_Flags()
    {
        // t_fsd_jump_unified (operator FINAL): hyperspace must be exactly 'one on enter, one on
        // leave' — ONE REAR deferred entry (StartJump) + ONE FORWARD arrival (FSDJump). The raw
        // Status "fsdJump" flag is routed through voice bindings (matching the live config): at
        // StartJump its ON edge is the spurious extra-forward 'entry' (#20) and after arrival its
        // OFF edge is the spurious duplicate-arrival forward (#27). BOTH must be dropped during
        // the in-flight jump; only the journal deck may fire.
        double now = 0.0;
        var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero,
            fsdChargeSweepInterval: TimeSpan.Zero);
        // Mirror the live config: the FSDJump ARRIVAL kick is FORWARD (leave direction).
        engine.SetEffectOverrides(new[]
        {
            new EffectSpec("FSDJump", "ramp", 0.55, 400, "y", DirectionY: 0, StartDelayMs: 3000),
        });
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

        engine.HandleJournalEvent("StartJump", observedAt: now, extra: Jump("Hyperspace"));
        // Status "fsdJump:ON" lands at the charge start -> MUST NOT fire a forward ramp at
        // StartJump (the spurious extra entry #20); the deferred entry is the only wanted deck.
        Assert.Null(engine.HandleFlagTransition("fsdJump", on: true, observedAt: now + 0.1));
        Assert.Empty(RampSends(signals));       // no StartJump forward push, no ramp yet

        // t_27ed2bd6 fsd-kick (merged): the hyperspace ENTRY jolt is deferred FsdEntryKickDelayMs
        // (5000; the FSDJump end kick below fires at its own configured 3s override delay).
        now += EffectTuning.FsdEntryKickDelayMs / 1000.0;
        engine.TickDelayedOneShots();           // land the hyperspace-ENTRY jolt (REAR)
        var afterEntry = RampSends(signals);
        Assert.Single(afterEntry);
        Assert.Equal("__hyperspace_entry", afterEntry[0].EffectName);
        Assert.Equal(18000, afterEntry[0].DirectionY);   // REAR entry

        signals.Clear();
        engine.HandleJournalEvent("FSDJump", observedAt: now, extra: Jump("Hyperspace"));
        // Status "fsdJump:OFF" trailing the arrival -> MUST NOT fire a duplicate forward ramp
        // (the spurious #27); the journal FSDJump arrival is the ONLY leave kick.
        Assert.Null(engine.HandleFlagTransition("fsdJump", on: false, observedAt: now + 0.1));
        now += 3.0;
        engine.TickDelayedOneShots();           // land the hyperspace ARRIVAL kick (FORWARD)
        var afterArrival = RampSends(signals);
        Assert.Single(afterArrival);
        Assert.Equal("FSDJump", afterArrival[0].EffectName);
        Assert.Equal(0, afterArrival[0].DirectionY);      // FORWARD arrival (the leave)

        // No spurious fires anywhere: exactly ONE entry + ONE leave across the whole jump.
        // Nothing else ever ramps — the fsdJump:ON/OFF bindings and any stray FSDJump duplicates
        // never made it to the deck (the Single checks above already prove no extras).
        Assert.Equal(2, afterEntry.Count + afterArrival.Count);
    }

    [Fact]
    public void Supercruise_Leading_fsdJump_On_Flag_Before_Journal_StartJump_Still_Never_Pushes_Forward()
    {
        // t_fsdflag_lead_race (2026-10-20, operator live test on build 7072f76): the WIRE-VERIFIED
        // race — the Status "fsdJump:ON" flag edge is delivered ~2ms BEFORE the journal StartJump
        // event arms _inFsdJump/_supercruiseJump, so on a supercruise StartJump the forward
        // 'early push' slipped through the gap and fired at 22:30:14.615. This test pins EXACTLY
        // that ordering: feed the fsdJump:ON flag transition FIRST, before any StartJump, and
        // assert NO forward ramp ever reaches the deck — the first FSD kick must be the REAR
        // SupercruiseEntry. (The previous guard gated both edges on the arming latch the flag edge
        // could beat; the fix drops the ON edge unconditionally, so ordering no longer matters.)
        var (engine, signals) = Rig();
        engine.SetVoiceBindings(new Dictionary<string, string>
        {
            ["fsdJump:ON"] = "fsdjump_on",      // forward ramp voice (the spurious early push)
            ["fsdJump:OFF"] = "trailing_fsd_jump", // forward ramp voice (the spurious 3rd fire)
        });
        engine.SetVoices(new Dictionary<string, Voice>
        {
            ["fsdjump_on"] = RampVoice("fsdjump_on"),
            ["trailing_fsd_jump"] = RampVoice(),
        });

        // LIVE ORDERING: the Status "fsdJump:ON" edge ARRIVES BEFORE the journal StartJump.
        var earlyOn = engine.HandleFlagTransition("fsdJump", on: true, observedAt: 0.0);
        Assert.Null(earlyOn);                    // MUST NOT fire the forward push even un-armed
        Assert.Empty(RampSends(signals));        // nothing fired in the arming gap

        // The journal StartJump then arrives (the ~2ms-later arming that used to be too late).
        engine.HandleJournalEvent("StartJump", observedAt: 0.02, extra: Jump("Supercruise"));
        var fsdJump = engine.HandleJournalEvent("FSDJump", observedAt: 0.5, extra: Jump("Supercruise"));
        Assert.Null(fsdJump);                    // spurious arrival suppressed on supercruise

        // The ONE wanted entry ramp fires synchronously at SupercruiseEntry — still REAR.
        var entryStart = engine.HandleJournalEvent(EntryName, observedAt: 1.0);
        Assert.NotNull(entryStart);

        // The trailing fsdJump:OFF (still armed) is dropped — the previous 3rd bump.
        Assert.Null(engine.HandleFlagTransition("fsdJump", on: false, observedAt: 2.0));

        // Exactly ONE ramp across the whole supercruise jump AND it is the REAR entry —
        // the leading forward push is gone, the entry + exit are unaffected.
        var ramps = RampSends(signals);
        Assert.Single(ramps);
        var kick = ramps[0];
        Assert.Equal(EntryName, kick.EffectName);
        Assert.Equal(18000, kick.DirectionY);    // REAR — the first FSD kick is the entry, never forward
        Assert.Equal(0, kick.DirectionX);
        Assert.DoesNotContain(ramps, r => r.EffectName == "FSDJump");
    }
}