# ED → MOZA State-Effect Design (STATE-EFFECT-DESIGN)

**Purpose:** governing design for the ED→MOZA state-bound effect layer. Partners with
`DCS-FFB-MAPPING.md` (per-action recipe) and `FLIGHT-STATE-HAPTIC-REFERENCE.md` (authoritative
ED state enumeration + sourced FFB patterns). This doc is the single source of truth for the
effect-model, the state→effect binding, and the v1/v2/v3 slicing. **Design only — no code.**

**Date:** 2026-09-27 · **Owner:** chief (design), coader (implement), judge (approve)

---

## 1. The effect-model (four kinds)

Established-sim behavior, mirrored faithfully (DCS/VPforce/FFB-Bridge vocabulary, not invented):

| Kind | Signal | Ends on | Examples |
|---|---|---|---|
| **1. One-shot** | single trigger events | envelope decay | FSD pull, touchdown jolt, hull impact |
| **2. Latched start/stop** | journal `:On` → `:Off` event pair | matching stop event | turret mode, hardpoints, cargo scoop, silent running |
| **3. State-bound** | Status.json flag bit | flag clears | supercruise thrum, mass-lock heaviness, engine rumble, gear-down buffet |
| **4. Motion-windowed** | "in transit" window (mechanism moving) | mechanism seated | gear lowering/raising, hardpoint deploy/retract |

**Runtime:** kinds 2/3/4 all share ONE **HeldEffect** primitive — a force that holds until
released, fed by any start/stop signal (event pair #2, flag bit #3, or transit window #4).
One-shot (#1) stays as the existing trigger→envelope path. This is the core model enhancement:
a single held-effect runtime with multiple signal sources.

**End-of-effect on vehicles:** landing gear has a durable flag (`F2 LandingGearDown`); turret/scoop/
hardpoints come from event pairs. When a *vehicle change* (ship↔SRV↔fighter, obs #14/#17 confirms
shared ship chains) re-anchors the reader, held effects must null (link `t_f8ea1ddd` docked-freeze
nulling) rather than hold stale values.

## 2. Effect-to-sim fit analysis (which established patterns apply to ED)

Legend: ✅ natural fit · ⚠️ adapted · ❌ no fit (dropped).

### ✅ Natural fit (near-copy from DCS/VPforce)
- **Engine rumble ∝ throttle** → ship thrusters, scaled by memory speed/accel. **S4 core.**
- **Boost/afterburner rumble** → ED boost: sustained G-pull + thrust spike. **S5.**
- **G-load / stick-hardens-under-G** (exp curve 2.2) → **surge = longitudinal G.** THE spaceflight
  effector; applies in every flight domain. **Locked in FORWARD (`t_c58e1c60`).**
- **Low hydraulic pressure (damper+inertia+friction)** → **exactly ED mass-lock heaviness.** **S11.**
- **Mechanism motion** (gear/flaps/scoop travel) → **ED gear/hardpoints/scoop transit rumble.** **kind 4.**
- **Gear buffet ∝ airspeed** (gear down in flight) → **operator's "flying with gear down" idea.** Standard pattern, cheap. **kind 3, speed-scaled.**
- **Touchdown jolt / runway rumble** → ED **touchdown / landed.** **S12** (already mapped 0.35).
- **Warning pulses** (low fuel, overheat) → ED **low fuel / overheating.** **S23/S24** (already mapped).
- **Damage / impact** → ED **under attack / interdiction, shield hits.** **S26** (already mapped).
- **Overspeed shake** → ED **supercruise thrum (S6) + SCO escalation (S7).** Best high-speed fit.

### ⚠️ Adapted (physics diverges from DCS — handle deliberately, not copied blindly)
- **Airspeed stiffness (spring ∝ speed)** → in **space** this must read as **inertial mass / FA feel**,
  NOT aero pressure (no atmosphere). Only in **atmosphere** (S14) is true aero stiffness correct.
  Divergence point from DCS.
- **Turbulence / gusty buffeting** → ED **atmosphere flight (S14)** only; state-gated on inferred
  atmosphere signal; silent in vacuum.
- **ETL/VRS speed-band shudder** → ED **orbital-glide/approach band (S15/S16)**. Band-gated shimmer.
- **Deceleration braking push** → ED **reverse-thruster / negative surge** (obs #8: negative surge
  pushes forward). Adapted mapping.

### ❌ No fit (dropped)
- Rotor/blade-count rumble (no rotors; HSRV wheel rumble is the SRV analog, not rotor).
- True stall buffet / stick-shaker (no atmosphere/stall in space; closest = SCO heat shake, optional).
- Runway rumble / nosewheel shimmy (no wheels in space; touchdown jolt covers the ground case).

## 3. ED flight-state → effect binding (from FLIGHT-STATE-HAPTIC-REFERENCE Part C)

State → effect type · axis · priority. Full table in `FLIGHT-STATE-HAPTIC-REFERENCE.md` §C.1.
Notable foregrounds baked into the model:
- **Mass locked (F16)** → damper+inertia+friction heaviness (S11), *suppresses* S4 stiffness spring.
- **Supercruise (F4)** → sustained thrum (S6); **SCO** overrides it with escalating overspeed shake (S7, inferred gate).
- **Orbital glide (F2:12 Glide Mode)** → distinct glide buffet (S16), overrides approach (S15).
- **GLIDE SWAY voice (t_a5017a23, implemented)** → MOZA has no glide force and the in-game glide
  is violent, so the operator asked for a SUBTLE DIRECTIONAL SWAY felt during the descent instead
  of either effect. Gated SOLELY by the F2:12 `GlideMode` Status flag (no altitude/journal/telemetry
  inference → cannot false-fire in supercruise or normal flight), driven on its own `__glide_sway`
  FFB block as a low-freq (~0.5 Hz) signed directional push (constant effect, signed magnitude),
  with an attack/decay envelope so entry/exit eases and never hard-bumps. Knobs: `GlideSwayConfig`
  (Amplitude defaults 0.30, FrequencyHz 0.5, Axis "y", AttackMs 400, DecayMs 800).
- **In atmosphere (inferred)** → turbulence gusts + ETL band (S14).
- **Silent states (S1 menu, S2 docked, S12 landed, S20 on-foot) → OFF/limp** per DCS "no FFB in menu."
- **FA-off (F5)** → LOOSER stick (reduce centering spring) — modifier channel, not additive.
- **Silent-running (F10)** → REDUCE engine feel (quiet) — modifier channel, not additive.

## 4. Slicing — v1/v2/v3 (design defaults; operator may override)

**v1 (vertical slice — build first, faithful to proven sims):**
S4 engine rumble ∝ throttle · S5 boost G-pull · **S11 mass-lock heaviness** (low-hydraulic) ·
supercruise thrum (S6) · touchdown/pulses/under-attack (already mapped) · gear-down buffet (S23/
gear F2 flag, speed-scaled) · held-effect runtime (kinds 2/3/4 unified).

**v2 (adapted physics):**
in-atmosphere turbulence (S14) + ETL · orbital glide vs approach (S15/S16) · quiet on FA-off &
silent-running (modifiers) · SCO escalation (S7, inferred).

**v3 (polish / deferred):**
HSRV surface-contact rumble ∝ speed (S17) · fighter light-rumble (S19) · mechanism-motion
transients for hardpoints (kind 4) · witchspace tunnel rumble (S8) · hyperspace center-drop
refinement.

**Not in scope (dropped):** rotor rumble, true stall shaker, runway rumble (no ED fit).

## 5. Gating / arbitration rules (from research §C.2)
- One active background at a time — never stack forces on the stick.
- Override chain: SCO > SC thrum; Glide > approach; MassLocked > S4 stiffness.
- Background forces sit LOW (≤ ~0.20 normalized) so one-shot events (FSD 0.45, touchdown 0.35,
  impact 0.45) always cut through.
- Silence gate: everything off in S1/S2/S12/S20 + low-speed station creep (DCS "no forces until
  loaded").

## 6. Open design questions (operator to decide — defaults marked ✓)
1. One shared HeldEffect runtime for kinds 2/3/4? **✓ (recommend yes — one primitive, many signals).**
2. Ship inferred gates (SCO, in-atmosphere) in v1? **✓ ship them but gate low; mark for hardware calibration.**
3. Gear-down buffet in v1? **✓ yes (cheap, standard); gear MOTION transient (kind 4) can follow.**

## 7. Sources (index in FLIGHT-STATE-HAPTIC-REFERENCE.md §C.3)
ED Status File / Player Journal; VPforce TelemFFB (CC-BY-4.0); FFB-Bridge force model; DCS Export
Script API; MOZA KB (DCS/MSFS); DCS-FFB-MAPPING.md; repo `config/schema.py` (effect types).