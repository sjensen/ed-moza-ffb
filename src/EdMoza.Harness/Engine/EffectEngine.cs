// FFB Effect Engine (SDD §3.3, §4.4) — causes → typed signals.
// Consumes journal events + Status flag transitions + conditioned memory-motion
// force, consults the mapping, allocates effect-block indices (1–80, FR-22/FR-26),
// and emits the signals the bridge would send, recording cause→send latency.
// Hardware-free.

using System;
using System.Collections.Generic;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Engine;

public sealed class EffectEngine
{
    public const int IndexStart = 1;
    public const int IndexEnd = 80;

    public const int OpNewEffect = 603;        // MainCtrl_FfbNewEffect
    public const int OpEffectOperation = 609;  // MainCtrl_FfbEffectOperation

    private readonly object _lock = new();
    private readonly List<Action<Signal>> _callbacks = new();
    private readonly Dictionary<string, int> _active = new();   // name → block
    // t_stuckforce (2026-10-26): the LAST block each effect physically engaged on,
    // kept independent of _active so a release can ALWAYS be emitted to the base
    // even when the active ledger lost the registration (run-boundary Reset /
    // stale bookkeeping). The MOZA base keeps an effect forcing until it receives
    // the stop op; a release gated on _active membership strands the force.
    private readonly Dictionary<string, int> _lastBlockByEffect = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<EffectSpec> _overrides = new();       // live config source (UI)
    // t_20e2567c V1: the NAMED VOICE library (config "voices:" section). Keyed by
    // the canonical voice id. Fed via SetVoices (from ConfigMapper via
    // HarnessHost.ApplyConfig, mirroring SetEffectOverrides/SetStatusFlagTriggers);
    // PlayVoice resolves a 1-track voice here and plays it through FireScoopSequence.
    private readonly Dictionary<string, Voice> _voices = new(StringComparer.OrdinalIgnoreCase);
    // t_85278799: the set of cause names whose recipes must NOT fire. This is the
    // OVERLAP set of the complementary model — MOZA fires all 8 MOZA ED events
    // natively, so by default (all toggles OFF) our engine SKIPS every overlapping
    // recipe here; enabling a toggle TAKES that event OVER and removes its overlaps
    // from this set so ours fires them instead. Both sources coexist — no source
    // switch. NOT empty by default: ConfigMapper feeds this from
    // Config.MozaEvents.SuppressedOverlappingOurEffectIds(). The name doubles as
    // effect-name and cause-name (journal event / status flag), so a single set
    // gates both HandleJournalEvent and HandleFlagTransition.
    private readonly HashSet<string> _suppressed = new(StringComparer.OrdinalIgnoreCase);
    // t_b3e5a391: configured Status-flag triggers (flag name → voice + edge).
    // A flag present here is "owned" by the Status Flag triggers section: on its
    // configured edge it emits the bound voice and preempts the override/EffectMap
    // fallback; flags not present fall through to today's existing behavior.
    private readonly Dictionary<string, (EffectSpec Spec, StatusFlagEdge Edge)> _statusTriggers =
        new(StringComparer.OrdinalIgnoreCase);
    // t_f2113616 V3: the VOICE BINDINGS map (config "voiceBindings:" section) —
    // an event-or-flag-transition key → named voice id. A bound key REPLACES that
    // event's/flag's flat (and multi-voice) effect with the named voice. Resolution
    // precedence: voice binding → per-effect override → flat EffectSpec default.
    // Empty by default → legacy flat behavior preserved until a voice is bound.
    private readonly Dictionary<string, string> _voiceBindings =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<double> _clock;
    // t_clockcomp: measures + compensates the drift between journal Zulu and the
    // engine's Windows clock. Null (default) = no-op, byte-identical today behavior.
    private readonly ClockCompensation? _clockComp;
    // t_6f00a5e7: single source of truth for the vehicle mode the journal->effect
    // gate consults. Defaults to Ship (no gate) so an engine built without a
    // tracker keeps today's exact behavior; production wires this to the same
    // VehicleModeTracker the memory path samples with. NEVER a telemetry-derived
    // heuristic — inferred-from-values mode classification is banned by design.
    private readonly Func<VehicleMode> _modeProvider;
    private int _nextIndex = IndexStart;
    // t_sc_entry_fix (2026-10-20, operator-settled UNIFIED FSD rule): tracks whether the
    // in-flight FSD jump is a SUPERCRUISE hop (StartJump JumpType=Supercruise). A supercruise
    // jump must fire exactly ONE entry ramp — the SupercruiseEntry kick (REAR 18000, no delay)
    // — so the spurious FSDJump arrival kick (HandleFsdJump) and any trailing Status
    // "fsdJump:OFF" ramp are suppressed while this is set. Hyperspace jumps leave it false,
    // so their entry+arrival kicks are byte-for-byte untouched. Set on a supercruise
    // StartJump, cleared on SupercruiseExit and on any non-supercruise StartJump.
    private bool _supercruiseJump;
    // t_fsd_jump_unified (2026-10-20, operator FINAL UNIFIED FSD rule): whether ANY FSD jump
    // (hyperspace OR supercruise) is currently in-flight. Armed on EVERY StartJump, cleared on
    // SupercruiseExit (the unified "leave"). While armed, the Status "fsdJump" flag transitions
    // (ON eng-charge ramps AND OFF trailing ramps) are suppressed for BOTH jump types — the
    // real single entry (StartJump->hyperspace deferred REAR / SupercruiseEntry REAR) and the
    // single leave (FSDJump arrival FORWARD / SupercruiseExit FORWARD) are fired by the journal
    // recipes, never by the raw fsdJump flag. A hyperspace arrival's trailing "fsdJump:OFF"
    // (previously a spurious 4th ramp) is caught because the shield stays armed through the
    // cruise to the next SupercruiseExit. Distinct from <see cref="_supercruiseJump"/>, which
    // separately suppresses the journal FSDJump ARRIVAL kick for supercruise only (hyperspace's
    // FSDJump journal arrival is a wanted deck and must keep firing).
    private bool _inFsdJump;

    // M3-MEM-WIRE: the continuous motion effect state (single block, magnitude
    // updated via send-op). -1 = no motion effect currently held.
    private static readonly string MotionEffectName = "__mem_motion";
    private static readonly string MotionEffectType = "damper"; // DCS weight-feel for G
    // t_37863d97: the ATMOSPHERE / GLIDE AIR-RESISTANCE channel — its own continuous
    // block, INDEPENDENT of the surge/sway/heave damper so neither blocks the other.
    // "spring" is the DCS dynamic-stiffness-by-speed effect type (§2.4.1): on-planet
    // its magnitude is speed-driven air resistance; in void space a constant baseline
    // reads as inertial mass. Both continuous effects share one generic manager below.
    private static readonly string AtmosphereEffectName = "__atmo_drag";
    private static readonly string AtmosphereEffectType = "spring";
    // Continuous-effect state shared by both managed blocks: effect name -> last
    // emitted magnitude (the 2% hysteresis band). Block allocation lives in _active.
    private readonly Dictionary<string, double> _continuousMag = new();
    // t_8cc9b93a / t_1d7927b1 (vector): continuous forces MUST render on the AB6 base,
    // which drops a constant immediately when duration=0. Two facts drove the fix:
    //   1) a 604 with duration>0 renders and HOLDS for its whole duration (proven
    //      repeatedly via ffb-hold), and
    //   2) the base never "loops" an effect, so a continuous force must be re-sent
    //      (keep-alive) before its duration expires or it droops to zero mid-input.
    // So every continuous send carries a real duration and the engine ALSO re-sends
    // on a fixed keep-alive clock INDEPENDENT of the magnitude-change gate, so even
    // a perfectly steady G (no magnitude movement) holds. IMPORTANT hardware fact
    // (validated 2026-10-14 live): a 604 PARAMETER re-send updates the running
    // effect's MAGNITUDE but does NOT extend its DURATION countdown — the base ends
    // the effect when the duration first sent reaches zero, regardless of re-sends.
    // So the duration must itself be long enough to cover any single sustained
    // input (ED boost/accel never lasts 60s flat). 60000ms fills that window while
    // keep-alive still refreshes magnitude at 400ms.
    private const int ContinuousDurationMs = 60000;
    private const int ContinuousKeepAliveMs = 400;
    // t_startgate (2026-10-16): continuous effects must not flicker-engage on a
    // sub-floor magnitude. A translator/channel that scrapes a non-zero-but-invisible
    // magnitude (~0.00, e.g. an envelope decaying toward zero or an attach-derived
    // noise floor) used to satisfy `mag > 0.0` and spin a full register→send→start on
    // a FRESH block (block counters visibly climbing with no real force) — the X/sway
    // release→start→send churn seen at boot. Engaging requires a magnitude at/above the
    // floor; a held effect still releases the moment it drops below (a genuine silent
    // input must release once), but a sub-floor magnitude never re-engages, so the
    // ~0.00 case settles to silence instead of churning fresh blocks.
    private const double EngageFloor = 0.001;
    private readonly Dictionary<string, double> _continuousLastSendSec = new();
    // t_fsdcooldown: last-sent waveform period per continuous effect, so a period change
    // (the cooldown deceleration sweep) re-emits even when magnitude is steady.
    private readonly Dictionary<string, int> _continuousPeriodMs = new();

    // t_90bac8f4: the MOZA StartJump FSD-charge voice — a periodic electricity/rotor
    // buzz held through the charge, released at FSDJump / FsdCharging:OFF — plus the
    // FSDJump one-shot RAMP kick. Keyed to journal StartJump/FSDCharge AND the Status
    // FsdCharging flag (bit17): the 2026-10-15 session observed the journal write
    // path stalling on disk while Status.json kept updating, so the Status flag
    // transition is the reliable engage/release path. The journal and flag triggers
    // share ONE logical block (idempotent engage — no double-allocation).
    private const string FsdChargeEffectName = "__fsd_charge";
    private const string FsdChargeEffectType = "sine";
    // t_fsdbuzz (2026-10-16, operator): the FSD-charge voice must be a TIGHT ELECTRICAL
    // BUZZ, not a big slow sine. Operator: "it is a sine that is way too big and slow".
    // Lowered from 0.40 to 0.13 (subtle vibration, under 0.20). t_fsdchargesweep
    // (2026-10-16, operator approved): the buzz now also ACCELERATES as the charge
    // spools — a smooth 20Hz->60Hz frequency build over ~5s (period 50ms -> 17ms),
    // anchored to ELAPSED time since the charge flag/event turned ON, then HOLDs at
    // 60Hz until the charge releases. Reuses the FSD-cooldown decel live-period-update
    // seam (EffectivePeriod -> FsdChargePeriodAt + a background sweep timer that
    // re-emits the fresh period WITHOUT counting as a new cause). Continuous,
    // symmetric on both axes.
    private const double FsdChargeMagnitude = 0.13;
    private const string FsdChargeAxis = "both";
    private const int FsdChargeStartPeriodMs = 50;            // 20Hz at charge start
    private const int FsdChargeSettlePeriodMs = 17;           // 60Hz, held once spooled
    private const double FsdChargeSweepSec = 5.0;             // ~5s measured charge window
    private const string FsdChargingFlagName = "FsdCharging";
    private const string FsdJumpKickEffectType = "ramp";
    private const double FsdJumpKickMagnitude = 0.55;
    private const int FsdJumpKickDurationMs = 400;
    private const string FsdJumpKickAxis = "x";

    // t_90bac8f4 + t_hyperspace + t_hyperspaceLissajous (2026-10-16): hyperspace-tunnel
    // turbulence (SINE_SPACE_TURBULENCE_SHAKE) — a gentle slow sway held through the
    // tunnel, traced as a SIDEWAYS-8 (infinity) Lissajous from TWO periodic voices on
    // TWO blocks, NOT one in-phase 'both' sine (which renders a strict diagonal).
    // MOZA: one effect = one resultant force (fixed direction angle), so a single
    // periodic cannot trace a figure-8 — the sway is TWO independent axis forces:
    //   X voice axis 'x' at frequency f   (slow/BasePeriodMs)   DirX 9000 (lateral in),
    //   Y voice axis 'y' at frequency 2f  (the doubled axis)    DirY 0   (fwd),
    // the base composites them into the sideways-8. Engaged on StartJump(Hyperspace)
    // right after a brief hyperspace-ENTRY kick, released at FSDJump. Supercruise
    // jumps do NOT fire it. Feel values live in EffectTuning.ResolveSpaceTurbulenceSway
    // (overlay-recordable via ffb-save --sway, no rebuild).
    private const string SpaceTurbulenceXName = "__space_turbulence_x";
    private const string SpaceTurbulenceYName = "__space_turbulence_y";
    private const string SpaceTurbulenceEffectType = "sine";

    // t_glide_inf (2026-10-16, operator): the GLIDE voice reuses the SAME two-voice
    // infinity figure-8 Lissajous machinery as hyperspace (X=sint dirX 9000 /
    // Y=sin2t dirY 0, released together) but with an URGENT preset — the faster
    // base period + harder amplitude from EffectTuning.ResolveGlideSway (which
    // honors a recorded ffb-save --glide-sway overlay before its compiled defaults).
    // Engaged on the GlideMode status flag (Flags2 bit 12) ON, released on clear.
    // Uses its own two voice ids so the hyperspace sway and the glide sway never
    // collide on the engine blocks.
    private const string GlideInfinityXName = "__glide_infinity_x";
    private const string GlideInfinityYName = "__glide_infinity_y";
    private const string GlideInfinityEffectType = "sine";

    // t_8170d4b5: JetConeBoost — the neutron-cone supercharge (a SHIP journal event).
    // It has no OFF partner, so the bind is a BOUNDED finite burst on its OWN two blocks
    // (never a held continuous voice / stuck-force trap). Same recipe as the flag-seam
    // glide (EffectTuning.ResolveGlideSway) so the two coupled changes share one feel
    // unit: taming the glide tames the boost too. Fixed operator-set 15s hold from the
    // JetConeBoost timestamp, then auto-release (the finite duration expires).
    private const string JetConeBoostName = "JetConeBoost";
    private const string GlideSwayBurstXName = "__glide_sway_burst_x";
    private const string GlideSwayBurstYName = "__glide_sway_burst_y";
    private const string GlideSwayBurstEffectType = "sine";
    private const int GlideSwayBurstHoldMs = 15000;

    // t_overheat_warn (2026-10-16, operator 'I love it'): the Overheating flag
    // (bit 20) drives a REPEATING two-layer cadence, NOT a single continuous:
    //   WARNING layer = repeated iPhone-style square buzz 0.10/120ms @ period 6
    //     (~170Hz), ON/OFF with gaps ACCELERATING 1600->75ms as heat climbs.
    //   HEAT DAMAGE layer (journal HeatDamage) = SAME 0.10 buzz as an urgent
    //     fast pulse (100ms buzz / 15ms gaps, barely-paused).
    // The warning layer is driven by a cadence timer that re-fires the buzz on a
    // dedicated block, then silences for a gap that tightens with elapsed heat
    // time (wall-clock anchored like the scoop timeline / cooldown sweep).
    private const string OverheatWarningName = "Overheating";
    private readonly object _overheatLock = new();
    private System.Threading.Timer? _overheatTimer;
    private bool _overheatEngaged;
    private int _overheatBlock;
    private bool _overheatBuzzOn;         // true = buzz currently sounding
    private double _overheatEngagedAtSec;  // t0 for the accelerating gap
    private double _overheatObservedSec;   // observed anchor for the first buzz (status mtime / observedAt)
    private double _overheatLastSwitchSec;
    private double _overheatSweepSec;      // reference tighten window
    private int _overheatBuzzMs;
    private int _overheatGapStartMs;
    private int _overheatGapEndMs;
    private TimeSpan _overheatSweepInterval;

    // t_overheat_damage: the HEAT DAMAGE urgent pulse is a short finite rapid
    // burst (several 100ms buzzes with 15ms gaps) fired per journal HeatDamage.
    private const string OverheatDamageName = "HeatDamage";

    // t_hyperspace (2026-10-16): a distinct one-shot JOLT the instant a hyperspace
    // jump begins (StartJump JumpType=Hyperspace), BEFORE the sustained tunnel sway —
    // a mini version of the FSDJump end kick, fired on entry in ISOLATION (the old
    // square was masked by the continuous ∞-sway; v3.2: RAMP 0->0.85/Y/dir(0,18000)=REAR/
    // 600ms that builds BEFORE the sway engages). The end-of-tunnel FSDJump kick is
    // unchanged. SupercruiseEntry (in-system) ALSO fires this same ramp kick (the
    // operator wants FSD entry to feel consistent between hyperspace and supercruise;
    // supercruise has NO sway so the kick stands alone).
    private const string HyperspaceKickEffectName = "__hyperspace_entry";
    private const string HyperspaceKickEffectType = EffectTuning.FsdEntryKickType;
    private const double HyperspaceKickMagnitude = EffectTuning.FsdEntryKickMagnitude;
    private const int HyperspaceKickDurationMs = EffectTuning.FsdEntryKickDurationMs;
    private const string HyperspaceKickAxis = EffectTuning.FsdEntryKickAxis;

    // t_fsdcooldown (2026-10-16, operator): FSD Cooldown is a LIGHT high-frequency hum
    // that DECELERATES over the cooldown — a cooldown tail ringing out then settling.
    // The Buzz period is anchored to ELAPSED time since the FsdCooldown flag turned ON
    // (t0 = engage), ramping from a fast buzz toward a slow tail over a REFERENCE window
    // (no fixed cooldown duration — the cooldown is variable, so the sweep tracks however
    // long it actually lasts), then HOLDING the slowest buzz while the flag is still set.
    // When the flag clears, the voice releases to silence. Live 606 re-sends carry the
    // swept period; if the AB6 ignores period updates on a running periodic, it degrades
    // to a constant buzz at the ramp start — acceptable (operator: "if possible").
    private const string FsdCooldownFlagName = "FsdCooldown";
    private const string FsdCooldownEffectName = "FsdCooldown";
    private const string FsdCooldownEffectType = "sine";
    private const double FsdCooldownMagnitude = 0.04;           // light, in 0.03-0.05 (tuned 2026-10-16)
    private const string FsdCooldownAxis = "x";
    private const int FsdCooldownStartPeriodMs = 30;            // fast buzz at t0
    private const int FsdCooldownSettlePeriodMs = 90;            // slow tail / hold (tuned 30->90ms, no rock)
    private const double FsdCooldownSweepSec = 3.5;             // reference decelerate window
    private readonly object _fsdCooldownLock = new();
    private double _fsdCooldownEngagedAt = double.NaN;
    private TimeSpan _fsdCooldownSweepInterval;
    private System.Threading.Timer? _fsdCooldownTimer;

    // t_shieldseam (2026-10-16, operator 'good'): the SHIELDS-UP voice — a FAST→SLOW
    // decelerating slight buzz (sine 0.06, X, period ~6ms→~25ms over ~500ms) — reuses
    // the FSD-cooldown decel-frequency mechanism (period anchored to elapsed time since
    // the Shields flag turned ON). Same engagedAt/lock/timer trio, separate fields.
    private const string ShieldsEffectName = "Shields";
    private const string ShieldsFlagName = "Shields";
    private readonly object _shieldsLock = new();
    private double _shieldsEngagedAt = double.NaN;
    private TimeSpan _shieldsSweepInterval;
    private System.Threading.Timer? _shieldsTimer;

    // t_0e334aa7 (2026-10-19): the FUEL-SCOOP hum — bit-11 "Scooping" (ScoopingFuel) ON
    // engages a HELD low sine (0.05 / 125ms ~8Hz / BOTH) sustained for the WHOLE scoop.
    // Mirrors the FSD-charge continuous seam (UpdateContinuous with a real 60000ms
    // duration + a keep-alive sweep timer): a plain StartContinuous sent DurationMs=0,
    // which the AB6 base DROPS — that is why the old scoop voice reached NOTHING.
    private const string FuelScoopName = "Scooping";
    private const string FuelScoopFlagName = "Scooping";
    private readonly object _fuelScoopLock = new();
    private TimeSpan _fuelScoopSweepInterval;
    private System.Threading.Timer? _fuelScoopTimer;

    // t_fsdchargesweep (2026-10-16): the FSD-charge ACCELERATING build mirrors the
    // cooldown decel seam — period anchored to ELAPSED time since the charge turned ON,
    // ramped 50ms->17ms (20->60Hz) over the charge window, then HELD at 60Hz until the
    // charge releases. Same lock/timer/engagedAt trio, separate fields so the two voices
    // never collide.
    private readonly object _fsdChargeLock = new();
    private double _fsdChargeEngagedAt = double.NaN;
    private TimeSpan _fsdChargeSweepInterval;
    private System.Threading.Timer? _fsdChargeTimer;

    // t_scoopseq (2026-10-16, operator): the cargo-scoop deploy/retract feels are
    // MULTI-PHASE timelines (approved in the harness). The engine plays these back-to-back
    // on ONE block as one continuous gesture, each phase superseding the previous after
    // its own duration, no per-phase reopen. A rapid deploy/retract toggle cancels the
    // in-flight timeline (gate) so gestures never stack/overlap. Driven by a background
    // cadence timer (like the FSD-cooldown sweep) that checks elapsed wall-time against
    // the phase schedule. NOTE on the cadence clock: the timeline advance is WALL-CLOCK
    // anchored (`_clock()`), NOT driven by the rate of a consumer pumping Emit — the
    // background timer + the manual TickScoopTimeline seam BOTH derive phase start times
    // from `_clock()`, so playback paces with real durations in-game and is deterministic
    // in tests (they inject TimeSpan.Zero to disable the timer and drive the seam).
    private readonly object _scoopLock = new();
    private System.Threading.Timer? _scoopTimer;
    private readonly TimeSpan _scoopCadence;
    private IReadOnlyList<ScoopPhase>? _scoopPhases;
    private int _scoopBlock;
    private double _scoopStartSec;
    private int _scoopIndex;             // phases SCHEDULED so far (1-based cursor into the list)
    private int _phaseEmittedUpTo;       // phases already EMITTED (guards the emit loop)
    private string _scoopKind = "";
    private string _scoopSource = "";
    private string _scoopName = "CargoScoop";   // t_genscoop: the effect's logical id (gear/hardpoints/scoop)
    private double _scoopObserved;

    // t_20e2567c V2: the N-TRACK PARALLEL-LAYER voice player. One lock, ONE cadence
    // timer and ONE gate coordinate all tracks of the current voice — a re-fire cancels
    // every track of the previous voice (releases their blocks, no stacking). Each track
    // runs on its OWN auto-allocated SDK block (the base has 80; a per-voice cap guards
    // exhaustion). N parallel tracks are the "on top of each other" layered case and
    // generalize the existing 2-voice hyperspace Lissajous (each axis on its own block).
    // The per-track emit reuses the SAME EmitScoopPhase primitive as the single-track
    // path, so MasterGain (Scaled) + the EffectiveXDirection fallback are honoured exactly.
    private readonly object _voiceLock = new();
    private System.Threading.Timer? _voiceTimer;
    private List<VoiceTrackRuntime> _voiceTracks = new();
    /// <summary>Per-voice block cap (design §6 guardrail): a single voice may auto-allocate
    /// at most this many parallel tracks/blocks, so a (mis)configured voice can never
    /// exhaust the base's 80 blocks.</summary>
    private const int MaxTracksPerVoice = 8;

    // t_fsdkickdelay (v3.6, operator 2026-10-17): the hyperspace-ENTRY jolt and the
    // FSDJump end-kick ('FSD bump') must fire ~3s AFTER their journal event, not the
    // instant it is observed ('the hyperspace and FSD bump occur too early, they need
    // to wait 3 sec then fire'). A spec whose StartDelayMs > 0 is DEFERRED through this
    // background cadence timer, mirroring the scoop-timeline pattern: the SAME lock/
    // timer/landfall discipline (a re-fire cancels any pending delayed fire so rapid
    // double events never double-fire, and block allocation happens at LANDFALL — the
    // time the force actually hits the stick — not schedule time). Only the two entry/
    // end kicks carry StartDelayMs; every other one-shot is byte-for-byte unchanged.
    private readonly object _delayLock = new();
    private System.Threading.Timer? _delayTimer;
    private readonly TimeSpan _delayCadence;
    private EffectSpec? _delayedSpec;
    private string _delayedKind = "";
    private string _delayedSource = "";
    private double _delayedObserved;
    private double _delayedDueSec;
    private bool _delayPending;

    // t_hyperspace_sway_defer (2026-10-27, operator-hit bug): the hyperspace tunnel sway
    // must engage at WITCHSPACE ENTRY, ~FsdEntryKickDelayMs after StartJump·Hyperspace —
    // not the moment the FSD begins charging (the charge buzz already IS the spool feel at
    // StartJump). The sway shares the SAME deferred-fire lock/timer/landfall seam as the
    // entry kick, so the two land TOGETHER at the ~5s mark and tests drive both through
    // the one TickDelayedOneShots seam. Release stays at FSDJump arrival, unchanged.
    private string _swayKind = "";
    private string _swaySource = "";
    private double _swayObserved;
    private double _swayDueSec;
    private bool _swayPending;

    public EffectEngine(Func<double>? clock = null, Func<VehicleMode>? modeProvider = null,
        TimeSpan? fsdCooldownSweepInterval = null, TimeSpan? scoopCadence = null,
        TimeSpan? fsdChargeSweepInterval = null, TimeSpan? overheatCadence = null,
        TimeSpan? shieldsSweepInterval = null, TimeSpan? oneShotDelayCadence = null,
        TimeSpan? fuelScoopSweepInterval = null, ClockCompensation? clockComp = null)
    {
        _clock = clock ?? (() => Now);
        // t_clockcomp: default null / disabled means the compensator is a complete
        // no-op — every latency/freshness decision is byte-identical to before.
        _clockComp = clockComp;
        if (_clockComp is not null)
        {
            // t_clockcomp: forward a drift warning to the host's log sink (bridge.log).
            _clockComp.Alerted += msg => { try { ClockAlertLog?.Invoke(msg); } catch { /* alert logging must never crash intake */ } };
        }
        _modeProvider = modeProvider ?? (() => VehicleMode.Ship);
        // The cooldown decel sweep driver. Zero/null disables the background timer
        // (tests drive the sweep deterministically via the core/tick seams).
        _fsdCooldownSweepInterval = fsdCooldownSweepInterval ?? TimeSpan.FromMilliseconds(100);
        // The charge accel sweep driver (t_fsdchargesweep), same seam as the cooldown.
        _fsdChargeSweepInterval = fsdChargeSweepInterval ?? TimeSpan.FromMilliseconds(100);
        // The shields decel sweep driver (t_shieldseam), same seam as the cooldown.
        _shieldsSweepInterval = shieldsSweepInterval ?? TimeSpan.FromMilliseconds(100);
        // The fuel-scoop hum keep-alive driver (t_0e334aa7). Zero/null disables the
        // background timer so tests drive the keep-alive via TickFuelScoopSweep.
        _fuelScoopSweepInterval = fuelScoopSweepInterval ?? TimeSpan.FromMilliseconds(100);
        // The scoop timeline cadence. Zero/null disables the background timer so
        // tests drive the phase stepping deterministically via TickScoopTimeline.
        _scoopCadence = scoopCadence ?? TimeSpan.FromMilliseconds(10);
        // t_overheat_warn: the overheat warning cadence re-fire driver. Zero/null
        // disables the background timer (tests drive via TickOverheatWarning).
        _overheatSweepInterval = overheatCadence ?? TimeSpan.FromMilliseconds(10);
        // t_fsdkickdelay: the deferred-one-shot cadence. Zero/null disables the background
        // timer so tests drive the landfall deterministically via TickDelayedOneShots.
        _delayCadence = oneShotDelayCadence ?? TimeSpan.FromMilliseconds(10);
    }

    internal static double Now => DateTime.UtcNow.Ticks / 10_000_000.0;

    public LatencyTracker Latency { get; } = new();
    public int TotalSignals { get; private set; }
    public int TotalCauses { get; private set; }
    public int DroppedNoEffect { get; private set; }

    // t_clockcomp: Diagnostics-visible clock-drift state. Null compensator / not yet
    // warmed up / ~0 offset all read as a no-op (Offset=0, Status=Unobserved), so an
    // accurate clock renders identically to an engine built without a compensator.
    /// <summary>Estimated journal-Zulu-minus-local-clocks drift (s); 0 when unmeasured.</summary>
    public double ClockOffsetSeconds => _clockComp is { } c ? c.OffsetSeconds : 0.0;

    /// <summary>Trust status of the engine clock vs journal Zulu.</summary>
    public ClockOffsetStatus ClockOffsetStatus => _clockComp is { } c ? c.Status : ClockOffsetStatus.Unobserved;

    /// <summary>Optional sink receiving clock-drift warning lines (log it). Wired by
    /// the host to EventLog so a drifted clock surfaces in bridge.log.</summary>
    public Action<string>? ClockAlertLog { get; set; }

    // t_f255ee6e: live-write instrumentation. A subscribed callback that throws
    // (e.g. the real AdapterSink → MozaSdkAdapter.SendSync hardware write failing
    // on a device gate/timeout) must NEVER crash the live tail, but it MUST NOT
    // vanish silently either — a silently swallowed write is exactly the "live
    // bridge writes nothing" symptom we chased. Every failure is first written to
    // stderr (so it lands in the bridge's captured log under 2>&1), then forwarded
    // here. Null by default (stderr output only).
    /// <summary>Optional sink for exceptions raised by subscribed callbacks during <see cref="Emit"/>.</summary>
    public Action<Exception, Signal>? ErrorHandler { get; set; }

    /// <summary>Master output gain applied to emitted magnitudes (UI MasterGain).</summary>
    public double MasterGain { get; set; } = 1.0;

    /// <summary>
    /// Replace the live-config effect overrides. Any effect whose Name matches a
    /// cause that the default map would handle is replaced by this spec instead.
    /// SetEffectOverrides is the seam by which the UI config drives the engine.
    /// </summary>
    public void SetEffectOverrides(IEnumerable<EffectSpec>? overrides)
    {
        lock (_lock)
        {
            _overrides.Clear();
            if (overrides is not null) _overrides.AddRange(overrides.Where(s => s is not null));
        }
    }

    /// <summary>
    /// t_85278799: set the cause names whose recipes must not fire (the overlap
    /// suppression set, fed from Config via ConfigMapper; by default it holds every
    /// MOZA-covered our-recipe because MOZA fires those natively). Any cause in this
    /// set is dropped at the gate — BEFORE the override/EffectMap lookup — so neither
    /// our override NOR the default recipe can fire for it. Passing null/empty clears
    /// the set (nothing suppressed).
    /// </summary>
    public void SetSuppressedEffects(IEnumerable<string>? names)
    {
        lock (_lock)
        {
            _suppressed.Clear();
            if (names is not null) _suppressed.UnionWith(names);
        }
    }

    /// <summary>
    /// t_b3e5a391: set the Status-flag trigger voices the Configure UI configures.
    /// A flag named here is owned by the Status Flag triggers section — its bound
    /// voice fires on its configured edge and preempts the generic override/EffectMap
    /// fallback for that flag. Passing null/empty clears the set (no owned flags,
    /// today's existing flag behavior is unchanged).
    /// edmoza-gui-v3: DISABLED entries (Enabled == false) are skipped entirely — they
    /// never occupy the owned-flag set, so a legacy disabled Overheating / GlideMode
    /// entry can never preempt the tuned dedicated voice. Durable at the engine seam
    /// (no reliance on the caller having filtered).
    /// </summary>
    public void SetStatusFlagTriggers(IEnumerable<StatusFlagTriggerSpec>? triggers)
    {
        lock (_lock)
        {
            _statusTriggers.Clear();
            if (triggers is null) return;
            foreach (var t in triggers)
            {
                if (t is null || !t.Enabled || string.IsNullOrWhiteSpace(t.FlagName) || t.Spec is null) continue;
                _statusTriggers[t.FlagName] = (t.Spec, t.Edge);
            }
        }
    }

    /// <summary>
    /// t_20e2567c V1: replace the named-VOICE library the engine resolves from
    /// (the config "voices:" section, fed via HarnessHost.ApplyConfig). A named
    /// voice is a composition container — parallel tracks of sequenced primitives.
    /// V1's player plays 1-track sequence voices (through FireScoopSequence);
    /// multi-track (layered) voices and the engine-sweep seam are V2's concern.
    /// Passing null/empty clears the library (no named voices resolvable).
    /// </summary>
    public void SetVoices(IReadOnlyDictionary<string, Voice>? voices)
    {
        lock (_lock)
        {
            _voices.Clear();
            if (voices is null) return;
            foreach (var (id, voice) in voices)
            {
                if (string.IsNullOrWhiteSpace(id) || voice is null) continue;
                _voices[id] = voice;
            }
        }
    }

    /// <summary>
    /// t_f2113616 V3: set the VOICE BINDINGS map — an event-or-flag-transition key →
    /// named voice id (the config "voiceBindings:" section, fed via
    /// HarnessHost.ApplyConfig). Journal keys are event names ("MaterialCollected",
    /// "FSDJump", "StartJump", ...); status-flag keys are the "{flag}:{ON|OFF}"
    /// transition form ("Gear:ON", "CargoScoop:OFF", "Hardpoints:ON", ...). Binding
    /// a voice REPLACES that event's flat (and multi-voice) effect with the named
    /// voice. Resolution precedence: voice binding → per-effect override → flat
    /// EffectSpec default. Suppression/overlap (MOZA takeover gates, SRV-vs-ship)
    /// apply identically to a bound cause. Passing null/empty clears the map (no
    /// bindings — legacy flat behavior preserved).
    /// </summary>
    public void SetVoiceBindings(IReadOnlyDictionary<string, string>? bindings)
    {
        lock (_lock)
        {
            _voiceBindings.Clear();
            if (bindings is null) return;
            foreach (var (key, voiceId) in bindings)
            {
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(voiceId)) continue;
                _voiceBindings[key] = voiceId;
            }
        }
    }

    private bool IsSuppressed(string cause)
    {
        lock (_lock) return _suppressed.Count > 0 && _suppressed.Contains(cause);
    }

    private EffectSpec? OverrideFor(string name)
    {
        // Last matching override wins; only consider enabled entries (specs carry no
        // enabled flag here — the UI filters them out before they reach the engine).
        EffectSpec? hit = null;
        foreach (var spec in _overrides)
            if (string.Equals(spec.Name, name, StringComparison.OrdinalIgnoreCase))
                hit = spec;
        return hit;
    }

    /// <summary>
    /// t_configoverride (2026-10-16, deployed-build root cause): resolve the effective
    /// spec for a cause honoring the compiled MULTI-PHASE default. A single-voice config
    /// override (no Phases list) must NOT collapse a compiled multi-phase timeline — the
    /// UI Effect override model cannot express a sequence, so a stale single-voice
    /// CargoScoop/Hardpoints/Gear row would silently replace the approved click-&gt;move-&gt;thunk
    /// with one flat click (the deployed build played ONLY phase 0). Mirrors the t_sotgap
    /// rule the recorded-defaults overlay already applies one layer up: a compiled
    /// multi-phase default is authoritative over an obsolete single-voice override. When the
    /// override DOES carry a full phase list (an explicit ffb-save --seq / overlay sequence)
    /// it wins; otherwise a phased compiled default wins over a phase-less override. All other
    /// (non-phased) effects keep today's override-wins behavior.
    /// </summary>
    private EffectSpec? ResolveEffectiveSpec(string cause, EffectSpec? defaultSpec)
    {
        var overrideSpec = OverrideFor(cause);
        bool overrideHasPhases = overrideSpec is { Phases: { Count: > 0 } };
        bool defaultIsMultiPhase = defaultSpec?.Phases is { Count: > 0 };
        if (!overrideHasPhases && defaultIsMultiPhase)
            return defaultSpec;   // stale single-voice override -> compiled multi-phase wins
        return overrideSpec ?? defaultSpec;
    }

    public void Subscribe(Action<Signal> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        // _lock: Emit() iterates _callbacks and every producer holds _lock when it
        // runs, so a re-attach (write-path recovery supervisor, t_be6c148d) subscribe
        // from a background timer thread must serialize with that iteration or it can
        // mutate the list mid-enumeration. Idempotent (no duplicate subscriptions).
        lock (_lock)
        {
            if (!_callbacks.Contains(callback)) _callbacks.Add(callback);
        }
    }

    /// <summary>
    /// Remove a previously-subscribed callback (t_be6c148d). Used by the write-path
    /// recovery supervisor to DETACH a released router before the adapter it owns is
    /// shut down — otherwise a stale router keeps routing every signal to a dead
    /// adapter (send-failure churn + concurrent native access during re-open).
    /// Idempotent: removing an absent callback is a no-op. Serialized with
    /// <see cref="Subscribe"/> and the emit iteration via the same _lock.
    /// </summary>
    public void Unsubscribe(Action<Signal> callback)
    {
        lock (_lock)
        {
            _callbacks.Remove(callback);
        }
    }

    /// <summary>logical name → allocated block for currently-held effects.</summary>
    public IReadOnlyDictionary<string, int> ActiveBlocks()
    {
        lock (_lock) return new Dictionary<string, int>(_active);
    }

    public void Reset()
    {
        // t_20e2567c V2: release any held/mid-flight parallel voice so its blocks return
        // to silence and the cadence timer is disposed (never leaked between runs).
        CancelVoiceTracks();
        StopFsdCooldownSweepTimer();
        StopShieldsSweepTimer();
        ResetOverheatWarning();
        StopFuelScoopSweepTimer();
        lock (_delayLock)
        {
            _delayTimer?.Dispose();
            _delayTimer = null;
            _delayedSpec = null;
            _delayPending = false;
            // t_hyperspace_sway_defer: a held-back (not-yet-landed) tunnel-sway engage is
            // also dropped on reset so a hard engine stop never fires a stale sway later.
            _swayPending = false;
        }
        lock (_lock)
        {
            // t_stuckforce (2026-10-26): a run boundary must NEVER drop a held
            // effect from the ledger without the base receiving the stop — the
            // MOZA base keeps an effect forcing until it gets the release op, so
            // silently clearing _active strands the force (operator: charge buzz
            // survived across jumps, only a process restart stopped it). Emit a
            // physical release for every block the engine still tracks FIRST.
            foreach (var (name, block) in new Dictionary<string, int>(_active))
            {
                EmitReleasesOnReset(name, block);
            }
            foreach (var (name, rec) in new Dictionary<string, int>(_lastBlockByEffect))
            {
                if (_active.ContainsKey(name)) continue;   // already released above
                EmitReleasesOnReset(name, rec);
            }
            _active.Clear();
            _lastBlockByEffect.Clear();
            _continuousMag.Clear();
            _continuousLastSendSec.Clear();
            _continuousPeriodMs.Clear();
            _fsdCooldownEngagedAt = double.NaN;
            _shieldsEngagedAt = double.NaN;
            _nextIndex = IndexStart;
            _supercruiseJump = false;
            _inFsdJump = false;
            TotalSignals = 0;
            TotalCauses = 0;
            DroppedNoEffect = 0;
            Latency.Reset();
        }
    }

    /// <summary>Physical-stop at a run boundary: forward the release for one still-held
    /// block through the normal emit path (t_stuckforce). The op payload only needs the
    /// block number to stop (SignalToCommand → 609 Stop); type/axis are cosmetic here.</summary>
    private void EmitReleasesOnReset(string name, int block)
    {
        if (block <= 0) return;
        double now = _clock();
        Emit(new Signal(now, "release", name, "continuous", 0.0, 0, "both",
            block, OpEffectOperation, "harness", "engine:reset", 0));
    }

    // ------------------------------------------------------------------ causes

    /// <summary>Consume a journal event; returns the primary signal or null.</summary>
    public Signal? HandleJournalEvent(string eventName, double? observedAt = null,
        IReadOnlyDictionary<string, object>? extra = null)
    {
        lock (_lock)
        {
            TotalCauses++;
            // t_clockcomp: measure the journal-Zulu-vs-local-clock offset at intake,
            // where both the Zulu stamp (observedAt) and a reliable now (_clock) are
            // available. Journal events carry Frontier's true Zulu; ONLY these reveal
            // the Windows-clock drift (status file mtime is local-clock-based already,
            // so feeding those would dilute the median toward 0).
            if (_clockComp is { Enabled: true } && observedAt is not null)
                _clockComp.Observe(observedAt.Value, _clock());
            // t_6f00a5e7: while the operator is in an SRV, ship-class journal
            // events (Liftoff/Touchdown/Docked/gear/SC — emitted for the ship or
            // a dismissed ship) must not drive FFB on the SRV they are driving.
            // Consult the SAME VehicleModeTracker the memory path samples with;
            // never infer mode from telemetry values.
            if (_modeProvider() == VehicleMode.Srv && EffectMap.IsShipClassJournalEvent(eventName))
            {
                DroppedNoEffect++;
                return null;   // suppressed, must NOT FireOneShot
            }
            // t_85278799: this cause is in the overlap suppression set (MOZA fires the
            // same in-game moment natively) — drop OUR recipe entirely (override AND
            // EffectMap default AND the FSD-charge/jump routing below) so it never
            // double-fires. Default all-toggles-OFF suppresses every overlapping cause.
            // t_stuckforce (2026-10-26): suppression drops RECIPES, never the physical
            // stop of a held continuous effect. A suppressed FSDJump is STILL the OFF
            // edge for the charge/sway voices — release them before dropping, or the
            // base keeps the block forcing (operator: charge survived jumps).
            if (IsSuppressed(eventName))
            {
                if (IsFsdJumpTrigger(eventName))
                {
                    ReleaseFsdCharge("journal", eventName, observedAt ?? _clock());
                    ReleaseSpaceTurbulence("journal", eventName, observedAt ?? _clock());
                }
                DroppedNoEffect++;
                return null;
            }
            double observed = observedAt ?? _clock();
            // t_f2113616 V3: a bound journal event plays its named voice INSTEAD of the
            // flat (and multi-voice) effect for that event. Resolution precedence: voice
            // binding → per-effect override → flat EffectSpec default. The SRV + overlap
            // gates above already applied identically (a suppressed/bound cause still
            // drops). Release hygiene: an FSDJump binding still releases any held charge
            // /sway BEFORE playing — a bound FSDJump replaces the ramp kick, never the
            // charge release, or the charge block would stay engaged (stuck force).
            if (_voiceBindings.TryGetValue(eventName, out var boundVoiceId))
            {
                if (IsFsdJumpTrigger(eventName))
                {
                    ReleaseFsdCharge("journal", eventName, observed);
                    ReleaseSpaceTurbulence("journal", eventName, observed);
                }
                return PlayVoice(boundVoiceId, "journal", eventName, observed);
            }
            // t_90bac8f4: the FSD-charge recipe voice is engaged by StartJump or
            // FSDCharge and released by FSDJump (which then fires the ramp kick).
            // A StartJump(Hyperspace) ALSO engages the space-turbulence tunnel sway.
            if (IsFsdChargeTrigger(eventName))
            {
                var sig = EngageFsdCharge("journal", eventName, observed);
                // t_sc_entry_fix: classify the in-flight FSD jump. A supercruise StartJump arms
                // the supercruise-jump state (so the spurious FSDJump arrival kick + trailing
                // "fsdJump:OFF" are suppressed — only the SupercruiseEntry kick fires, REAR).
                // Only StartJump carries a meaningful JumpType; an FSDCharge line (no JumpType)
                // must NOT clear it, and a hyperspace start clears it to leave hyperspace's own
                // entry+arrival kicks untouched.
                if (string.Equals(eventName, "StartJump", StringComparison.OrdinalIgnoreCase))
                {
                    _supercruiseJump = IsSupercruiseStart(extra);
                    // t_fsd_jump_unified: ANY StartJump (hyperspace OR supercruise) begins an
                    // in-flight FSD jump — arm the fsdJump-flag shield for the whole jump so
                    // the raw Status "fsdJump" ON/OFF ramps never double up the journal deck.
                    _inFsdJump = true;
                }
                if (IsHyperspaceStart(extra))
                {
                    // t_hyperspace: the jump ENTRY jolt and — t_hyperspace_sway_defer
                    // (2026-10-27) — the slow tunnel sway are BOTH deferred to witchspace
                    // entry (~FsdEntryKickDelayMs after StartJump), so the sway begins when
                    // the tunnel actually opens, not when the FSD starts charging. The
                    // charge buzz (above) engages immediately — it IS the spool feel.
                    FireHyperspaceEntryKick("journal", eventName, observed);
                    ScheduleSpaceTurbulenceEngage("journal", eventName, observed);
                    _supercruiseJump = false;
                }
                return sig;
            }
            if (IsFsdJumpTrigger(eventName))
                return HandleFsdJump(observed, extra);
            // t_sc_entry_fix (operator-settled UNIFIED FSD rule): supercruise ENTRY is exactly
            // ONE rearward ramp — the SupercruiseEntry kick (REAR 18000, no delay) — handled by
            // its own recipe that forces the authoritative REAR direction over a stale
            // direction-less config override (the live config saved SupercruiseEntry with
            // direction [0,0], which flattened the kick to FORWARD). SupercruiseExit stays the
            // unchanged single FORWARD ramp but clears the supercruise-jump state (hop complete).
            if (string.Equals(eventName, "SupercruiseEntry", StringComparison.OrdinalIgnoreCase))
                return FireOneShot(SupercruiseEntryRecipe(), "journal", eventName, observed, extra);
            if (string.Equals(eventName, "SupercruiseExit", StringComparison.OrdinalIgnoreCase))
            {
                _supercruiseJump = false;
                _inFsdJump = false;
            }
            // t_overheat_damage (2026-10-16): the HeatDamage journal event fires the
            // URGENT fast pulse — the SAME 0.10 square buzz as the warning layer but
            // as a barely-paused rapid pulse (100ms buzz / 15ms gap). It is a short
            // finite burst, NOT a continuous voice.
            if (string.Equals(eventName, OverheatDamageName, StringComparison.OrdinalIgnoreCase))
                return FireOverheatDamageBurst("journal", eventName, observed);
            // t_8170d4b5: JetConeBoost (neutron-cone supercharge) fires the GLIDE sway
            // as a bounded 15s two-voice burst. Pure fixed hold from this timestamp —
            // no FSDJump dependency, no other stopper event (a fired jet-cone boost has
            // no expiry event; the operator chose the fixed 15s). Bounded finite one-shots
            // auto-release, so a stuck force is impossible.
            if (string.Equals(eventName, JetConeBoostName, StringComparison.OrdinalIgnoreCase))
                return FireJetConeBoostGlideBurst("journal", eventName, observed);
            var spec = ResolveEffectiveSpec(eventName, EffectMap.ForJournalEvent(eventName));
            if (spec is null) { DroppedNoEffect++; return null; }
            return FireOneShot(spec, "journal", eventName, observed, extra);
        }
    }

    /// <summary>Consume a Status flag transition (ON/OFF); returns the primary signal.</summary>
    public Signal? HandleFlagTransition(string flag, bool on, double? observedAt = null,
        IReadOnlyDictionary<string, object>? extra = null)
    {
        lock (_lock)
        {
            TotalCauses++;
            double observed = observedAt ?? _clock();
            // t_fsd_jump_unified (operator FINAL 2026-10-20, UNIFIED FSD rule): the raw Status
            // "fsdJump" flag transitions are spurious EXTRA FSD ramps — firing them would double
            // up the wanted journal deck. Supercruise's trailing "fsdJump:OFF" (the previous 3rd
            // ramp) and hyperspace's StartJump "fsdJump:ON" forward push (the previous extra
            // entry) AND hyperspace's trailing "fsdJump:OFF" (the previous 4th / duplicate-
            // arrival ramp) are ALL suppressed while the jump is armed. The real single entry
            // and leave come from the journal recipes (StartJump->hyperspace deferred REAR,
            // FSDJump arrival FORWARD, SupercruiseEntry REAR, SupercruiseExit FORWARD) — those
            // are separate events and keep firing. A held continuous block still releases
            // (stuck-force guard, like every other suppression seam).
            // t_fsdflag_lead_race (operator FINAL 2026-10-20): the OFF edge stays gated ONLY on
            // the armed shield (`_supercruiseJump || _inFsdJump`), so a trailing OFF after the
            // jump (e.g. the SupercruiseExit-test replay) still plays its bound voice. The ON
            // edge, however, is dropped UNCONDITIONALLY — independent of arming — because it is
            // the leading 'early forward push' and has NO legitimate kick use (the journal deck
            // always provides the real REAR entry). This is stateless-on-purpose: the live race
            // is that the Status "fsdJump:ON" edge is delivered ~2ms BEFORE the journal StartJump
            // event arms _inFsdJump/_supercruiseJump, so a guard gated on that arming latch can
            // be beaten by the flag edge. Suppressing the ON ramp on the ON edge itself closes
            // the race by construction with no ordering dependency. The FSD-charge buzz is
            // untouched — it rides the separate FsdCharging flag (bit 17) via its own seam
            // below, unrelated to this bit-30 flag.
            if (string.Equals(flag, "fsdJump", StringComparison.OrdinalIgnoreCase)
                && (on || _supercruiseJump || _inFsdJump))
            {
                var fsdFlagReleased = ReleaseIfHeld(flag, observed);
                if (fsdFlagReleased is not null) return fsdFlagReleased;
                DroppedNoEffect++;
                return null;
            }
            // t_90bac8f4: the FsdCharging flag (bit17) drives the SAME charge recipe voice as
            // the journal StartJump/FSDCharge events — the Status transition
            // is the reliable engage/release path when the journal write path lags
            // (observed 2026-10-15). Routed here (not the generic continuous path
            // below) so the voice stays on ONE shared block with the journal triggers.
            // t_85278799: FsdCharging overlaps the MOZA "FSD Startup" event and is in
            // the default suppressed set, so by default (toggle OFF) our engine must
            // NOT engage the charge voice here either — MOZA fires FSD charge natively.
            // A take-over (toggle ON) removes FsdCharging from the set and this branch
            // routes normally. When suppressed we still release a held charge on OFF
            // (stuck-force guard: the charge block may be held from a take-over engage).
            if (string.Equals(flag, FsdChargingFlagName, StringComparison.OrdinalIgnoreCase))
            {
                if (IsSuppressed(flag))
                {
                    if (!on)
                    {
                        var rel = ReleaseFsdCharge("status", $"{flag}:OFF", observed);
                        if (rel is not null) return rel;
                    }
                    DroppedNoEffect++;
                    return null;
                }
                return on
                    ? EngageFsdCharge("status", $"{flag}:ON", observed)
                    : ReleaseFsdCharge("status", $"{flag}:OFF", observed);
            }
            // t_fsdcooldown: the FSD Cooldown voice — a light, DECELERATING buzz driven
            // by elapsed time since the flag turned ON (variable cooldown duration), held
            // until the flag clears. Mirrors the FsdCharging suppression/release guard.
            if (string.Equals(flag, FsdCooldownFlagName, StringComparison.OrdinalIgnoreCase))
            {
                if (IsSuppressed(flag))
                {
                    if (!on)
                    {
                        var rel = ReleaseFsdCooldown("status", $"{flag}:OFF", observed);
                        if (rel is not null) return rel;
                    }
                    DroppedNoEffect++;
                    return null;
                }
                return on
                    ? EngageFsdCooldown("status", $"{flag}:ON", observed)
                    : ReleaseFsdCooldown("status", $"{flag}:OFF", observed);
            }
            // t_overheat_warn (2026-10-16, operator 'I love it'): the Overheating
            // flag (bit 20) drives a REPEATING two-layer buzz cadence, not a single
            // continuous. ON engages the WARNING layer (repeated square buzz with
            // gaps accelerating 1600->75ms as heat climbs); OFF releases it. Honors
            // the same overlap suppression release-guard as the FSD seams.
            if (string.Equals(flag, OverheatWarningName, StringComparison.OrdinalIgnoreCase)
                && !_statusTriggers.ContainsKey(flag))
            {
                if (IsSuppressed(flag))
                {
                    if (!on)
                    {
                        // t_stuckforce: the OFF edge must still stop the physical
                        // block — return the release instead of swallowing it.
                        var rel = ReleaseOverheatWarning("status", flag + ":OFF", observed);
                        if (rel is not null) return rel;
                    }
                    DroppedNoEffect++;
                    return null;
                }
                return on
                    ? EngageOverheatWarning("status", flag + ":ON", observed)
                    : ReleaseOverheatWarning("status", flag + ":OFF", observed);
            }
            // t_glide_inf (2026-10-16, operator): the GLIDE voice. The GlideMode
            // status flag (Flags2 bit 12) engages BOTH infinity sway voices together
            // and releases both on clear — exactly like the hyperspace sway, with
            // the URGENT (faster + harder) preset config.
            if (string.Equals(flag, "GlideMode", StringComparison.OrdinalIgnoreCase)
                && !_statusTriggers.ContainsKey(flag))
            {
                if (IsSuppressed(flag))
                {
                    if (!on)
                    {
                        var rel = ReleaseGlideInfinity("status", flag + ":OFF", observed);
                        if (rel is not null) return rel;
                    }
                    DroppedNoEffect++;
                    return null;
                }
                return on
                    ? EngageGlideInfinity("status", flag + ":ON", observed)
                    : ReleaseGlideInfinity("status", flag + ":OFF", observed);
            }
            // t_shieldseam (2026-10-16, operator 'good'): the SHIELDS-UP voice — OFF→ON
            // on the Shields flag (bit 3) fires a FAST→SLOW decelerating slight buzz
            // (sine 0.06, X, period ~6ms→~25ms over ~500ms). Mirrors the FSD-cooldown
            // decel seam: a continuous voice whose period is swept by elapsed time since
            // engage, and released on the flag OFF. Honors the same suppression
            // release-guard, and never preempts an explicitly-enabled Shields status
            // trigger (the section owns it then).
            if (string.Equals(flag, ShieldsFlagName, StringComparison.OrdinalIgnoreCase)
                && !_statusTriggers.ContainsKey(flag))
            {
                if (IsSuppressed(flag))
                {
                    if (!on)
                    {
                        var rel = ReleaseShields("status", flag + ":OFF", observed);
                        if (rel is not null) return rel;
                    }
                    DroppedNoEffect++;
                    return null;
                }
                return on
                    ? EngageShields("status", flag + ":ON", observed)
                    : ReleaseShields("status", flag + ":OFF", observed);
            }
            // t_0e334aa7 (2026-10-19): the FUEL-SCOOP hum — bit-11 "Scooping"
            // (ScoopingFuel) ON drives a HELD low sine (0.05/125ms ~8Hz/BOTH), released
            // on OFF. An engine-owned continuous seam (UpdateContinuous + keep-alive)
            // like the FSD-charge/shields family — NOT the generic flat-flag path, whose
            // StartContinuous send carries DurationMs=0 and is DROPPED by the base
            // (the old silent scoop). Honors the same suppression release-guard, and
            // never preempts an explicitly-enabled Scooping status trigger (the section
            // owns it then).
            if (string.Equals(flag, FuelScoopFlagName, StringComparison.OrdinalIgnoreCase)
                && !_statusTriggers.ContainsKey(flag))
            {
                if (IsSuppressed(flag))
                {
                    if (!on)
                    {
                        var rel = ReleaseFuelScoop("status", flag + ":OFF", observed);
                        if (rel is not null) return rel;
                    }
                    DroppedNoEffect++;
                    return null;
                }
                return on
                    ? EngageFuelScoop("status", flag + ":ON", observed)
                    : ReleaseFuelScoop("status", flag + ":OFF", observed);
            }
            // t_f2113616 V3: a bound status-flag transition key ("{flag}:ON"/"{flag}:OFF")
            // plays its named voice INSTEAD of the per-flag override / flat EffectSpec
            // default for that edge. Resolution precedence: voice binding → per-effect
            // override → flat EffectSpec default. Suppression (MOZA takeover) applies
            // identically: a suppressed flag STILL drops, but a held continuous block on
            // OFF still releases (stuck-force guard), mirroring the statusTriggers gate.
            // The dedicated engine sweep seams ABOVE (FsdCharging / FsdCooldown / Overheat
            // / Glide / Shields / FuelScoop) stay authoritative — they are engine-owned
            // continuous recipes with engage/release pairing, not flat rows a binding replaces.
            string flagBindingKey = $"{flag}:{(on ? "ON" : "OFF")}";
            if (_voiceBindings.TryGetValue(flagBindingKey, out var boundFlagVoiceId))
            {
                if (IsSuppressed(flag))
                {
                    if (!on)
                    {
                        var released = ReleaseIfHeld(flag, observed);
                        if (released is not null) return released;
                    }
                    DroppedNoEffect++;
                    return null;
                }
                return PlayVoice(boundFlagVoiceId, "status", flagBindingKey, observed);
            }
            // t_b3e5a391: STATUS FLAG TRIGGERS SECTION — a flag configured in the
            // Configure UI's "Status Flag triggers" is OWNED by that section: on its
            // configured edge it emits the bound voice (honoring the MOZA-overlap
            // suppression gate like every other our-voice) and PREEMPTS the generic
            // override/EffectMap fallback below. Flags not configured there fall
            // through to the existing behavior (which keeps the shipped flag rows in
            // the Configured Actions list working unchanged).
            if (_statusTriggers.TryGetValue(flag, out var trigger))
            {
                bool edgeMatches = trigger.Edge == StatusFlagEdge.Both
                    || (on && trigger.Edge == StatusFlagEdge.Set)
                    || (!on && trigger.Edge == StatusFlagEdge.Cleared);
                if (!edgeMatches)
                {
                    // Not the configured edge: do not fire the voice, but still
                    // release a held continuous block so a stuck force from a prior
                    // engage cannot persist on the stick.
                    var released = ReleaseIfHeld(flag, observed);
                    if (released is not null) return released;
                    DroppedNoEffect++;
                    return null;
                }
                // Edge matches. Our-voice suppression still applies (a MOZA-covered
                // flag cause stays dropped unless taken over); releasing a held
                // continuous block on OFF survives suppression (no stuck force).
                if (IsSuppressed(flag))
                {
                    if (!on)
                    {
                        var rel = ReleaseIfHeld(flag, observed);
                        if (rel is not null) return rel;
                    }
                    DroppedNoEffect++;
                    return null;
                }
                var triggerSpec = trigger.Spec;
                if (triggerSpec.Continuous)
                    return on ? StartContinuous(triggerSpec, flag, observed)
                              : ReleaseIfHeld(flag, observed);
                return FireOneShot(triggerSpec, "status", flag + (on ? ":ON" : ":OFF"), observed, extra);
            }
            int bit = FlagBits.NameToBit(flag);
            // t_85278799: MOZA covers this status flag natively — drop our recipe
            // (override AND EffectMap default) so it never double-fires. BUT still
            // release a currently-held continuous block: if the operator enables the
            // MOZA toggle live while our continuous effect is engaged, the next OFF
            // must release the held force — gating it here would leave a constant
            // force stuck on the stick until engine reset/restart.
            if (IsSuppressed(flag))
            {
                if (!on)
                {
                    var released = ReleaseIfHeld(flag, observedAt ?? _clock());
                    if (released is not null) return released;
                }
                DroppedNoEffect++;
                return null;
            }
            var spec = ResolveEffectiveSpec(flag, EffectMap.ForFlag(bit, on));

            if (spec is null)
            {
                var released = ReleaseIfHeld(flag, observed);
                if (released is not null) return released;
                DroppedNoEffect++;
                return null;
            }

            if (spec.Continuous)
            {
                return on ? StartContinuous(spec, flag, observed)
                          : ReleaseIfHeld(flag, observed);
            }
            // Discrete one-shot row (either direction).
            return FireOneShot(spec, "status", $"{flag}:{(on ? "ON" : "OFF")}", observed, extra);
        }
    }

    /// <summary>
    /// t_20e2567c V1+V2: play a NAMED VOICE by its library id.
    /// V1 keeps the 1-track contract: a 1-track voice routes through the existing
    /// MULTI-PHASE timeline player (ScoopPhase + FireScoopSequence + the cadence
    /// timer) — its seq's steps play one after another on ONE block (each superseding
    /// the previous), and a mag:0 (constant 0.0) step = a PAUSE (holds the block silent
    /// for its dur_ms). The delivered force is byte-for-byte the SAME the source-built
    /// voice emits, because this is the SAME FireScoopSequence path those sources play.
    /// V2 generalizes to N tracks: a voice with 2..N tracks plays each track as its own
    /// timeline on its OWN auto-allocated block, all coordinated by ONE cadence timer +
    /// ONE gate (a re-fire cancels all tracks of the previous voice — no stacking). It
    /// honours MasterGain + the EffectiveXDirection fallback exactly (same emit primitive).
    /// The engine-sweep seam (FSD charge) and a voice that would exceed the per-voice
    /// block cap (~8) are REFUSED (DroppedNoEffect); an unknown / empty-track id too.
    /// </summary>
    public Signal? PlayVoice(string voiceId, string? kind = null, string? sourceName = null,
        double? observedAt = null)
    {
        lock (_lock)
        {
            TotalCauses++;
            Voice? voice = null;
            if (string.IsNullOrWhiteSpace(voiceId) || !_voices.TryGetValue(voiceId, out voice!))
            {
                DroppedNoEffect++;
                return null;
            }
            // The engine-sweep seam stays an engine-side live build, never a fixed timeline.
            if (voice!.SweepSeam)
            {
                DroppedNoEffect++;
                return null;
            }
            // Refuse voices with no tracks at all.
            if (voice.Tracks is null || voice.Tracks.Count == 0)
            {
                DroppedNoEffect++;
                return null;
            }
            double observed = observedAt ?? _clock();
            string effKind = string.IsNullOrEmpty(kind) ? "voice" : kind!;
            string effSource = string.IsNullOrEmpty(sourceName) ? voiceId : sourceName!;

            // V1 path: 1-track sequence voice (byte-identical to the source-built one).
            if (voice.Tracks.Count == 1)
            {
                var phases = voice.ToScoopPhases(0);
                if (phases is null || phases.Count == 0)
                {
                    DroppedNoEffect++;
                    return null;
                }
                // The effect carries the ordered phase timeline (FireOneShot's contract);
                // its base fields mirror phase 0 so the gesture is identified by its first
                // step. The effect/block id is the VOICE id — a stable, unique logical id.
                var p0 = phases[0];
                var spec = new EffectSpec(voiceId, p0.EffectType, p0.Magnitude, p0.DurationMs,
                    p0.Axis, Continuous: false, PeriodMs: p0.PeriodMs,
                    DirectionX: p0.DirectionX, DirectionY: p0.DirectionY, Phases: phases);
                return FireScoopSequence(spec, phases, effKind, effSource, observed);
            }

            // V2 path: N parallel tracks, each on its OWN block (cap guards exhaustion).
            if (voice.Tracks.Count > MaxTracksPerVoice)
            {
                DroppedNoEffect++;
                return null;
            }
            return FireVoiceTracks(voiceId, voice, effKind, effSource, observed);
        }
    }

    // ------------------------------------------------- FSD-charge recipe voice

    private static bool IsFsdChargeTrigger(string eventName)
        => string.Equals(eventName, "StartJump", StringComparison.OrdinalIgnoreCase)
        || string.Equals(eventName, "FSDCharge", StringComparison.OrdinalIgnoreCase);

    private static bool IsFsdJumpTrigger(string eventName)
        => string.Equals(eventName, "FSDJump", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// t_90bac8f4: the charge voice spec. A fixed recipe unless the operator
    /// explicitly tunes it via an "FSDCharge" effect row (magnitude/type/axis).
    /// The StartJump / FsdCharging rows are informational this pass — honoring a
    /// stale StartJump ramp config as the charge spec would give the wrong
    /// (non-periodic) feel, so only the dedicated FSDCharge knob retunes the recipe.
    /// </summary>
    private EffectSpec FsdChargeRecipe()
    {
        var tuned = OverrideFor("FSDCharge");
        if (tuned is not null && tuned.Magnitude > 0)
            return tuned with { Name = FsdChargeEffectName, DurationMs = 0, Continuous = true,
                PeriodMs = tuned.PeriodMs > 0 ? tuned.PeriodMs : FsdChargeStartPeriodMs };
        return new EffectSpec(FsdChargeEffectName, FsdChargeEffectType, FsdChargeMagnitude,
            0, FsdChargeAxis, Continuous: true, PeriodMs: FsdChargeStartPeriodMs);
    }

    /// <summary>
    /// Engage the FSD-charge buzz (idempotent: a second engage while already held
    /// is a no-op, so journal StartJump/FSDCharge and Status FsdCharging:ON arriving
    /// close together engage ONCE on one block). Counts as an extra TotalCauses entry
    /// (the continuous update), in addition to the journal/flag cause that drove it.
    /// t_fsdchargesweep: anchors the accelerating frequency build to t0 = the moment
    /// the charge turned ON and starts the sweep timer that re-emits the rising period.
    /// </summary>
    private Signal? EngageFsdCharge(string kind, string source, double observed)
    {
        lock (_fsdChargeLock)
        {
            // t0: anchor the acceleration sweep to the ENGINE clock the sweep compares
            // against (<see cref="EffectivePeriod"/> / <see cref="FsdChargePeriodAt"/> use
            // <c>_clock()</c>). Anchoring to the caller's observedAt would mismatch when the
            // two time bases differ (tests pass small synthetic event times while the wall
            // clock is real epoch seconds) and instantly clamp the build to the settle
            // period. The charge-flag-ON edge IS the t0 — grabbed here on engage.
            _fsdChargeEngagedAt = _clock();
            StartFsdChargeSweepTimer();
        }
        var spec = FsdChargeRecipe();
        return UpdateContinuous(spec, spec.Magnitude, kind, source, observed);
    }

    /// <summary>Release a held FSD-charge buzz. t_stuckforce (2026-10-26): ALWAYS
    /// emit the physical stop — when the active ledger lost the effect (run-boundary
    /// clear / stale bookkeeping) the base may still be forcing the last block, and
    /// a release that returns null strands the force (operator: charge survived jumps,
    /// only process restart stopped it).</summary>
    private Signal? ReleaseFsdCharge(string kind, string source, double observed)
    {
        StopFsdChargeSweepTimer();
        _fsdChargeEngagedAt = double.NaN;   // disarm the next sweep anchor until the next real engage
        if (_active.ContainsKey(FsdChargeEffectName))
            return UpdateContinuous(FsdChargeRecipe(), 0.0, kind, source, observed);
        return EmitReleaseOnLastBlock(FsdChargeEffectName, FsdChargeEffectType, FsdChargeAxis,
            kind, source, observed);
    }

    /// <summary>
    /// t_stuckforce (2026-10-26): emit a PHYSICAL release on the LAST block an effect
    /// engaged, even when the active ledger lost the registration. The base keeps an
    /// effect forcing until it receives the stop op; gating the release on _active
    /// membership strands the force. No-op ONLY when the effect never engaged a block
    /// this run, or when its last block was already re-issued to a different live
    /// effect (a wrap-around reuse — never kill the wrong force).
    /// </summary>
    private Signal? EmitReleaseOnLastBlock(string effectName, string effectType, string axis,
        string kind, string source, double observed)
    {
        if (!_lastBlockByEffect.TryGetValue(effectName, out int block)) return null;
        foreach (var kv in _active)
            if (kv.Value == block && !string.Equals(kv.Key, effectName, StringComparison.OrdinalIgnoreCase))
                return null;   // block now owned by a different live effect — stay hands-off
        _lastBlockByEffect.Remove(effectName);
        double now = _clock();
        double latency = LatencyMs(kind, now, observed);
        var release = new Signal(now, "release", effectName, effectType, 0.0, 0, axis,
            block, OpEffectOperation, kind, source, latency);
        Emit(release);
        Latency.Push(latency);
        return release;
    }

    /// <summary>
    /// t_90bac8f4: at FSDJump release the held charge buzz AND the hyperspace
    /// turbulence sway, then fire the one-shot RAMP kick (605) — MOZA's
    /// "vibration during charge, then a jump at the jump". The kick honors an
    /// FSDJump override (UI seam); the default is the ramp recipe.
    /// </summary>
    private Signal? HandleFsdJump(double observed, IReadOnlyDictionary<string, object>? extra)
    {
        ReleaseFsdCharge("journal", "FSDJump", observed);
        ReleaseSpaceTurbulence("journal", "FSDJump", observed);
        // t_sc_entry_fix (operator-settled UNIFIED FSD rule): a SUPERCRUISE jump must fire
        // exactly ONE entry ramp — the SupercruiseEntry kick (REAR 18000). The FSDJump journal
        // event on a supercruise arrival is spurious: firing it would stack a second ramp with
        // SupercruiseEntry. Suppress its ramp kick (the charge/sway releases above still
        // happen); the supercruise-jump state stays armed until SupercruiseExit / next start so
        // a trailing Status "fsdJump:OFF" is also caught. Hyperspace FSDJump (arrival, FORWARD)
        // is byte-for-byte unchanged — its own kick fires.
        if (_supercruiseJump || IsSupercruiseStart(extra) == true)
            return null;
        var kick = OverrideFor("FSDJump") ?? EffectMap.ForJournalEvent("FSDJump");
        if (kick is null) { DroppedNoEffect++; return null; }
        // t_27ed2bd6 (operator 2026-10-19): the EXIT end-kick ('FSD bump') fires AT
        // FSDJump — NO added delay (the 5s belongs to the hyperspace ENTRY only). The
        // recipe's StartDelayMs already carries FsdEndKickDelayMs (0); an explicit
        // positive StartDelayMs in an override still wins, but an override without one
        // must not inherit the entry delay.
        if (kick.StartDelayMs < 0)
            kick = kick with { StartDelayMs = EffectTuning.FsdEndKickDelayMs };
        return FireOneShot(kick, "journal", "FSDJump", observed, extra);
    }

    /// <summary>
    /// True when a StartJump line carries JumpType=Hyperspace — the condition that
    /// fires SINE_SPACE_TURBULENCE_SHAKE during the tunnel (supercruise vs
    /// hyperspace are distinct; supercruise starts get only the charge buzz).
    /// </summary>
    private static bool IsHyperspaceStart(IReadOnlyDictionary<string, object>? extra)
    {
        if (extra is null || !extra.TryGetValue("JumpType", out var v)) return false;
        return string.Equals(v as string ?? v?.ToString(), "Hyperspace", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// t_sc_entry_fix: true when a StartJump/FSDJump line carries JumpType=Supercruise — the
    /// in-system hop that must fire exactly ONE entry ramp (the SupercruiseEntry kick, REAR).
    /// Distinguishes it from hyperspace (which keeps its own entry+arrival kicks) so only the
    /// supercruise spurious FSDJump fires are suppressed. Null-safe: no JumpType ⇒ not a
    /// supercruise start (Unknown/Hyperspace behave as before).
    /// </summary>
    private static bool IsSupercruiseStart(IReadOnlyDictionary<string, object>? extra)
    {
        if (extra is null || !extra.TryGetValue("JumpType", out var v)) return false;
        return string.Equals(v as string ?? v?.ToString(), "Supercruise", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// t_hyperspaceLissajous: the turbulence sway is TWO independent periodic voices
    /// (X at f, Y at 2f) tracing a sideways-8 on TWO blocks — MOZA composites the two
    /// axis forces, so a single 'both' sine would only give a strict diagonal. The
    /// per-axis feel (magnitudes, base period, 2:1 ratio, phase offset, doubled-axis)
    /// comes from <see cref="EffectTuning.ResolveSpaceTurbulenceSway"/>, which honors
    /// a recorded ffb-save --sway overlay before the compiled defaults.
    /// </summary>
    private EffectSpec SpaceTurbulenceVoice(string axis)
    {
        var cfg = EffectTuning.ResolveSpaceTurbulenceSway();
        bool isX = string.Equals(axis, "x", StringComparison.OrdinalIgnoreCase);
        double mag = cfg.MagnitudeFor(axis);
        int period = cfg.PeriodFor(axis);
        int phase = cfg.PhaseFor(axis);
        int dirX = isX ? ThrustVector.DirX_Left : 0;        // X lateral inward; Y none
        int dirY = isX ? 0 : ThrustVector.DirY_Forward;     // Y fwd; X none
        return new EffectSpec(isX ? SpaceTurbulenceXName : SpaceTurbulenceYName,
            SpaceTurbulenceEffectType, mag, 0, axis, Continuous: true,
            PeriodMs: period, DirectionX: dirX, DirectionY: dirY, Phase: phase);
    }

    /// <summary>
    /// t_hyperspaceLissajous: engage BOTH sway voices (X + Y) together on their own
    /// blocks, so the figure starts whole and neither channel alone is the force.
    /// Idempotent per voice (UpdateContinuous re-engages a named block only once).
    /// </summary>
    private Signal? EngageSpaceTurbulence(string kind, string source, double observed)
    {
        var x = SpaceTurbulenceVoice("x");
        var y = SpaceTurbulenceVoice("y");
        var sx = UpdateContinuous(x, x.Magnitude, kind, source, observed,
            directionX: x.DirectionX, directionY: x.DirectionY);
        var sy = UpdateContinuous(y, y.Magnitude, kind, source, observed,
            directionX: y.DirectionX, directionY: y.DirectionY);
        return sy ?? sx;
    }

    /// <summary>
    /// Release a held turbulence sway — BOTH voices, so the figure releases whole and
    /// no single axis' force is left stuck on the stick. No-op if neither is held.
    /// </summary>
    private Signal? ReleaseSpaceTurbulence(string kind, string source, double observed)
    {
        // t_hyperspace_sway_defer: an arrival (or any release edge) before the deferred
        // sway landfall cancels the pending engage — the sway must never start AFTER the
        // jump has already ended.
        CancelSwayDelayedEngage();
        var x = SpaceTurbulenceVoice("x");
        var y = SpaceTurbulenceVoice("y");
        Signal? rx = _active.ContainsKey(SpaceTurbulenceXName)
            ? UpdateContinuous(x, 0.0, kind, source, observed,
                directionX: x.DirectionX, directionY: x.DirectionY)
            : EmitReleaseOnLastBlock(SpaceTurbulenceXName, x.EffectType, NormalizeAxis(x.Axis),
                kind, source, observed);
        Signal? ry = _active.ContainsKey(SpaceTurbulenceYName)
            ? UpdateContinuous(y, 0.0, kind, source, observed,
                directionX: y.DirectionX, directionY: y.DirectionY)
            : EmitReleaseOnLastBlock(SpaceTurbulenceYName, y.EffectType, NormalizeAxis(y.Axis),
                kind, source, observed);
        return ry ?? rx;
    }

    /// <summary>
    /// The hyperspace-ENTRY jolt recipe (t_hyperspace): a brief one-shot ramp kick fired
    /// the instant a hyperspace jump begins, before the sustained tunnel sway. Respects
    /// a "StartHyperspace" override row (magnitude/type/axis/duration). A mini version of
    /// the FSDJump end kick. t_fsdkickdelay (v3.6) + t_27ed2bd6 (2026-10-19): the ENTRY
    /// jolt is DEFERRED FsdEntryKickDelayMs (5s) after the StartJump event — the operator
    /// wants the bump to land after the charge spool, not the instant the jump begins.
    /// (The FSDJump END kick has no delay; see HandleFsdJump.)
    /// </summary>
    internal EffectSpec HyperspaceEntryRecipe()
    {
        var tuned = OverrideFor("StartHyperspace");
        int delay = EffectTuning.FsdEntryKickDelayMs;
        if (tuned is not null && tuned.Magnitude > 0)
            return tuned with
            {
                Name = HyperspaceKickEffectName,
                StartDelayMs = tuned.StartDelayMs > 0 ? tuned.StartDelayMs : delay,
            };
        return new EffectSpec(HyperspaceKickEffectName, HyperspaceKickEffectType, HyperspaceKickMagnitude,
            HyperspaceKickDurationMs, HyperspaceKickAxis,
            DirectionX: EffectTuning.FsdEntryKickDirectionX,
            DirectionY: EffectTuning.FsdEntryKickDirectionY,
            StartDelayMs: delay);
    }

    /// <summary>Fire the one-shot hyperspace-entry jolt.</summary>
    private void FireHyperspaceEntryKick(string kind, string source, double observed)
        => FireOneShot(HyperspaceEntryRecipe(), kind, source, observed, extra: null);

    /// <summary>
    /// t_sc_entry_fix (operator FINAL 2026-10-20, UNIFIED FSD rule): the supercruise-ENTRY
    /// recipe — a one-shot RAMP 0-&gt;0.85 / Y / dir(0,18000)=REAR / 600ms, fired IMMEDIATELY
    /// (StartDelayMs forced 0 — the operator explicitly wants NO delay on supercruise entry).
    /// The unified rule fixes the entry direction to REAR unconditionally, so a stale config
    /// override whose direction field is [0,0] (saved before entry kicks carried direction,
    /// the 2026-10-20 direction-drop root cause) can no longer flatten the kick to FORWARD.
    /// Magnitude/type/duration/axis tuning from a "SupercruiseEntry" override row IS still
    /// honored; only the direction corners come authoritatively from EffectTuning (REAR).
    /// </summary>
    internal EffectSpec SupercruiseEntryRecipe()
    {
        var tuned = OverrideFor("SupercruiseEntry");
        if (tuned is not null && tuned.Magnitude > 0)
            return tuned with
            {
                Name = "SupercruiseEntry",
                StartDelayMs = 0,                                  // no delay (operator-settled)
                DirectionX = EffectTuning.FsdEntryKickDirectionX,  // 0 centered
                DirectionY = EffectTuning.FsdEntryKickDirectionY,  // 18000 REAR (forced, not clobberable)
            };
        return new EffectSpec("SupercruiseEntry", EffectTuning.FsdEntryKickType, EffectTuning.FsdEntryKickMagnitude,
            EffectTuning.FsdEntryKickDurationMs, EffectTuning.FsdEntryKickAxis,
            DirectionX: EffectTuning.FsdEntryKickDirectionX,
            DirectionY: EffectTuning.FsdEntryKickDirectionY);
    }

    // --------------------------------------------- GLIDE infinity two-voice sway
    // t_glide_inf (2026-10-16, operator): the GLIDE voice reuses the SAME two-voice
    // infinity figure-8 machinery as hyperspace but with the URGENT preset — the
    // faster base period + harder amplitude from EffectTuning.ResolveGlideSway
    // (honoring a recorded ffb-save --glide-sway overlay). Engaged on the GlideMode
    // flag ON, released both on clear.

    private EffectSpec GlideInfinityVoice(string axis)
    {
        var cfg = EffectTuning.ResolveGlideSway();
        bool isX = string.Equals(axis, "x", StringComparison.OrdinalIgnoreCase);
        double mag = cfg.MagnitudeFor(axis);
        int period = cfg.PeriodFor(axis);
        int phase = cfg.PhaseFor(axis);
        int dirX = isX ? ThrustVector.DirX_Left : 0;        // X lateral inward; Y none
        int dirY = isX ? 0 : ThrustVector.DirY_Forward;     // Y fwd; X none
        return new EffectSpec(isX ? GlideInfinityXName : GlideInfinityYName,
            GlideInfinityEffectType, mag, 0, axis, Continuous: true,
            PeriodMs: period, DirectionX: dirX, DirectionY: dirY, Phase: phase);
    }

    /// <summary>
    /// t_8170d4b5: the JetConeBoost glide-sway BURST on a given axis — a FINITE
    /// one-shot (DurationMs = <see cref="GlideSwayBurstHoldMs"/> = the operator-set
    /// 15s, NOT Continuous:true) resolved from the SAME <see cref="EffectTuning.ResolveGlideSway"/>
    /// recipe the flag-seam glide uses (tamed with it). A finite duration expires on the
    /// stick automatically — a one-shot journal event has no OFF partner, so the burst
    /// must never hold a continuous block (the V4 stuck-force trap).
    /// </summary>
    private EffectSpec GlideSwayBurstVoice(string axis)
    {
        var cfg = EffectTuning.ResolveGlideSway();
        bool isX = string.Equals(axis, "x", StringComparison.OrdinalIgnoreCase);
        double mag = cfg.MagnitudeFor(axis);
        int period = cfg.PeriodFor(axis);
        int phase = cfg.PhaseFor(axis);
        int dirX = isX ? ThrustVector.DirX_Left : 0;        // X lateral inward; Y none
        int dirY = isX ? 0 : ThrustVector.DirY_Forward;     // Y fwd; X none
        return new EffectSpec(isX ? GlideSwayBurstXName : GlideSwayBurstYName,
            GlideSwayBurstEffectType, mag, GlideSwayBurstHoldMs, axis, Continuous: false,
            PeriodMs: period, DirectionX: dirX, DirectionY: dirY, Phase: phase);
    }

    /// <summary>Fire the JetConeBoost glide sway as a bounded 15s TWO-voice burst
    /// (the whole sideways-8 on independent blocks, auto-releasing).</summary>
    private Signal? FireJetConeBoostGlideBurst(string kind, string source, double observed)
    {
        var x = GlideSwayBurstVoice("x");
        var y = GlideSwayBurstVoice("y");
        var sx = FireOneShot(x, kind, source, observed, extra: null);
        var sy = FireOneShot(y, kind, source, observed, extra: null);
        return sy ?? sx;
    }

    /// <summary>Engage BOTH glide infinity voices together (idempotent per voice).</summary>
    private Signal? EngageGlideInfinity(string kind, string source, double observed)
    {
        var x = GlideInfinityVoice("x");
        var y = GlideInfinityVoice("y");
        var sx = UpdateContinuous(x, x.Magnitude, kind, source, observed,
            directionX: x.DirectionX, directionY: x.DirectionY);
        var sy = UpdateContinuous(y, y.Magnitude, kind, source, observed,
            directionX: y.DirectionX, directionY: y.DirectionY);
        return sy ?? sx;
    }

    /// <summary>Release a held glide sway — BOTH voices, so the figure releases whole.</summary>
    private Signal? ReleaseGlideInfinity(string kind, string source, double observed)
    {
        var x = GlideInfinityVoice("x");
        var y = GlideInfinityVoice("y");
        Signal? rx = _active.ContainsKey(GlideInfinityXName)
            ? UpdateContinuous(x, 0.0, kind, source, observed,
                directionX: x.DirectionX, directionY: x.DirectionY)
            : EmitReleaseOnLastBlock(GlideInfinityXName, x.EffectType, NormalizeAxis(x.Axis),
                kind, source, observed);
        Signal? ry = _active.ContainsKey(GlideInfinityYName)
            ? UpdateContinuous(y, 0.0, kind, source, observed,
                directionX: y.DirectionX, directionY: y.DirectionY)
            : EmitReleaseOnLastBlock(GlideInfinityYName, y.EffectType, NormalizeAxis(y.Axis),
                kind, source, observed);
        return ry ?? rx;
    }

    // ------------------------------------- Overheating two-layer buzz cadence
    // t_overheat_warn / t_overheat_damage (2026-10-16, operator 'I love it').

    /// <summary>Period gap at <paramref name="nowSec"/> for the WARNING layer:
    /// interpolates the buzz gap from slow (1600ms) at heat-ON t0 toward the fast
    /// flicker (75ms) as heat climbs (elapsed since <see cref="_overheatEngagedAtSec"/>
    /// over a reference tighten window). Returns ms.</summary>
    internal int OverheatWarningGapAt(double nowSec)
    {
        if (!_overheatEngaged) return _overheatGapStartMs;
        double elapsed = Math.Max(0.0, nowSec - _overheatEngagedAtSec);
        double t = _overheatSweepSec > 0 ? Math.Clamp(elapsed / _overheatSweepSec, 0.0, 1.0) : 0.0;
        double gap = _overheatGapStartMs + (_overheatGapEndMs - _overheatGapStartMs) * t;
        return (int)Math.Round(gap);
    }

    /// <summary>Engage the WARNING layer buzz cadence on the Overheating flag ON.
    /// Starts the repeating buzz immediately and arms the cadence timer that
    /// re-fires the buzz / silences per the accelerating gap.</summary>
    private Signal? EngageOverheatWarning(string kind, string source, double observed)
    {
        lock (_overheatLock)
        {
            if (_overheatEngaged) return null;          // already warning
            _overheatEngaged = true;
            _overheatBuzzOn = false;                     // first tick turns it on
            _overheatEngagedAtSec = _clock();
            _overheatObservedSec = observed;             // anchor the first buzz to the status mtime / observedAt
            _overheatLastSwitchSec = _clock();
            _overheatSweepSec = 20.0;                    // ~20s to reach tight flicker
            _overheatBuzzMs = EffectTuning.OverheatWarningBuzzMs;
            _overheatGapStartMs = EffectTuning.OverheatWarningGapStartMs;
            _overheatGapEndMs = EffectTuning.OverheatWarningGapEndMs;
            ArmOverheatTimer();
        }
        return TickOverheatWarning(forceOn: true);
    }

    /// <summary>Release the WARNING layer cadence (flag OFF) — stop the timer and
    /// free the buzz block. t_stuckforce (2026-10-26): the release MUST target the
    /// block the buzz actually engaged (was released to #0 while the real buzz block
    /// kept playing — operator-confirmed wrong-block stop), and must fire even when
    /// the engaged flag was already cleared (stale OFF edge).</summary>
    private Signal? ReleaseOverheatWarning(string kind, string source, double observed)
    {
        lock (_overheatLock)
        {
            _overheatTimer?.Dispose();
            _overheatTimer = null;
            if (_overheatEngaged || _overheatBlock != 0)
            {
                // Cadence OFF symmetry: emit a release so a downstream replay/log
                // sees the OFF edge even when no buzz block is currently live (the
                // warning layer re-fires self-expiring one-shots, so there is no
                // held continuous block to free; the release stops the seam).
                int block = _overheatBlock != 0 ? _overheatBlock : 0;
                _overheatBlock = 0;
                _overheatEngaged = false;
                double now = _clock();
                double ovLat = LatencyMs(kind, now, observed);
                var release = new Signal(now, "release", OverheatWarningName, EffectTuning.OverheatBuzzType,
                    0.0, 0, EffectTuning.OverheatBuzzAxis, block, OpEffectOperation, kind, source, ovLat);
                Emit(release);
                return release;
            }
        }
        // t_stuckforce: stale state — the seam may have buzzed on a block the
        // overheat flags no longer track; still stop the last known buzz block.
        return EmitReleaseOnLastBlock(OverheatWarningName, EffectTuning.OverheatBuzzType,
            EffectTuning.OverheatBuzzAxis, kind, source, observed);
    }

    private void ResetOverheatWarning()
    {
        lock (_overheatLock)
        {
            _overheatTimer?.Dispose();
            _overheatTimer = null;
            _overheatEngaged = false;
            _overheatBlock = 0;
            _overheatBuzzOn = false;
        }
    }

    private void ArmOverheatTimer()
    {
        if (_overheatSweepInterval <= TimeSpan.Zero) return;
        lock (_overheatLock)
        {
            _overheatTimer?.Dispose();
            _overheatTimer = new System.Threading.Timer(
                _ => TickOverheatWarning(), null, _overheatSweepInterval, _overheatSweepInterval);
        }
    }

    /// <summary>One cadence tick driving the WARNING layer's buzz/gap rhythm:
    /// engages the buzz immediately on the first tick, holds it for
    /// <see cref="_overheatBuzzMs"/>, then silences for a gap that TIGHTENS as
    /// heat climbs (<see cref="OverheatWarningGapAt"/>), then re-fires — the
    /// slow->fast flicker the operator approved. Returns the primary signal or
    /// null. Internal for deterministic manual-Tick tests.</summary>
    internal Signal? TickOverheatWarning(bool forceOn = false)
    {
        try
        {
            lock (_overheatLock)
            {
                if (!_overheatEngaged) return null;
                double now = _clock();
                double buzzOnSec = _overheatBuzzMs / 1000.0;

                // Start the buzz immediately on engage (first tick / forceOn).
                if (forceOn && !_overheatBuzzOn)
                {
                    _overheatBuzzOn = true;
                    _overheatLastSwitchSec = now;
                    // t_overheat_warn: the FIRST buzz is anchored to the observed
                    // cause time (status file mtime / observedAt) so latency is
                    // honest, exactly like any other our-voice; cadence re-fires
                    // use 'now' (hardware keep-alive, ~0ms).
                    return FireOverheatWarningBuzz("status", "Overheating:ON", _overheatObservedSec, false);
                }

                if (_overheatBuzzOn)
                {
                    // Buzz sound window has elapsed -> enter silent gap.
                    if (now - _overheatLastSwitchSec >= buzzOnSec)
                    {
                        _overheatBuzzOn = false;
                        _overheatLastSwitchSec = now;   // gap begins now
                    }
                    return null;
                }

                // Buzz is OFF (in the silent gap): re-fire once the gap (tightening
                // as heat climbs) elapses.
                double gapSec = OverheatWarningGapAt(now) / 1000.0;
                if (now - _overheatLastSwitchSec >= gapSec)
                {
                    _overheatBuzzOn = true;
                    _overheatLastSwitchSec = now;
                    return FireOverheatWarningBuzz("status", "Overheating:ON", now, false);
                }
                return null;
            }
        }
        catch { /* a cadence tick must never crash the engine */ }
        return null;
    }

    /// <summary>Fire one warning-layer buzz (the repeating square 0.10/120ms) as a
    /// self-expiring one-shot — the base drops it after DurationMs, so the cadence
    /// gap is truly silent until the next re-fire. Returns the start signal.
    /// t_stuckforce (2026-10-26): record the block the buzz engages into
    /// <see cref="_overheatBlock"/> so the OFF-edge release stops THAT block (the
    /// base 609 stop op is per-block; releasing #0 stopped nothing — operator felt
    /// the buzz continue 24s after the flag cleared).</summary>
    private Signal? FireOverheatWarningBuzz(string kind, string source, double observed, bool countAsCause)
    {
        TotalCauses += countAsCause ? 1 : 0;
        var spec = new EffectSpec(OverheatWarningName, EffectTuning.OverheatBuzzType,
            EffectTuning.OverheatBuzzMagnitude, EffectTuning.OverheatWarningBuzzMs,
            EffectTuning.OverheatBuzzAxis, PeriodMs: EffectTuning.OverheatBuzzPeriodMs);
        var start = FireOneShot(spec, kind, source, observed, extra: null);
        if (start is not null)
        {
            lock (_overheatLock)
            {
                _overheatBlock = start.EffectBlock;
            }
        }
        return start;
    }

    /// <summary>
    /// t_overheat_damage: fire the HEAT DAMAGE URGENT pulse — SAME 0.10 square buzz
    /// but ~100ms ON / ~15ms gap (barely-paused rapid); a short finite rapid burst.
    /// The operator wants 'urgent is just faster with less pauses' — so the burst
    /// is a tight staccato of a fixed number of pulses.
    /// </summary>
    private Signal? FireOverheatDamageBurst(string kind, string source, double observed)
    {
        // Rapid urgent staccato: repeatedly emit a 100ms buzz (period 6 ~170Hz)
        // with ~15ms gaps. Emitted as a finite multi-phase timeline on ONE block
        // via the general phase machinery (FireOneShot honors spec.Phases).
        const int pulses = 6;   // ~6 rapid pulses -> roughly 0.7s of urgent staccato
        var phases = new ScoopPhase[pulses * 2];
        for (int i = 0; i < pulses; i++)
        {
            phases[i * 2] = new ScoopPhase(
                EffectTuning.OverheatBuzzType,
                EffectTuning.OverheatBuzzMagnitude,
                EffectTuning.OverheatDamageBuzzMs,
                EffectTuning.OverheatBuzzPeriodMs,
                EffectTuning.OverheatBuzzAxis);
            // Gap phase (silence / barely-paused) between buzzes; no trailing gap.
            if (i < pulses - 1)
                phases[i * 2 + 1] = new ScoopPhase(
                    "constant", 0.0, EffectTuning.OverheatDamageGapMs,
                    EffectTuning.OverheatBuzzPeriodMs, EffectTuning.OverheatBuzzAxis);
        }
        var spec = EffectTuning.PhasedSpec(OverheatDamageName, OverheatDamageName, phases);
        FireOneShot(spec, kind, source, observed, extra: null);
        // Return the first emitted signal so the caller has a primary.
        return null;
    }

    // --------------------------------------------- FSD-cooldown decelerating buzz

    /// <summary>
    /// The FSD Cooldown recipe (t_fsdcooldown): a light continuous sine hum on X, resuming
    /// the FSDCharge-surround seam. The period is OVERRIDDEN at each send by the elapsed
    /// deceleration sweep (<see cref="EffectivePeriod"/>), so no fixed period rides the
    /// base spec; it only seeds the start period.
    /// </summary>
    private EffectSpec FsdCooldownRecipe()
    {
        var tuned = OverrideFor("FsdCooldown");
        double mag = tuned is not null && tuned.Magnitude > 0 ? tuned.Magnitude : FsdCooldownMagnitude;
        string axis = tuned is not null && !string.IsNullOrWhiteSpace(tuned.Axis) ? tuned.Axis : FsdCooldownAxis;
        return new EffectSpec(FsdCooldownEffectName, FsdCooldownEffectType, mag,
            0, axis, Continuous: true, PeriodMs: FsdCooldownStartPeriodMs);
    }

    /// <summary>
    /// The swept waveform period for the FSD-cooldown buzz, anchored to ELAPSED time since
    /// the FsdCooldown flag turned ON (t0 = engage). Ramps from the fast buzz at t0 toward
    /// the slow tail over the reference <see cref="FsdCooldownSweepSec"/> window, then
    /// HOLDS the slowest buzz while the flag stays set — the cooldown duration is variable,
    /// so the "faster-to-slower" feel tracks however long it actually lasts. Returns 0 to
    /// mean "use the recipe's default" for non-cooldown effects.
    /// </summary>
    internal int FsdCooldownPeriodAt(double nowSec)
    {
        if (double.IsNaN(_fsdCooldownEngagedAt)) return FsdCooldownStartPeriodMs;
        double elapsed = Math.Max(0.0, nowSec - _fsdCooldownEngagedAt);
        double t = Math.Clamp(elapsed / FsdCooldownSweepSec, 0.0, 1.0);
        double period = FsdCooldownStartPeriodMs + (FsdCooldownSettlePeriodMs - FsdCooldownStartPeriodMs) * t;
        return (int)Math.Round(period);
    }

    /// <summary>Effective send period: the cooldown sweep for FSD Cooldown, the charge
    /// sweep for FSD Charge, otherwise the recipe's period.</summary>
    private int EffectivePeriod(EffectSpec spec, double now)
        => string.Equals(spec.Name, FsdCooldownEffectName, StringComparison.OrdinalIgnoreCase)
            ? FsdCooldownPeriodAt(now)
            : string.Equals(spec.Name, FsdChargeEffectName, StringComparison.OrdinalIgnoreCase)
                ? FsdChargePeriodAt(now)
                : string.Equals(spec.Name, ShieldsEffectName, StringComparison.OrdinalIgnoreCase)
                    ? ShieldsPeriodAt(now)
                    : spec.PeriodMs;

    /// <summary>
    /// t_fsdchargesweep: the swept waveform period for the FSD-charge buzz, anchored to
    /// ELAPSED time since the charge turned ON (t0 = engage). Ramps the period DOWN from
    /// the fast start (50ms = 20Hz) toward the spooled-up settle (17ms = 60Hz) over the
    /// <see cref="FsdChargeSweepSec"/> charge window, then HOLDS the spooled-up buzz while
    /// the charge stays set — the charge duration is variable, so the build tracks however
    /// long it actually lasts. SMOOTH: a continuous linear interpolation, never stepped.
    /// Returns the start period when not engaged (recipe default for the base spec).
    /// </summary>
    internal int FsdChargePeriodAt(double nowSec)
    {
        if (double.IsNaN(_fsdChargeEngagedAt)) return FsdChargeStartPeriodMs;
        double elapsed = Math.Max(0.0, nowSec - _fsdChargeEngagedAt);
        double t = Math.Clamp(elapsed / FsdChargeSweepSec, 0.0, 1.0);
        double period = FsdChargeStartPeriodMs
            + (FsdChargeSettlePeriodMs - FsdChargeStartPeriodMs) * t;   // 50ms -> 17ms
        return (int)Math.Round(period);
    }

    private Signal? EngageFsdCooldown(string kind, string source, double observed)
    {
        lock (_fsdCooldownLock)
        {
            _fsdCooldownEngagedAt = observed;   // t0: deceleration is anchored to the flag-ON edge
            StartFsdCooldownSweepTimer();
        }
        return UpdateContinuous(FsdCooldownRecipe(), FsdCooldownMagnitude, kind, source, observed);
    }

    private Signal? ReleaseFsdCooldown(string kind, string source, double observed)
    {
        StopFsdCooldownSweepTimer();
        if (_active.ContainsKey(FsdCooldownEffectName))
            return UpdateContinuous(FsdCooldownRecipe(), 0.0, kind, source, observed);
        // t_stuckforce: stale ledger — the base may still hold the last block.
        return EmitReleaseOnLastBlock(FsdCooldownEffectName, FsdCooldownEffectType, FsdCooldownAxis,
            kind, source, observed);
    }

    /// <summary>Start the driver that periodically re-emits the cooldown voice with a fresh swept period (no-op when the interval is zero — tests).</summary>
    private void StartFsdCooldownSweepTimer()
    {
        if (_fsdCooldownSweepInterval <= TimeSpan.Zero) return;
        _fsdCooldownTimer ??= new System.Threading.Timer(
            _ => TickFsdCooldownSweep(), null, _fsdCooldownSweepInterval, _fsdCooldownSweepInterval);
    }

    private void StopFsdCooldownSweepTimer()
    {
        lock (_fsdCooldownLock)
        {
            _fsdCooldownTimer?.Dispose();
            _fsdCooldownTimer = null;
        }
    }

    /// <summary>
    /// One deceleration-sweep tick: while the cooldown voice is still held, refresh it with
    /// the swept period (the send path re-emits on a period change). Fault-isolated so a bad
    /// tick can never break the engine. Also internal for deterministic manual-Tick tests.
    /// </summary>
    internal void TickFsdCooldownSweep()
    {
        try
        {
            if (!_active.ContainsKey(FsdCooldownEffectName)) return;   // released
            var spec = FsdCooldownRecipe();
            UpdateContinuous(spec, Math.Abs(spec.Magnitude), "status", "FsdCooldown:ON", _clock(),
                countAsCause: false);   // sweep re-sends are not new causes (keeps TotalCauses a real-event barrier)
        }
        catch { /* a sweep tick must never crash the engine */ }
    }

    /// <summary>Start the driver that periodically re-emits the charge voice with a fresh
    /// accelerating period (no-op when the interval is zero — tests).</summary>
    private void StartFsdChargeSweepTimer()
    {
        if (_fsdChargeSweepInterval <= TimeSpan.Zero) return;
        lock (_fsdChargeLock)
        {
            _fsdChargeTimer ??= new System.Threading.Timer(
                _ => TickFsdChargeSweep(), null, _fsdChargeSweepInterval, _fsdChargeSweepInterval);
        }
    }

    private void StopFsdChargeSweepTimer()
    {
        lock (_fsdChargeLock)
        {
            _fsdChargeTimer?.Dispose();
            _fsdChargeTimer = null;
        }
    }

    /// <summary>
    /// One acceleration-sweep tick (t_fsdchargesweep): while the charge voice is still
    /// held, refresh it with the swept (rising-frequency) period — the send path re-emits
    /// on a period change, so the periodic accelerates live toward 60Hz. Fault-isolated so
    /// a bad tick can never break the engine. Internal for deterministic manual-Tick tests.
    /// </summary>
    internal void TickFsdChargeSweep()
    {
        try
        {
            if (!_active.ContainsKey(FsdChargeEffectName)) return;   // released
            if (double.IsNaN(_fsdChargeEngagedAt)) return;           // no real charge anchor
            var spec = FsdChargeRecipe();
            UpdateContinuous(spec, Math.Abs(spec.Magnitude), "status", "FsdCharging:ON", _clock(),
                countAsCause: false);   // sweep re-sends are NOT new causes (TotalCauses stays a real-event barrier)
        }
        catch { /* a sweep tick must never crash the engine */ }
    }

    // --------------------------------------------- SHIELDS-UP decel chirp (t_shieldseam)

    /// <summary>
    /// The SHIELDS-UP recipe (operator 2026-10-16, 'good'): a light continuous sine on X
    /// whose PERIOD is overridden at each send by the elapsed deceleration sweep
    /// (<see cref="ShieldsPeriodAt"/>) — ~6ms (170Hz) at t0 decaying to ~25ms (~40Hz)
    /// over ~500ms. The period never rides a fixed spec; it only seeds the start.
    /// </summary>
    private EffectSpec ShieldsRecipe()
    {
        var tuned = OverrideFor(ShieldsEffectName);
        double mag = tuned is not null && tuned.Magnitude > 0 ? tuned.Magnitude : EffectTuning.ShieldsMagnitude;
        string axis = tuned is not null && !string.IsNullOrWhiteSpace(tuned.Axis) ? tuned.Axis : EffectTuning.ShieldsAxis;
        return new EffectSpec(ShieldsEffectName, EffectTuning.ShieldsType, mag,
            500, axis, Continuous: true, PeriodMs: EffectTuning.ShieldsStartPeriodMs);
    }

    /// <summary>
    /// The swept waveform period for the SHIELDS-UP buzz, anchored to ELAPSED time since
    /// the Shields flag turned ON (t0 = engage). Ramps from the fast start (~6ms / 170Hz)
    /// toward the slow tail (~25ms / 40Hz) over the ~500ms <see cref="EffectTuning.ShieldsSweepSec"/>
    /// window, then HOLDS the slowest buzz while the flag stays set. Returns the start
    /// period when not engaged (recipe default for the base spec).
    /// </summary>
    internal int ShieldsPeriodAt(double nowSec)
    {
        if (double.IsNaN(_shieldsEngagedAt)) return EffectTuning.ShieldsStartPeriodMs;
        double elapsed = Math.Max(0.0, nowSec - _shieldsEngagedAt);
        double t = Math.Clamp(elapsed / EffectTuning.ShieldsSweepSec, 0.0, 1.0);
        double period = EffectTuning.ShieldsStartPeriodMs
            + (EffectTuning.ShieldsSettlePeriodMs - EffectTuning.ShieldsStartPeriodMs) * t;
        return (int)Math.Round(period);
    }

    private Signal? EngageShields(string kind, string source, double observed)
    {
        lock (_shieldsLock)
        {
            _shieldsEngagedAt = observed;   // t0: deceleration anchored to the flag-ON edge
            StartShieldsSweepTimer();
        }
        return UpdateContinuous(ShieldsRecipe(), EffectTuning.ShieldsMagnitude, kind, source, observed);
    }

    private Signal? ReleaseShields(string kind, string source, double observed)
    {
        StopShieldsSweepTimer();
        _shieldsEngagedAt = double.NaN;
        if (_active.ContainsKey(ShieldsEffectName))
            return UpdateContinuous(ShieldsRecipe(), 0.0, kind, source, observed);
        // t_stuckforce: stale ledger — the base may still hold the last block.
        return EmitReleaseOnLastBlock(ShieldsEffectName, ShieldsRecipe().EffectType,
            NormalizeAxis(ShieldsRecipe().Axis), kind, source, observed);
    }

    /// <summary>Start the driver that periodically re-emits the Shields voice with a fresh
    /// decelerating period (no-op when the interval is zero — tests).</summary>
    private void StartShieldsSweepTimer()
    {
        if (_shieldsSweepInterval <= TimeSpan.Zero) return;
        lock (_shieldsLock)
        {
            _shieldsTimer ??= new System.Threading.Timer(
                _ => TickShieldsSweep(), null, _shieldsSweepInterval, _shieldsSweepInterval);
        }
    }

    private void StopShieldsSweepTimer()
    {
        lock (_shieldsLock)
        {
            _shieldsTimer?.Dispose();
            _shieldsTimer = null;
        }
    }

    /// <summary>
    /// One deceleration-sweep tick: while the Shields voice is still held, refresh it with
    /// the swept (widening) period — the send path re-emits on a period change, so the
    /// buzz decelerates live over ~500ms. Fault-isolated. Internal for deterministic manual-Tick tests.
    /// </summary>
    internal void TickShieldsSweep()
    {
        try
        {
            if (!_active.ContainsKey(ShieldsEffectName)) return;   // released
            if (double.IsNaN(_shieldsEngagedAt)) return;           // no real anchor
            var spec = ShieldsRecipe();
            UpdateContinuous(spec, Math.Abs(spec.Magnitude), "status", "Shields:ON", _clock(),
                countAsCause: false);   // sweep re-sends are NOT new causes
        }
        catch { /* a sweep tick must never crash the engine */ }
    }

    // ----------------------------------------------------- fuel-scoop hum (t_0e334aa7)

    /// <summary>
    /// The FUEL-SCOOP hum recipe — a HELD low sine (0.05 / 125ms ~8Hz / BOTH) resolved
    /// through <see cref="EffectTuning.FuelScoopSpec"/> so a recorded "FuelScoop" overlay
    /// (ffb-save) retunes it with no rebuild. The base NEVER loops an effect, so the
    /// engine re-sends the hold (UpdateContinuous 60000ms) on a keep-alive tick.
    /// </summary>
    private EffectSpec FuelScoopRecipe()
        => EffectTuning.FuelScoopSpec();

    private Signal? EngageFuelScoop(string kind, string source, double observed)
    {
        lock (_fuelScoopLock)
        {
            StartFuelScoopSweepTimer();
        }
        var spec = FuelScoopRecipe();
        return UpdateContinuous(spec, Math.Abs(spec.Magnitude), kind, source, observed);
    }

    private Signal? ReleaseFuelScoop(string kind, string source, double observed)
    {
        StopFuelScoopSweepTimer();
        if (_active.ContainsKey(FuelScoopName))
            return UpdateContinuous(FuelScoopRecipe(), 0.0, kind, source, observed);
        // t_stuckforce: stale ledger — the base may still hold the last block.
        var recipe = FuelScoopRecipe();
        return EmitReleaseOnLastBlock(FuelScoopName, recipe.EffectType,
            NormalizeAxis(recipe.Axis), kind, source, observed);
    }

    /// <summary>Start the driver that periodically refreshes the held hum on the base
    /// (no-op when the interval is zero — tests drive TickFuelScoopSweep manually).</summary>
    private void StartFuelScoopSweepTimer()
    {
        if (_fuelScoopSweepInterval <= TimeSpan.Zero) return;
        lock (_fuelScoopLock)
        {
            _fuelScoopTimer ??= new System.Threading.Timer(
                _ => TickFuelScoopSweep(), null, _fuelScoopSweepInterval, _fuelScoopSweepInterval);
        }
    }

    private void StopFuelScoopSweepTimer()
    {
        lock (_fuelScoopLock)
        {
            _fuelScoopTimer?.Dispose();
            _fuelScoopTimer = null;
        }
    }

    /// <summary>
    /// One keep-alive tick: while the hum is still held, refresh it so the base keeps
    /// playing (UpdateContinuous only re-sends on a real change / the keep-alive due
    /// window, so this is quiet while steady). Fault-isolated. Internal for
    /// deterministic manual-Tick tests.
    /// </summary>
    internal void TickFuelScoopSweep()
    {
        try
        {
            if (!_active.ContainsKey(FuelScoopName)) return;   // released
            var spec = FuelScoopRecipe();
            UpdateContinuous(spec, Math.Abs(spec.Magnitude), "status", "Scooping:ON", _clock(),
                countAsCause: false);   // keep-alive re-sends are NOT new causes
        }
        catch { /* a sweep tick must never crash the engine */ }
    }

    // ----------------------------------------------------- continuous effects

    /// <summary>
    /// One continuous conditioned force (already bounded 0..1, per the
    /// haptic-not-motion rule), keyed by its logical effect id. Engages
    /// (register+start) on the first nonzero magnitude, emits a parameter-update
    /// (send) when the magnitude moves meaningfully, and releases when it drops to
    /// silence. Magnitude changes below the 2% hysteresis band do not spam the FFB
    /// bus — a steady engagement stays quiet, so the stick does not jump around.
    /// Both the memory motion damper and the atmosphere spring run through this one
    /// manager, each on its own effect block.
    /// </summary>
    public Signal? HandleMotionForce(double magnitude, string axis, string channel, double observedAt)
    {
        var spec = new EffectSpec(MotionEffectName, MotionEffectType, 0.0, 0, axis, Continuous: true);
        return UpdateContinuous(spec, magnitude, "motion", $"mem:{channel}", observedAt);
    }

    /// <summary>
    /// t_37863d97: the atmosphere / glide air-resistance channel. <paramref name="magnitude"/>
    /// is the already-conditioned stick force in [0,1] (speed-driven air resistance on a
    /// planet, constant inertial-mass baseline in void space); <paramref name="state"/>
    /// only decorates the emitted source name so diagnostics read the regime.
    /// </summary>
    public Signal? HandleAtmosphereForce(double magnitude, string axis, AtmosphereState state, double observedAt)
    {
        var spec = new EffectSpec(AtmosphereEffectName, AtmosphereEffectType, 0.0, 0, axis, Continuous: true);
        string source = state == AtmosphereState.OnPlanet ? "atmo:on-planet" : "atmo:space";
        return UpdateContinuous(spec, magnitude, "atmo-drag", source, observedAt);
    }

    /// <summary>
    /// t_c58e1c60: the MOZA FFB translation layer. One bounded per-voice force (already
    /// conditioned and in [0,1]) emitted on its OWN effect block with its own SDK effect
    /// type, INDEPENDENT of the single-channel motion damper, bootstrap, and atmosphere
    /// spring so no recipe voice blocks another. Each voice has a distinct logical effect
    /// id (e.g. __mem_thrust) so engage/send/release lifecycle and the 2% hysteresis band
    /// are per-voice.
    /// t_360thrust: <paramref name="directionX"/>/<paramref name="directionY"/> carry the
    /// per-axis direction corners (X lateral 9000/27000, Y longitudinal 0/18000) for the
    /// constant wire payload — the two independent axis forces the base composites.
    /// used by the unified thrust voice. 0 = no directional corner (signal unchanged).
    /// </summary>
    public Signal? HandleTranslationForce(string effectName, string effectType,
        double magnitude, string axis, string channel, double observedAt,
        int directionX = 0, int directionY = 0)
    {
        var spec = new EffectSpec(effectName, effectType, 0.0, 0, axis, Continuous: true);
        return UpdateContinuous(spec, magnitude, "motion", $"transl:{channel}", observedAt,
            signedOutput: true, directionX: directionX, directionY: directionY);
    }

    /// <summary>Generic engage/send/release manager shared by the continuous effects.
    /// <paramref name="signedOutput"/> (t_1d7927b1): when true the input magnitude is
    /// treated as signed [−1,1] and its sign re-applied on emit (direction for
    /// vector-matched push); when false (motion damper, atmosphere) negatives stay
    /// silent and output magnitude is [0,1]).
    /// <paramref name="directionX"/>/<paramref name="directionY"/> (t_360thrust): the
    /// per-axis direction corners carried to the wire on the send signal. 0 default.</summary>
    public Signal? UpdateContinuous(EffectSpec spec, double magnitude, string kind, string sourceName, double observedAt, bool signedOutput = false, int directionX = 0, int directionY = 0, bool countAsCause = true)
    {
        lock (_lock)
        {
            if (countAsCause) TotalCauses++;
            double now = _clock();
            double latency = LatencyMs(kind, now, observedAt);
            // Level clamp is [0,1] (negatives stayed SILENT before this point for
            // motion/atmosphere — a negative conditioned magnitude means "no force").
            // When signedOutput (vector translation, t_1d7927b1) the SIGN instead
            // carries direction: forward+ / backward-, so magnitude is taken as |v|
            // and the direction sign is re-applied on emit for the wire payload.
            double magLevel = Math.Clamp(magnitude, 0.0, 1.0);
            double directionSign = 1.0;
            if (signedOutput)
            {
                double s = Math.Clamp(magnitude, -1.0, 1.0);
                magLevel = Math.Abs(s);
                directionSign = s < 0.0 ? -1.0 : 1.0;
            }
            double mag = magLevel;
            string axis = NormalizeAxis(spec.Axis);
            // Engage requires a real magnitude at/above the floor (t_startgate): a
            // sub-floor scrap ~0.00 must not spin a fresh block. Release is unchanged —
            // a genuine silent (below-floor) input releases a held effect once.
            bool active = mag >= EngageFloor;
            bool held = _active.TryGetValue(spec.Name, out int block);

            if (!active)
            {
                // Below-threshold / silent: release the held effect once.
                if (!held) { DroppedNoEffect++; return null; }
                _active.Remove(spec.Name);
                _lastBlockByEffect.Remove(spec.Name);
                _continuousMag.Remove(spec.Name);
                _continuousPeriodMs.Remove(spec.Name);
                var release = new Signal(now, "release", spec.Name, spec.EffectType, 0.0, 0, axis,
                    block, OpEffectOperation, kind, sourceName, latency);
                Emit(release);
                Latency.Push(latency);
                return release;
            }

            // Signed emit magnitude: level = Scaled(|mag|), direction = directionSign.
            // Storing the signed value lets the wire payload (SignalToCommand) carry
            // +forward / -backward by sign; downstream hysteresis compares absolute.
            double emitMag = Scaled(mag) * directionSign;
            if (!held)
            {
                // Engage: allocate the block, register the effect, send its
                // parameters, then start it. Sending the parameters on engage is
                // REQUIRED — a continuous effect (ramp/periodic) that is started
                // without a parameter send carries zero force. The 'send' branch
                // below only fires on a later magnitude change, so a steady
                // continuous force (FSD charge ramp at fixed magnitude) would
                // otherwise never get its force parameters.
                int nb = Allocate(spec.Name);
                _active[spec.Name] = nb;
                _lastBlockByEffect[spec.Name] = nb;   // t_stuckforce: remember the physical block
                _continuousMag[spec.Name] = emitMag;
                _continuousLastSendSec[spec.Name] = now;
                int engagePeriod = EffectivePeriod(spec, now);         // t_fsdcooldown sweep
                _continuousPeriodMs[spec.Name] = engagePeriod;
                Emit(new Signal(now, "register", spec.Name, spec.EffectType, emitMag, 0, axis,
                    nb, OpNewEffect, kind, sourceName, latency));
                Emit(new Signal(now, "send", spec.Name, spec.EffectType, emitMag, ContinuousDurationMs, axis,
                    nb, spec.SendCommandId, kind, sourceName, latency,
                    EffectiveXDirection(axis, directionX), directionY, engagePeriod, spec.Phase));
                var start = new Signal(now, "start", spec.Name, spec.EffectType, emitMag, 0, axis,
                    nb, OpEffectOperation, kind, sourceName, latency);
                Emit(start);
                Latency.Push(latency);
                return start;
            }

            // Already held: push a parameter update when magnitude moved (2% band)
            // OR the keep-alive clock says we're within ContinuousKeepAliveMs of the
            // effect expiring. The magnitude gate alone is NOT enough: a perfectly
            // steady continuous force (e.g. constant G held flat) never changes, so
            // it would expire after ContinuousDurationMs and drop mid-input. A fixed
            // keep-alive re-send keeps the base refreshed well before expiry — smooth
            // hold, no pulse (t_8cc9b93a / t_1d7927b1).
            double prev = _continuousMag.TryGetValue(spec.Name, out double p) ? p : emitMag;
            double lastSend = _continuousLastSendSec.TryGetValue(spec.Name, out double ls) ? ls : double.NegativeInfinity;
            bool magnitudeMoved = Math.Abs(emitMag - prev) >= 0.02;
            bool keepAliveDue = (now - lastSend) >= (ContinuousKeepAliveMs / 1000.0);
            // t_fsdcooldown: a changed WAVEFORM PERIOD also forces a re-send (the cooldown
            // deceleration sweep updates frequency live without moving the magnitude).
            int effPeriod = EffectivePeriod(spec, now);
            int lastPeriod = _continuousPeriodMs.TryGetValue(spec.Name, out int lp) ? lp : effPeriod;
            bool periodChanged = effPeriod != lastPeriod;
            if (magnitudeMoved || keepAliveDue || periodChanged)
            {
                _continuousMag[spec.Name] = emitMag;
                _continuousLastSendSec[spec.Name] = now;
                _continuousPeriodMs[spec.Name] = effPeriod;
                var send = new Signal(now, "send", spec.Name, spec.EffectType, emitMag, ContinuousDurationMs, axis,
                    block, spec.SendCommandId, kind, sourceName, latency,
                    EffectiveXDirection(axis, directionX), directionY, effPeriod, spec.Phase);
                Emit(send);
                Latency.Push(latency);
                return send;
            }
            return null;
        }
    }

    private static string NormalizeAxis(string axis)
        => (axis ?? "").Trim().ToLowerInvariant() switch
        {
            "" => "both",
            "x" => "x",
            "y" => "y",
            _ => "both",
        };

    // t_clockcomp: latency/freshness comparison between a cause timestamp and "now".
    // A JOURNAL cause carries Frontier Zulu (which the drifted Windows clock makes
    // look "already dead" by the offset), so when the compensator is active the
    // latency reference clock is shifted by the estimated offset (compensatedNow =
    // _clock() + offsetEstimate). Status/motion causes are already local-clock-based
    // (file mtime / mem sample time), so they are NEVER shifted — the latency signal
    // records the true elapsed time in the engine's own clock base. Physical effect
    // scheduling (StartDelayMs, durations) is untouched: it uses the raw _clock().
    private double LatencyMs(string kind, double now, double observed)
    {
        bool journal = string.Equals(kind, "journal", StringComparison.OrdinalIgnoreCase);
        double refNow = (journal && _clockComp is { Enabled: true })
            ? _clockComp.CompensatedNow(now)
            : now;
        return (refNow - observed) * 1000.0;
    }

    // t_xdirdefault (2026-10-16, operator Hardpoints-no-feel): the AB6 only engages the
    // X motor when a VALID lateral angle (directionX 9000=left / 27000=right) rides the
    // wire with an X force; a directionX of 0 renders NOTHING on X — including the X
    // component of a 'both'-axis periodic (e.g. the space-turbulence sway rendered only
    // on Y until the direction was supplied). The thrust voice already passes a real
    // corner (ThrustVector), so ONLY effects emitting an X force WITHOUT an explicit
    // direction (recipe one-shots / continuous voices on 'x' or 'both', e.g. Hardpoints
    // deploy/retract, space turbulence, the FSD-charge buzz) are defaulted here:
    // axis 'x' OR 'both' + directionX==0 → 9000 (a valid lateral angle). Pure-Y effects
    // and effects that supply their own direction are left untouched.
    private static int EffectiveXDirection(string axis, int directionX)
        => ((axis == "x" || axis == "both") && directionX == 0) ? ThrustVector.DirX_Left : directionX;

    // --------------------------------------------------------------- generators

    private double Scaled(double mag)
    {
        double v = mag * MasterGain;
        if (v < 0) v = 0;
        return v > 1.0 ? 1.0 : v;
    }

    private Signal? FireOneShot(EffectSpec spec, string kind, string sourceName,
        double observed, IReadOnlyDictionary<string, object>? extra)
    {
        // t_scoopseq: a spec carrying a multi-phase timeline is NOT a single one-shot —
        // the engine plays its phases back-to-back on one block as one continuous
        // gesture (each phase supersedes the previous after its duration, no per-phase
        // reopen, gated against rapid toggle stacking). Only the cargo-scoop deploy/
        // retract voices carry Phases; every other one-shot falls through unchanged.
        if (spec.Phases is { Count: > 0 })
            return FireScoopSequence(spec, spec.Phases, kind, sourceName, observed);

        // t_fsdkickdelay (v3.6, operator): a spec with a start delay does NOT emit now.
        // Schedule the FULL register/send/start to land StartDelayMs after "observed"
        // (anchored to the engine clock) via the cadence timer. Block allocation happens
        // at LANDFALL (TickDelayedOneShots), not at schedule time. Only the hyperspace-
        // entry jolt and the FSDJump end-kick carry StartDelayMs — every other one-shot
        // still emits synchronously below.
        if (spec.StartDelayMs > 0)
            return ScheduleDelayedOneShot(spec, kind, sourceName, observed);

        return EmitOneShotBlock(spec, kind, sourceName, observed);
    }

    /// <summary>Emit one one-shot's register+send+start on a freshly allocated block.</summary>
    private Signal EmitOneShotBlock(EffectSpec spec, string kind, string sourceName, double observed)
    {
        int block = Allocate(spec.Name);
        double now = _clock();
        double latency = LatencyMs(kind, now, observed);
        double mag = Scaled(spec.Magnitude);
        // Prerequisite register + send commands are also signals.
        Emit(new Signal(now, "register", spec.Name, spec.EffectType, mag,
            spec.DurationMs, spec.Axis, block, OpNewEffect, kind, sourceName, latency));
        Emit(new Signal(now, "send", spec.Name, spec.EffectType, mag,
            spec.DurationMs, spec.Axis, block, spec.SendCommandId, kind, sourceName, latency,
            // t_360dir: an EffectSpec may carry its own direction corners (e.g. the
            // claw deploy FORWARD dirY 0 / retract BACKWARD dirY 18000). Thread them
            // onto the wire so push direction survives in-game. X still falls back to
            // a valid lateral angle for pure-X/'both' effects without an explicit one.
            EffectiveXDirection(NormalizeAxis(spec.Axis), spec.DirectionX), spec.DirectionY, spec.PeriodMs, spec.Phase));
        var start = new Signal(now, "start", spec.Name, spec.EffectType, mag,
            spec.DurationMs, spec.Axis, block, OpEffectOperation, kind, sourceName, latency);
        Emit(start);
        Latency.Push(latency);
        return start;
    }

    /// <summary>
    /// t_fsdkickdelay (v3.6): schedule the full one-shot emit (register+send+start) to land
    /// <c>StartDelayMs</c> after this call ticks (anchored to the engine wall clock). Any
    /// prior pending delayed fire is CANCELED first (a re-fired kick before the delay
    /// elapses must NOT double-fire). Block allocation is deferred to LANDFALL
    /// (<see cref="TickDelayedOneShots"/>), not reserved here. No signal is emitted now;
    /// returns null (the caller observes the cause, the force lands later).
    /// </summary>
    private Signal? ScheduleDelayedOneShot(EffectSpec spec, string kind, string sourceName, double observed)
    {
        lock (_delayLock)
        {
            _delayTimer?.Dispose();
            _delayTimer = null;
            _delayedSpec = spec;
            _delayedKind = kind ?? "";
            _delayedSource = sourceName ?? "";
            _delayedObserved = observed;
            _delayedDueSec = _clock() + Math.Max(0, spec.StartDelayMs) / 1000.0;
            _delayPending = true;
        }
        ArmDelayTimer();
        return null;
    }

    /// <summary>
    /// t_fsdkickdelay: schedule a one-shot deferred-fire check. One-shot (due-only, NOT
    /// repeating); after a completed landfall it leaves no callback, so the deployed app
    /// only ever holds one pending delayed kick and it cannot be lost to a dropped
    /// repeating tick. No-op when the cadence is zero/null (tests drive the seam).
    /// </summary>
    private void ArmDelayTimer()
    {
        if (_delayCadence <= TimeSpan.Zero) return;
        lock (_delayLock)
        {
            if (!_delayPending && !_swayPending) return;
            _delayTimer?.Dispose();
            _delayTimer = new System.Threading.Timer(
                _ => { try { TickDelayedOneShots(); } catch (Exception ex) { ReportDelayTickError(ex); } },
                null, _delayCadence, System.Threading.Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Land any deferred one-shot whose start delay has elapsed (t_fsdkickdelay). The base
    /// block is allocated HERE at landfall, then register+send+start fire exactly as they
    /// would have synchronously — the SAME single-block emit, just StartDelayMs later.
    /// Internal (like <see cref="TickScoopTimeline"/>) so tests drive the landfall
    /// deterministically with a fake clock and no background timer; a not-yet-due pending
    /// fire re-arms so the next tick checks it, a completed fire leaves nothing pending.
    /// </summary>
    internal void TickDelayedOneShots()
    {
        EffectSpec? spec = null;
        string osKind = "", osSource = "";
        double osObserved = 0;
        bool landOneShot = false;
        string swKind = "", swSource = "";
        double swObserved = 0;
        bool landSway = false;
        double now = _clock();
        lock (_delayLock)
        {
            if (_delayPending && _delayedSpec is not null && now >= _delayedDueSec)
            {
                spec = _delayedSpec;
                osKind = _delayedKind;
                osSource = _delayedSource;
                osObserved = _delayedObserved;
                _delayPending = false;
                _delayedSpec = null;
                landOneShot = true;
            }
            // t_hyperspace_sway_defer: land a due tunnel-sway engage on the same raw-clock
            // seam as the delayed one-shot, so the sway and the entry kick land together.
            if (_swayPending && now >= _swayDueSec)
            {
                swKind = _swayKind;
                swSource = _swaySource;
                swObserved = _swayObserved;
                _swayPending = false;
                landSway = true;
            }
            if ((_delayPending && _delayedSpec is not null) || _swayPending)
                ArmDelayTimer();   // something still waiting — keep the poll alive
        }
        if (landOneShot) EmitOneShotBlock(spec!, osKind, osSource, osObserved);
        // t_hyperspace_sway_defer: engage the whole X+Y figure at landfall so neither
        // channel alone is the force; blocks are allocated here, at the time the force
        // actually hits the stick.
        if (landSway) EngageSpaceTurbulence(swKind, swSource, swObserved);
    }

    /// <summary>
    /// t_hyperspace_sway_defer (2026-10-27, operator): defer the tunnel-sway engage to
    /// witchspace entry — <see cref="EffectTuning.FsdEntryKickDelayMs"/> after a
    /// StartJump·Hyperspace, in line with the deferred entry kick — instead of engaging
    /// the sway the moment the charge begins. The sway and the entry jolt share the one
    /// deferred-fire clock, so both land together at the ~5s mark. The charge buzz and
    /// every other voice stay immediate (the charge IS the spool feel). No signals emit
    /// now; the caller observes the cause and the sway lands later (blocks allocated at
    /// landfall, not here).
    /// </summary>
    private void ScheduleSpaceTurbulenceEngage(string kind, string source, double observed)
    {
        lock (_delayLock)
        {
            _swayKind = kind ?? "";
            _swaySource = source ?? "";
            _swayObserved = observed;
            _swayDueSec = _clock() + Math.Max(0, EffectTuning.FsdEntryKickDelayMs) / 1000.0;
            _swayPending = true;
        }
        ArmDelayTimer();
    }

    /// <summary>t_hyperspace_sway_defer: drop a still-pending tunnel-sway engage. Called
    /// on release (FSDJump arrival / stuck-force reset) so the sway can never start after
    /// the jump has already ended. No-op when nothing is pending.</summary>
    private void CancelSwayDelayedEngage()
    {
        lock (_delayLock)
        {
            _swayPending = false;
        }
    }

    /// <summary>
    /// Surface a deferred-one-shot landfall failure instead of swallowing it (mirrors
    /// <see cref="ReportScoopTickError"/>): a failing emit is routed to stderr + the error
    /// sink so a real cadence failure is visible in bridge.log instead of hiding.
    /// </summary>
    private void ReportDelayTickError(Exception ex)
    {
        string msg = $"[FFB:delay] one-shot landfall tick failed: {ex}";
        try { Console.Error.WriteLine(msg); }
        catch { /* stderr unavailable must not mask the original failure */ }
        try
        {
            ErrorHandler?.Invoke(ex, new Signal(_clock(), "start", _delayedSource, "", 0, 0, "y",
                0, OpEffectOperation, _delayedKind, _delayedSource, 0));
        }
        catch { /* a failing error sink must not crash the tail either */ }
    }

    /// <summary>
    /// t_scoopseq: play a multi-phase timeline back-to-back on ONE block as one
    /// continuous gesture. Phase 0 fires immediately (register+send+start on the
    /// allocated block); the background cadence timer steps each subsequent phase's
    /// register+send+start on the SAME block after the previous phase's duration — no
    /// per-phase reopen, phases contiguous. A new timeline (rapid deploy↔retract
    /// toggle) cancels the in-flight one (gate) so gestures never stack/overlap.
    /// </summary>
    private Signal FireScoopSequence(EffectSpec spec, IReadOnlyList<ScoopPhase> phases,
        string kind, string sourceName, double observed)
    {
        // Gate: a prior/superseding scoop timeline is cancelled so rapid toggles
        // don't stack. Dispose the cadence timer and reset state; the new timeline
        // owns the block from here.
        //
        // The cancel MUST release the abandoned block. A rapid-fire voice (the SRV/fighter
        // plasma repeater, ~110 ms cadence) re-fires this path every round, and the gate used
        // to only dispose the timer: every round before the last one left its block holding a
        // constant force, and the engine-trace showed exactly that (blocks 12/13 started, only
        // 14 released). The base keeps a block forcing until it gets the stop op, so the stick
        // drifted on its own. Operator: "the stick is moving without me firing".
        int staleBlock = 0;
        lock (_scoopLock)
        {
            if (_scoopPhases is not null && _scoopBlock > 0 &&
                string.Equals(_scoopName, spec.Name, StringComparison.OrdinalIgnoreCase))
                staleBlock = _scoopBlock;
            _scoopTimer?.Dispose();
            _scoopTimer = null;
        }
        if (staleBlock > 0) EmitReleasesOnReset(spec.Name, staleBlock);

        int block = Allocate(spec.Name);
        lock (_scoopLock)
        {
            _scoopPhases = phases;
            _scoopBlock = block;
            _scoopIndex = 1;          // phase 0 fires immediately below
            _scoopStartSec = _clock();
            _scoopKind = kind;
            _scoopSource = sourceName;
            _scoopName = spec.Name;   // t_genscoop: general timeline emits under ITS OWN id
            _scoopObserved = observed;
        }
        var first = FireScoopPhase(0, block, kind, sourceName, observed);
        lock (_scoopLock) _phaseEmittedUpTo = 1;   // phase 0 fired synchronously here
        ArmScoopTimer();
        return first;
    }

    /// <summary>Emit one phase's register+send+start on the given block (its own
    /// direction corners + period ride the wire like any one-shot). Shared by the
    /// single-track <see cref="FireScoopPhase"/> wrapper and the V2 parallel player,
    /// so EVERY path honours MasterGain (<see cref="Scaled"/>) + the per-axis
    /// <see cref="EffectiveXDirection"/> fallback identically.</summary>
    private Signal EmitScoopPhase(IReadOnlyList<ScoopPhase> phases, string effectName,
        int index, int block, string kind, string sourceName, double observed)
    {
        var phase = phases[index];
        double now = _clock();
        double latency = LatencyMs(kind, now, observed);
        double mag = Scaled(phase.Magnitude);
        Emit(new Signal(now, "register", effectName, phase.EffectType, mag,
            phase.DurationMs, phase.Axis, block, OpNewEffect, kind, sourceName, latency));
        Emit(new Signal(now, "send", effectName, phase.EffectType, mag,
            phase.DurationMs, phase.Axis, block,
            new EffectSpec(effectName, phase.EffectType, phase.Magnitude, phase.DurationMs,
                phase.Axis, PeriodMs: phase.PeriodMs).SendCommandId,
            kind, sourceName, latency,
            EffectiveXDirection(NormalizeAxis(phase.Axis), phase.DirectionX), phase.DirectionY,
            phase.PeriodMs, phase.Phase));
        var start = new Signal(now, "start", effectName, phase.EffectType, mag,
            phase.DurationMs, phase.Axis, block, OpEffectOperation, kind, sourceName, latency);
        Emit(start);
        Latency.Push(latency);
        return start;
    }

    /// <summary>Emit one phase of the (single-block) scoop timeline on its block.</summary>
    private Signal FireScoopPhase(int index, int block, string kind, string sourceName,
        double observed)
        => EmitScoopPhase(_scoopPhases!, _scoopName, index, block, kind, sourceName, observed);

    /// <summary>Emit a timeline's terminal RELEASE on its block (t_scoopseq hold): after
    /// the last phase supersedes the previous and runs its full duration, the block is
    /// freed to silence so a multi-phase gesture never leaves a stale force held. The V2
    /// parallel player uses this same helper to release each of its tracks' blocks.</summary>
    private Signal EmitScoopRelease(string effectName, int block, string kind,
        string sourceName, double observed)
    {
        double now = _clock();
        double latency = LatencyMs(kind, now, observed);
        // t_genscoop: release under THIS timeline's id, not a hardcoded CargoScoop.
        var release = new Signal(now, "release", effectName, "constant", 0.0, 0, "y",
            block, OpEffectOperation, kind, sourceName, latency);
        Emit(release);
        Latency.Push(latency);
        return release;
    }

    /// <summary>Release the (single-block) scoop timeline.</summary>
    private Signal ReleaseScoop(int block, string kind, string sourceName, double observed)
        => EmitScoopRelease(_scoopName, block, kind, sourceName, observed);

    /// <summary>
    /// Schedule the timeline's next transition at <paramref name="dueIn"/> from now.
    /// One-shot (due-only, NOT a repeating period): after it fires it disposes itself, so
    /// a completed timeline leaves zero persistent callbacks. This is the runtime driver
    /// that ADVANCES the scoop sequence — a self-rescheduling one-shot per phase, so the
    /// deployed app only ever has exactly one pending callback and it cannot be lost to a
    /// dropped repeating tick. No-op when the cadence is zero/null (tests drive the seam).
    /// </summary>
    private void ArmScoopTimer()
    {
        if (_scoopCadence <= TimeSpan.Zero) return;
        lock (_scoopLock)
        {
            _scoopTimer?.Dispose();
            // One-shot due-time timer. Using the cadence as the minimum granularity so a
            // (0, cadence] wait still fires promptly; the tick derives the true wall-clock
            // due time, so coarse cadence cannot drift a multi-phase timeline.
            _scoopTimer = new System.Threading.Timer(
                _ => { try { TickScoopTimeline(); } catch (Exception ex) { ReportScoopTickError(ex); } },
                null, _scoopCadence, System.Threading.Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Surface a scoop-timeline tick failure instead of swallowing it (t_configoverride /
    /// t_scoopseq runtime guard): a failing phase advance was previously POISONED by a bare
    /// <c>catch {}</c>, so the deployed build silently stalled at phase 0 with no trace. Any
    /// tick exception now goes to stderr + the ErrorHandler sink, exactly like a subscriber
    /// write failure, so a real cadence failure is visible in bridge.log instead of hiding.
    /// </summary>
    private void ReportScoopTickError(Exception ex)
    {
        string msg = $"[FFB:scoop] timeline tick failed: {ex}";
        try { Console.Error.WriteLine(msg); }
        catch { /* stderr unavailable must not mask the original failure */ }
        try { ErrorHandler?.Invoke(ex, new Signal(_clock(), "start", _scoopName, "", 0, 0, "y",
                _scoopBlock, OpEffectOperation, _scoopKind, _scoopSource, 0)); }
        catch { /* a failing error sink must not crash the tail either */ }
    }

    /// <summary>
    /// Advance the scoop timeline: emit any phase whose start time has arrived (each
    /// phase runs its full DurationMs then the next supersedes it on the same block).
    /// Time-anchored to the wall clock so in-game playback paces with real durations.
    /// After the LAST phase's duration, emits the terminal release and clears state.
    /// Internal (like TickFsdCooldownSweep) so tests drive stepping deterministically.
    /// </summary>
    internal void TickScoopTimeline()
    {
        // Phase i starts at startSec + sum(durations[0..i-1]). Fire every due phase in
        // one pass so a coarse cadence still lands the whole timeline correctly.
        bool completed = false;
        int block;
        string kind, source;
        double observed;
        lock (_scoopLock)
        {
            if (_scoopPhases is null) return;
            double now = _clock();
            while (_scoopIndex < _scoopPhases.Count
                && now >= _scoopStartSec + ElapsedUpTo(_scoopIndex))
            {
                _scoopIndex++;
            }
            // _scoopIndex now = number of phases fired so far (0..count).
            // Completed once the FINAL phase's own duration has also elapsed (the last
            // superseding gesture runs its full feel before the terminal release frees it).
            completed = now >= _scoopStartSec + ElapsedUpTo(_scoopIndex);
            block = _scoopBlock;
            kind = _scoopKind;
            source = _scoopSource;
            observed = _scoopObserved;
        }

        // Emit (outside the lock) the due phases in index order.
        int fired = _scoopIndex;
        for (int i = _phaseEmittedUpTo; i < fired; i++)
            FireScoopPhase(i, block, kind, source, observed);
        _phaseEmittedUpTo = fired;

        if (completed)
        {
            ReleaseScoop(block, kind, source, observed);
            lock (_scoopLock)
            {
                _scoopTimer?.Dispose();
                _scoopTimer = null;
                _scoopPhases = null;
                _phaseEmittedUpTo = 0;
            }
            return;
        }
        // Not complete yet: re-arm a one-shot so the next tick lands BOTH the remaining
        // phases AND the terminal-release wait. Always re-arm here (not just when phase
        // 1..N remains) so the completion test at the last phase's end is actually polled.
        ArmScoopTimer();
    }

    private static double ElapsedUpTo(IReadOnlyList<ScoopPhase> phases, int index)
    {
        double sec = 0;
        for (int i = 0; i < index; i++) sec += phases[i].DurationMs / 1000.0;
        return sec;
    }

    private double ElapsedUpTo(int index) => ElapsedUpTo(_scoopPhases!, index);

    // ---------------------------------------------- V2 N-TRACK PARALLEL-LAYER PLAYER
    // t_20e2567c V2: plays 2..N parallel tracks, each on its OWN auto-allocated block,
    // coordinated by ONE cadence timer + ONE gate. A re-fire cancels every track of the
    // previous voice (releases its blocks, no stacking). Parallel tracks ARE the "on top
    // of each other" layered case and generalize the existing 2-voice Lissajous.

    /// <summary>Per-track runtime state for the parallel voice player: its own phase
    /// timeline, its own block, and its own timeline cursor/time anchor.</summary>
    private sealed class VoiceTrackRuntime
    {
        public readonly IReadOnlyList<ScoopPhase> Phases;
        public readonly int Block;
        public readonly string Name;
        public readonly string Kind;
        public readonly string Source;
        public readonly double Observed;
        /// <summary>True when the track's LAST step is a duration-0 (continuous/loop)
        /// primitive: the track fires once and HOLDS on its block until the whole voice
        /// is cancelled (re-fire) — the Lissajous continuous case the gate exists for.
        /// A finite track (all steps &gt; 0) instead terminates with a release on its own.</summary>
        public bool ContinuousHold;
        public double StartSec;
        public int Index = 1;          // phases SCHEDULED so far (phase 0 fires at start)
        public int EmittedUpTo = 1;    // phases already EMITTED (guards the emit loop)

        public VoiceTrackRuntime(IReadOnlyList<ScoopPhase> phases, int block, string name,
            string kind, string source, double observed, bool continuousHold)
        {
            Phases = phases;
            Block = block;
            Name = name;
            Kind = kind;
            Source = source;
            Observed = observed;
            ContinuousHold = continuousHold;
        }
    }

    /// <summary>
    /// Fire a multi-track voice: allocate a distinct auto block per track, start every
    /// track's timeline together (one cadence timer coordinating all of them), and gate
    /// out any previously-playing voice's tracks first so they never stack on top.
    /// Returns the first track's phase-0 start signal, the primary of the gesture.
    /// </summary>
    private Signal? FireVoiceTracks(string voiceId, Voice voice, string kind,
        string sourceName, double observed)
    {
        // THE GATE: cancelling every track of any previously-playing voice (releases its
        // blocks to silence) so a re-fire never stacks the new voice on the old one's tail.
        CancelVoiceTracks();

        var tracks = new List<VoiceTrackRuntime>();
        for (int i = 0; i < voice.Tracks.Count; i++)
        {
            var phases = voice.ToScoopPhases(i);
            if (phases is null || phases.Count == 0) continue;   // empty track -> no block, no force
            // A track whose final step is duration-0 is a continuous/loop force that holds
            // on its block until the voice is cancelled (the Lissajous continuous case).
            bool hold = phases[phases.Count - 1].DurationMs == 0;
            tracks.Add(new VoiceTrackRuntime(phases, Allocate(voiceId),
                $"{voiceId}#{i}", kind, sourceName, observed, hold));
        }
        if (tracks.Count == 0) { DroppedNoEffect++; return null; }

        double startSec;
        lock (_voiceLock)
        {
            startSec = _clock();
            _voiceTracks = tracks;
            foreach (var t in tracks) t.StartSec = startSec;
        }

        // Phase 0 of every track fires immediately on its own block.
        Signal? first = null;
        foreach (var t in tracks)
        {
            var s = EmitScoopPhase(t.Phases, t.Name, 0, t.Block, t.Kind, t.Source, t.Observed);
            if (first is null) first = s;
        }
        ArmVoiceTimer();
        return first;
    }

    /// <summary>
    /// The gate side of the parallel player: cancel every still-live track of the current
    /// voice — dispose its timer and release each live block to silence so the previous
    /// voice's force stops (no stacking) and its blocks are freed. No-op when nothing plays.
    /// </summary>
    private void CancelVoiceTracks()
    {
        List<VoiceTrackRuntime> prior;
        lock (_voiceLock)
        {
            _voiceTimer?.Dispose();
            _voiceTimer = null;
            prior = _voiceTracks;
            _voiceTracks = new List<VoiceTrackRuntime>();
        }
        foreach (var t in prior)
            if (t.EmittedUpTo > 0)
                EmitScoopRelease(t.Name, t.Block, t.Kind, t.Source, t.Observed);
    }

    /// <summary>Schedule the parallel voice player's next tick (one-shot, self-arming),
    /// using the SAME cadence as the single-track timeline. No-op when cadence is zero
    /// (tests drive the seam via <see cref="TickVoiceTimeline"/>).</summary>
    private void ArmVoiceTimer()
    {
        if (_scoopCadence <= TimeSpan.Zero) return;
        lock (_voiceLock)
        {
            _voiceTimer?.Dispose();
            _voiceTimer = new System.Threading.Timer(
                _ => { try { TickVoiceTimeline(); } catch (Exception ex) { ReportVoiceTickError(ex); } },
                null, _scoopCadence, System.Threading.Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Advance EVERY live track of the parallel voice (time-anchored to <c>_clock()</c>):
    /// emit each track's due phases on its own block; a finite track terminates with a
    /// release on its block when its whole seq has elapsed, whereas a continuous-held
    /// track stays live until the voice is cancelled. Once no track has any future work
    /// (all finite completed, or all held at their terminal step), the timer stops so a
    /// held voice does not busy-tick. Internal (like TickScoopTimeline) so tests drive
    /// the parallel seam deterministically.
    /// </summary>
    internal void TickVoiceTimeline()
    {
        // Capture per-track work under the lock, then emit OUTSIDE it (a subscriber must
        // never run callbacks while holding the timeline lock — same discipline as the
        // single-track TickScoopTimeline).
        var work = new List<(VoiceTrackRuntime track, int fired, bool done)>();
        lock (_voiceLock)
        {
            if (_voiceTracks.Count == 0) return;
            double now = _clock();
            foreach (var t in _voiceTracks)
            {
                while (t.Index < t.Phases.Count
                    && now >= t.StartSec + ElapsedUpTo(t.Phases, t.Index))
                {
                    t.Index++;
                }
                bool done = !t.ContinuousHold
                    && now >= t.StartSec + ElapsedUpTo(t.Phases, t.Index);
                work.Add((t, t.Index, done));
            }
        }

        // Emit due phases (outside the lock).
        foreach (var (t, fired, done) in work)
        {
            for (int i = t.EmittedUpTo; i < fired; i++)
                EmitScoopPhase(t.Phases, t.Name, i, t.Block, t.Kind, t.Source, t.Observed);
            t.EmittedUpTo = fired;
        }

        // Terminal-release + deactivate the completed FINITE tracks (outside the lock).
        foreach (var (t, fired, done) in work)
        {
            if (done)
            {
                EmitScoopRelease(t.Name, t.Block, t.Kind, t.Source, t.Observed);
                lock (_voiceLock) _voiceTracks.Remove(t);
            }
        }

        // Stop the timer once no track has future work; otherwise stay armed for the next
        // phase transition / completion.
        bool needReArm = false;
        lock (_voiceLock)
        {
            if (_voiceTracks.Count == 0)
            {
                _voiceTimer?.Dispose();
                _voiceTimer = null;
                return;
            }
            double now = _clock();
            foreach (var t in _voiceTracks)
            {
                double elapsedEnd = t.StartSec + ElapsedUpTo(t.Phases, t.Phases.Count);
                if (t.Index < t.Phases.Count || (!t.ContinuousHold && now < elapsedEnd))
                {
                    needReArm = true;
                    break;
                }
            }
            if (!needReArm)
            {
                _voiceTimer?.Dispose();
                _voiceTimer = null;
            }
        }
        if (needReArm) ArmVoiceTimer();
    }

    /// <summary>Surface a parallel-voice tick failure instead of swallowing it (same
    /// discipline as <see cref="ReportScoopTickError"/> — a failing track advance must be
    /// visible in bridge.log, never a silent stall).</summary>
    private void ReportVoiceTickError(Exception ex)
    {
        string name = "voice";
        int block = 0;
        string kind = "";
        string source = "";
        lock (_voiceLock)
        {
            if (_voiceTracks.Count > 0)
            {
                var t = _voiceTracks[0];
                name = t.Name;
                block = t.Block;
                kind = t.Kind;
                source = t.Source;
            }
        }
        string msg = $"[FFB:voice] parallel voice timeline tick failed: {ex}";
        try { Console.Error.WriteLine(msg); }
        catch { /* stderr unavailable must not mask the original failure */ }
        try { ErrorHandler?.Invoke(ex, new Signal(_clock(), "start", name, "", 0, 0, "y",
                block, OpEffectOperation, kind, source, 0)); }
        catch { /* a failing error sink must not crash the tail either */ }
    }

    private Signal StartContinuous(EffectSpec spec, string flag, double observed)
    {
        // t_dupengage (2026-10-26, log 23:53:01.029/.080): a duplicate ON edge
        // (status re-poll / journal+status double route) previously allocated a NEW
        // block and overwrote _active[flag] every call, stranding the FIRST block on
        // the base — the 609 stop op is per-block and only the newest registration
        // was ever released, so the orphaned block kept forcing until engine reset.
        // A repeated ON while the flag already holds a block is idempotent: re-apply
        // the payload to the SAME block so no physical block is ever orphaned.
        if (_active.TryGetValue(flag, out int held))
        {
            double now = _clock();
            double latency = LatencyMs("status", now, observed);
            double mag = Scaled(spec.Magnitude);
            Emit(new Signal(now, "register", spec.Name, spec.EffectType, mag,
                spec.DurationMs, spec.Axis, held, OpNewEffect, "status", $"{flag}:ON", latency));
            Emit(new Signal(now, "send", spec.Name, spec.EffectType, mag,
                spec.DurationMs, spec.Axis, held, spec.SendCommandId, "status", $"{flag}:ON", latency,
                EffectiveXDirection(NormalizeAxis(spec.Axis), spec.DirectionX), spec.DirectionY, spec.PeriodMs, spec.Phase));
            var start = new Signal(now, "start", spec.Name, spec.EffectType, mag,
                spec.DurationMs, spec.Axis, held, OpEffectOperation, "status", $"{flag}:ON", latency);
            Emit(start);
            Latency.Push(latency);
            return start;
        }
        int block = Allocate(spec.Name);
        _active[flag] = block;
        _lastBlockByEffect[flag] = block;   // t_stuckforce: remember the physical block
        double now2 = _clock();
        double latency2 = LatencyMs("status", now2, observed);
        double mag2 = Scaled(spec.Magnitude);
        Emit(new Signal(now2, "register", spec.Name, spec.EffectType, mag2,
            spec.DurationMs, spec.Axis, block, OpNewEffect, "status", $"{flag}:ON", latency2));
        Emit(new Signal(now2, "send", spec.Name, spec.EffectType, mag2,
            spec.DurationMs, spec.Axis, block, spec.SendCommandId, "status", $"{flag}:ON", latency2,
            EffectiveXDirection(NormalizeAxis(spec.Axis), spec.DirectionX), spec.DirectionY, spec.PeriodMs, spec.Phase));
        var start2 = new Signal(now2, "start", spec.Name, spec.EffectType, mag2,
            spec.DurationMs, spec.Axis, block, OpEffectOperation, "status", $"{flag}:ON", latency2);
        Emit(start2);
        Latency.Push(latency2);
        return start2;
    }

    private Signal ReleaseIfHeldSafe(string flag, int block, double observed)
    {
        double now = _clock();
        double latency = LatencyMs("status", now, observed);
        var release = new Signal(now, "release", flag, "continuous", 0.0, 0, "both",
            block, OpEffectOperation, "status", $"{flag}:OFF", latency);
        Emit(release);
        Latency.Push(latency);
        return release;
    }

    private Signal? ReleaseIfHeld(string flag, double observed)
    {
        if (_active.Remove(flag, out int block))
        {
            _lastBlockByEffect.Remove(flag);
            return ReleaseIfHeldSafe(flag, block, observed);
        }
        // t_stuckforce: stale ledger — the base may still hold the last block.
        return EmitReleaseOnLastBlock(flag, "continuous", "both", "status", $"{flag}:OFF", observed);
    }

    private int Allocate(string name)
    {
        int index = _nextIndex;
        _nextIndex++;
        if (_nextIndex > IndexEnd) _nextIndex = IndexStart;
        return index;
    }

    private void Emit(Signal signal)
    {
        if (signal.EffectName?.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) == true)
            RailTrail(signal);
        foreach (var cb in _callbacks)
        {
            try { cb(signal); }
            catch (Exception ex)
            {
                // Keep the catch (a subscriber must never kill the live tail) but
                // STOP swallowing: surface every failure to stderr and the error
                // sink so a dead hardware write becomes visible in the bridge log.
                ReportSubscriberError(ex, signal);
            }
        }
        TotalSignals++;
    }

    /// <summary>Diagnostic: the engine's own view of the rail gesture, one line per signal.</summary>
    private static void RailTrail(Signal s)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EDMozaTap");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "engine-trace.log"),
                $"{DateTime.Now:HH:mm:ss.fff} clock={s.EmittedAtSec:0.000} op={s.Operation} name={s.EffectName} dur={s.DurationMs} mag={s.Magnitude:0.00} block={s.EffectBlock} lat={s.LatencyMs:0.0}\n");
        }
        catch (Exception) { }
    }

    private void ReportSubscriberError(Exception ex, Signal signal)
    {
        string msg = $"[FFB:emit] subscriber threw on {signal.Operation} '{signal.EffectName}' " +
                     $"(cmd {signal.CommandId}, {signal.SourceKind}:{signal.SourceName}): {ex}";
        try { Console.Error.WriteLine(msg); }
        catch { /* stderr unavailable must not mask the original failure */ }
        try { ErrorHandler?.Invoke(ex, signal); }
        catch { /* a failing error sink must not crash the tail either */ }
    }
}
