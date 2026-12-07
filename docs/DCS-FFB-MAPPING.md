# DCS Action → Force Mapping (DCS-FFB-MAPPING)

**Card:** `t_bf213338` — M3-MEM-RESEARCH-2 · **Milestone:** M3 (Bridge) · **Assignee:** research
**Status:** Research deliverable (doc only, no code). Companion to PRD-ED-MOZA-MEMORY-TELEMETRY.md (PR #15).
**Date:** 2026-09-24

---

## 0. Purpose & scope

This memo determines how existing force-feedback (FFB) implementations translate
actions/telemetry into **stick FORCE**, using DCS World as the gold standard, so the
ED→MOZA bridge can *replicate the recipe* for the Elite Dangerous actions it already maps.

- **What we replicate:** the mapping/recipe (idea level) — which telemetry value becomes
  which force character, what curves/shapes are used, what conditioning is required.
- **What we never copy:** source code. GPL/copyleft projects (VPforce TelemFFB, tux-ffb)
  are **reference only**. MIT/BSD projects (EDForceFeedback, EDHaptics, walmis FFB fix,
  EliteMotionTelemetry) are citable. Every external source is listed with its license in §6.
- **Output:** this document. No code was written.

---

## 1. Executive summary

1. **DCS feeds the stick through two complementary paths** (both verified): (a) **native
   DirectInput FFB** — a spring/centering effect per axis ("FF Tune"), trim forces, and
   per-module periodic/constant effects (buffeting, G-pull, overspeed shake); and (b) a
   **Lua export telemetry surface** (`Saved Games\DCS\Scripts\Export.lua` + Lo* API) that
   exposes airspeed (IAS/TAS/Mach), **G-load in 3 axes in G units** (`LoGetAccelerationUnits`),
   **AoA in radians**, and mechanism states (gear/flaps/speedbrakes/canopy/hook) plus
   control-surface deflections (`LoGetMechInfo`). MOZA Cockpit's "Telemetry FFB" for DCS is
   built on path (b) — it installs its own `Saved Games\DCS\Scripts\MOZA` export script.
2. **The recipe is a small vocabulary of shapes:** (i) *spring/centering scaled by
   airspeed* — dynamic stiffness across the speed envelope (25% of force accumulates 0→VS,
   75% VS→VNE); (ii) *G-load → constant force or spring-center offset* — the "stick hardens
   as you pull G"; (iii) *AoA → linear force ramp* (AoA reduction), plus *buffeting bands*
   (onset-AoA → stall-AoA) and a distinct *stick-shaker square wave* at a threshold;
   (iv) *periodic rumble* for engines, gear buffet, runway, ETL/VRS; and (v) *transient
   bumps/jolts* for events — gear motion (vibration + end-of-travel clunks), touchdown
   (jolt scaled by landing G), damage (random-direction bump), weapons (thump/jolt/gunfire
   vibration). All of it passes through device-level conditioning: spring gain, damper,
   inertia, friction, master gain.
3. **ED has no native FFB, so we replicate the DCS recipe using our two existing feeds** —
   journal/Status discrete events (already mapped) and (M3-MEM) memory telemetry
   (speed + surge/sway/heave G + roll/pitch/yaw from the Wagnard/EMT pointer set). Speed →
   airspeed-stiffness/overspeed-type feel; surge (longitudinal G) → G-pull; heave/sway →
   manoeuvre "buzz"; the journal's *mechanism* events (gear, hardpoints, scoop, FSD) plug
   directly into the same transient vocabulary DCS uses for its mechanisms.
4. **Per-action force character is derivable** for all 37 currently-mapped ED actions
   (§4). The headline recommendations: **hardpoints = mechanical thump** (DCS gear/canopy
   motion analog), **gear = double-thump + travel shudder**, **FSD = long-duration pull +
   release-center drop** (DCS G-load ramp analog), **damage = randomized short bump** (DCS
   Damage Effect verbatim recipe), **shields = soft directional pulse**, **supercruise
   entry/exit = accel/decel push-pull** (DCS deceleration/landing-G analog), **scooping =
   high-frequency texture buzz**, **boost = sustained G-pull with attack envelope**.
5. **EliteMotionTelemetry (BSD-3) semantics map cleanly onto the recipe inputs:** its raw
   7-float datagram (Speed magnitude, Surge/Sway/Heave, Roll/Pitch/Yaw) provides exactly the
   speed + G-channels the DCS recipe consumes — but the values must be **conditioned**
   (gating, envelope, damping, scaling per PRD §4b) before they become forces, and the
   offset chains are per game-mode (Horizons/Odyssey × Ship/SRV) and version-fragile.

---

## 2. What DCS exposes — and the CURVE/SHAPE it feeds the stick

### 2.1 Two telemetry paths (verified)

| Path | Mechanism | What it delivers |
|---|---|---|
| Native FFB (DirectInput effects) | DCS creates DirectInput effects per axis (spring + trim + per-module extras); strength per axis = "FF Tune" (default 100%). No effect is generated until you are loaded into an aircraft. | Centering spring, trim-position forces, aerodynamics (buffet, G-pull, overspeed) sent straight to the device. |
| Lua export telemetry | `LuaExportStart/BeforeNextFrame/AfterNextFrame` in `Saved Games\DCS\Scripts\Export.lua`; Lo* read functions every frame. MOZA Cockpit installs `Saved Games\DCS\Scripts\MOZA` and reads this; TelemFFB (VPforce) auto-installs its own export script the same way. | Airspeed, G, AoA, mechanism states, control deflections — consumed by external software (MOZA Cockpit, TelemFFB, motion rigs). |

Sources: MOZA KB "DCS World" article (Telemetry FFB Support section); DCS forum MOZA AB9
setup thread (installation of `Saved Games\DCS\Scripts\MOZA`, "Direct / Telemetry /
Integrated" modes); VPforce docs (DCS auto-setup writes the export script; two required
lines in Export.lua).

### 2.2 The actual telemetry surface (official DCS Export Script API v1.2)

From the DCS Export Script reference (wiki.hoggitworld.com, mirrors Eagle Dynamics' file):

| Function | Value | Units | Recipe role |
|---|---|---|---|
| `LoGetAccelerationUnits()` | `{x=Nx, y=Ny, z=Nz}` | **G (1 G = 9.81 m/s²)** | G-load → stick pull / spring offset (the "force by g-load" channel) |
| `LoGetIndicatedAirSpeed()` | IAS | m/s (game) | Airspeed → spring stiffness, overspeed shake |
| `LoGetTrueAirSpeed()` / `LoGetMachNumber()` | TAS / Mach | m/s / – | Airspeed envelope curves |
| `LoGetAngleOfAttack()` | AoA | **radians** | AoA reduction ramp; buffeting band; stick shaker threshold |
| `LoGetMechInfo()` | `gear/flaps/speedbrakes/refuelingboom/airintake/noseflap/parachute/wheelbrakes/hook/wing/canopy` states + `controlsurfaces` {elevator, eleron, rudder} deflections (−1..1) | status/value | Mechanism events → motion vibration, end-of-travel clunks |
| `LoGetVerticalVelocity()`, `LoGetVectorVelocity()` | vertical/vector velocity | m/s | Sink-rate recipes (VRS), touchdown intensity |
| `LoGetSlipBallPosition()` | −1..1 | – | Lateral force feel |
| `LoGetAngularVelocity()` | `{x,y,z}` | rad/s | Orientation-rate texture |
| `LoGetHelicopterFMData()` / external FM | `G_factor={x,y,z}`, speed, acceleration, angular (body axis) | G / m/s | Heli/rotor recipe inputs |

**The "force by g-load" claim is confirmed**: DCS exposes 3-axis G in G units, and the
community forum implementation list (§2.3) repeatedly cites "stick is harder to pull during
Gs" as a defining per-module FFB feature (F-4, F-5, F-14).

### 2.3 Per-module FFB implementation list (DCS World forum thread, community-maintained)

Thread: forum.dcs.world/topic/391372-force-feedback-implementation-list/ (started 2026-08-14 by 84-Simba; ED does **not** publish an official per-module list — this is the community's consensus table, confirmed by several owners in the thread and by the older "My experience with force feedback in DCS" thread):

| Module | Native FFB behavior (community-verified) |
|---|---|
| A-10C II | Trim effects only — stick moves when trimming |
| F-4E/F-4 (Heatblur) | "Very good implementation" (Heatblur documented their approach); stick is harder to pull during Gs; some shaking/vibration |
| F-5E | Trim + optional stick displacement; harder to pull during Gs; **roll limiter implemented — you push through it** |
| F-14 (Heatblur) | Vibrations & shaking during flight regime (departure shake = max-rate-turn cue); stick harder during Gs |
| F-16 | No FFB effects (fly-by-wire sidestick) |
| F/A-18 | No meaningful FFB; FBW — stick doesn't move while trimming |
| AH-64D / SA342 (Gazelle) | Force trim only |
| Mirage F1, P-51, F-4, F-14 | Rated among the **best implementations** by owners |
| Sabre / FC3 A-10 (per one owner) | Little/no FFB effects |
| MB-339, C-101 | Fun implementations (e.g. C-101 limp pitch until speed builds) |
| MiG-21, F-5 | Good implementations (community opinion) |
| Most modern jets | No native gunfire/weapon-release vibration — **that's why telemetry apps (TelemFFB/MOZA) exist** |

Note: DCS native effects = spring/trim + aerodynamics only. Anything like gunfire, weapon
release, countermeasures, engine rumble customization comes from **telemetry software on
top** (TelemFFB supplemental mode, or MOZA Cockpit telemetry mode) — the exact position ED
is in, minus the native base.

### 2.4 The recipe vocabulary (curve/shape primitives, from VPforce TelemFFB docs + MOZA KB)

TelemFFB's effects reference (CC-BY-4.0 docs) is the most complete public description of
how DCS-class telemetry is shaped into forces. MOZA KB independently confirms the same
channels (airspeed, G-loading, altitude, AoA, stall) with the same conditioning knobs
(spring, damping, inertia, friction, vibration). Primitives:

1. **Dynamic spring (airspeed→stiffness).** Spring gain mapped against a speed envelope.
   Pedal-mode defaults show the canonical shape: **first 25% of force accumulates between 0
   and stall speed (VS); remaining 75% between VS and never-exceed speed (VNE)**.
   Configurable per-axis; advanced mode = free-form curve (min 4 points, Akami
   interpolation, 0–100% gain bounds), often imported from published VNE.
2. **G-force effect.** Two implementations:
   - *Exponential curve*: force ramps from Min-Gs to Max-Gs with a curvature exponent
     (1.0 = linear; **2.2 = default** — flattens onset, steepens toward max G). Output as a
     percentage of the device "constant force" value.
   - *Custom curve*: `force = curve(G) × stick deflection` (pull harder AND pull more G =
     multiplicative), or *spring-offset mode*: shift the spring center against you.
3. **AoA channels.** *AoA Reduction*: linear force from Critical-AoA-start to
   Critical-AoA-max. *AoA/Stall Buffeting*: periodic shake whose intensity ramps from
   buffet-onset AoA to stall AoA, scaled by dynamic pressure relative to the aircraft's own
   stall speed; frequency setting in Hz ("Classic" steady vs "Dynamic" gusty style).
   *Stick Shaker*: distinct high-frequency **square-wave** stall warning at an AoA
   threshold — separate from buffeting.
4. **Periodic rumble channels.** Engine/prop/rotor rumble (RPM-pair or power-scaled, freq
   in Hz), afterburner rumble, ETL shudder (10–25 kt band, peaking mid-band), VRS rumble
   (ramps with sink rate below an airspeed threshold), overspeed shake (ramps from a start
   speed to max), runway rumble (surface+speed), gear buffet (intensity grows between
   low/high speed bounds), speedbrake/spoiler buffet, turbulence (high-pass-filtered wind
   impulses — gust memory/attack/sensitivity/intensity).
5. **Transient event primitives.** Touchdown = single jolt, magnitude ramping with landing
   G up to a Max-G's ceiling. Gear motion = vibration in transit **plus clunks at end of
   travel**. Canopy/flaps/speedbrake/tailhook/wing-fold motion = vibration while moving.
   Damage = **short bump in a random direction at randomized intensity**. Countermeasures =
   thump per release. Weapons release = jolt. Gunfire = vibration (IL-2's dynamic mode
   derives character from shell mass/velocity: lighter/faster = quicker/sharper).
   Deceleration = forward push while braking on ground (cap, scale, invert options).
6. **Device-level conditioning (applies to everything):** Spring gain (centering),
   damper (velocity-proportional), inertia (acceleration-proportional), friction
   (constant sliding), master gain. MOZA recommended DCS starting points: Overall 70–80%,
   Spring 50–60% fixed-wing / 0% helicopter, Damping 30–40%, Inertia 20–30%, Friction
   10–15%, Vibration 40–50%. MCLS = MOZA's physics-model layer on top of raw telemetry
   (toggleable; recommended fixed-wing, off for helis).
7. **Known DCS gotchas to design around:** no FFB in menus (stick goes limp); do **not**
   stack DCS curves/deadzones with FFB (they break the position-force mapping); FF Tune the
   per-axis spring strength; disable in-game FFB when MOZA telemetry mode is active (double
   spring); trim conflicts when spring centering fights the trimmed center (heli: spring=0).

---

## 3. What is REPLICABLE for ED (ED has no native FFB)

### 3.1 Source-mapping DCS channels → ED data

| DCS channel (recipe input) | ED equivalent | Availability now | Notes |
|---|---|---|---|
| Airspeed (IAS/TAS) → dynamic spring, overspeed shake | Ship/SRV speed (m/s game units) | **Memory only** (EMT/Wagnard); NOT in journal/Status (proven in PRD §1) | Supercruise speed is a separate, much larger scale — same recipe channel, different envelope |
| G-load (3-axis, G) → G-pull / spring offset / buffeting | Surge (longitudinal), Sway (lateral), Heave (vertical) | **Memory only** | Surge→pull; heave→vertical-texture; magnitude gating needed |
| AoA (rad) → AoA reduction, buffeting band, stick shaker | No direct AoA; approximate with acceleration magnitude / pitch-rate | Partial (memory orientation only) | Treat as secondary; do not emulate stall shaker in spaceflight |
| Mechanism states (gear/flaps/canopy) → motion vibrate + clunks | Journal events: Gear, Hardpoints, CargoScoop, FSD state, docking, etc. | **Journal/Status (already mapped)** | ED is *richer* here than DCS exposes |
| Transient events (touchdown, damage, weapons) | Touchdown/Liftoff, HullDamage, UnderAttack, Interdiction, Jump | **Journal (already mapped)** | Same primitives ported 1:1 |
| Engine/rotor rumble (RPM/power) | Ship power/throttle — journal has no throttle; memory has speed-derivative | Memory-derived later | Lower priority (PRD open Q2) |
| Deceleration braking push | Boost cancels, FSD spool-down, FA-off drift | Memory + journal | Use speed-derivative (surge) — not journal |

### 3.2 The two-feed architecture this implies (mirrors DCS exactly)

- **Journal/Status = "mechanism + transient" channel** (like DCS mech-info + weapons).
  Already implemented; keep as the event layer.
- **Memory telemetry = "aerodynamic/inertial" channel** (like DCS airspeed/G/AoA).
  Under M3-MEM-PROTO; must be conditioned (gating/envelope/damping/scaling) per PRD §4b
  before reaching the stick — the north-star rule: the stick is for **haptic feedback**,
  not a motion rig.

### 3.3 ED-specific adaptations (do NOT copy DCS blindly)

- **No atmosphere, no stall.** Centering-stiffness-by-speed should read as *inertial
  mass* (ships have strong flight assist), not aerodynamic pressure. In supercruise the
  "airspeed" scale is ~c multiples — a dedicated envelope is required.
- **No lift → no "stick hardens under G" via aerodynamics.** The G-pull recipe still
  applies and is *more* appropriate: sustained acceleration (boost, FA-off turns, gravity
  wells) should produce sustained pull — DCS's G channel is the direct analog.
- **FSD jump** has no DCS analog (warp). Recipe: long attack ramp + center-drop on
  arrival — assembled from primitives, not copied.
- **Shields** are unique to ED: a soft absorbing "pulse" channel (direction toward
  incoming fire) is a synthesis of DCS's damage-bump + directional-weapons primitives.

---

## 4. Per-action force CHARACTER (for each ED journal action already mapped)

Conventions: **thump** = single short low-freq event bump; **pull** = constant-force ramp
(axis push/pull); **rumble** = sustained periodic low-freq shake; **buzz** = higher-freq
texture; **pulse** = medium-freq decaying wave; **clunk** = sharp transient pair.
Axis/duration/magnitude references below cite the current default config
(`proto/python-m1/config/configs/edmoza.default.json`, gain 0.5) as the baseline to tune.

### 4.1 Named priority actions (deep dive)

| ED action | DCS recipe analog | Recommended character on a real FFB stick | Current config baseline | Proposed changes implied by DCS |
|---|---|---|---|---|
| **Hardpoints** deploy/retract | DCS gear/canopy mechanism motion (vibration in transit + end clunks) | **Mechanical thump**: two-phase — short travel-shudder (60–100 ms buzz) then a firm end-of-travel thump; directional on y | sine, 180 ms, 0.22 | Add second clunk (retract); bias magnitude up 0.22→0.30; make direction alternate ±y |
| **Gear** up/down | DCS gear motion (vibrate while moving, clunks at ends) | **Double-thump + shroud shudder**: 2–3 clunks at ~150 ms spacing (3 legs), with light buzz between; y-axis | constant, 150 ms, 0.28 | Replace constant with clunk-pattern sequence (2×150 ms + 250 ms tail) |
| **FSD jump** (hyperjump) | DCS G-load ramp on takeoff + decel release | **Long pull + drop**: attack ramp 400–600 ms pulling aft, sustain at boost plateau, then release to center with a single soft clunk; stronger than any event | sine 500 ms, 0.35 + envelope | Prefer ramp/constant ("pull") over sine; raise magnitude 0.35→0.45; add 80 ms release clunk at end |
| **HullDamage** | DCS Damage Effect: "short bump, random direction, randomized intensity" | **Randomized impact thump**: 1–2 bumps, random ±xy direction, intensity jitter ±20%; envelope attack 10 ms (already configured) | sine 350 ms 0.45 + envelope | Keep; add per-hit intensity randomization and direction randomization (DCS weapon-direction −1 = random) |
| **Shields** (hit/regeneration) | DCS AoA-reduction linear ramp + damage-bump (synthesized) | **Soft directional pulse**: short decaying wave toward incoming fire axis; lower intensity than hull damage (shield absorbs) | sine 250 ms, 0.25 | Keep sine; scale to 0.15–0.2; add direction-to-damage-source option later |
| **SupercruiseEntry / SupercruiseExit** | DCS deceleration push (braking) + touchdown jolt | **Push-pull pair**: entry = push (away) on x at engage, exit = pull (back) on x; medium magnitude, 300 ms | sine 300 ms, 0.22, x | Prefer constant-force direction over sine; different polarity for entry vs exit |
| **CargoScoop / Scooping / FuelScoop** | DCS gear buffet / turbulence high-pass impulses | **Texture buzz**: steady high-freq low-magnitude buzz while deployed (duration 0 = until state change), amp-modulated by scooping rate; fuel scoop = slightly lower freq | Scooping sine 0.18/250 ms; FuelScoop sine 0.18/200 ms; CargoScoop sine 0.18/200 ms | Unify to ~180–220 Hz-frame buzz, 0.15–0.2, duration 0 (state-driven), envelope in/out |
| **Boost** (ship boost) — currently NOT a mapped journal action (boost is status flag) | DCS afterburner rumble (power-scaled) + G-pull | **Sustained pull at boost onset**: attack ramp 120 ms to 0.5–0.6 constant pull on y, decaying tail 300 ms; plus low rumble texture while boosting | — (needs Status/Memory drive) | New effect `Boost`: ramp+rumble pair; drive from memory surge when available |
| **StartJump / FsdCharging / FsdCooldown** | DCS spool-up rumble (jet engine power ramp) | **Spool-up rumble**: ramp (StartJump 400 ms) growing to charge-phase sustained buzz (until state ends), cooldown = descending decay | StartJump ramp 0.3/400 ms; FsdCharging ramp 0.22/0 ms; FsdCooldown sine 0.2/180 ms | Keep ramp family; cooldown should be *decay* shaped, not sine |
| **UnderAttack / Interdicted / Interdiction / EscapeInterdiction** | DCS gunfire vibration + weapons-release jolts | **Aggressive periodic**: square-ish buzz at 8–10 Hz while under attack (duration 0), escalating with hits; interdiction = sawtooth (already) — feels "grabby" | UnderAttack square 0.3/120 ms; Interdicted sawtooth_up 0.35/500 ms | UnderAttack should be duration-0 sustained while flag on, not single 300 ms; raise to 0.35–0.4 |
| **Died / CockpitBreached** | DCS damage bump at max + deceleration | **Death slam**: long full-strength double-pulse 700–900 ms, xy, 0.55–0.6 (already), then limp release | Died square 0.6/800 ms; CockpitBreached square 0.55/700 ms | Keep; add final center-drop clunk |

### 4.2 Remaining mapped actions (table)

| Action | DCS analog | Character | Baseline |
|---|---|---|---|
| ApproachBody / ApproachSettlement | ETL-band shudder (speed-band texture) | Soft approach buzz, y | sine 0.15/220 ms |
| DockFighter / DockSRV / LaunchFighter / LaunchSRV | Canopy/flaps motion vibrate | Light motion thump-pair, y | sine 0.22–0.25/250 ms |
| Docked | — (no DCS analog; post-event confirmation) | Gentle constant nudge | constant 0.12/300 ms |
| DockingGranted / Requested / Denied / Cancelled / Timeout | — (synthesized) | Short directional pulse; denied = sharper + negative | 0.15–0.2 sine/constant, 120–200 ms |
| DockingCancelled / Undocked | — | Soft release tick | constant ~0.10/120 ms |
| Liftoff / Touchdown | DCS touchdown jolt (G-scaled) + runway rumble | Touchdown: 0.35 constant thump, y (already); Liftoff: light lift-pull | constant 0.2/200 ms, 0.35/250 ms |
| LowFuel | DCS low-fuel warning (synthesized) | Slow warning pulse, xy (square already) | square 0.28/500 ms |
| MassLocked | DCS low-hydraulic dampening (heavier, sluggish) | Damper-type weight while locked (already damper!) | damper 0.25/duration 0 |
| Overheating | DCS engine overheat rumble (FBW jets) | Mid-freq buzz while overheating, xy | sine 0.3/150 ms |
| EscapeInterdiction (done above) | — | — | — |
| Died/CockpitBreached (done above) | — | — | — |

### 4.3 What a real FFB stick can deliver (constraint check)

MOZA AB6/AB9 (SDK effects incl. constant/sine/square/ramp/damper per `edmoza.default.json`
types) can render all four characters: thump = constant/sine burst; pull = constant/ramp;
rumble = low-freq sine (20–40 Hz band where possible); buzz = higher-freq sine/square.
"Sustained while state true" is the key capability to verify on the SDK (duration-0
effects with explicit stop) — three of the biggest wins (scoop buzz, under-attack buzz,
overheating buzz, boost pull) depend on it.

---

## 5. EliteMotionTelemetry (BSD-3) offset semantics — intersection

### 5.1 How EMT works (verified from source, BSD-3 — citable, per-line attribution)

- Attaches to `EliteDangerous64.exe` (Memory.dll), reads **7 floats at 50 ms** via
  **pointer chains** (`base,offset,offset,...`) loaded from `MotionOffsets.json`.
- **Four mapping sets** — `HorizonsShip`, `HorizonsSRV`, `OdysseyShip`, `OdysseySRV` —
  switched by journal state (LibElite: Odyssey flag on LoadGame; InSRV/OnFoot notifications).
  Evidence EM sentinel pointers for ship (e.g. `041D0448` → ... `0x4B8` → +0x150..0x3E0) vs
  SRV (e.g. `041C69A8` → ... → different leaves) and Odyssey vs Horizons bases differ.
- Datagram = 7 little-endian floats, no framing: `Speed, Roll, Pitch, Yaw, Heave, Sway,
  Surge` on UDP 4444. Data is **read-only, unmodified** ("no manipulation or cheating").
- **Semantics per README:** Speed = magnitude only (no fore/aft distinction); Roll/Pitch/
  Yaw = orientation; Heave/Sway/Surge = 3-axis acceleration. Unit scale is game-native
  (m/s and game "G" — not empirically verified against real units; see §7).

### 5.2 Intersection with the DCS recipes

| Recipe input (§2.4) | EMT field | Fit | Conditioning required (PRD §4b) |
|---|---|---|---|
| Airspeed → stiffness / overspeed | `Speed` (magnitude) | High — speed envelope is the dynamic-spring X axis | Envelope scaling per mode (ship/SRV/supercruise); low-pass |
| G-load → pull / offset | `Surge` (longitudinal) | High — the G-pull channel (align sign; surge sign convention needs one calibration flight) | **Gate** (engage > threshold, e.g. boost onset), **attack/decay envelope**, scale to ≤40% of constant |
| Heave/Sway → texture | `Heave`, `Sway` | Medium — vertical/lateral manoeuvre buzz | High-pass for buzz-only; gate to avoid constant chatter |
| Rotation texture | `Roll/Pitch/Yaw` | Low priority | Not needed for v1 recipes |
| Mechanism events | — (EMT has none) | n/a — journal covers these | — |

### 5.3 Operational implications for M3-MEM-PROTO

- **Consume the Wagnard/EMT pointer XML/JSON format, don't hardcode** (offsets change every
  game patch; community republishes quickly — Wagnard republished 2026-09-02 for 4.4.1.0).
  EMT/MotionOffsets.json shows exactly the per-mode chain shape to mirror.
- **Mode switching is a journal dependency** (EMT uses journal events to pick the mapping
  set) — our bridge already has the journal, so this is free.
- **Speed-magnitude limitation:** EMT provides no fore/aft speed sign; the DCS "airspeed"
  recipe wants signed IAS. Mitigations: (a) derive direction from surge sign, (b) use
  journal thrust state, (c) accept magnitude-only for stiffness feel (fine for haptics).
- **Unit uncertainty:** until a capture is verified against known in-game values, treat
  surge/sway/heave as *proportional* inputs and calibrate via gain — do not assume 1:1 with
  real G like `LoGetAccelerationUnits` guarantees in DCS.

---

## 6. Sources & licenses

| # | Source | URL / path | License | Usage |
|---|---|---|---|---|
| 1 | MOZA Support KB — "DCS World" (Telemetry FFB Support; per-aircraft presets; MCLS) | support.mozaracing.com/en/support/solutions/articles/70000684200-dcs-world (retrieved 2026-09-24) | Proprietary (cite for facts) | Facts: DCS native telemetry FFB; per-aircraft presets; MCLS |
| 2 | MOZA Support KB — "Force Feedback & Telemetry Settings" | support.mozaracing.com/.../70000684205-force-feedback-telemetry-settings (retrieved 2026-09-24) | Proprietary (cite for facts) | Conditioning knobs + recommended values; Standard vs Telemetry vs MCLS |
| 3 | DCS World forum — "Force Feedback implementation list" | forum.dcs.world/topic/391372-force-feedback-implementation-list/ (retrieved 2026-09-24) | Forum posts (community) | Per-module native FFB matrix (community consensus) |
| 4 | DCS World forum — "My experience with force feedback in DCS" | forum.dcs.world/topic/272322-my-experience-with-force-feedback-in-dcs/ | Forum posts | F-14 departure shake, trim force build, heli force trim, module opinions |
| 5 | DCS World forum — "MOZA force feedback base AB9 How to get started?" | forum.dcs.world/topic/357649-moza-force-feedback-base-ab9-how-to-get-started/ | Forum posts | MOZA↔DCS integration mechanics (Scripts\MOZA, Direct/Telemetry/Integrated modes, trim/spring conflicts) |
| 6 | VPforce TelemFFB docs (Effects Reference; DCS guide; Advanced Spring & G-Force Curves; Sim Setup) | docs.vpforce.eu/telemffb/ (pages retrieved 2026-09-24) | **CC-BY-4.0** | The recipe vocabulary (curves, primitives, DCS integration) |
| 7 | walmis/VPforce-TelemFFB — GitHub | github.com/walmis/VPforce-TelemFFB | **GPL-3.0 — reference only; NO code copied** | Confirms interpretation of the docs; feature list |
| 8 | walmis/dcs-force-feedback-fix — GitHub | github.com/walmis/dcs-force-feedback-fix | **MIT** | Verified: dinput8 FFB proxy exists; per-device block/scale |
| 9 | Mudspike — "DCS FFB data?" | forums.mudspike.com/t/dcs-ffb-data/17666 | Forum posts | Community request for FFB data out of DCS (export.lua path; VPforce pointer) |
| 10 | DCS Export Script reference (official Export.lua API) | wiki.hoggitworld.com/view/DCS_Export_Script (retrieved 2026-09-24) | ED reference doc | Lo* API surface incl. `LoGetAccelerationUnits` (G), `LoGetMechInfo`, airspeed/AoA functions |
| 11 | EDForceFeedback (bobhelander) — local | ~/sdks/moza/community/EDForceFeedback/ | **MIT** | How an ED-native tool mapped Status events → .ffe effects (Docked/Gear/Hardpoints/LowFuel/CargoScoop/Overheating) |
| 12 | EDHaptics (LunchAndVR) — local | ~/sdks/moza/community/EDHaptics/ | **MIT** | Event set confirmation (boost, hardpoint firing, damage) |
| 13 | EliteMotionTelemetry (JefferiesTube) — local | ~/sdks/moza/community/EliteMotionTelemetry/ | **BSD-3-Clause** | Offset semantics; 7-float UDP datagram; per-mode mapping sets |
| 14 | Wagnard / EliteDangerous-Motion-Pointer (referenced in PRD) | ~/sdks/moza/community/EliteDangerous-Motion-Pointer/ | **MIT** | Offset XML source for memory telemetry (adopted pointers) |
| 15 | tux-ffb (robertswillmax) — local | ~/sdks/moza/community/tux-ffb/ | **GPL-3.0 — research only** | MOZA serial protocol knowledge (not used in this memo) |
| 16 | Project config: mapped ED actions baseline | proto/python-m1/config/configs/edmoza.default.json (repo) | Project (MIT) | Current 37-effect mappings (baseline for §4 recommendations) |
| 17 | PRD-ED-MOZA-MEMORY-TELEMETRY.md (PR #15) | docs/ (repo) | Project | Scope; dual-source architecture; §4b conditioning decisions |

---

## 7. Limitations & gaps

1. **MOZA's actual curve shapes are proprietary.** We know MOZA telemetry FFB uses
   airspeed/G/AoA/AoA-stall channels from its KB and that its DCS path is export.lua-based,
   but the exact per-channel curves/envelopes are not published. The VPforce docs (CC-BY-4.0)
   are treated as the published, auditable proxy for "the DCS recipe".
2. **Ther per-module FFB list is community-maintained, not official.** ED publishes no
   comprehensive native-FFB-per-module list (VPforce docs state this explicitly). Table §2.3
   is consensus from two forum threads; verify on hardware per module before relying on any
   single row.
3. **EMT units unverified empirically.** Speed magnitude/axes and the "G" scale of
   surge/sway/heave are asserted by the README; no captured-ground-truth comparison was
   done here. Calibrate gains against known in-game states (PRD NFRs) before production.
4. **Unverified community allegation:** a Mudspike post alleges MOZA "straight lifted"
   VPforce/TelemFFB code (GPL). Unconfirmed; we do NOT rely on MOZA binaries at all — our
   position (replicate idea-level recipes, cite sources, never copy GPL code) is unaffected,
   but the allegation is flagged for the ToS/license-risk review.
5. **DCS "FFB data" extraction** (Mudspike) confirms the export.lua mechanism is how the
   community extracts FFB-relevant data, but no public spec of DCS's *internal* FFB effect
   composition per module was found — consistent with gap #2.
6. **ED supercruise envelope** (speed ~c multiples, no lift, FA-assist) has no DCS analog;
   all supercruise-stiffness recommendations are synthesized from the airspeed-stiffness
   recipe and must be validated by feel (hardware-gated).

---

## 8. Open questions (for Chief/tech/judge)

- Verify AB6/AB9 SDK supports duration-0 sustained effects with clean stop (drives the
  soak-in effects in §4.1: Boost pull, scoop/attack/overheat buzz).
- Confirm MOZA Cockpit integration mode used in ED-mapping production (Direct vs Telemetry)
  once AB6 is attached — affects whether our recipe layers on top of MOZA's spring.
- Priority for the memory-driven effects first pass (PRD open Q2): Boost pull vs
  speed-stiffness vs orientation feel.