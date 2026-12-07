# Elite: Dangerous Flight States → Background Haptic Reference (FLIGHT-STATE-HAPTIC)

**Purpose:** authoritative enumeration of the ED "flight states" a player lives through and
the established background/haptic force-feedback (FFB) patterns those states should drive,
with DCS/VPforce/FFB-Bridge as the reference recipe. Directly feeds the ED→MOZA translation
design card. Companion to `DCS-FFB-MAPPING.md` (the per-*action* recipe); this doc covers the
per-*state* background layer.

**Date:** 2026-09-27 · **Scope:** research reference only (no code)

---

# PART A — ED flight states and the signals that expose them

## A.0 Signal inventory (ground truth)

Elite: Dangerous exposes player state via two mechanisms, both verified live on the operator
machine under `Saved Games\Frontier Developments\Elite Dangerous\`:

- **`Status.json`** — rewrites ~every few seconds. `Flags` (32 bits) + `Flags2` (Odyssey
  bits) + scalar fields (`Fuel`, `Pips`, `Altitude`, `Latitude/Longitude`, `Heading`,
  `BodyName`, `PlanetRadius`, `GuiFocus`, `LegalState`). *(source: ED Player Journal "Status
  File" doc — doc.elitedangereuse.fr/Status%20File)*
- **`Journal.<UTC>.NN.log`** — append-only; each event is time-stamped JSON. Transitional
  events (docking, FSD, SRV, fighter, takeoff/landing) are here. *(source: ED Player Journal
  "Travel" + "Exploration" docs; official `Journal_Manual_v23.pdf`)*
- **Memory telemetry (proto)** — the `Speed + Surge/Sway/Heave + Roll/Pitch/Yaw` 7-float
  datagram (EliteMotionTelemetry, BSD-3). Continuous acceleration/speed that Status.json does
  *not* carry. Supplies the DCS-style "airspeed + G" channels for sustained background feel.

**Confirmed flag table** (bit → name → meaning): Status.json `Flags` — 0 Docked, 1 Landed,
2 LandingGearDown, 3 ShieldsUp, 4 Supercruise, 5 FlightAssistOff, 6 HardpointsDeployed,
7 InWing, 8 LightsOn, 9 CargoScoopDeployed, 10 SilentRunning, 11 ScoopingFuel, 12 SrvHandbrake,
13 SrvUsingTurretView, 14 SrvTurretRetracted, 15 SrvDriveAssist, **16 FsdMassLocked**,
17 FsdCharging, 18 FsdCooldown, 19 LowFuel(<25%), 20 Overheating(>100%), 21 HasLatLong,
22 IsInDanger, 23 BeingInterdicted, 24 InMainShip, 25 InFighter, 26 InSRV, 27 HudAnalysisMode,
28 NightVision, 29 AltitudeFromAverageRadius, 30 fsdJump (FSD transition/witchspace), 31 srvHighBeam.
`Flags2` — 0 OnFoot, 1 InTaxi(shuttle), 2 InMulticrew, 3 OnFootInStation, 4 OnFootOnPlanet,
5 AimDownSight, 6 LowOxygen, 7 LowHealth, 8 Cold, 9 Hot, 10 VeryCold, 11 VeryHot,
**12 Glide Mode**, 13 OnFootInHangar, 14 OnFootSocialSpace, 15 OnFootExterior,
16 BreathableAtmosphere (on-foot only), 17/18 Telepresence/Physical Multicrew,
19 FsdHyperdriveCharging.

## A.1 Headline answers the operator asked for

| "Is it exposed?" | Answer |
|---|---|
| **Mass locked** | **Yes — first-class.** `Flags` bit **16 `FsdMassLocked`**. Documented and the repo already maps it → damper. (Status File doc.) Not to be confused with `FsdCharging`(17)/`FsdCooldown`(18). |
| **In atmosphere** | **No dedicated Status bit.** There is **no per-frame "in atmosphere" flag** for a ship. Detected by *combination*: normal-space (Supercruise bit4 off + InMainShip/InSRV) **near a landable body** (`HasLatLong` bit21 + `Altitude`) whose profile has an atmosphere (`AtmosphereType != ""` / `Atmosphere` non-"None"), which you learn from `Scan` / `FSDJump` / `SupercruiseExit` body data. `Flags2` bit **16 `BreathableAtmosphere`** is *on-foot only* — do not use it for ships. |
| **Orbital glide** | **Yes — `Flags2` bit 12 `Glide Mode`** (added for Odyssey). The definitive "in the glide" signal. Entry into the *approach* regime is the journal `ApproachBody` (fires when supercruise distance drops into the Orbital Cruise zone); leaving is `LeaveBody`. |
| **Supercruise** | **Yes — `Flags` bit 4 `Supercruise`** + journal `SupercruiseEntry`/`SupercruiseExit`. |
| **Supercruise Overcharge (SCO)** | **No clean signal.** No SCO Status bit, no SCO journal event. Detection is *inferred*: (a) Supercruise flag set **and** speed/accel (memory telemetry) far above normal SC ceiling (~30× `c` nominal; SCO pushes into thousands of `c`), and/or (b) `FSDJump."BoostUsed":true` when an SCO is used to jump, and/or (c) heat spike (fast SCO overheats). Flag this as an inferred state; earliest reliable trigger is the player's Boost keypress while in supercruise with an SCO drive. |

## A.2 The complete state list (typical session)

Notation for Detection: `F<bit>` = `Flags` bit, `F2<bit>` = `Flags2` bit, `J:<event>` = journal (with key field). Feel column describes the dominant haptic signature.

| # | State | Detection | Dominant "feel" |
|---|---|---|---|
| S1 | **Main menu / load / GalMap** | `Status.json` absent/stale, no journal flight events | Silent base; stick limp (DCS: no FFB in menu) |
| S2 | **Docked (station or surface settlement)** | `F0 Docked` + `J:Docked` | Silent / still; only a faint pad-rest. No background effect |
| S3 | **Station/outpost flight (inside pad zone)** | `F0` off, normal space, `GuiFocus` none, near `MarketID` | Light FA-centering only; negligible rumble (low speed) |
| S4 | **Normal-space ship flight (cruise/explore/scout)** | `F24 InMainShip` + `F4 Supercruise` off | FA centering + **engine rumble scaled by throttle** (memory accel/speed); maneuver G-pull on surge |
| S5 | **Ship boost (normal space)** | Boost input + memory `Surge` spike / `F4` off | **Strong sustained G-pull** (attack ramp→plateau→decay) + rumble (DCS afterburner analog) |
| S6 | **Supercruise cruise** | `F4 Supercruise` (+ `J:SupercruiseEntry`) | Light stiffness + **sustained high-speed thrum** (speed-band texture); slight roll/yaw resistance |
| S7 | **Supercruise Overcharge (SCO)** | `F4` + speed ≫ SC ceiling (memory) / `FSDJump.BoostUsed` / heat spike | **Intense high-frequency thrum / shake ramping with speed** (DCS overspeed-shake analog); heat-to-thrum correlation |
| S8 | **Hyperspace jump / witchspace tunnel** | `J:StartJump(JumpType=Hyperspace)` → `J:FSDJump`; `F30 fsdJump` (transition) | Long **pull** on engage + **center-drop clunk** on arrival (already mapped); optional sustained rumble during tunnel |
| S9 | **FSD charging** (pre-jump / pre-supercruise) | `F17 FsdCharging` (+`F19 FsdHyperdriveCharging`) | Spool-up **rumble ramp** growing to sustained buzz |
| S10 | **FSD cooldown** | `F18 FsdCooldown` | Descending decay texture |
| S11 | **Mass locked** (can't charge FSD near big body) | `F16 FsdMassLocked` | **Heavier / sluggish stick** — this is the "stick harder" cue (low-hydraulic / damper+inertia+friction analog) |
| S12 | **Ship landed — planet surface** | `F1 Landed` + `J:Touchdown` | Silent rest; only touchdown jolt on land (already mapped) |
| S13 | **Surface liftoff / hover** | `J:Liftoff`; `F1` off; `F21 HasLatLong` | Light lift-pull + FA; gravity-well heaviness if high-g body |
| S14 | **Planet normal-space flight (in atmosphere, Odyssey)** | Normal space + `F21 HasLatLong` + body `AtmosphereType != None` | **Atmosphere turbulence/buffet** (randomized gust impulses, DCS turbulence analog) + ETL-band texture on descent/accel |
| S15 | **Orbital cruise approach (supercruise over a body)** | `F4` + `J:ApproachBody` (into Orbital Cruise zone) | Approach buzz / speed-band shudder (ETL analog), intensifying toward glide |
| S16 | **Orbital glide** | **`F2 12 Glide Mode`** | Distinct **glide buffet**: strong sustained vibration + into-atmosphere turbulence ramp; transition cue out to normal space on drop |
| S17 | **SRV on planet surface** | `F26 InSRV` + `F21 HasLatLong` + `J:LaunchSRV/DockSRV` | **Surface-contact rumble scaled by speed** + wheel/4-drive vibration; heave (terrain bumps) texture |
| S18 | **SRV drive-assist / handbrake / turret** | `F12 SrvHandbrake`, `F13 SrvTurret`, `F14 SrvTurretRetracted`, `F15 SrvDriveAssist` | Sub-feels: handbrake → damped/stopped rim; turret → lighter; drive-assist → cruise hum |
| S19 | **Fighter / SLF flight** | `F25 InFighter` + `J:LaunchFighter/DockFighter` | Light, nimble feel; engine rumble scaled by thrust (lighter than ship) |
| S20 | **OnFoot (Odyssey)** | `F2 0 OnFoot` (+`F2 3/4/13-15` contexts) | **No flight stick** — silent / N/A (controls are the ground FPS shell) |
| S21 | **Silent running** | `F10 SilentRunning` | **Reduced engine feel** (systems quiet) + subtle damped texture; not louder |
| S22 | **Flight assist OFF** | `F5 FlightAssistOff` | **Looser, drift-y stick** — reduce centering spring (FBW-to-manual analogy); drift feel added |
| S23 | **Scoop deployed / scooping fuel** | `F9 CargoScoopDeployed`, `F11 ScoopingFuel` | High-frequency **texture buzz** while deployed / scooping (already mapped) |
| S24 | **Overheating** | `F20 Overheating(>100%)` | Mid-freq continuous buzz (already mapped) |
| S25 | **Low fuel (<25%)** | `F19 LowFuel` | Slow warning pulse (already mapped) |
| S26 | **Under attack / interdiction** | `F22 IsInDanger`, `F23 BeingInterdicted`, `J:UnderAttack/Interdicted/EscapeInterdiction` | Aggressive periodic buzz / grabby sawtooth (already mapped) |
| S27 | **Supercruise entry/exit transition** | `J:SupercruiseEntry/SupercruiseExit` | Push-pull pair on x (already mapped) |

### A.3 States that should get **no** background effect (silent)
- **S1 main-menu / GalMap / paused** — stick limp (DCS behavior: no FFB in menus).
- **S2 Docked, S12 Landed, S20 OnFoot** — resting/on-foot; any motion here is noise. Keep only the already-mapped tactile confirmation pulses.
- **S3 station low-speed creep** — only baseline FA centering, no rumble.

---

# PART B — FFB background-effect patterns in the established sims

Patterns below are the canonical, published background haptics. Primary reference available on
the operator platform: the VPforce **TelemFFB** docs (CC-BY-4.0) at `docs.vpforce.eu/telemffb/`
(effects now organized as effects-* pages; the repo's `DCS-FFB-MAPPING.md` §2.4 cites the older
flat layout of the same content), plus MOZA's DCS/MSFS KB articles and the DCS Export Script API
(what DCS natively exposes). **FFB-Bridge** (Rohsam, MSFS2024/2020 + X-Plane; ffb-bridge.com) is
used as a second, current corroboration of the same force-model vocabulary.

## B.1 The effect primitive vocabulary
Established sims build every background haptic from a small set of force shapes, exactly matching
this bridge's SDK types `[constant, ramp, square, sine, triangle, sawtoothUp, sawtoothDown,
spring, damper, inertia, friction]` (repo `config/schema.py` maps these to MOZA `MainCtrl_Ffb*`
types):
- **Spring** — position-proportional centering; gain maps to a *stiffness*.
- **Constant / Ramp** — steady directional push/pull (a "feel", not a shake).
- **Periodic (sine/square/etc.)** — vibration/rumble at a frequency (the "shake" channel).
- **Damper / Inertia / Friction** — velocity/accel/constant-sliding resistance (the *heavy* channel).

Orientation: trace back to the body (longitudinal=X, lateral=Y, vertical=Z); the stick maps
pitch→Y-ish and roll→X-ish; overall shakes push on both.

## B.2 Pattern catalogue

### 1. Engine / rotor rumble (power-scaled)
Established: piston → RPM-paired intensity (low-RPM vs high-RPM levels, with a documented
*high-freq-feels-stronger* tip to set high-RPM intensity *lower*); jet → power-scaled intensity at
a base frequency; afterburner → rumble while lit, scaled by stage; heli rotor → rotor-RPM × blade
count. **(source: VPforce `effects-mechanical` — Jet/Propeller/Afterburner/Heli Rumble)**.
*Implementation:* low-frequency **sine/periodic** on the shake channel, intensity = f(throttle/power).

### 2. Air turbulence / buffeting (gusty random force)
Established: relative-wind telemetry high-pass-filtered; rapid shifts become **randomized force
impulses** on the stick ("gusty air"). Knobs: Gust Memory (rolling feel), Attack Speed
(sharpness), Sensitivity, Intensity — recommended start 70/40/50/30%. **(source: VPforce
`effects-aerodynamics` §Turbulence; FFB-Bridge "stall buffet … mach & overspeed buffets" &
"ground effects" corroborate)**. *Implementation:* randomized short **constant/ramp** impulses
signed by wind direction; a "Dynamic" buffet style is an irregular gusty shake that surges/ebbs
(VPforce `AoA/Stall Buffeting`, `effects-aerodynamics`).

### 3. Aerodynamic / speed-load factor (stiffness by airspeed)
Established: **spring gain mapped against an airspeed envelope** — the canonical DCS pedal curve:
first 25% of force accumulates 0→stall speed, remaining 75% stall→VNE (``VPforce advanced
spring & G-force curves``; MOZA KB). FFB-Bridge calls it "aerodynamic loading … press back
proportional to airspeed", separate pitch/roll gains ("Cable & pushrod" loads with speed and G;
"Powered yoke" gentler; FBW side-stick constant-feel). **(sources: VPforce spring curves; MOZA
KB DCS article; FFB-Bridge /force-model)**. *Implementation:* **spring**, coefficient = f(speed).

### 4. G-load / mass-feel (stick hardens under acceleration)
Established: DCS exposes 3-axis G in G units (`LoGetAccelerationUnits`), and community-verified
native modules (F-4E, F-5E, F-14) get "stick is harder to pull during Gs" (DCS forum FFB
implementation-list); VPforce renders it as **exponential G-curve** (default curvature **2.2** —
flattens onset, steepens toward max G) **or custom curve = force(G) × stick-deflection**, output
as % of the device's constant-force; FFB-Bridge does a **G-loaded centring spring** (base spring
stiffens with G). **(sources: VPforce `effects-inertial` §G-Force; DCS-FFB-MAPPING §2.2/2.3)**.
*Implementation:* **constant-force** magnitude ramped by surge/longitudinal G, on the pitch axis.

### 5. Deceleration braking push
Established: **on the ground**, deceleration g-push the stick *forward* (away from pilot),
capped/scaled/invertible, ground-only gate. **(source: VPforce `effects-inertial` §Deceleration;
FFB-Bridge brake-shudder)**. *Implementation:* **ramp/constant** on pitch, gate "grounded".

### 6. Stall buffet + stick-shaker
Established: (a) **AoA/Stall Buffeting** = intensity ramps buffet-onset-AoA→stall-AoA, scaled by
dynamic pressure rel. the aircraft's own stall speed; (b) **Stick Shaker** = *distinct*
high-frequency **square-wave** at an AoA threshold, separate from buffeting (source:
VPforce `effects-aerodynamics` §AoA/Stall Buffeting + `effects-mechanical` §Stick Shaker).
*Implementation:* buffeting = low-freq **sine**; shaker = high-freq **square**, threshold-gated.

### 7. ETL / VRS speed-band shudder (heli)
Established: ETL = shudder while airspeed in a start/stop band, **hardest mid-band** (~10-25 kt);
VRS = rumble armed below an airspeed threshold, ramping with sink rate. **(source: VPforce
`effects-aerodynamics` §ETL / §VRS)**. *Implementation:* band-gated **sine**; intensity peaks at
band center. — *This is the direct analog for ED's "approach/glide speed-band shimmer".*

### 8. Overspeed shake (supercruise-thrum analog)
Established: airframe shake ramping from a **start speed** toward max as speed builds beyond the
safe limit (Su-25T native DCS; VPforce `effects-aerodynamics` §Overspeed Shake; FFB-Bridge). 
*Implementation:* speed-threshold-gated **sine/square**, intensity ∝ speed past threshold. —
*Direct analog for both ED supercruise thrum (sustained) and SCO overcharge shake (escalating).*

### 9. Touchdown jolt / runway rumble (ground state)
Established: touchdown = single jolt scaled by landing G to a max-G ceiling (VPforce `inertial` +
MOZA); runway rumble = shake scaled to surface type + speed; gear bumps/nosewheel shimmy/brake
shudder (FFB-Bridge "The runway talks back"). *Implementation:* touchdown = one-shot **constant/
ramp** scaled by impact; runway = **sine**, intensity ∝ surface hardness × speed.

### 10. Mechanism motion vibration (moving parts)
Established: gear/flaps/canopy/speedbrake/spoiler/tailhook/wing-fold = **vibration while moving +
clunks at end of travel**; gear buffet grows with airspeed between low/high-speed bounds
(VPforce `effects-mechanical` §Gear Motion/Gear Buffet etc.). *Implementation:* **sine/square**
during travel; **constant** clunks at limits. — The repo already ports these 1:1 (hardpoints,
gear, scoop).

### 11. Low-hydraulic / system-failure heaviness — **the mass-lock analog**
Established: as hydraulic integrity falls, **damper + inertia + friction ramp from normal toward
configured high levels** → "heavy, sluggish controls" (VPforce `effects-mechanical`
§Low Hydraulic Pressure — DCS/BMS/MSFS). *Implementation:* raise **damper/inertia/friction**
condition values, state-gated. — *This is the canonical recipe for ED's **mass-locked**
heaviness: not a shake, but a loss of response.* The repo's existing `MassLocked → damper 0.25`
is exactly this, and should be widened to damper+inertia+friction arm.

---

# PART C — Recommended ED game-state → FFB binding

## C.0 Design rules (from Part B, applied to ED)
1. **Background vs gated vs event.** Background = sustained floor feel while in a state; gated =
   conditional continuous channel enabled only by a state/combination; event = one-shot transient
   (most of Part A's journal transitions are already mapped in `EffectMap.cs` / `edmoza.default.json`).
2. **Mass lock = heaviness, not rumble.** Use the low-hydraulic recipe (damper+inertia+friction),
   not a periodic — this is the "stick harder/heavier" cue the operator described.
3. **Supercruise = sustained thrum; SCO = escalating overspeed shake.** Both are periodic, gated
   on `F4`; SCO ramps harder and correlates with the heat channel.
4. **Atmosphere = turbulence** (randomized gust impulses), gated on the *inferred* in-atmosphere
   combination (A.1); **glide = distinct buffet** gated on `F2:12 Glide Mode`.
5. **Inertial feel** (G-pull on surge, drift on FA-off, gravity-well heaviness) rides the
   *memory-telemetry* channels — treat as the "aerodynamic/G" layer like DCS's export path.
6. **Silent states stay silent** (S1/S2/S12/S20) per DCS "no FFB in menu" behavior.

## C.1 Binding table (ED state → background effect)

Columns: **State** (from A.2) · **Background effect** · **Effect type** (vocabulary) · **Axis** ·
**Priority** (bkg=background always-on, gated=state-gated continuous, gate+event=state plus
transitional one-shot, off=silent). Magnitude/period are starting points to calibrate.

| State | Background effect | Type | Axis | Priority |
|---|---|---|---|---|
| S1 Menu/GalMap/pause | none — stick limp | — | — | **off** |
| S2 Docked / S12 Landed / S20 OnFoot | none (rest) | — | — | **off** |
| S3 Station creep | flight-assist centering only | spring | both | bkg |
| S4 **Normal-space ship flight** | flight-assist centering + **engine rumble ∝ throttle** | spring + sine(0.10–0.18, ~40 Hz) | both | bkg |
| S5 **Boost** | sustained G-pull + rumble (attack→plateau→decay) | ramp + sine | Y+both | **gated** (event: exists) |
| S6 **Supercruise cruise** | sustained **high-speed thrum** (light) | sine (0.10, ~35 Hz) | both | gated (`F4`) |
| S7 **SCO overcharge** | **escalating overspeed shake** ∝ speed + heat | square/sine (0.25→0.45) | both | **gated**, overrides S6 (`F4`+speed-high) |
| S8 **Hyperspace / witchspace** | long pull + center-drop (already mapped); optional tunnel rumble | ramp / constant | Y | gate+event (already mapped) |
| S9 FSD charging | spool-up rumble ramp → sustained buzz | ramp / sine | X | gated (`F17`) |
| S10 FSD cooldown | descending decay texture | sine→ramp | X | gated (`F18`) |
| S11 **Mass locked** | **heaviness: damper + inertia + friction** (low-hydraulic recipe) | damper+inertia+friction (Arm 0.25/0.2/0.15) | both | **gated** (`F16`), *suppresses S4 stiffness* |
| S13 Surface liftoff/hover | lift-pull + gravity-well heaviness (surge/vertical) | constant ∝ G | Y | gated (event: already mapped) |
| S14 **In-atmosphere flight** | **atmosphere turbulence** (randomized gust impulses) + ETL band | constant/ramp impulses (gust) + sine (band) | both | **gated** (inferred combo, A.1) |
| S15 Orbital-cruise approach | approach buzz / speed-band shimmer (ETL analog) | sine (0.15, band) | Y | gated (`ApproachBody`→`F2:12`) |
| S16 **Orbital glide** | **distinct glide buffet**: strong sustained vib + turbulence ramp | sine (0.3–0.45, ~30 Hz) + gust | both | **gated** (`F2:12 Glide Mode`), *overrides S15* |
| S17 **SRV on surface** | **surface-contact rumble ∝ speed** + heave-texture (terrain) | sine ∝ speed + short bursts on heave | both | gated (`F26`+`F21`) |
| S18 SRV drive-assist / handbrake / turret | handbrake→damped stop; turret→lighter; drive-assist→cruise hum | damper / sine | both | gated (`F12–15`) |
| S19 **Fighter / SLF** | light engine rumble ∝ thrust (lighter scaling than ship) | sine (0.08–0.14) | both | gated (`F25`) |
| S21 **Silent running** | **reduce** engine feel + subtle damped texture (quiet) | sine attenuation + friction | both | gated (`F10`) |
| S22 **Flight assist OFF** | **looser stick**: reduce centering spring, add drift | spring gain↓ (+ friction) | both | gated (`F5`) |
| S23 Scoop deployed / scooping | high-freq texture buzz (already mapped) | sine 0.18 | both | gated (`F9`/`F11`) |
| S24 Overheating | mid-freq continuous buzz (already mapped) | sine 0.30, ~period 150 | both | gated (`F20`) |
| S25 Low fuel | slow warning pulse (already mapped) | square 0.28, ~500 ms | both | gated (`F19`) |
| S26 Under attack / interdiction | aggressive periodic buzz / grabby sawtooth (already mapped) | square / sawtoothUp | both | gated (`F22/23`+events) |
| S27 Supercruise entry/exit | push-pull pair on X (already mapped) | constant ± | X | event |

## C.2 Gating / combination notes (translation-layer rules)
- **Mutual exclusivity & override chain** (single active background at a time, so the stick never
  stacks forces): `S7 SCO` **overrides** `S6 SC thrum` (or ramps on top of it); `S16 Glide`
  **overrides** `S15 approach`; `S11 MassLocked` **suppresses/replaces** the `S4` stiffness
  spring (heaviness replaces responsiveness — per DCS "don't stack spring with FFB" gotcha).
- **Priority ceiling:** background forces should sit low (≤ ~0.20 normalized, per repo default
  gain 0.5) so one-shot events (FSD pull 0.45, touchdown 0.35, hull impact 0.45) always cut through.
- **Silence gate:** gate every background off when S1/S2/S12/S20/S3-low-speed — matching DCS
  "no forces until loaded into an aircraft" (DCS-FFB-MAPPING §2.1) and "neutral spring while
  paused" (FFB-Bridge).
- **FA-off & silent-running** are modifier channels (spring down / engine down), not additive ones.

## C.3 Source index (citable)
- ED Status File (Flags/Flags2 incl. Glide Mode b12): doc.elitedangereuse.fr/Status%20File
- ED Player Journal — Travel (ApproachBody/LeaveBody/Supercruise/SupercruiseExit/StartJump/
  FSDJump/FSDTarget), Exploration (Scan AtmosphereType), Appendix: doc.elitedangereuse.fr/Travel,
  /Exploration, /Appendix; official Journal_Manual_v23.pdf (hosting.zaonce.net)
- VPforce TelemFFB docs (CC-BY-4.0): overview docs.vpforce.eu/telemffb; effects-aerodynamics
  (AoA/Stall Buffeting, ETL, VRS, Turbulence, Overspeed), effects-inertial (G-Force, Deceleration,
  Simulated Lateral), effects-mechanical (Engine/Rotor/Afterburner Rumble, Gear/Speedbrake Motion,
  Low Hydraulic Pressure, Damage), effects-ffb (damper/inertia/friction), effects-basic (spring
  modes/force trim)
- VPforce Rhino Manual (vpforce.eu/downloads/VPforce_Rhino_Manual.pdf) — G-force min/max range &
  sim support, per-effect config
- FFB-Bridge force model (MSFS2024/2020 + X-Plane): ffb-bridge.com /force-model — G-loaded centring
  spring, aerodynamic loading ∝ airspeed, runway rumble, stall buffet + stick shaker, engine/
  reverse-thrust rumble, control-system feel (manual/hydraulic/FBW)
- DCS Export Script API (LoGetAccelerationUnits G / LoGetAirSpeed / LoGetAngleOfAttack /
  LoGetMechInfo): wiki.hoggitworld.com/view/DCS_Export_Script
- DCS per-module FFB list: forum.dcs.world/topic/391372-force-feedback-implementation-list
- MOZA KB — DCS (70000684200) and MSFS (70000684199): telemetry FFB, airspeed/G/AoA channels, MCLS
- Repo companions: DCS-FFB-MAPPING.md (per-action recipe); config/schema.py (MOZA effect types);
  EffectMap.cs + edmoza.default.json (current mapping baselines)

## C.4 Open questions / gaps (honest)
1. **SCO has no clean Status signal** — the inferred detection (speed≫ceiling / BoostUsed / heat)
   must be validated by feel on hardware before trusting it as a gate (mirrors DCS-FFB-MAPPING §7.6).
2. **"In atmosphere" is inferred**, not flagged — depends on banked body `AtmosphereType` metadata;
   the first-flight calibration should confirm the threshold (altitude + lat/long) at which
   turbulence feels "right".
3. **Witchspace (`F30 fsdJump` / StartJump→FSDJump)** — bit 30's semantics are community-labeled;
   prefer the journal *window* over the bit for the transition feel.
4. **Memory-telemetry channels are proportional, unverified against real G** — keep the inertial
   background (S4/S5/S13/S14) low-gain and calibrate per DCS-FFB-MAPPING §5.3.