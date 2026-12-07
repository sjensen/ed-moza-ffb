// Event → FFB effect mapping (SDD §5), translated into C#.
// This is the single source of truth turning causes into effects.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Mapping;

/// <summary>
/// The default event→effect mapping from SDD §5. Magnitudes are normalized
/// [0,1] (validated for FR-39); a DurationMs of 0 marks a continuous effect
/// that runs until its OFF/release.
/// </summary>
public static class EffectMap
{
    private static EffectSpec Esp(string name, string type, double mag, int dur,
        string axis, bool continuous = false, int periodMs = 200)
        => new(name, type, mag, dur, axis, continuous, periodMs);

    private static EffectSpec Esp(string name, string type, double mag, int dur,
        string axis, bool continuous, int periodMs, int directionX, int directionY)
        => new(name, type, mag, dur, axis, continuous, periodMs, directionX, directionY);

    // t_fsdkickdelay (v3.6): a one-shot with a START DELAY (StartDelayMs > 0) defers its
    // register/send/start to <paramref name="startDelayMs"/> after the event is observed
    // (the FSDJump end-kick / hyperspace entry jolt — see EffectEngine.FireOneShot).
    private static EffectSpec Esp(string name, string type, double mag, int dur,
        string axis, bool continuous, int periodMs, int directionX, int directionY, int startDelayMs)
        => new(name, type, mag, dur, axis, continuous, periodMs, directionX, directionY,
            StartDelayMs: startDelayMs);

    /// <summary>Status.json flag bit → ON/OFF effect (SDD §5.1). null = hook only.</summary>
    private static readonly IReadOnlyDictionary<int, (EffectSpec? On, EffectSpec? Off)>
        FlagEffects = BuildFlagMap();

    /// <summary>Journal event name → effect (SDD §5.2). Missing key = no default.</summary>
    private static readonly IReadOnlyDictionary<string, EffectSpec?> JournalEffects =
        BuildJournalMap();

    private static Dictionary<int, (EffectSpec?, EffectSpec?)> BuildFlagMap() => new()
    {
        [0] = (null, null),                       // Docked (journal preferred, FR-33)
        [1] = (null, null),                       // Landed (journal preferred, FR-33)
        // t_90bac8f4: gear = ~2s SLIGHT vibration ending at the gear-limit stop
        // (landing-gear limit stop, corrected 2026-10-15), firing on BOTH deploy (bit2 ON) and
        // retract (bit2 OFF). Operator feel: "just a slight vibration".
        [2] = (Esp("Gear", "sine", 0.18, 2000, "y"),
               Esp("Gear", "sine", 0.15, 2000, "y")),
        // t_90bac8f4 + operator 2026-10-16 (SHIELDS-UP): Shields (bit 3) ON = a FAST→SLOW
        // DECELERATING slight buzz — sine 0.06 on X, period sweeping ~6ms→~25ms over
        // ~500ms (the decel-seam voice in the engine, not a fixed constant). The map
        // carries the START-period spec; the engine's Shields decel seam re-sends the
        // swept period over the window (same mechanism FSD-cooldown uses).
        [3] = (Esp("Shields", EffectTuning.ShieldsType, EffectTuning.ShieldsMagnitude, 500,
                   EffectTuning.ShieldsAxis, periodMs: EffectTuning.ShieldsStartPeriodMs), null),
        [4] = (Esp("Supercruise", EffectTuning.SupercruiseType, EffectTuning.SupercruiseMagnitude, 0, EffectTuning.SupercruiseAxis, continuous: true, periodMs: EffectTuning.SupercruisePeriodMs), null),
        [5] = (null, null),                       // FlightAssistOff hook
        // t_90bac8f4: hardpoints = deploy/retract ONLY, NO weapon-fire recoil
        // (fired-verify 2026-10-15). Feel = vibration (~1.5s periodic sine) then a
        // soft thunk, firing on BOTH deploy (bit6 ON) and retract (bit6 OFF). The
        // trailing soft thunk is approximated by the effect's termination this pass.
        [6] = (Esp("Hardpoints", "sine", 0.35, 1500, "x"),
               Esp("Hardpoints", "sine", 0.30, 1500, "x")),
        [7] = (null, null),                       // InWing hook
        [8] = (null, null),                       // Lights (none)
        // t_90bac8f4 + operator 2026-10-16: cargo scoop = a HYDRAULIC ramp
        // (deploy = progressive open toward 0.35 over ~500ms on Y; retract =
        // gentler close toward 0.25 over ~600ms), NOT the old flat 150ms square
        // that read as a thunk. Tunable via EffectTuning consts / overlay.
        [9] = (EffectTuning.ScoopDeploySpec(),
               EffectTuning.ScoopRetractSpec()),
        [10] = (null, null),                      // SilentRunning hook
        [11] = (Esp("Scooping", EffectTuning.ScoopingType, EffectTuning.ScoopingMagnitude, 0, EffectTuning.ScoopingAxis, continuous: true, periodMs: EffectTuning.ScoopingPeriodMs), null),
        [12] = (null, null), [13] = (null, null), [14] = (null, null), [15] = (null, null),
        [16] = (Esp("MassLocked", EffectTuning.MassLockedInertiaType, EffectTuning.MassLockedInertiaMagnitude, 0, EffectTuning.MassLockedInertiaAxis, continuous: true), null),
        [17] = (Esp("FsdCharging", EffectTuning.FsdChargeType, EffectTuning.FsdChargeMagnitude, 0, EffectTuning.FsdChargeAxis, continuous: true, periodMs: EffectTuning.FsdChargePeriodMs), null),
        [18] = (Esp("FsdCooldown", EffectTuning.FsdCooldownType, EffectTuning.FsdCooldownMagnitude, 0, EffectTuning.FsdCooldownAxis, continuous: true, periodMs: EffectTuning.FsdCooldownStartPeriodMs), null),
        [19] = (Esp("LowFuel", "square", 0.50, 200, "y"), null),
        // t_overheat_warn (2026-10-16): the Overheating flag (bit 20, ON while the
        // heat warning is active) now drives a REPEATING two-layer buzz cadence in
        // the engine, NOT a single continuous sine. EffectMap carries the BUZZ spec
        // (the engine's HandleFlagTransition routes bit20 through the overheat
        // warning cadence seam, whose warning layer re-fires this square buzz with
        // accelerating gaps). Default suppression mirrors the pre-existing overlap
        // with MOZA's native Overheat Warning.
        [20] = (Esp("Overheating", EffectTuning.OverheatBuzzType, EffectTuning.OverheatBuzzMagnitude, EffectTuning.OverheatWarningBuzzMs, EffectTuning.OverheatBuzzAxis, periodMs: EffectTuning.OverheatBuzzPeriodMs), null),
    };

    private static Dictionary<string, EffectSpec?> BuildJournalMap() => new()
    {
        // Travel / FSD
        // t_90bac8f4: StartJump/FSDCharge are the MOZA StartJump charge buzz — a
        // continuous PERIODIC sine held through the charge (released at FSDJump or
        // FsdCharging:OFF). The engine routes these to the __fsd_charge recipe voice.
        ["StartJump"] = Esp("StartJump", EffectTuning.FsdChargeType, EffectTuning.FsdChargeMagnitude, 0, EffectTuning.FsdChargeAxis, continuous: true, periodMs: EffectTuning.FsdChargePeriodMs),
        ["FSDCharge"] = Esp("FSDCharge", EffectTuning.FsdChargeType, EffectTuning.FsdChargeMagnitude, 0, EffectTuning.FsdChargeAxis, continuous: true, periodMs: EffectTuning.FsdChargePeriodMs),
        // t_90bac8f4 + t_fsdentryexit (2026-10-16) + v3.1 (2026-10-17) + t_27ed2bd6 (2026-10-19):
        // FSDJump fires the one-shot ARRIVAL END-kick after releasing the charge buzz/∞-sway.
        // Operator FINAL 2026-10-19: FSD entry/exit is FORWARD/BACKWARD SURGE, Y axis NEVER X.
        // This arrival kick is RAMP 0->0.85/Y/dir(0,0)=FRONT/800ms — DECOUPLED from the
        // hyperspace ENTRY (rear/5000ms) as its own END kick, with NO added start delay
        // (fires at FSDJump). Was the entry's rear kick w/ FsdKickDelayMs under v3.6.
        ["FSDJump"] = Esp("FSDJump", EffectTuning.FsdEndKickType, EffectTuning.FsdEndKickMagnitude, EffectTuning.FsdEndKickDurationMs, EffectTuning.FsdEndKickAxis, false, 200, EffectTuning.FsdEndKickDirectionX, EffectTuning.FsdEndKickDirectionY, EffectTuning.FsdEndKickDelayMs),
        // t_fsdentryexit + operator FINAL v3.1 (2026-10-17): FSD entry/exit is FORWARD/
        // BACKWARD SURGE — Y axis, never X. ENTRY (hyperspace StartJump lead-in +
        // SupercruiseEntry) = RAMP 0->0.65/Y/dir(0,18000)=REAR/800ms (soft->hard push
        // of the stick to the REAR). EXIT (SupercruiseExit drop-out) = RAMP
        // 0->0.65/Y/dir(0,0)=FRONT/800ms (opposite dir for exit).
        ["SupercruiseEntry"] = Esp("SupercruiseEntry", EffectTuning.FsdEntryKickType, EffectTuning.FsdEntryKickMagnitude, EffectTuning.FsdEntryKickDurationMs, EffectTuning.FsdEntryKickAxis, false, 200, EffectTuning.FsdEntryKickDirectionX, EffectTuning.FsdEntryKickDirectionY),
        ["SupercruiseExit"] = Esp("SupercruiseExit", EffectTuning.FsdExitKickType, EffectTuning.FsdExitKickMagnitude, EffectTuning.FsdExitKickDurationMs, EffectTuning.FsdExitKickAxis, false, 200, EffectTuning.FsdExitKickDirectionX, EffectTuning.FsdExitKickDirectionY),
        // Combat
        // t_combat_impact (2026-10-16, tuned): BOTH UnderAttack + HullDamage are
        // centered FORWARD jolts (square, axis y, dir 0,0) — 'no wiggle, needs to
        // feel like an impact'. UnderAttack (shield-hit) is the SOFTER square 0.15/
        // 100ms; HullDamage (hull hit) is the HARDER square 0.51/140ms.
        ["HullDamage"] = Esp("HullDamage", EffectTuning.HullDamageType, EffectTuning.HullDamageMagnitude, EffectTuning.HullDamageDurationMs, EffectTuning.CombatImpactAxis, false, 200, EffectTuning.CombatImpactDirectionX, EffectTuning.CombatImpactDirectionY),
        ["UnderAttack"] = Esp("UnderAttack", EffectTuning.UnderAttackType, EffectTuning.UnderAttackMagnitude, EffectTuning.UnderAttackDurationMs, EffectTuning.CombatImpactAxis, false, 200, EffectTuning.CombatImpactDirectionX, EffectTuning.CombatImpactDirectionY),
        ["Interdicted"] = Esp("Interdicted", "sine", 0.50, 400, "x"),
        ["Interdiction"] = Esp("Interdiction", "sine", 0.50, 400, "x"),
        ["EscapeInterdiction"] = Esp("EscapeInterdiction", "sine", 0.55, 500, "x"),
        ["Died"] = Esp("Died", "damper", 0.90, 1200, "both"),
        ["CockpitBreached"] = Esp("CockpitBreached", "damper", 0.85, 1000, "both"),
        // t_overheat_damage (2026-10-16): the HeatDamage journal event (fires only
        // past ~100% heat when the ship takes heat damage) drives the URGENT fast
        // pulse layer — the SAME 0.10 square buzz but as a barely-paused rapid
        // pulse (100ms buzz / 15ms gap). Routed through the engine's overheat
        // heat-damage burst seam (not a plain one-shot) so the cadence is right.
        ["HeatDamage"] = Esp("HeatDamage", EffectTuning.OverheatBuzzType, EffectTuning.OverheatBuzzMagnitude, EffectTuning.OverheatDamageBuzzMs, EffectTuning.OverheatBuzzAxis, periodMs: EffectTuning.OverheatBuzzPeriodMs),
        // Deployment / Docking / SRV / Fighter
        // Revert t_f37994a6: SRV deploy/retrieve are the flat single-effect constant
        // 0.35/200/y (the EffectMap SRV single-effect recipe — operator's VR verdict:
        // the multi-phase ratchet/grind does not sync to the real SRV bay animation).
        ["LaunchSRV"] = Esp("LaunchSRV", "constant", 0.35, 200, "y"),
        ["DockSRV"] = Esp("DockSRV", "constant", 0.35, 200, "y"),
        // v3.4.3 (operator-tuned 2026-10-17, FINAL LOCKED): the MaterialCollected journal event —
        // every cargo canister / material scoop pickup — fires the cargo-COLLECT
        // 4-phase gesture (square THUNK 0.25/60ms BACK -> PAUSE -> triangle hydraulic
        // MOVE 0.08/2400ms@30ms FORWARD -> square END CLICK 0.18/40ms) on ONE block.
        // It is a COLLECTION event for
        // ANY vehicle (ship OR SRV) and must NOT be gated by the SRV ship-class
        // filter, so it is deliberately NOT in ShipClassJournalEvents. A recorded
        // "MaterialCollected" overlay (ffb-save --seq) wins; else compiled phases.
        ["MaterialCollected"] = EffectTuning.MaterialCollectedSpec(),
        // t_fighter_seq (2026-10-16, tuned): LaunchFighter/DockFighter are FULL
        // multi-phase ~5s gestures played back-to-back on ONE block via the same
        // sequence machinery as the scoop — the engine emits the WHOLE timeline,
        // not separate blocks fighting. Launch = triangle 0.12/4500ms travel ->
        // pause 1500ms -> square 0.40/140 thump; Dock = square 0.20/120 light thump
        // -> pause 700ms -> triangle 0.05/4500ms gentle forward push.
        // (operator 2026-10-16: Launch pause 500 -> 1500ms so the end thump lands on
        // the actual in-game launch completion, ~6.1s total.)
        ["LaunchFighter"] = EffectTuning.PhasedSpec("LaunchFighter", "LaunchFighter", EffectTuning.FighterLaunchPhases()),
        ["DockFighter"] = EffectTuning.PhasedSpec("DockFighter", "DockFighter", EffectTuning.FighterRetrievePhases()),
        // t_launch_eject (2026-10-16, tuned 'I like it'): quick single-eject items
        // fire a short forward square thump 0.28/100ms. NOT applied to LaunchFighter/
        // LaunchSRV (those are multi-phase deploy). NOTE (v3 correction): only
        // LaunchDrone is a REAL Elite Dangerous journal event — heat sinks and probes
        // emit NO journal event (verified against the official journal spec + real
        // journals), so LaunchDrone is the ONLY trigger for the launch-eject thump
        // (launching any limpet). Heat-sink feel would need physical-bind input (no
        // journal signal) — noted for the composite-source enhancement.
        ["LaunchDrone"] = Esp("LaunchDrone", EffectTuning.LaunchEjectType, EffectTuning.LaunchEjectMagnitude, EffectTuning.LaunchEjectDurationMs, EffectTuning.LaunchEjectAxis, false, 200, EffectTuning.LaunchEjectDirectionX, EffectTuning.LaunchEjectDirectionY),
        ["DockingRequested"] = Esp("DockingRequested", "constant", 0.20, 150, "x"),
        ["DockingGranted"] = Esp("DockingGranted", "sine", 0.40, 250, "x"),
        ["DockingDenied"] = Esp("DockingDenied", "square", 0.45, 300, "y"),
        ["DockingCancelled"] = Esp("DockingCancelled", "constant", 0.25, 150, "x"),
        ["DockingTimeout"] = Esp("DockingTimeout", "constant", 0.30, 200, "x"),
        ["FuelScoop"] = Esp("FuelScoop", "constant", 0.25, 150, "y"),
        // t_25373a37 MOZA-mirror: System Shutdown. We wire this to the
        // "SystemsShutdown" journal event — the REAL in-game power-down moment
        // (ship systems cut, e.g. a Thargoid shutdown field / weapon kill) — not
        // the plain "Shutdown" teardown marker. "Shutdown" is deliberately left
        // unmapped: the SessionBoundarySuppressor (t_db04bb99) absorbs it as part
        // of the exit-to-menu burst, so wiring an effect to it would be dead in
        // the live/replay path. "SystemsShutdown" is a distinct event that the
        // suppressor does NOT absorb, so this effect genuinely reaches the pilot.
        ["SystemsShutdown"] = Esp("SystemsShutdown", "constant", 0.40, 400, "both"),
        ["ApproachSettlement"] = Esp("ApproachSettlement", "ramp", 0.30, 500, "x"),
        ["ApproachBody"] = Esp("ApproachBody", "ramp", 0.30, 500, "x"),
        ["Touchdown"] = Esp("Touchdown", "constant", 0.50, 180, "y"),
        ["Liftoff"] = Esp("Liftoff", "ramp", 0.30, 300, "y"),
        ["Docked"] = Esp("Docked", "square", 0.35, 200, "y"),
        ["Undocked"] = Esp("Undocked", "square", 0.30, 250, "y"),
    };

    /// <summary>
    /// t_6f00a5e7: journal event names whose meaning is defined in SHIP terms —
    /// the life-cycle/navigation events (Liftoff/Touchdown/Docked/Undocked/gear/
    /// supercruise/atmosphere/approach) that the journal emits for the operator's
    /// ship (or a dismissed ship), NEVER for the SRV they are currently driving.
    /// While VehicleModeTracker.Current == Srv these must be suppressed so the
    /// dismissed ship's motion cannot drive phantom FFB on the wrong vehicle.
    /// Combat/damage events (HullDamage, UnderAttack, Died, Interdicted, …) are
    /// deliberately NOT classified here — an SRV can legitimately be damaged or
    /// attacked, so those must still fire for it. SRV deployment events
    /// (LaunchSRV/DockSRV) and SRV motion telemetry are likewise not ship-class.
    /// </summary>
    private static readonly IReadOnlySet<string> ShipClassJournalEvents = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase)
    {
        "Liftoff", "Touchdown", "Docked", "Undocked",
        "GearDown", "GearUp", "LandingGear", "LandingGearDown", "LandingGearUp",
        "SupercruiseEntry", "SupercruiseExit", "StartJump", "FSDCharge", "FSDJump",
        "AtmosphereStart", "AtmosphereRelease", "AtmosphereEntry",
        "DockingRequested", "DockingGranted", "DockingDenied", "DockingCancelled",
        "DockingTimeout", "FuelScoop", "ApproachSettlement", "ApproachBody",
        "JetConeBoost",   // t_8170d4b5: supercharge happens in the SHIP (never SRV)
    };

    /// <summary>True if a journal event is a ship-class (not SRV) lifecycle/transit event.</summary>
    public static bool IsShipClassJournalEvent(string eventName)
        => ShipClassJournalEvents.Contains(eventName);

    /// <summary>Effect for a journal event, or null if unmapped.</summary>
    public static EffectSpec? ForJournalEvent(string eventName)
        => JournalEffects.TryGetValue(eventName, out var spec) ? spec : null;

    /// <summary>
    /// t_scoopseq general: apply an overlay-recorded deploy/withdraw phase timeline to
    /// ANY flag effect. The static map below stays the compiled fallback; when the
    /// recorded overlay carries a phase list for the effect's "&lt;Name&gt;Deploy" /
    /// "&lt;Name&gt;Retract" ids (ffb-save --seq), the engine plays that multi-phase feel
    /// instead of the single spec — so hardpoints/gear/scoop can be re-tuned in a file
    /// with no rebuild. CargoScoop keeps its own dedicated resolve (deploy is NOT the
    /// reverse of retract); every other effect derives withdraw via reverse+invert.
    /// </summary>
    private static EffectSpec? ApplyOverlayTimeline(EffectSpec? baseSpec, bool on)
    {
        if (baseSpec is null) return null;
        var name = baseSpec.Name;
        // CargoScoop: deploy/retract are both independently tuned (deploy has a thunk,
        // retract does not) — honor that explicit pair, not the generic reverse+invert.
        if (string.Equals(name, "CargoScoop", StringComparison.OrdinalIgnoreCase))
            return on ? EffectTuning.ScoopDeploySpec() : EffectTuning.ScoopRetractSpec();

        // t_gearseq3 (v3.3, operator FINAL): Gear deploy AND retract are the SAME forward
        // timeline (triangle travel -> constant LOCK THUNK). Both-ways-forward — NOT the
        // generic reverse+invert that flipped retract to 18000 BACKWARD. Honor the explicit
        // "GearDeploy"/"GearRetract" overlay pair; otherwise the shared compiled forward phases.
        if (string.Equals(name, "Gear", StringComparison.OrdinalIgnoreCase))
            return on ? EffectTuning.GearDeploySpec() : EffectTuning.GearRetractSpec();

        var (deploy, withdraw) = EffectTuning.ResolveDeployWithdrawPhases(
            name + "Deploy", name + "Retract", DefaultDeployPhasesFor(name));
        var phases = on ? deploy : withdraw;
        if (phases is { Count: > 0 })
            return EffectTuning.PhasedSpec(name, on ? name + "Deploy" : name + "Retract", phases);
        return baseSpec;
    }

    /// <summary>Effect for a Status flag transition (bit + on/off), or null.</summary>
    public static EffectSpec? ForFlag(int bit, bool on)
    {
        if (!FlagEffects.TryGetValue(bit, out var row)) return null;
        return ApplyOverlayTimeline(on ? row.On : row.Off, on);
    }

    /// <summary>
    /// Compiled multi-phase DEPLOY default for an effect id (used as the fallback the
    /// general overlay resolve starts from). Non-phase effects (gear, landing etc.) have
    /// no compiled timeline — their base single spec stays the fallback, so no timeline
    /// is applied unless the operator records one.
    /// </summary>
    private static System.Collections.Generic.IReadOnlyList<ScoopPhase>? DefaultDeployPhasesFor(string name)
    {
        if (string.Equals(name, "Hardpoints", StringComparison.OrdinalIgnoreCase))
            return EffectTuning.HardpointsDeployPhases();
        // t_gearseq (operator directive 2026-10-16): gear deploy = the same mechanism
        // travel as hardpoints, but 5s and a slightly lower ~6Hz frequency (bigger
        // actuators); retract derives via ReverseInvert in the general machinery.
        if (string.Equals(name, "Gear", StringComparison.OrdinalIgnoreCase))
            return EffectTuning.GearDeployPhases();
        return null;
    }

    /// <summary>All journal event names with a non-null default effect.</summary>
    public static IReadOnlyList<string> MappedJournalEvents()
        => JournalEffects.Where(kv => kv.Value is not null).Select(kv => kv.Key)
                         .OrderBy(x => x).ToList();

    /// <summary>All Status flag bits with at least one mapped side.</summary>
    public static IReadOnlyList<int> MappedFlagBits()
        => FlagEffects.Where(kv => kv.Value.On is not null || kv.Value.Off is not null)
                      .Select(kv => kv.Key).OrderBy(x => x).ToList();
}