// t_sot_20261016: SINGLE SOURCE OF TRUTH for the tuned FEEL VOICES (FSD charge
// buzz, FSD cooldown buzz + decel sweep, space-turbulence sway). Every consumer
// reads these authoritative values — the EffectEngine recipe fallbacks, the
// EffectMap default catalog, and the AvaloniaUI Config defaults + load-time
// reconciliation all reference EffectTuning — so the value SHOWN in the UI is
// exactly the value the engine EXECUTES, and a stale persisted config.json can
// never silently run old feel values (the 2026-10-16 root cause: the engine was
// retuned to 0.13/0.09 but the on-disk config carried 0.40/0.35 and won).
//
// Bump RecipeVersion whenever a tuned feel-voice value changes. The config load
// path reconciles a persisted config whose RecipeVersion is older back to these
// authoritative values, so shown == run == tuned.
namespace EdMoza.Harness.Engine;

using System;
using System.Collections.Generic;
using System.IO;
using EdMoza.Harness.Models;

/// <summary>Authoritative tuned feel voices + the current recipe version. The
/// single source both the engine and the UI read; never multiple copies.</summary>
public static class EffectTuning
{
    /// <summary>
    /// Current feel-recipe version. Bump on ANY tuned feel-voice retune so a
    /// persisted config saved before the retune is reconciled on load.
    /// </summary>
    public const int RecipeVersion = 4;

    // ---- FSD charge buzz (t_fsdbuzz + t_fsdchargesweep) -----------------
    // "a sine that is way too big and slow" -> a TIGHT ELECTRICAL BUZZ: subtle,
    // under 0.20. The buzz now also ACCELERATES (operator approved): a smooth build
    // from 50ms (20Hz) at charge start to 17ms (60Hz) held once spooled, over the
    // ~5s charge window (EffectivePeriod -> FsdChargePeriodAt in the engine). The
    // static period below is just the START period / recipe default.
    public const double FsdChargeMagnitude = 0.13;
    public const int FsdChargePeriodMs = 50;     // start period = 20Hz at charge-ON
    public const int FsdChargeSettlePeriodMs = 17; // held 60Hz once spooled
    public const double FsdChargeSweepSec = 5.0;   // ~5s measured charge window
    public const string FsdChargeType = "sine";
    public const string FsdChargeAxis = "both";

    // ---- FSD cooldown buzz + decel sweep (t_fsdcooldown) -----------------
    // A light high-frequency hum that DECELERATES over the cooldown tail.
    public const double FsdCooldownMagnitude = 0.04;
    public const string FsdCooldownType = "sine";
    public const string FsdCooldownAxis = "x";
    public const int FsdCooldownStartPeriodMs = 30;   // fast buzz at t0
    public const int FsdCooldownSettlePeriodMs = 90; // slow tail / hold (tuned 30->90ms, no rock)

    // ---- Space-turbulence tunnel sway (t_hyperspace + t_hyperspaceLissajous) -----
    // A gentle slow sway held through the hyperspace tunnel. 2026-10-16 operator
    // find: a single in-phase 'both'-axis sine renders a STRICT DIAGONAL — it must
    // trace a sideways-8 (infinity) instead, so the sway is TWO periodic voices on
    // TWO blocks (MOZA: one effect = one resultant force, fixed angle — no single
    // effect can trace a Lissajous). X at frequency f (DirX 9000), Y at 2f (DirY 0
    // fwd), Y completing two cycles per X. Defaults are the operator's 2026-10-16
    // feel candidates (~0.22 magnitude, ~1800ms base/slow axis) — A/B from there,
    // tune by feel, then ffb-save --sway to persist with no rebuild.
    public const double SpaceTurbulenceMagnitude = 0.22;   // shared feel candidate (~0.22)
    public const int SpaceTurbulencePeriodMs = 1800;       // slow/X-axis period (~0.56 Hz)
    public const double SpaceTurbulenceRatio = 2.0;        // fast : slow frequency ratio (2:1)
    public const string SpaceTurbulenceDoubledAxis = "y";  // "y" = Y at 2f (sideways-8 ∞); "x" = vertical 8
    public const int SpaceTurbulencePhaseUnits = 0;        // fast-axis phase offset (SDK units 0..36000); 0 = natural 8
    public const string SpaceTurbulenceType = "sine";
    public const string SpaceTurbulenceAxis = "both";

    // ---- FSD ENTRY/EXIT KICKS (operator FINAL 2026-10-17 03:xx, v3.2, supersedes v3.1; t_27ed2bd6 2026-10-19) ----
    // FSD entry/exit is FORWARD/BACKWARD SURGE on Y — never X. Direction ground truth
    // (operator, supersedes the v3 labels): dir(0,0) = FORWARD, dir(0,18000) = REAR.
    //  - ENTRY (hyperspace FSDJump lead-in + SupercruiseEntry): a soft->hard BUILD —
    //    RAMP 0 -> 0.85 / Y / dir(0,18000) = REAR / 800ms, UNIDIRECTIONAL. A held square
    //    past ~250ms reads as a forward cycle, so it MUST be a ramp (never square 604,
    //    which is bidirectional). The hyperspace entry ramp fires as a SEQUENCED lead-in
    //    BEFORE the infinity-sway; SupercruiseEntry is standalone.
    //  - END (FSDJump arrival kick, t_27ed2bd6 2026-10-19): DECOUPLED from the entry and
    //    the supercruise exit — RAMP 0 -> 0.85 / Y / dir(0,0) = FRONT / 800ms, matching
    //    the entry's 800ms ramp build and 0.85 intensity, but pushing FORWARD (the arrival
    //    surge). Was the entry's REAR kick under v3.2; operator: same feel, opposite push.
    //  - EXIT (SupercruiseExit drop-out): RAMP 0 -> 0.85 / Y / dir(0,0) = FRONT
    //    (opposite) / 600ms, UNIDIRECTIONAL.
    public const string FsdEntryKickType = "ramp";
    public const double FsdEntryKickMagnitude = 0.85;
    public const int FsdEntryKickDurationMs = 800;   // was 600 (t_27ed2bd6: 800ms ramp build)
    public const string FsdEntryKickAxis = "y";
    public const int FsdEntryKickDirectionX = 0;     // centered
    public const int FsdEntryKickDirectionY = 18000; // REAR (stick pushed to the rear)
    public const string FsdEndKickType = "ramp";
    public const double FsdEndKickMagnitude = 0.85;  // same intensity as entry
    public const int FsdEndKickDurationMs = 800;     // same 800ms ramp build as entry
    public const string FsdEndKickAxis = "y";
    public const int FsdEndKickDirectionX = 0;       // centered
    public const int FsdEndKickDirectionY = 0;       // FRONT (arrival surge pushes forward)
    public const string FsdExitKickType = "ramp";
    public const double FsdExitKickMagnitude = 0.85;
    public const int FsdExitKickDurationMs = 600;
    public const string FsdExitKickAxis = "y";
    public const int FsdExitKickDirectionX = 0;      // centered
    public const int FsdExitKickDirectionY = 0;      // FRONT (opposite of entry)

    // ---- FSD ENTRY/END KICK START DELAY (v3.6, operator 2026-10-17; t_27ed2bd6 2026-10-19) ----
    // 'the hyperspace and FSD bump occur too early. they need to wait 3 sec then fire.'
    // v3.6 deferred the hyperspace-ENTRY jolt AND the FSDJump end-kick together; the
    // 2026-10-19 operator DECOUPLED them (end kick was firing too early in their feel):
    //  - ENTRY jolt: deferred FsdEntryKickDelayMs (5000) after StartJump before it
    //    physically registers/sends/starts on the base.
    //  - END kick (FSDJump): NO added delay (FsdEndKickDelayMs = 0) — it fires AT
    //    FSDJump, the original pre-v3.6 behavior. The 5s belongs to the ENTRY only.
    // Only the hyperspace ENTRY jolt carries the delay — every other one-shot /
    // continuous voice fires immediately. Read from EffectTuning (not a magic literal)
    // so it is a one-line tune later; a GUI knob is NOT required.
    public const int FsdEntryKickDelayMs = 5000;   // ENTRY jolt (was 3000 under v3.6)
    public const int FsdEndKickDelayMs = 0;        // END kick: NO added delay (fires at FSDJump)

    // ---- CARGO-COLLECT voice (operator-tuned live 2026-10-17, v3.4.3) ------
    // The MaterialCollected journal event (ED emits it on EVERY cargo canister /
    // material scoop pickup) has NO voice in prior builds — the operator picked up
    // cargo and got only the scoop-deploy click, no collection feel. This is a NEW
    // 4-phase gesture fired as ONE back-to-back timeline on ONE block (same machinery
    // as fighter/scoop/gear — never per-phase opens). FINAL LOCKED 2026-10-17:
    //   phase1 square   0.25 /   60ms   (THUNK — pulls BACK, dirY 18000)
    //   phase2 constant 0.00 /  500ms   (PAUSE — silent gap)
    //   phase3 triangle 0.08 / 2400ms @30ms (~33Hz high-freq smooth hydraulic stroke, FORWARD dirY 0)
    //   phase4 square   0.18 /   40ms   (END CLICK)
    // TOTAL = 3.0s (60+500+2400+40 = 3000ms). Each PHASE carries its OWN direction
    // (thunk BACK, move FORWARD, click — mirror what the operator felt on the rig).
    // Overlay-editable post-deploy via `ffb-save --seq MaterialCollected ...` like the
    // other multi-phase voices (ResolveGeneralPhases path + t_sotgap stale-single-phase
    // protection below).
    public const string MaterialCollectedAxis = "y";
    public const int MaterialCollectedDirectionX = 0;                       // single-Y, no corner
    public const string MaterialCollectedPhase1Type = "square";
    public const double MaterialCollectedPhase1Magnitude = 0.25;
    public const int MaterialCollectedPhase1DurationMs = 60;
    public const int MaterialCollectedPhase1PeriodMs = WaveformPeriod.DefaultPeriodMs;
    public const int MaterialCollectedPhase1DirectionY = ThrustVector.DirY_Backward; // 18000 BACK thunk
    public const string MaterialCollectedPhase2Type = "constant";          // PAUSE
    public const double MaterialCollectedPhase2Magnitude = 0.0;
    public const int MaterialCollectedPhase2DurationMs = 500;
    public const int MaterialCollectedPhase2PeriodMs = WaveformPeriod.DefaultPeriodMs;
    public const int MaterialCollectedPhase2DirectionY = ThrustVector.DirY_Forward;  // silent, 0
    public const string MaterialCollectedPhase3Type = "triangle";          // hydraulic move
    public const double MaterialCollectedPhase3Magnitude = 0.08;
    public const int MaterialCollectedPhase3DurationMs = 2400;             // 60+500+2400+40 = 3000ms total
    public const int MaterialCollectedPhase3PeriodMs = 30;                 // ~33Hz high-freq stroke
    public const int MaterialCollectedPhase3DirectionY = ThrustVector.DirY_Forward;  // 0 FORWARD
    public const string MaterialCollectedPhase4Type = "square";            // END CLICK
    public const double MaterialCollectedPhase4Magnitude = 0.18;
    public const int MaterialCollectedPhase4DurationMs = 40;
    public const int MaterialCollectedPhase4PeriodMs = WaveformPeriod.DefaultPeriodMs;
    public const int MaterialCollectedPhase4DirectionY = ThrustVector.DirY_Forward;  // click forward

    // ---- Cargo-scoop hydraulic feel (operator 2026-10-16, t_scoopseq) ---------
    // The operator LIVE-TUNED the scoop on the harness and APPROVED a MULTI-PHASE
    // gesture, NOT a single effect. Deploy (open) plays three phases back-to-back
    // on ONE engine block, each superseding the previous after its duration:
    //   phase1 square 0.30 / 70ms            (sharp engagement pulse)
    //   phase2 triangle 0.14 / 2000ms @150ms (~6.7Hz low-amplitude mechanical buzz)
    //   phase3 square 0.65 / 50ms            (the closing thunk)
    // Retract (close) plays phase1+2 only (NO thunk). Both run ~2.1s. Direction:
    // DEPLOY pushes FORWARD (dirY 0), RETRACT pulls BACKWARD (dirY 18000), both on
    // the single-Y pivot (CargoScoopDirectionX = 0). These ride the Signal -> wire
    // payload (DirectionX/DirectionY + the DirectionEnable bit) exactly like the
    // direction-coder's single-spec scoop did; here every PHASE carries them.
    public const string CargoScoopAxis = "y";

    public const string CargoScoopPhase1Type = "square";
    public const double CargoScoopPhase1Magnitude = 0.30;
    public const int CargoScoopPhase1DurationMs = 70;
    public const int CargoScoopPhase1PeriodMs = WaveformPeriod.DefaultPeriodMs; // square: sharp pulse, default period

    public const string CargoScoopPhase2Type = "triangle";
    public const double CargoScoopPhase2Magnitude = 0.14;
    public const int CargoScoopPhase2DurationMs = 2000;   // the long mechanical buzz
    public const int CargoScoopPhase2PeriodMs = 150;      // ~6.7Hz

    public const string CargoScoopDeployThunkType = "square";
    public const double CargoScoopDeployThunkMagnitude = 0.65;
    public const int CargoScoopDeployThunkDurationMs = 50;
    public const int CargoScoopDeployThunkPeriodMs = WaveformPeriod.DefaultPeriodMs;

    public const int CargoScoopDeployDirectionY = ThrustVector.DirY_Forward;    // 0 = FORWARD
    public const int CargoScoopRetractDirectionY = ThrustVector.DirY_Backward;  // 18000 = BACKWARD
    public const int CargoScoopDirectionX = 0;                                   // single-Y, no lateral corner

    // ---- Hardpoints deploy/retract timeline (operator approved 2026-10-16, t_hardseq) ----
    // The general multi-phase overlay (t_scoopseq generalized, EffectMap.ForFlag bit6)
    // now carries the operator's APPROVED hardpoint gesture as a compiled default:
    //   phase1 ramp      0.20 /  500ms              (hatch open)
    //   phase2 triangle  0.11 / 3900ms @140ms       (mechanism cross-pane vibration)
    //   phase3 square    0.45 /   40ms              (sharp click at seat)
    //   phase4 constant  0.00 /  280ms              (delay / dwell ~silence)
    //   phase5 constant  0.20 /  100ms              (the soft bump at the lock)
    // Total ~4.8s, all FORWARD (dirY 0) on the single-Y pivot. RETRACT is NOT a
    // separate record — it DERIVES via ReverseInvert (reverse order + invert dirY to
    // 18000 BACKWARD), per the general overlay rule. An explicit "HardpointsDeploy" /
    // "HardpointsRetract" overlay record (ffb-save --seq) still wins (operator re-tune).
    public const string HardpointsAxis = "y";
    public const int HardpointsDeployDirectionY = ThrustVector.DirY_Forward;    // 0 FORWARD (deploy)
    public const int HardpointsRetractDirectionY = ThrustVector.DirY_Backward;  // 18000 BACKWARD (derived)
    public const int HardpointsDirectionX = 0;                                   // single-Y, no lateral corner

    public const string HardpointsPhase1Type = "ramp";
    public const double HardpointsPhase1Magnitude = 0.20;
    public const int HardpointsPhase1DurationMs = 500;
    public const int HardpointsPhase1PeriodMs = WaveformPeriod.DefaultPeriodMs;

    public const string HardpointsPhase2Type = "triangle";
    public const double HardpointsPhase2Magnitude = 0.11;
    public const int HardpointsPhase2DurationMs = 3900;
    public const int HardpointsPhase2PeriodMs = 140;      // ~7.1Hz mechanism vibration

    public const string HardpointsPhase3Type = "square";
    public const double HardpointsPhase3Magnitude = 0.45;
    public const int HardpointsPhase3DurationMs = 40;
    public const int HardpointsPhase3PeriodMs = WaveformPeriod.DefaultPeriodMs;

    public const string HardpointsPhase4Type = "constant";   // delay / dwell (~silence)
    public const double HardpointsPhase4Magnitude = 0.0;
    public const int HardpointsPhase4DurationMs = 280;
    public const int HardpointsPhase4PeriodMs = WaveformPeriod.DefaultPeriodMs;

    public const string HardpointsPhase5Type = "constant";   // the soft bump
    public const double HardpointsPhase5Magnitude = 0.20;
    public const int HardpointsPhase5DurationMs = 100;
    public const int HardpointsPhase5PeriodMs = WaveformPeriod.DefaultPeriodMs;

    // ---- LANDING GEAR deploy/retract (operator FINAL 2026-10-17, v3.3, t_gearseq3) ----
    // The gear feel is the SAME mechanism travel as the hardpoints but LONGER (4.5s)
    // at a slightly LOWER ~6Hz frequency (bigger actuators), ending in an END-STOP
    // LOCK THUNK:
    //   phase1 triangle 0.11 / 4500ms @165ms (~6Hz)  Y travel
    //   phase2 constant 0.32 / 60ms                  the LOCK THUNK (CONSTANT 604
    //                                                UNIDIRECTIONAL — NEVER square 603,
    //                                                which is bidirectional; operator caught this).
    // Total ~4.56s. SAME for deploy AND retract, BOTH dir(0,0) FORWARD — the old
    // GearRetractDirectionY=18000 BACKWARD-derived flip (ReverseInvert) is REMOVED for
    // both-ways-forward. Gear resolves as a dedicated pair like CargoScoop (NOT derived
    // via reverse+invert). Operator re-tune path: ffb-save --seq "GearDeploy"/"GearRetract".
    public const string GearAxis = "y";
    public const int GearDeployDirectionY = ThrustVector.DirY_Forward;   // 0 FORWARD (deploy)
    public const int GearRetractDirectionY = ThrustVector.DirY_Forward;  // 0 FORWARD (retract, NO flip)
    public const int GearThunkDirectionY = ThrustVector.DirY_Forward;    // 0 FORWARD lock thunk
    public const int GearDirectionX = 0;                                  // single-Y, no lateral corner
    public const string GearPhase1Type = "triangle";
    public const double GearPhase1Magnitude = 0.11;
    public const int GearPhase1DurationMs = 4500;
    public const int GearPhase1PeriodMs = 165;   // ~6Hz, slightly lower than hardpoints' 140ms
    public const string GearPhase2Type = "constant";   // 604 unidirectional LOCK THUNK, never square
    public const double GearPhase2Magnitude = 0.32;
    public const int GearPhase2DurationMs = 60;
    public const int GearPhase2PeriodMs = WaveformPeriod.DefaultPeriodMs;

    // ---- SUPERCRUISE hum (operator FINAL 2026-10-16, t_sc_hum) ------------
    // A low sustained travel hum fired while the Supercruise status flag/state is
    // active, released on clear. NO ramp — it engages at its tuned level and holds.
    // sine 0.02 / BOTH axes (X renders via engine EffectiveXDirection 9000) /
    // period 12 (~83Hz). (0.025@100Hz too strong; 0.02@100Hz too fast; final 0.02@83Hz.)
    public const double SupercruiseMagnitude = 0.02;
    public const string SupercruiseType = "sine";
    public const string SupercruiseAxis = "both";
    public const int SupercruisePeriodMs = 12;        // ~83Hz
    public const int SupercruiseDirectionX = 9000;    // engine auto-defaults this for 'both'

    // ---- Supercruise thrust-pull scale (operator 2026-10-16, t_sc_thrust) ----
    // The surge/Y thrust pull runs HOT while cruising in-system (low wake). Scope a
    // gentler pull there: ~0.6x to the surge/thrust gain ONLY in
    // FlightRegime.Supercruise (NOT hyperspace FSDJump, NOT NormalSpace — those stay
    // full). Overlay-editable (recorded-defaults style) so Scott can retune in-game
    // without a rebuild.
    public const double SupercruiseThrustScale = 0.6;

    // ---- Mass-locked TRUE INERTIA (operator 2026-10-16, t_inertia) -------
    // 'heavier feel, not harder to move' = a genuine MOZA/DirectInput INERTIA
    // condition, NOT a stiffer spring/damper (inertia resists a CHANGE in the
    // applied force — the base needs its own load decrement -> a heavy, massy
    // stick). Tuned ~0.35 to start (placeholder was damper 0.35; the write-path
    // subtype fix lets a real inertia render in-game, then re-tune by feel).
    public const double MassLockedInertiaMagnitude = 0.35;
    public const string MassLockedInertiaType = "inertia";
    public const string MassLockedInertiaAxis = "both";

    // ---- Combat impact pair (tuned 2026-10-16, 'not bad' / ~near-final) ---
    // BOTH centered FORWARD jolts (axis y, dir 0,0) — ED does not give hit
    // direction -> the impact is in the MIDDLE. Single clean square, NO wiggle
    // (operator: 'no need to wiggle, it needs to feel like an impact').
    public const string CombatImpactAxis = "y";
    public const int CombatImpactDirectionX = 0;
    public const int CombatImpactDirectionY = 0;      // forward, centered

    public const string UnderAttackType = "square";
    public const double UnderAttackMagnitude = 0.15;  // shield-hit (softer)
    public const int UnderAttackDurationMs = 100;

    public const string HullDamageType = "square";
    public const double HullDamageMagnitude = 0.51;   // hull hit (harder)
    public const int HullDamageDurationMs = 140;

    // ---- Launch-eject THUMP (tuned 2026-10-16, 'I like it') --------------
    // Quick single-eject items (heat sink / probe / drone): a short square thump
    // forward. NOT applied to LaunchFighter/LaunchSRV (those are full multi-phase).
    public const string LaunchEjectType = "square";
    public const double LaunchEjectMagnitude = 0.28;
    public const int LaunchEjectDurationMs = 100;
    public const string LaunchEjectAxis = "y";
    public const int LaunchEjectDirectionX = 0;
    public const int LaunchEjectDirectionY = 0;       // forward, centered

    // ---- Overheating two-layer (tuned 2026-10-16, 'I love it') -----------
    // A) HEAT WARNING (Overheating flag bit 20 ON): a REPEATING 'iPhone' square
    //    buzz — ON/OFF cadence SLOW->FAST as heat climbs. buzz square 0.10 /
    //    120ms at period 6 (~170Hz); gaps accelerate 1600->75ms as heat climbs.
    // B) HEAT DAMAGE (journal HeatDamage): URGENT fast pulse — SAME 0.10 buzz,
    //    ~100ms at period 6, ~15ms gaps (barely-paused rapid pulse).
    public const double OverheatBuzzMagnitude = 0.10;
    public const string OverheatBuzzType = "square";
    public const int OverheatBuzzPeriodMs = 6;        // ~170Hz buzz square
    public const string OverheatBuzzAxis = "both";
    public const int OverheatWarningBuzzMs = 120;     // buzz-ON length in warning layer
    public const int OverheatWarningGapStartMs = 1600; // gap SLOW start
    public const int OverheatWarningGapEndMs = 75;    // gap FAST (tight flicker) as heat climbs
    public const int OverheatDamageBuzzMs = 100;       // urgent pulse buzz-ON
    public const int OverheatDamageGapMs = 15;         // urgent barely-paused pulse

    // ---- SHIELDS-UP decel chirp (operator 2026-10-16, 'good') ----------------
    // The Shields flag (bit 3) ON voice, replacing the old EffectMap constant
    // 0.30/100ms/x with a FAST→SLOW DECELERATING slight buzz: sine 0.06 on X,
    // sweeping ~170Hz→~40Hz (period ~6ms→~25ms) over ~500ms — a light buzzy
    // chirp that decays. Reuses the FSD-cooldown decel-frequency seam (the period
    // increases over the voice window). Hold argument: period 6 end, 25 settle.
    public const double ShieldsMagnitude = 0.06;
    public const string ShieldsType = "sine";
    public const string ShieldsAxis = "x";
    public const int ShieldsStartPeriodMs = 6;        // fast, ~170Hz at t0
    public const int ShieldsSettlePeriodMs = 25;      // slow tail, ~40Hz (decayed)
    public const double ShieldsSweepSec = 0.5;        // ~500ms decel window

    // ---- Fighter LAUNCH multi-phase (tuned 2026-10-16, 'nice') -----------
    // triangle 0.12/4500ms/165ms travel (~6Hz) -> PAUSE 1500ms (const 0.0) ->
    // square 0.40/140ms launch thump. Total ~6.1s. Y forward dir(0,0).
    // (operator 2026-10-16: pause 500 -> 1500ms so the end thump aligns with the
    // in-game launch completion.)
    public const string FighterAxis = "y";
    public const int FighterDirectionX = 0;
    public const int FighterDirectionY = 0;           // forward
    public const string FighterLaunchPhase1Type = "triangle";
    public const double FighterLaunchPhase1Magnitude = 0.12;
    public const int FighterLaunchPhase1DurationMs = 4500;
    public const int FighterLaunchPhase1PeriodMs = 165;
    public const string FighterLaunchPhase2Type = "constant"; // PAUSE
    public const double FighterLaunchPhase2Magnitude = 0.0;
    public const int FighterLaunchPhase2DurationMs = 1500;   // operator 2026-10-16: 500 -> 1500ms so the end thump aligns with in-game launch completion
    public const string FighterLaunchPhase3Type = "square";   // launch thump
    public const double FighterLaunchPhase3Magnitude = 0.40;
    public const int FighterLaunchPhase3DurationMs = 140;

    // ---- FUEL-SCOOP hum (operator 2026-10-16) --------------------------------
    // The Scooping Status flag (bit 11) ON voice: a continuous (~17Hz) LIGHT sine on
    // BOTH axes held until the ScoopingFuel flag clears — a low steady "scooping"
    // hum, distinct from the one-shot FuelScoop journal kick (constant 0.25/150 Y)
    // which stays SEPARATE. Continuous: DurationMs 0, released on flag clear.
    // t_0e334aa7 (2026-10-19): operator-LOCKED feel — sine 0.05, period 125ms (~8Hz),
    // axis BOTH, sustained for the WHOLE scoop. (The AB6 base DROPS a duration-0
    // periodic, so the engine's SCOOP seam re-sends with a real 60000ms duration +
    // keep-alive; see EffectEngine.FuelScoopSpec/EngageFuelScoop.)
    public const double ScoopingMagnitude = 0.05;
    public const string ScoopingType = "sine";
    public const string ScoopingAxis = "both";
    public const int ScoopingPeriodMs = 125;   // ~8Hz hum

    // ---- Fighter RETRIEVAL multi-phase (tuned 2026-10-16) ---------------
    // square 0.20/120ms (LIGHT thump) -> PAUSE 700ms (const 0.0) ->
    // triangle 0.05/4500ms/165ms (~6Hz gentle forward push). Total ~5.3s.
    // Lighter + gentle FORWARD push into the bay. Same Y-forward dir(0,0).
    public const string FighterRetrievePhase1Type = "square";
    public const double FighterRetrievePhase1Magnitude = 0.20;
    public const int FighterRetrievePhase1DurationMs = 120;
    public const string FighterRetrievePhase2Type = "constant"; // PAUSE
    public const double FighterRetrievePhase2Magnitude = 0.0;
    public const int FighterRetrievePhase2DurationMs = 700;
    public const string FighterRetrievePhase3Type = "triangle";
    public const double FighterRetrievePhase3Magnitude = 0.05;
    public const int FighterRetrievePhase3DurationMs = 4500;
    public const int FighterRetrievePhase3PeriodMs = 165;

    // ---- SRV DEPLOY / RETRIEVE multi-phase (operator-validated live on the ---- 
    // rig 2026-10-17, t_dcb19c48). The SRV save/recall bay's actuator gesture is
    // FOUR back-to-back phases on ONE block (same sequence machinery as the
    // fighter/scoop/gear — never per-phase opens). GEAR-GRIND MUST be
    // SAWTOOTH_DOWN (periodic 606 type 7) — the periodic 'gears working' buzz is a
    // vibrating sawtooth, NEVER 'ramp' (ramp is a one-shot 605 whose period is
    // ignored — it never buzzes).
    //   DEPLOY (journal LaunchSRV), axis y, dirY 0 (forward):
    //     P1 click      = square        0.32 /   50ms
    //     P2 gear grind = sawtooth_down 0.12 / 3000ms @ period 125ms (~8Hz)
    //     P3 pause      = constant      0.00 /  500ms  (operator's 'pause .5 sec
    //                    between the grind and the drop')
    //     P4 hard thump = constant      0.35 /  200ms  (end-stop lock; validated
    //                    'felt great' stacked on live thrust)
    //   RETRIEVE (journal DockSRV), axis y, dirY 18000 (reverse):
    //     P1 medium thunk = square        0.47 /   80ms
    //     P2 pause        = constant      0.00 /  500ms  (operator's 'pause between
    //                       the retrieve thunk and grind')
    //     P3 gear grind   = sawtooth_down 0.12 / 3000ms @ period 125ms
    //     P4 end click    = square        0.32 /   50ms
    // Overlay-editable post-deploy via `ffb-save --seq LaunchSRV ...` / `DockSRV ...`
    // like the other multi-phase voices (ResolveGeneralPhases path).
    public const string SrvAxis = "y";
    public const int SrvDirectionX = 0;
    public const int SrvDeployDirectionY = ThrustVector.DirY_Forward;    // 0 FORWARD
    public const int SrvRetrieveDirectionY = ThrustVector.DirY_Backward; // 18000 REVERSE

    public const string SrvDeployPhase1Type = "square";                  // click
    public const double SrvDeployPhase1Magnitude = 0.32;
    public const int SrvDeployPhase1DurationMs = 50;
    public const int SrvDeployPhase1PeriodMs = WaveformPeriod.DefaultPeriodMs;
    public const string SrvDeployPhase2Type = "sawtooth_down";           // gear grind (never ramp)
    public const double SrvDeployPhase2Magnitude = 0.12;
    public const int SrvDeployPhase2DurationMs = 3000;
    public const int SrvDeployPhase2PeriodMs = 125;                      // ~8Hz
    public const string SrvDeployPhase3Type = "constant";                // pause
    public const double SrvDeployPhase3Magnitude = 0.0;
    public const int SrvDeployPhase3DurationMs = 500;
    public const int SrvDeployPhase3PeriodMs = WaveformPeriod.DefaultPeriodMs;
    public const string SrvDeployPhase4Type = "constant";                // hard thump (end-stop lock)
    public const double SrvDeployPhase4Magnitude = 0.35;
    public const int SrvDeployPhase4DurationMs = 200;
    public const int SrvDeployPhase4PeriodMs = WaveformPeriod.DefaultPeriodMs;

    public const string SrvRetrievePhase1Type = "square";                // medium thunk
    public const double SrvRetrievePhase1Magnitude = 0.47;
    public const int SrvRetrievePhase1DurationMs = 80;
    public const int SrvRetrievePhase1PeriodMs = WaveformPeriod.DefaultPeriodMs;
    public const string SrvRetrievePhase2Type = "constant";              // pause
    public const double SrvRetrievePhase2Magnitude = 0.0;
    public const int SrvRetrievePhase2DurationMs = 500;
    public const int SrvRetrievePhase2PeriodMs = WaveformPeriod.DefaultPeriodMs;
    public const string SrvRetrievePhase3Type = "sawtooth_down";         // gear grind (never ramp)
    public const double SrvRetrievePhase3Magnitude = 0.12;
    public const int SrvRetrievePhase3DurationMs = 3000;
    public const int SrvRetrievePhase3PeriodMs = 125;                    // ~8Hz
    public const string SrvRetrievePhase4Type = "square";                // end click
    public const double SrvRetrievePhase4Magnitude = 0.32;
    public const int SrvRetrievePhase4DurationMs = 50;
    public const int SrvRetrievePhase4PeriodMs = WaveformPeriod.DefaultPeriodMs;

    // ---- GLIDE infinity (operator direction 2026-10-16, t_glide_inf) -----
    // The GLIDE (GlideMode flag, Flags2 bit 12) must be the SAME two-voice
    // infinity figure-8 Lissajous as hyperspace (X=sint dirX 9000 / Y=sin2t dirY 0,
    // released together) but an URGENT preset — FASTER base period + HARDER
    // amplitude multiplier than the gentle hyperspace rock (~1800ms). Operator:
    // 'we need the figure 8 from hyperspace faster and harder'; intensity ~0.22
    // confirmed OK. Ratio / doubled-axis / magnitude / base-period config-editable
    // post-deploy via ffb-save --glide-sway (no rebuild).
    // t_8170d4b5 (2026-10-19): glide intensity TAMED — the operator read the prior
    // hard preset (0.22 scaled by 1.3 = 0.286, 600ms base; and their recorded override
    // at 0.110) as "too intense", so the effective magnitude here is CUT compared to
    // the earlier urgent preset. Same "one feel unit" is shared by the JetConeBoost
    // burst below (ResolveGlideSway), so taming glide == taming JetConeBoost.
    public const double GlideSwayMagnitude = 0.18;             // calmer intensity basis (was 0.22)
    public const int GlideSwayBasePeriodMs = 600;              // cadence kept at ~600ms base (same speed)
    public const double GlideSwayRatio = 2.0;                  // same 2:1 X/Y infinity
    public const string GlideSwayDoubledAxis = "y";            // Y at 2f (sideways-8)
    public const int GlideSwayPhaseUnits = 0;                  // natural 8
    public const double GlideSwayAmplitudeMultiplier = 0.5;    // tamed: gentle (~0.5x), NOT the hard 1.3x

    /// <summary>The APPROVED hardpoints DEPLOY timeline (5 phases, all FORWARD). A recorded
    /// "HardpointsDeploy" overlay (ffb-save --seq) wins; otherwise these compiled phases.</summary>
    public static IReadOnlyList<ScoopPhase> HardpointsDeployPhases()
        => ResolveGeneralPhases("HardpointsDeploy", DefaultHardpointsDeployPhases());

    /// <summary>The landing-gear DEPLOY timeline (forward travel + end-stop LOCK THUNK).
    /// A recorded "GearDeploy" overlay (ffb-save --seq) wins; otherwise these compiled
    /// phases. Retract is the SAME forward timeline (both-ways-forward, no reverse+invert).</summary>
    public static IReadOnlyList<ScoopPhase> GearDeployPhases()
        => ResolveGeneralPhases("GearDeploy", DefaultGearPhases());

    /// <summary>The landing-gear RETRACT timeline — IDENTICAL to deploy (both-ways-forward,
    /// operator final). A recorded "GearRetract" overlay wins; otherwise the same compiled
    /// forward phases. NOT reverse+inverted (the old 18000 BACKWARD flip is removed).</summary>
    public static IReadOnlyList<ScoopPhase> GearRetractPhases()
        => ResolveGeneralPhases("GearRetract", DefaultGearPhases());

    /// <summary>The landing-gear DEPLOY voice as a MULTI-PHASE EffectSpec (triangle
    /// travel -> constant LOCK THUNK, forward). Honors a recorded "GearDeploy" override;
    /// falls back to the compiled forward phases.</summary>
    public static Models.EffectSpec GearDeploySpec()
        => PhasedSpec("Gear", "GearDeploy", GearDeployPhases());

    /// <summary>The landing-gear RETRACT voice — the SAME forward timeline as deploy
    /// (both-ways-forward). Honors a recorded "GearRetract" override.</summary>
    public static Models.EffectSpec GearRetractSpec()
        => PhasedSpec("Gear", "GearRetract", GearRetractPhases());

    private static IReadOnlyList<ScoopPhase> DefaultGearPhases()
        => new[]
        {
            new ScoopPhase(GearPhase1Type, GearPhase1Magnitude, GearPhase1DurationMs,
                GearPhase1PeriodMs, GearAxis, GearDirectionX, GearDeployDirectionY),
            new ScoopPhase(GearPhase2Type, GearPhase2Magnitude, GearPhase2DurationMs,
                GearPhase2PeriodMs, GearAxis, GearDirectionX, GearThunkDirectionY),
        };

    private static IReadOnlyList<ScoopPhase> DefaultHardpointsDeployPhases()
        => new[]
        {
            new ScoopPhase(HardpointsPhase1Type, HardpointsPhase1Magnitude, HardpointsPhase1DurationMs,
                HardpointsPhase1PeriodMs, HardpointsAxis, HardpointsDirectionX, HardpointsDeployDirectionY),
            new ScoopPhase(HardpointsPhase2Type, HardpointsPhase2Magnitude, HardpointsPhase2DurationMs,
                HardpointsPhase2PeriodMs, HardpointsAxis, HardpointsDirectionX, HardpointsDeployDirectionY),
            new ScoopPhase(HardpointsPhase3Type, HardpointsPhase3Magnitude, HardpointsPhase3DurationMs,
                HardpointsPhase3PeriodMs, HardpointsAxis, HardpointsDirectionX, HardpointsDeployDirectionY),
            new ScoopPhase(HardpointsPhase4Type, HardpointsPhase4Magnitude, HardpointsPhase4DurationMs,
                HardpointsPhase4PeriodMs, HardpointsAxis, HardpointsDirectionX, HardpointsDeployDirectionY),
            new ScoopPhase(HardpointsPhase5Type, HardpointsPhase5Magnitude, HardpointsPhase5DurationMs,
                HardpointsPhase5PeriodMs, HardpointsAxis, HardpointsDirectionX, HardpointsDeployDirectionY),
        };

    // ---- Fighter launch / retrieval multi-phase timelines (t_2026-10-16) ----
    // BOTH are ONE multi-phase gesture played back-to-back on ONE block via the
    // same sequence machinery as the scoop/hardpoints — the engine plays the full
    // ~5s deploy or ~5.3s retrieve timeline, not separate blocks fighting.
    /// <summary>The APPROVED fighter LAUNCH timeline (tuned: 'nice'): triangle
    /// 0.12/4500ms travel (~6Hz) -> PAUSE 1500ms -> square 0.40/140ms launch
    /// thump. Total ~6.1s, Y forward dir(0,0). A recorded "LaunchFighter" overlay
    /// (ffb-save --seq) wins; otherwise these compiled phases.</summary>
    public static IReadOnlyList<ScoopPhase> FighterLaunchPhases()
        => ResolveGeneralPhases("LaunchFighter", DefaultFighterLaunchPhases());

    /// <summary>The APPROVED fighter RETRIEVAL timeline (tuned 2026-10-16):
    /// square 0.20/120ms LIGHT thump -> PAUSE 700ms -> triangle 0.05/4500ms
    /// gentle forward push. Total ~5.3s, Y forward dir(0,0).</summary>
    public static IReadOnlyList<ScoopPhase> FighterRetrievePhases()
        => ResolveGeneralPhases("DockFighter", DefaultFighterRetrievePhases());

    /// <summary>The approved SRV DEPLOY timeline (journal LaunchSRV): ONE block,
    /// axis y dirY 0 (forward): square CLICK 0.32/50ms -> sawtooth_down GEAR GRIND
    /// 0.12/3000ms@125ms -> constant PAUSE 0.0/500ms -> constant HARD THUMP
    /// 0.35/200ms (end-stop lock). Operator-validated live 2026-10-17. A recorded
    /// "LaunchSRV" overlay (ffb-save --seq) wins; otherwise these compiled phases.
    /// NOTE (revert t_f37994a6): PRESERVED but currently UNWIRED — EffectMap/VoiceLibrary
    /// resolve SRV deploy/retrieve to the flat single constant 0.35/200ms recipe. This
    /// phase table is kept only as the operator-validated recipe for a possible future
    /// re-tune. No caller.</summary>
    public static IReadOnlyList<ScoopPhase> SrvDeployPhases()
        => ResolveGeneralPhases("LaunchSRV", DefaultSrvDeployPhases());

    /// <summary>The approved SRV RETRIEVE timeline (journal DockSRV): ONE block,
    /// axis y dirY 18000 (reverse): square MEDIUM THUNK 0.47/80ms -> constant PAUSE
    /// 0.0/500ms -> sawtooth_down GEAR GRIND 0.12/3000ms@125ms -> square END CLICK
    /// 0.32/50ms. A recorded "DockSRV" overlay (ffb-save --seq) wins.
    /// NOTE (revert t_f37994a6): PRESERVED but currently UNWIRED — see SrvDeployPhases.
    /// No caller.</summary>
    public static IReadOnlyList<ScoopPhase> SrvRetrievePhases()
        => ResolveGeneralPhases("DockSRV", DefaultSrvRetrievePhases());

    private static IReadOnlyList<ScoopPhase> DefaultFighterLaunchPhases()
        => new[]
        {
            new ScoopPhase(FighterLaunchPhase1Type, FighterLaunchPhase1Magnitude, FighterLaunchPhase1DurationMs,
                FighterLaunchPhase1PeriodMs, FighterAxis, FighterDirectionX, FighterDirectionY),
            new ScoopPhase(FighterLaunchPhase2Type, FighterLaunchPhase2Magnitude, FighterLaunchPhase2DurationMs,
                WaveformPeriod.DefaultPeriodMs, FighterAxis, FighterDirectionX, FighterDirectionY),
            new ScoopPhase(FighterLaunchPhase3Type, FighterLaunchPhase3Magnitude, FighterLaunchPhase3DurationMs,
                WaveformPeriod.DefaultPeriodMs, FighterAxis, FighterDirectionX, FighterDirectionY),
        };

    private static IReadOnlyList<ScoopPhase> DefaultFighterRetrievePhases()
        => new[]
        {
            new ScoopPhase(FighterRetrievePhase1Type, FighterRetrievePhase1Magnitude, FighterRetrievePhase1DurationMs,
                WaveformPeriod.DefaultPeriodMs, FighterAxis, FighterDirectionX, FighterDirectionY),
            new ScoopPhase(FighterRetrievePhase2Type, FighterRetrievePhase2Magnitude, FighterRetrievePhase2DurationMs,
                WaveformPeriod.DefaultPeriodMs, FighterAxis, FighterDirectionX, FighterDirectionY),
            new ScoopPhase(FighterRetrievePhase3Type, FighterRetrievePhase3Magnitude, FighterRetrievePhase3DurationMs,
                FighterRetrievePhase3PeriodMs, FighterAxis, FighterDirectionX, FighterDirectionY),
        };

    private static IReadOnlyList<ScoopPhase> DefaultSrvDeployPhases()
        => new[]
        {
            new ScoopPhase(SrvDeployPhase1Type, SrvDeployPhase1Magnitude, SrvDeployPhase1DurationMs,
                SrvDeployPhase1PeriodMs, SrvAxis, SrvDirectionX, SrvDeployDirectionY),
            new ScoopPhase(SrvDeployPhase2Type, SrvDeployPhase2Magnitude, SrvDeployPhase2DurationMs,
                SrvDeployPhase2PeriodMs, SrvAxis, SrvDirectionX, SrvDeployDirectionY),
            new ScoopPhase(SrvDeployPhase3Type, SrvDeployPhase3Magnitude, SrvDeployPhase3DurationMs,
                SrvDeployPhase3PeriodMs, SrvAxis, SrvDirectionX, SrvDeployDirectionY),
            new ScoopPhase(SrvDeployPhase4Type, SrvDeployPhase4Magnitude, SrvDeployPhase4DurationMs,
                SrvDeployPhase4PeriodMs, SrvAxis, SrvDirectionX, SrvDeployDirectionY),
        };

    private static IReadOnlyList<ScoopPhase> DefaultSrvRetrievePhases()
        => new[]
        {
            new ScoopPhase(SrvRetrievePhase1Type, SrvRetrievePhase1Magnitude, SrvRetrievePhase1DurationMs,
                SrvRetrievePhase1PeriodMs, SrvAxis, SrvDirectionX, SrvRetrieveDirectionY),
            new ScoopPhase(SrvRetrievePhase2Type, SrvRetrievePhase2Magnitude, SrvRetrievePhase2DurationMs,
                SrvRetrievePhase2PeriodMs, SrvAxis, SrvDirectionX, SrvRetrieveDirectionY),
            new ScoopPhase(SrvRetrievePhase3Type, SrvRetrievePhase3Magnitude, SrvRetrievePhase3DurationMs,
                SrvRetrievePhase3PeriodMs, SrvAxis, SrvDirectionX, SrvRetrieveDirectionY),
            new ScoopPhase(SrvRetrievePhase4Type, SrvRetrievePhase4Magnitude, SrvRetrievePhase4DurationMs,
                SrvRetrievePhase4PeriodMs, SrvAxis, SrvDirectionX, SrvRetrieveDirectionY),
        };

    // ---- Cargo-COLLECT timeline (operator-tuned live 2026-10-17, v3.4.3) ----
    /// <summary>The approved cargo-COLLECT timeline (4 phases on ONE block, 3.0s):
    /// square THUNK 0.25/60ms(dirY 18000 BACK) -> PAUSE constant 0.0/500ms ->
    /// triangle hydraulic MOVE 0.08/2400ms@30ms (dirY 0 FORWARD) -> square END CLICK
    /// 0.18/40ms. Each phase carries its OWN direction. A recorded "MaterialCollected"
    /// overlay (ffb-save --seq) wins; otherwise the compiled default. The journal event
    /// fires this for ANY vehicle scooping (ship or SRV).</summary>
    public static IReadOnlyList<ScoopPhase> MaterialCollectedPhases()
        => ResolveGeneralPhases("MaterialCollected", DefaultMaterialCollectedPhases());

    private static IReadOnlyList<ScoopPhase> DefaultMaterialCollectedPhases()
        => new[]
        {
            new ScoopPhase(MaterialCollectedPhase1Type, MaterialCollectedPhase1Magnitude,
                MaterialCollectedPhase1DurationMs, MaterialCollectedPhase1PeriodMs,
                MaterialCollectedAxis, MaterialCollectedDirectionX, MaterialCollectedPhase1DirectionY),
            new ScoopPhase(MaterialCollectedPhase2Type, MaterialCollectedPhase2Magnitude,
                MaterialCollectedPhase2DurationMs, MaterialCollectedPhase2PeriodMs,
                MaterialCollectedAxis, MaterialCollectedDirectionX, MaterialCollectedPhase2DirectionY),
            new ScoopPhase(MaterialCollectedPhase3Type, MaterialCollectedPhase3Magnitude,
                MaterialCollectedPhase3DurationMs, MaterialCollectedPhase3PeriodMs,
                MaterialCollectedAxis, MaterialCollectedDirectionX, MaterialCollectedPhase3DirectionY),
            new ScoopPhase(MaterialCollectedPhase4Type, MaterialCollectedPhase4Magnitude,
                MaterialCollectedPhase4DurationMs, MaterialCollectedPhase4PeriodMs,
                MaterialCollectedAxis, MaterialCollectedDirectionX, MaterialCollectedPhase4DirectionY),
        };

    /// <summary>The cargo-COLLECT voice as a MULTI-PHASE EffectSpec (the operator's
    /// approved 3-phase timeline). Honors a recorded "MaterialCollected" override.</summary>
    public static Models.EffectSpec MaterialCollectedSpec()
        => PhasedSpec("MaterialCollected", "MaterialCollected", MaterialCollectedPhases());

    // ---- GLIDE infinity two-voice sway (t_glide_inf) ----------------------
    /// <summary>Resolve the authoritative GLIDE two-voice sway config — the URGENT
    /// preset (faster base period + harder amplitude) of the same infinity figure-8
    /// as hyperspace. An overlay-recorded sway (ffb-save --glide-sway) wins;
    /// otherwise the compiled urgent-preset constants. Operator-confirmed intensity
    /// basis ~0.22 with a 1.3x harder amplitude multiplier + 600ms urgent base
    /// period (vs hyperspace's ~1800ms gentle rock).</summary>
    public static SpaceTurbulenceSwayConfig ResolveGlideSway()
    {
        EnsureOverlayLoaded();
        if (Overlay.GlideSway is { } recorded) return recorded;
        return new SpaceTurbulenceSwayConfig(
            Enabled: true,
            MagnitudeX: Math.Clamp(GlideSwayMagnitude * GlideSwayAmplitudeMultiplier, 0.0, 1.0),
            MagnitudeY: Math.Clamp(GlideSwayMagnitude * GlideSwayAmplitudeMultiplier, 0.0, 1.0),
            BasePeriodMs: GlideSwayBasePeriodMs,
            FrequencyRatio: GlideSwayRatio,
            DoubledAxis: GlideSwayDoubledAxis,
            PhaseUnits: GlideSwayPhaseUnits);
    }

    /// <summary>Record a tuned GLIDE two-voice sway config as the new authoritative
    /// default (ffb-save --glide-sway). The next engine start uses it with no rebuild.</summary>
    public static bool RecordGlideSway(SpaceTurbulenceSwayConfig cfg)
    {
        EnsureOverlayLoaded();
        Overlay.GlideSway = cfg;
        return true;
    }

    // ---- Supercruise thrust-pull scale (t_sc_thrust) ----------------------
    /// <summary>Resolve the in-system Supercruise surge/thrust pull scale (~0.6x by
    /// default, so cruising a system feels lighter but hyperspace/NormalSpace stay
    /// full). An overlay-recorded value (ffb-save --sc-thrust S) wins; otherwise the
    /// compiled <see cref="SupercruiseThrustScale"/>. Retunable in-game, no rebuild.</summary>
    public static double ResolveSupercruiseThrustScale()
    {
        EnsureOverlayLoaded();
        if (Overlay.SupercruiseThrustScale is >= 0.0 and <= 2.0)
            return Overlay.SupercruiseThrustScale.Value;
        return SupercruiseThrustScale;
    }

    /// <summary>Record a tuned Supercruise thrust-pull scale as the new authoritative
    /// default (ffb-save --sc-thrust S; clamped [0,2]). Next start uses it, no rebuild.</summary>
    public static bool RecordSupercruiseThrustScale(double scale)
    {
        EnsureOverlayLoaded();
        Overlay.SupercruiseThrustScale = Math.Clamp(scale, 0.0, 2.0);
        return true;
    }

    /// <summary>The APPROVED cargo-scoop DEPLOY timeline (3 phases, all FORWARD). A
    /// recorded overlay override keyed "CargoScoopDeploy" — a full phase list
    /// (ffb-save --seq) OR a legacy single voice (ffb-save) — wins; otherwise these
    /// authoritative compiled phases.</summary>
    public static IReadOnlyList<ScoopPhase> ScoopDeployPhases()
        => ResolveScoopPhases("CargoScoopDeploy", DefaultScoopDeployPhases());

    /// <summary>The APPROVED cargo-scoop RETRACT timeline (2 phases, all BACKWARD,
    /// NO thunk). Honors a "CargoScoopRetract" recorded override like deploy.</summary>
    public static IReadOnlyList<ScoopPhase> ScoopRetractPhases()
        => ResolveScoopPhases("CargoScoopRetract", DefaultScoopRetractPhases());

    private static System.Collections.Generic.IReadOnlyList<ScoopPhase> DefaultScoopDeployPhases()
        => new[]
        {
            new ScoopPhase(CargoScoopPhase1Type, CargoScoopPhase1Magnitude, CargoScoopPhase1DurationMs,
                CargoScoopPhase1PeriodMs, CargoScoopAxis, CargoScoopDirectionX, CargoScoopDeployDirectionY),
            new ScoopPhase(CargoScoopPhase2Type, CargoScoopPhase2Magnitude, CargoScoopPhase2DurationMs,
                CargoScoopPhase2PeriodMs, CargoScoopAxis, CargoScoopDirectionX, CargoScoopDeployDirectionY),
            new ScoopPhase(CargoScoopDeployThunkType, CargoScoopDeployThunkMagnitude, CargoScoopDeployThunkDurationMs,
                CargoScoopDeployThunkPeriodMs, CargoScoopAxis, CargoScoopDirectionX, CargoScoopDeployDirectionY),
        };

    private static System.Collections.Generic.IReadOnlyList<ScoopPhase> DefaultScoopRetractPhases()
        => new[]
        {
            new ScoopPhase(CargoScoopPhase1Type, CargoScoopPhase1Magnitude, CargoScoopPhase1DurationMs,
                CargoScoopPhase1PeriodMs, CargoScoopAxis, CargoScoopDirectionX, CargoScoopRetractDirectionY),
            new ScoopPhase(CargoScoopPhase2Type, CargoScoopPhase2Magnitude, CargoScoopPhase2DurationMs,
                CargoScoopPhase2PeriodMs, CargoScoopAxis, CargoScoopDirectionX, CargoScoopRetractDirectionY),
        };

    private static IReadOnlyList<ScoopPhase> ResolveScoopPhases(string id, IReadOnlyList<ScoopPhase> fallback)
    {
        EnsureOverlayLoaded();
        // A recorded sequence override replaces the WHOLE timeline (the operator's
        // tuned gesture is authoritative — t_scoopseq). Direction survives per phase.
        if (Overlay.TryGet(id, out var voice) && voice is not null && voice.Phases is { Count: > 0 })
            return voice.Phases;
        // t_sotgap (2026-10-16): a legacy SINGLE-voice overlay record (pre--seq: no
        // Phases list) must NOT clobber a compiled default that is now a MULTI-PHASE
        // timeline. The operator's stale single-phase CargoScoopDeploy (ramp 0.7/500)
        // silently replaced the approved 3-phase click->move->thunk sequence; the stale
        // single-phase record wins ONLY when the compiled default is itself a single voice
        // (older pre-sequence effect). A multi-phase compiled default is authoritative over
        // an obsolete single-phase overlay — treat the single-phase record as stale and
        // fall back to the compiled timeline until the overlay is rewritten as multi-phase.
        if (voice is not null && fallback.Count > 1)
            return fallback;   // stale single-phase overlay -> compiled multi-phase wins
        // A legacy SINGLE-voice record (e.g. an earlier ffb-save, pre--seq) collapses
        // to a one-phase timeline reusing the tuned voice + its recorded direction.
        if (voice is not null)
            return new[]
            {
                new ScoopPhase(voice.Type, voice.Mag, Math.Max(0, voice.DurationMs),
                    voice.PeriodMs > 0 ? voice.PeriodMs : WaveformPeriod.DefaultPeriodMs,
                    string.IsNullOrWhiteSpace(voice.Axis) ? CargoScoopAxis : voice.Axis,
                    voice.DirectionX != 0 ? voice.DirectionX : CargoScoopDirectionX,
                    voice.DirectionY != 0 ? voice.DirectionY : fallback[0].DirectionY),
            };
        return fallback;
    }

    /// <summary>The cargo-scoop DEPLOY voice as a MULTI-PHASE EffectSpec (the operator's
    /// approved 3-phase timeline). Honors a recorded "CargoScoopDeploy" override; falls
    /// back to the approved compiled phases. Base fields mirror phase 1 for the UI row.</summary>
    public static Models.EffectSpec ScoopDeploySpec()
        => ScoopPhasedSpec("CargoScoop", "CargoScoopDeploy", ScoopDeployPhases());

    /// <summary>
    /// The FUEL-SCOOP hum recipe (Scooping Status flag, bit 11) — t_0e334aa7. A
    /// recorded "FuelScoop" overlay (ffb-save --voice FuelScoop ... → recorded-
    /// defaults.json) wins; otherwise the compiled <see cref="ScoopingMagnitude"/> /
    /// <see cref="ScoopingType"/> / <see cref="ScoopingAxis"/> / <see cref="ScoopingPeriodMs"/>
    /// consts (operator-LOCKED 2026-10-19: sine 0.05, 125ms ~8Hz, BOTH — a HELD low
    /// hum). Always a CONTINUOUS (held) spec: the engine sustains it on ScoopingFuel
    /// for the whole scoop (DurationMs is advisory — the SCOOP seam re-sends a real
    /// 60000ms so the AB6 base does not drop the clicktail periodic).
    /// </summary>
    public static Models.EffectSpec FuelScoopSpec()
    {
        string type = ScoopingType;
        double mag = ScoopingMagnitude;
        int durationMs = 0;
        string axis = ScoopingAxis;
        int periodMs = ScoopingPeriodMs;
        int dirX = 0, dirY = 0;
        TryResolveVoice("FuelScoop", ref type, ref mag, ref durationMs, ref axis, ref periodMs,
            ref dirX, ref dirY);
        return new Models.EffectSpec("Scooping", type, mag, 0, axis, Continuous: true,
            periodMs > 0 ? periodMs : ScoopingPeriodMs);
    }

    /// <summary>The cargo-scoop RETRACT voice (approved 2-phase timeline, NO thunk).
    /// Honors a "CargoScoopRetract" recorded override.</summary>
    public static Models.EffectSpec ScoopRetractSpec()
        => ScoopPhasedSpec("CargoScoop", "CargoScoopRetract", ScoopRetractPhases());

    private static Models.EffectSpec ScoopPhasedSpec(string specName, string id, IReadOnlyList<ScoopPhase> phases)
    {
        EnsureOverlayLoaded();
        // t_sotgap (2026-10-16): a legacy SINGLE-voice recorded override (no phase
        // list) must NOT clobber a compiled MULTI-PHASE timeline. The operator's stale
        // single-phase CargoScoopDeploy silently replaced the approved click->move->thunk
        // sequence on load; a multi-phase compiled default is authoritative over an
        // obsolete single-phase record, so we skip the legacy collapse and let the
        // compiled timeline win (ResolveScoopPhases already applied the same rule).
        if (phases.Count > 1 && Overlay.TryGet(id, out var rec) && rec is not null
            && rec.Phases is not { Count: > 0 })
            return PhasedSpec(specName, id, phases);   // stale single-phase -> compiled wins
        // A legacy SINGLE-voice recorded override (no phase list) collapses to a
        // 1-phase spec exactly as the pre-sequence scoop did, keeping the recorded
        // voice authoritative (direction preserves the tuned corners).
        if (Overlay.TryGet(id, out var rec2) && rec2 is not null && rec2.Phases is not { Count: > 0 })
        {
            return new Models.EffectSpec(specName, rec2.Type, rec2.Mag, Math.Max(0, rec2.DurationMs),
                string.IsNullOrWhiteSpace(rec2.Axis) ? CargoScoopAxis : rec2.Axis, Continuous: false,
                rec2.PeriodMs > 0 ? rec2.PeriodMs : WaveformPeriod.DefaultPeriodMs,
                DirectionX: rec2.DirectionX != 0 ? rec2.DirectionX : CargoScoopDirectionX,
                DirectionY: rec2.DirectionY != 0 ? rec2.DirectionY : phases[0].DirectionY,
                Phases: new[] {
                    new ScoopPhase(rec2.Type, rec2.Mag, Math.Max(0, rec2.DurationMs),
                        rec2.PeriodMs > 0 ? rec2.PeriodMs : WaveformPeriod.DefaultPeriodMs,
                        string.IsNullOrWhiteSpace(rec2.Axis) ? CargoScoopAxis : rec2.Axis,
                        rec2.DirectionX != 0 ? rec2.DirectionX : CargoScoopDirectionX,
                        rec2.DirectionY != 0 ? rec2.DirectionY : phases[0].DirectionY) });
        }
        return PhasedSpec(specName, id, phases);
    }

    // ---- GENERAL multi-phase timeline (t_scoopseq, generalized 2026-10-16) ----
    // ANY effect (cargo scoop, hardpoints, gear, …) can carry an ordered phase
    // timeline rather than a single effect. The engine plays any spec whose Phases
    // are non-empty (see FireOneShot → FireScoopSequence), so the ONLY new surface
    // here is sourcing phases from the recorded overlay for a generic effect, and
    // deriving a withdraw/retract variant by REVERSING the phase order + INVERTING
    // each phase's direction (the operator's "reverse+invert" rule for close/retract).

    /// <summary>
    /// Build a phased EffectSpec honoring an overlay-recorded PHASE LIST for
    /// <paramref name="id"/> (e.g. "HardpointsDeploy", "CargoScoopDeploy"). Returns
    /// a spec carrying those phases; base fields mirror phase 0 for the UI row.
    /// Falls back to <paramref name="fallback"/> when no sequence is recorded.
    /// </summary>
    public static Models.EffectSpec PhasedSpec(string specName, string id,
        IReadOnlyList<ScoopPhase>? fallback = null)
    {
        EnsureOverlayLoaded();
        var phases = ResolveGeneralPhases(id, fallback);
        if (phases.Count == 0) return fallback?[0] is { } f
            ? new Models.EffectSpec(specName, f.EffectType, f.Magnitude, f.DurationMs, f.Axis,
                DirectionX: f.DirectionX, DirectionY: f.DirectionY, PeriodMs: f.PeriodMs)
            : new Models.EffectSpec(specName, "sine", 0.3, 200, "y");
        var first = phases[0];
        return new Models.EffectSpec(specName, first.EffectType, first.Magnitude, first.DurationMs,
            first.Axis, Continuous: false, first.PeriodMs,
            DirectionX: first.DirectionX, DirectionY: first.DirectionY, Phases: phases);
    }

    /// <summary>
    /// Resolve a recorded phase timeline for <paramref name="id"/>: a full phase list
    /// (ffb-save --seq) wins; else a legacy single voice collapses to a 1-phase list;
    /// else <paramref name="fallback"/>. This is the general seam the engine/UI uses
    /// so a sequence lives in the overlay/config and can be re-tuned with no rebuild.
    /// </summary>
    public static System.Collections.Generic.IReadOnlyList<ScoopPhase> ResolveGeneralPhases(
        string id, System.Collections.Generic.IReadOnlyList<ScoopPhase>? fallback = null)
    {
        EnsureOverlayLoaded();
        if (Overlay.TryGet(id, out var voice) && voice is not null)
        {
            if (voice.Phases is { Count: > 0 }) return voice.Phases;      // full timeline
            // t_sotgap (2026-10-16): a legacy SINGLE-voice overlay (pre--seq, no
            // Phases list) must NOT clobber a compiled MULTI-PHASE default. A compiled
            // multi-phase timeline is authoritative over an obsolete single-phase record
            // (stale) — only fall through to the legacy 1-phase collapse when the compiled
            // default is itself a single voice (older pre-sequence effect).
            if (fallback is { Count: > 1 }) return fallback;   // stale single-phase -> compiled wins
            // Legacy single voice (pre--seq) → one-phase timeline.
            return new[]
            {
                new ScoopPhase(voice.Type, voice.Mag, Math.Max(0, voice.DurationMs),
                    voice.PeriodMs > 0 ? voice.PeriodMs : WaveformPeriod.DefaultPeriodMs,
                    string.IsNullOrWhiteSpace(voice.Axis) ? "y" : voice.Axis,
                    voice.DirectionX, voice.DirectionY),
            };
        }
        return fallback ?? Array.Empty<ScoopPhase>();
    }

    /// <summary>
    /// t_scoopseq reverse+invert transform: derive a RETRACT/WITHDRAW variant from a
    /// DEPLOY timeline by REVERSING the phase order and INVERTING each phase's
    /// direction (a withdrawal pushes the opposite way, in reverse steps — e.g.
    /// hardpoints retract = deploy folded back with dirY flipped). Direction corners
    /// are compass-flipped ((d + 18000) % 36000 keeps 0↔18000, 9000↔27000 consistent).
    /// </summary>
    public static System.Collections.Generic.IReadOnlyList<ScoopPhase> ReverseInvert(
        System.Collections.Generic.IReadOnlyList<ScoopPhase> deploy)
    {
        if (deploy is null || deploy.Count == 0) return deploy ?? Array.Empty<ScoopPhase>();
        var result = new ScoopPhase[deploy.Count];
        for (int i = 0; i < deploy.Count; i++)
        {
            var p = deploy[deploy.Count - 1 - i];
            result[i] = new ScoopPhase(p.EffectType, p.Magnitude, p.DurationMs, p.PeriodMs, p.Axis,
                (p.DirectionX + 18000) % 36000, (p.DirectionY + 18000) % 36000);
        }
        return result;
    }

    /// <summary>
    /// Resolve a deploy + withdraw (retract) pair for a GENERAL effect, honoring the
    /// recorded overlay: an explicit "&lt;Id&gt;Deploy"/"&lt;Id&gt;Retract" phase list wins;
    /// otherwise a deploy list is used as-is and the withdraw derives from it via
    /// <see cref="ReverseInvert"/>. Returns null when no timeline is recorded/derivable.
    /// </summary>
    public static (System.Collections.Generic.IReadOnlyList<ScoopPhase>? Deploy,
        System.Collections.Generic.IReadOnlyList<ScoopPhase>? Withdraw)
        ResolveDeployWithdrawPhases(string deployId, string withdrawId,
        System.Collections.Generic.IReadOnlyList<ScoopPhase>? defaultDeploy = null)
    {
        var deploy = ResolveGeneralPhases(deployId, defaultDeploy);
        var withdraw = ResolveGeneralPhases(withdrawId, null);
        if (deploy.Count == 0 && withdraw.Count > 0)
            return (null, withdraw);   // only a withdraw was recorded
        if (deploy.Count == 0)
            return (null, null);
        if (withdraw.Count == 0)
            withdraw = ReverseInvert(deploy);   // derive retract from deploy
        return (deploy, withdraw);
    }

    // ---- ffb-save / Test-button recorded defaults -------------------------
    // The single source of truth is authoritative, but the operator tunes LIVE
    // via the ffb-fire CLI / Test button and records the felt-right voice AS the
    // new default. Because EffectTuning here is compiled consts, the recorded
    // default is persisted as a JSON overlay (per-effect id) that the config
    // default catalog + reconciliation read BEFORE these consts — so what the UI
    // shows == what the engine runs == what was recorded, with no source rebuild.
    // EffectMap and EffectEngine consult the same overlay via the helpers below.
    public static EffectTuningOverlay Overlay { get; } = new();

    // Auto-load the persisted overlay once, on first read of any overlay-backed
    // value. The CLI (ffb-save) writes it on one run; the GUI/engine reads it on the
    // next — so a recorded voice is the default on the next engine start with no
    // source rebuild. Driven lazily so a corrupt/missing file never breaks startup.
    private static readonly object _initLock = new();
    private static bool _initialized;

    private static void EnsureOverlayLoaded()
    {
        if (_initialized) return;
        lock (_initLock)
        {
            if (_initialized) return;
            Overlay.LoadFrom(EdMoza.Harness.Engine.EffectTuningOverlay.DefaultPath());
            _initialized = true;
        }
    }

    /// <summary>
    /// Record a tuned voice as the new authoritative default for its effect id.
    /// The next engine start (and any fresh/reconciled config) uses it, without
    /// touching the compiled consts. Returns true when written. This is what
    /// `ffb-save --voice &lt;id&gt; --type … --mag …` and the GUI Record-as-default
    /// invoke.
    /// </summary>
    public static bool RecordDefault(string effectId, string type, double mag,
        int durationMs, string axis, double frequencyHz = 0)
        => RecordDefault(effectId, type, mag, durationMs, axis, frequencyHz, 0, 0);

    /// <summary>
    /// Record a tuned voice (including its per-axis direction corners) as the new
    /// authoritative default for its effect id. <paramref name="directionX"/> /
    /// <paramref name="directionY"/> are the SDK corners that must survive to the
    /// wire in-game (e.g. CargoScoopRetract = 18000 BACKWARD); 0/0 = no direction.
    /// RecordDefault(..., frequencyHz = 0, dirX = 0, dirY = 0) preserves the prior
    /// two-arg-signature semantics (frequency only, no direction).
    /// </summary>
    public static bool RecordDefault(string effectId, string type, double mag,
        int durationMs, string axis, double frequencyHz, int directionX, int directionY)
    {
        if (string.IsNullOrWhiteSpace(effectId)) return false;
        EnsureOverlayLoaded();
        Overlay[effectId.Trim()] = new RecordedVoice(type, mag, durationMs, axis,
            frequencyHz > 0 ? SignalFreqPeriod(frequencyHz) : 0, directionX, directionY);
        return true;
    }

    /// <summary>Clear all recorded defaults (used by tests; not production).</summary>
    public static void ClearRecordedDefaults()
    {
        Overlay.Clear();
        Overlay.Sway = null;
        Overlay.GlideSway = null;
    }

    /// <summary>
    /// Record a MULTI-PHASE scoop sequence as the authoritative default (t_scoopseq).
    /// The operator tunes the deploy/retract gesture in the harness (ffb-fire --seq),
    /// then persists it here (ffb-save --seq) so the NEXT engine start plays those
    /// phases in-game with no source rebuild. Direction rides per-phase so the wire
    /// still pushes the correct way.
    /// </summary>
    public static bool RecordDefaultScoopSequence(string effectId, IReadOnlyList<ScoopPhase> phases)
    {
        if (string.IsNullOrWhiteSpace(effectId) || phases is null || phases.Count == 0) return false;
        EnsureOverlayLoaded();
        // Collapse to a voice record carrying the full phase list; the reconcilers
        // (ScoopDeployPhases/ScoopRetractPhases) replace the compiled timeline with it.
        var p0 = phases[0];
        Overlay[effectId.Trim()] = new RecordedVoice(p0.EffectType, p0.Magnitude, p0.DurationMs,
            p0.Axis, p0.PeriodMs, p0.DirectionX, p0.DirectionY, Phases: phases);
        return true;
    }

    private static int SignalFreqPeriod(double hz)
        => hz > 0 ? (int)Math.Round(1000.0 / hz) : 0;

    /// <summary>
    /// t_hyperspaceLissajous: resolve the authoritative two-voice sway config. An
    /// overlay-recorded sway (ffb-save --sway) wins; otherwise the compiled feel
    /// constants (<see cref="SpaceTurbulenceMagnitude"/> / Period / Ratio / DoubledAxis
    /// / PhaseUnits) are the authoritative defaults. The engine + CLI + GUI all read
    /// this, so shown == run == recorded.
    /// </summary>
    public static SpaceTurbulenceSwayConfig ResolveSpaceTurbulenceSway()
    {
        EnsureOverlayLoaded();
        if (Overlay.Sway is { } recorded) return recorded;
        return SpaceTurbulenceSwayConfig.Defaults();
    }

    /// <summary>Record a tuned two-voice sway config as the new authoritative default
    /// (ffb-save --sway). The next engine start uses it with no source rebuild.</summary>
    public static bool RecordSpaceTurbulenceSway(SpaceTurbulenceSwayConfig cfg)
    {
        EnsureOverlayLoaded();
        Overlay.Sway = cfg;
        return true;
    }

    /// <summary>The sway overlay state is held on <see cref="Overlay"/> (Sway property),
    /// persisted alongside the voice overlay so a single ffb-save writes both tunables
    /// atomically.</summary>

    /// <summary>
    /// Resolve the authoritative voice for an effect id: a recorded overlay default
    /// (from ffb-save / GUI Record-as-default) wins; otherwise fall back to the given
    /// compiled defaults. Returns true when an overlay record was applied. This is the
    /// shown == run == recorded seam the config catalog + reconciliation consult so a
    /// recorded voice becomes the default on the NEXT engine start.
    /// </summary>
    public static bool TryResolveVoice(string effectId, ref string type, ref double mag,
        ref int durationMs, ref string axis, ref int periodMs, ref int directionX, ref int directionY)
    {
        EnsureOverlayLoaded();
        if (Overlay.TryGet(effectId, out var r))
        {
            type = r.Type;
            mag = r.Mag;
            durationMs = r.DurationMs;
            axis = r.Axis;
            if (r.PeriodMs > 0) periodMs = r.PeriodMs;
            // The recorded voice may also carry a tuned direction (ffb-save --dir);
            // surface it so an override spec keeps push direction on the wire.
            directionX = r.DirectionX;
            directionY = r.DirectionY;
            return true;
        }
        return false;
    }
}

/// <summary>A recorded, tuned default voice (the ffb-save / Record-as-default SOT overlay).</summary>
public sealed record RecordedVoice(
    string Type,
    double Mag,
    int DurationMs,
    string Axis,
    int PeriodMs /* 0 = recipe default period; favor the explicit period */,
    int DirectionX = 0,
    int DirectionY = 0,
    /// <summary>Optional full multi-phase timeline (t_scoopseq). When present and
    /// non-empty, this record is a SCOOP SEQUENCE override (ffb-save --seq) and replaces
    /// the compiled timeline; when null it is the legacy single-voice default.</summary>
    System.Collections.Generic.IReadOnlyList<ScoopPhase>? Phases = null);

/// <summary>
/// Thread-safe per-effect-id overlay of recorded defaults. EffectTuning consts
/// remain the compiled fallback; any id present here wins (shown == run == recorded).
/// Persisted as a JSON overlay file so the CLI (ffb-save) writes it on one run and
/// the GUI / engine reads it on the next — the operator tunes live, records, and the
/// next engine start uses it, with no source rebuild.
/// </summary>
public sealed class EffectTuningOverlay
{
    private readonly object _lock = new();
    private readonly Dictionary<string, RecordedVoice> _byId =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Default persisted location (%LOCALAPPDATA%\EDMozaBridge).</summary>
    public static string DefaultPath()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "EDMozaBridge", "recorded-defaults.json");
    }

    public RecordedVoice? this[string effectId]
    {
        get { lock (_lock) { return _byId.TryGetValue(effectId, out var v) ? v : null; } }
        set { lock (_lock) { _byId[effectId] = value!; } }
    }

    /// <summary>Optional recorded two-voice sway config (t_hyperspaceLissajous).
    /// When non-null, the engine's <see cref="EffectTuning.ResolveSpaceTurbulenceSway"/>
    /// prefers it over the compiled feel constants.</summary>
    public SpaceTurbulenceSwayConfig? Sway
    {
        get { lock (_lock) { return _sway; } }
        set { lock (_lock) { _sway = value; } }
    }
    private SpaceTurbulenceSwayConfig? _sway;

    /// <summary>Optional recorded GLIDE two-voice sway config (t_glide_inf).
    /// When non-null, the engine's <see cref="EffectTuning.ResolveGlideSway"/>
    /// prefers it over the compiled urgent-preset constants.</summary>
    public SpaceTurbulenceSwayConfig? GlideSway
    {
        get { lock (_lock) { return _glideSway; } }
        set { lock (_lock) { _glideSway = value; } }
    }
    private SpaceTurbulenceSwayConfig? _glideSway;

    /// <summary>Optional recorded in-system Supercruise surge/thrust pull scale
    /// (t_sc_thrust). When non-null, the engine's
    /// <see cref="EffectTuning.ResolveSupercruiseThrustScale"/> prefers it over the
    /// compiled <see cref="EffectTuning.SupercruiseThrustScale"/>.</summary>
    public double? SupercruiseThrustScale
    {
        get { lock (_lock) { return _supercruiseThrustScale; } }
        set { lock (_lock) { _supercruiseThrustScale = value; } }
    }
    private double? _supercruiseThrustScale;

    public IReadOnlyDictionary<string, RecordedVoice> Snapshot()
    { lock (_lock) { return new Dictionary<string, RecordedVoice>(_byId); } }

    public void Clear() { lock (_lock) { _byId.Clear(); } }

    public bool TryGet(string effectId, out RecordedVoice voice)
    {
        lock (_lock)
        {
            if (_byId.TryGetValue(effectId, out var v)) { voice = v; return true; }
        }
        voice = default!;
        return false;
    }

    /// <summary>Persist the overlay (voices + sway) to <paramref name="path"/> as JSON.
    /// Never throws.</summary>
    public bool Save(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) path = DefaultPath();
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var dict = Snapshot();
            // t_hyperspaceLissajous: an envelope carrying BOTH the voice dict and the
            // optional two-voice sway config so one file holds every recorded tunable.
            var envelope = new OverlayFile { Voices = new Dictionary<string, RecordedVoice>(dict), Sway = _sway, GlideSway = _glideSway, SupercruiseThrustScale = _supercruiseThrustScale };
            string json = System.Text.Json.JsonSerializer.Serialize(envelope,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Merge a persisted overlay file into this overlay (ids win). A file
    /// shaped as a bare voice dict (pre-sway envelope) is also accepted — its sway
    /// is null. Never throws.</summary>
    public void LoadFrom(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) path = DefaultPath();
        try
        {
            if (!File.Exists(path)) return;
            var txt = File.ReadAllText(path);
            var loaded = System.Text.Json.JsonSerializer
                .Deserialize<OverlayFile>(txt);
            if (loaded is not null && loaded.Voices is not null)
            {
                lock (_lock)
                {
                    foreach (var (k, v) in loaded.Voices)
                        if (v is not null) _byId[k] = v;
                    if (loaded.Sway is not null) _sway = loaded.Sway;
                    if (loaded.GlideSway is not null) _glideSway = loaded.GlideSway;
                    if (loaded.SupercruiseThrustScale is not null) _supercruiseThrustScale = loaded.SupercruiseThrustScale;
                }
                return;
            }
            // Legacy: a bare voice dict (no envelope) predates the sway seam.
            var legacy = System.Text.Json.JsonSerializer
                .Deserialize<Dictionary<string, RecordedVoice>>(txt);
            if (legacy is null) return;
            lock (_lock)
            {
                foreach (var (k, v) in legacy)
                    if (v is not null) _byId[k] = v;
            }
        }
        catch (Exception) { /* a corrupt overlay must never break startup */ }
    }

    /// <summary>On-disk envelope carrying the recorded voice dict + optional sway config.</summary>
    private sealed class OverlayFile
    {
        public Dictionary<string, RecordedVoice>? Voices { get; set; }
        public SpaceTurbulenceSwayConfig? Sway { get; set; }
        public SpaceTurbulenceSwayConfig? GlideSway { get; set; }
        public double? SupercruiseThrustScale { get; set; }
    }
}