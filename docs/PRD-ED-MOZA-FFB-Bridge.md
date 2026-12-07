# Product Requirements Document
## Elite Dangerous → MOZA Force-Feedback Bridge ("ED-MOZA Bridge")

**Version:** 1.0
**Date:** 2026-10-11
**Author:** ED-MOZA FFB Bridge team, with research assistance
**Status:** Release v1.0 (Production)

---

## 1. Executive Summary

Elite Dangerous (ED) ships without native force-feedback support and exposes no in-game FFB API. The only ED telemetry is a set of local text/JSON files (the journal log and Status.json) that the game writes continuously. MOZA Racing ships an FFB-capable flight stick base (AB6/AB9) with a public, documented SDK that can drive real-time force-feedback effects.

This product is a software bridge that:
1. Watches ED's journal and Status.json files as the game runs.
2. Translates discrete game events (jumps, weapons fire, hull damage, overheating, mass lock, etc.) and continuous flight state into force-feedback commands.
3. Sends those commands to a MOZA flight base (AB6 / AB9) through the official MOZA Flight SDK, producing haptic/force feedback while piloting.

The project is intended to be **open source** from inception.

---

## 2. Scope

### 2.1 In Scope
- Monitoring ED journal events (one or more cores).
- Monitoring ED Status.json (Flags + shift state) for continuous and state-change feedback.
- Mapping game events/state to FFB effect profiles (constant, periodic, condition forces; envelope support).
- Communicating with MOZA flight bases (AB6, AB9) via the official MOZA Flight SDK.
- Device discovery, connection management, and lifecycle handling (open, close, sleep/wake, device loss).
- User configuration (mapping, gain/scaling, enable/disable per effect).
- Documentation, sample configs, and an open-source license.
- Testing tools that can validate FFB output without running the full game.

### 2.2 Out of Scope (Phase 1)
- Reverse-engineering or replicating ED's internal physics.
- Supporting ED relpacements/mods beyond the official client behavior.
- Supporting racing SDK / wheelbases (R-series) — flight bases only.
- Headless/server operation.
- Console platforms.

---

## 3. Target Users & Personas

| Persona | Description | Key needs |
|---|---|---|
| **Primary Pilot** | Primary user of the bridge (plays Elite Dangerous in VR with a MOZA AB6 + MHG stick + MTP/MTQ throttle; also flies MSFS/DCS). Wants FFB immersion: weapon recoil, boost pushback, damage judder, overheating vibration. | Reliable, low-latency FFB; no binding conflicts with the game; sensible default mapping; easy configuration. |
| **Open-source contributor** | Developer without MOZA hardware but with ED knowledge or vice versa. | Clear docs; mocked/testable code paths; no hardware required to run the unit-test suite. |
| **Reviewer / maintainer** | Wants code quality, license clarity, security review ability. | Clean architecture, minimal dependencies, documented build, no closed-source runtime beyond the vendor DLL. |

---

## 4. Goals & Non-Goals

### 4.1 Goals
- **G1 — FFB on in-flight events:** Deliver perceivable force-feedback for a defined set of ED events (see §9).
- **G2 — Low latency:** End-to-end latency from journal/Status write to FFB onset within [see §10.1] ms on typical hardware.
- **G3 — Non-interference:** Bridge must not cause ED to misbehave; must not block, reorder, or hide ED's input devices.
- **G4 — Configurable:** Users can enable/disable and tune every effect (gain, duration, axis, magnitude).
- **G5 — Safe lifecycle:** Graceful handling of device connect/disconnect, ED quit, suspend/resume.
- **G6 — Open source:** Full source, permissive license, buildable by third parties on Windows.

### 4.2 Non-Goals
- Full re-implementation of ED joystick FFB physics.
- Support for continuous aerodynamic load-modeling identical to MSFS (ED does not emit the analog telemetry for this).
- Mobile/console deployment.

---

## 5. Terminology

| Term | Meaning |
|---|---|
| **Journal** | Directory of per-session log files (`Journal*.log`) under `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`, each line a JSON object with an `event` field. |
| **Status.json** | A single file in the same directory, rewritten continuously (~1 Hz) with JSON representing ship status, including a `Flags` integer bitfield. |
| **FFB** | Force feedback — forces applied by the flight base to the stick. |
| **Effect block** | A registered effect slot on the base (index 1–80), addressed by commands. |
| **Effect type** | One of 11 supported effect categories (constant, ramp, square, sine, triangle, sawtooth up/down, spring, damper, inertia, friction). |
| **Gain** | Overall scaling (0–10000 in legacy projects; normalized range in this product) applied to all effect magnitudes. |
| **Hardware** | A MOZA flight base: AB6, AB9 (AY90/AY210 are yoke bases; see §8.3). |

---

## 6. Reference Data Sources & Provenance

### 6.1 Existing ED FFB Projects (reference for event selection only — not copied code)
- **EDForceFeedback** — bobhelander/EDForceFeedback (GitHub, MIT, C#/.NET, v4.5). Watches the ED log files; plays `.ffe` force files on DirectInput devices (MSFFB2, Saitek Cyborg 3D, Xbox One via XInput mod).
  - Reference for: event-name list, Status.json Flags bit meaning, gain scaling concept.
- **EDForceFeedbackXinput** — Fenris159/EDForceFeedbackXinput (fork; .NET Framework 4.8, x64, MIT). Uses **EliteAPI v5.0.8** for parsing; ships an `EVENT_REFERENCE.md` event map.
  - Reference for: exact journal event names, Status.json Flags bits, event-driven effect model.

> **Provenance note:** These projects inform *which events to listen for*. This product does not reuse their code directly; it builds a native/C-interop architecture on the MOZA Flight SDK (see §8).

### 6.2 MOZA Flight SDK (official)
- **Source:** `https://mozaracing.com/pages/sdk` → Flight SDK Download (`MOZA_Flight_SDK_1.0.0.4 - enUS.zip`, from `http://image.gudsen.vip/as23repository/`).
- **Package inspection (this spec):** 104 MB ZIP (the MOZA Flight SDK download), extracted to the local MOZA SDK directory.
- **Language:** C API (`include/moza/moza.h`) and C++ wrapper (`include/moza/moza.hpp`); per-base generated headers (`include/moza/device_as.hpp`, `include/moza/generated/device_as.generated.hpp`). **No C# binding in the Flight SDK.**
- **Builds:** x86 and x64, each with debug and release (`x64-release/bin/MOZA_SDK.dll`, `x64-release/lib/MOZA_SDK.lib`, cmake).
- **Runtime DLL:** `MOZA_SDK.dll` (must be distributed with a built artifact).
- **Docs shipped in package:**
  - `docs/MOZA_SDK_Developer_Guide.md`
  - `docs/MOZA_SDK_API_Reference.md`
  - `docs/Flight_Base_Force_Feedback_Command_Guide.md`
  - `docs/CHANGELOG.md`
- **Examples shipped:**
  - `examples/c_api_example.c`
  - `examples/cpp_wrapper_example.cpp`
- **Debug/Test tool:** `tools/SdkDebugTool/` (Qt-based) — useful for validating device enumeration and raw commands.

### 6.3 MOZA-SDK "Proprietary Data Stays Local"
MOZA's flight SDK explicitly states core flight data/control logic is processed in the user's software and the base acts as a command-response device. This is consistent with an open-source, journal-driven bridge and carries no data exfiltration requirement from the vendor.

---

## 7. Roles & Responsibilities (RACI — high level)

| Activity | Maintainer | Contributors | Users |
|---|---|---|---|
| Feature requirements | Lead | Input | — |
| Architecture & design | Lead | Input | — |
| Development | Lead | Contributors | — |
| Testing/QA | Lead | Contributors | Beta users |
| Documentation | Lead | Contributors | — |
| Issue triage | Lead | Contributors | Report |

---

## 8. Functional Requirements

### 8.1 System Overview (requirements only)
**FR-1:** The product SHALL be a desktop application (Windows) that monitors ED telemetry files and generates force-feedback on a connected MOZA flight base.
**FR-2:** The product SHALL NOT require any modification to, or injection into, the ED game client.
**FR-3:** The product SHALL operate concurrently with the ED client without interference under normal conditions.
**FR-4:** The product SHALL provide a user-visible configuration surface (CLI and/or GUI) for all tunable settings.
**FR-5:** The product SHALL be installable and runnable on Windows 10 and Windows 11 (x64; x86 optional).
**FR-6:** The product SHALL be distributed under an open-source license (see §13).

### 8.2 ED Telemetry Monitoring
**FR-7:** The product SHALL locate the ED telemetry directory per ED defaults:
`%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`.
**FR-8:** The product SHALL allow overriding the telemetry directory via configuration (for testing with fixture files).
**FR-9:** The product SHALL tail the current journal file and follow rotation to new journal files (new session).
**FR-10:** The product SHALL parse each journal line as JSON and expose the parsed event to the FFB engine.
**FR-11:** The product SHALL monitor `Status.json`, detecting writes/changes.
**FR-12:** The product SHALL parse the `Status.json` `Flags` bitfield and relevant numeric fields.
**FR-13:** The product SHALL track changes in The Flags bitfield and emit state-transition events (e.g., `Overheating:ON/OFF`, `MassLocked:ON/OFF`).
**FR-14:** The product SHALL tolerate malformed lines/files (skip invalid entries, log a warning, continue).
**FR-15:** The product SHALL NOT depend on the presence of an Internet connection or any external service.

### 8.3 MOZA Hardware & SDK Integration
**FR-16:** The product SHALL initialize the MOZA SDK successfully before attempting device discovery.
**FR-17:** The product SHALL enumerate connected MOZA devices and identify flight bases.
**FR-18:** The product SHALL support at minimum the **AB6** and **AB9** flight bases.
**FR-19:** The product MAY detect and report (but not be required to fully drive) AY90/AY210 yoke bases.
**FR-20:** The product SHALL open a connected flight base for command transmission.
**FR-21:** The product SHALL check the FFB-enabled parameter (`Main_CtrlFfbEnable`) and SHALL NOT enter real-time FFB updates while it is `0`.
**FR-22:** The product SHALL map effect references by index and SHALL manage the effect-block index space (valid 1–80).
**FR-23:** The product SHALL implement all commands defined in the Flight Base FFB Command Guide: `MainCtrl_FfbNewEffect`, `MainCtrl_FfbConstant`, `MainCtrl_FfbRamp`, `MainCtrl_FfbPeriodic`, `MainCtrl_FfbCondition`, `MainCtrl_FfbEnvelope`, `MainCtrl_FfbEffectOperation`, `MainCtrl_FfbControl`.
**FR-24:** The product SHALL query command metadata by name (per the SDK) so it works across SDK revisions that rename typed accessors.
**FR-25:** The product SHALL send effect-parameter commands only when parameters change or at a controlled update interval (avoid duplicate high-frequency sends).

### 8.4 Effect Lifecycle & Control
**FR-26:** The product SHALL register effect blocks for the effect types it uses.
**FR-27:** The product SHALL support one-shot effects (register, parameter-set, start, stop, optionally free).
**FR-28:** The product SHALL support continuous/loop effects that track live state (e.g., damper or periodic while overheating or in mass lock).
**FR-29:** The product SHALL support effect update (changing magnitude/period/duration in place by effect-block index).
**FR-30:** The product SHALL support global control: start (`1`), stop-all (`3`), reset/free-all (`2`), pause (`0`) preserving state.
**FR-31:** On application shutdown, game exit, device change, or `Main_CtrlFfbEnable` → 0, the product SHALL send `MainCtrl_FfbControl(3)` (stop all).
**FR-32:** The product SHALL re-initialize effects after a global reset that frees all indices.

---

## 9. Event → Force-Feedback Mapping Requirements

The following are **requirements** for what must be represented. Exact effect-type/pare-am/magnitude choices are configuration defaults, not design decisions.

### 9.1 Flag/State Transitions (Status.json)
The product SHALL support mapping each of these Flag bits (both ON and OFF, as configured):

| Bit | Flag | Suggested default intent |
|---|---|---|
| 0 | Docked | (subtle / none) |
| 1 | Landed | (subtle / none) |
| 2 | Gear | (gear actuation pulse) |
| 3 | Shields | (shield-related impulse on change) |
| 4 | Supercruise | (state-dependent force) |
| 5 | FlightAssist | (state hook) |
| 6 | Hardpoints | (deploy/retract pulse) |
| 7 | Winging | (state hook) |
| 8 | Lights | (none) |
| 9 | CargoScoop | (deploy/retract pulse) |
| 10 | SilentRunning | (state hook) |
| 11 | Scooping | (continuous feed feel while scooping) |
| 12 | SrvHandbrake | (state hook) |
| 13 | SrvTurret | (state hook) |
| 14 | SrvNearShip | (state hook) |
| 15 | SrvDriveAssist | (state hook) |
| 16 | MassLocked | (raised damper while on) |
| 17 | FsdCharging | (charge ramp/throb while on) |
| 18 | FsdCooldown | (cooldown vibration while on) |
| 19 | LowFuel | (low-fuel warning pulse/spike) |
| 20 | Overheating | (sustained vibration/damper while on) |

### 9.2 Journal Events
The product SHALL support mapping each of the following journal events:

**Travel / FSD:**
- `StartJump` — jump charge/initiation
- `FSDJump` — jump pulse on arrival
- `SupercruiseEntry` — entry pulse
- `SupercruiseExit` — exit pulse

**Combat:**
- `HullDamage` — judder/sine on damage (magnitude may scale by damage severity)
- `UnderAttack` — attack warning pulse
- `Interdicted` — interdiction pulse
- `Interdiction` / `EscapeInterdiction` — resolution pulses
- `Died` — heavy feedback
- `CockpitBreached` — heavy feedback

**Deployment / Docking / SRV / Fighter:**
- `LaunchSRV`, `DockSRV` — deploy/dock pulse
- `LaunchFighter`, `DockFighter` — deploy/dock pulse
- `DockingRequested` / `Granted` / `Denied` / `Cancelled` / `Timeout` — confirmation pulses
- `DockingDenied` (if present as distinct event)
- `FuelScoop` — scooping contact pulse
- `ApproachSettlement`, `ApproachBody` — approach feedback
- `Touchdown`, `Liftoff` — touchdown bump / liftoff release
- `Docked`, `Undocked` — docked/lock pulse variants

**Suppression requirement (FR-33):** The product SHALL avoid duplicate effects when a state is represented both by a journal event and a Status Flag (e.g., `Touchdown`/`Docked` vs Flag `Docked`). Defaults SHALL prefer one representation per effect to prevent doubling.

### 9.3 Continuous / State-Driven Forces (beyond legacy projects)
**FR-34:** The product MAY drive continuous forces from live numeric/state telemetry where a mapping is defined, e.g.:
- Sustained damper or periodic while `Overheating:ON` or `MassLocked:ON`.
- Constant/ramp feel while in `Supercruise`, `Scooping`, or `FsdCharging`.
- Increase in continuous effect magnitude proportionally as heating/charge rises if numeric inputs are available and parsed.
**FR-35:** Any continuous force SHALL have a defined release condition (OFF transition or a maximum duration).

### 9.4 Effect Scaling & Tuning
**FR-36:** The product SHALL expose a master **Gain** setting that scales all effect magnitudes.
**FR-37:** The product SHALL allow per-effect override of: **magnitude, duration (ms), axis (X/Y), direction, repeat/period, attack/fade (envelope), and enable/disable.**
**FR-38:** The product SHALL support at minimum effect types: **Constant, Sine (periodic), Ramp, Damper (condition), Spring (condition), Friction, Inertia**, envelopes, plus Square/Triangle/Sawtooth as available.
**FR-39:** The product SHALL map internal normalized magnitudes to the SDK's native integer magnitude ranges, and SHALL document that mapping.
**FR-40:** The product SHALL provide defaults that are safe (not startling/overpowering) on first run, with documented escalation.

### 8.5 GUI Configuration Surface (added 2026-09-22)
**FR-41:** The product SHALL provide a **Windows graphical user interface** for configuring the application, so the primary pilot can tune the FFB experience without editing configuration files by hand.
**FR-42:** The product SHALL present, in a single shared application shell, at least two views: **(a) a Configure view** (configuration editor) and **(b) a Diagnostics view** (the signal monitor / cause→effect / latency harness). The two views SHALL be part of one application, not separate programs.
**FR-43:** The Configure view SHALL expose every field in the configuration schema (§8 of the SDD): `masterGain`, telemetry directory, device settings, logging settings, and the per-effect `effects` array. For each effect the UI SHALL provide at minimum: enable toggle, effect-type selector, magnitude control, duration, axis, direction, and envelope (attack/fade).
**FR-44:** The Configure view SHALL validate all inputs against the schema with clear, human-readable error messages (per NFR-11), and SHALL support **save, reset-to-defaults, and import/export** of the configuration file.
**FR-45:** Where feasible, configuration changes SHALL apply without a full application restart (the effect engine reads per-effect config). Any change that cannot be hot-applied SHALL be clearly signaled to the user.
**FR-46:** The GUI SHALL be built on the project's selected .NET host stack (see SDD tech-stack decision) and SHALL run without a connected FFB base (the Diagnostics harness replay mode and Configure editing work with no hardware).

#### 8.5.1 UI (captured 2026-09-28 from the running app)

The two views of the shared shell (FR-42), as built and running:

![Configure view — configuration editor (FR-43/44)](assets/edmoza-configure-view.png)
***Configure view** — the configuration editor (FR-43/44): every schema field exposed as an editable control, with validation and save/reset/import/export (FR-44).*

![Diagnostics view — signal monitor / cause→effect / latency harness (FR-45 harness, M1-HARNESS)](assets/edmoza-diagnostics-view.png)
***Diagnostics view** — the signal monitor / cause→effect / latency harness: live engine state, counters, event log, latency, and per-path memory status.*

These screenshots are informational captures for the current build; they illustrate the FR-42 shell and the two FR-43/44 view surfaces but are not a binding UI spec (exact layout may change).

---

## 10. Non-Functional Requirements

### 10.1 Performance
**NFR-1:** End-to-end latency from journal/Status file write to FFB onset SHOULD be **≤ 100 ms** on a typical modern desktop (target ≤ 50 ms where achievable).
**NFR-2:** The product SHALL consume negligible CPU/UI time (< 1% typical) and negligible memory (< 100 MB working set).
**NFR-3:** FFB command send SHALL not block the telemetry reader; telemetry read SHALL not block FFB send.

### 10.2 Reliability & Safety
**NFR-4:** If ED or the bridge quits, the product SHALL attempt to stop all effects (`FfbControl(3)`) so the stick returns to a neutral state.
**NFR-5:** The product SHALL detect device disconnect and re-enumerate/reconnect without the user restarting the app; on loss SHALL stop FFB.
**NFR-6:** The product SHALL handle rapid repeated events (e.g., many `HullDamage` events in close succession) without corruption — via coalescing/latest-wins policy (define in spec).
**NFR-7:** The product SHALL NOT commit credentials/keys/tokens and SHALL have no network send path (data stays local).

### 10.3 Compatibility
**NFR-8:** Requires Windows 10/11 x64. x86 optional.
**NFR-9:** SHALL work whether the stick is bound directly to ED or not; SHALL NOT require hiding devices from ED (unlike DirectInput legacy workarounds) since the base is a separately-addressed device.
**NFR-10:** SHALL remain functional across ED client updates (file schema is stable in practice; tolerant parser per FR-14).

### 10.4 Operability
**NFR-11:** Configuration SHALL be human-editable (e.g., JSON/YAML) with schema validation and helpful error messages.
**NFR-12:** The product SHALL log to a rotating local log with levels (debug/info/warn/error).
**NFR-13:** On startup the product SHALL report: detected device, connected status, telemetry directory resolved, and count of active mappings.

---

## 11. Testing & Acceptance Criteria

### 11.1 Unit / Offline Tests (no hardware)
- **T1:** Parser correctly reads fixture journal files (valid, rotated, malformed lines) and emits expected events.
- **T2:** Status.json Flags diff produces correct ON/OFF transitions.
- **T3:** Configuration validation rejects invalid values and loads defaults when unset.
- **T4:** Effect-coalescing policy behaves as specified under burst input.

### 11.2 Hardware-Enabled Tests (integration, requires AB6/AB9)
- **T5:** Device enumeration finds the base.
- **T6:** FFB-enabled check gates real-time updates correctly.
- **T7:** Each supported effect type can be fired at a defined magnitude/duration and is perceivable/permitted.
- **T8:** No effect leaks (stick returns neutral) after: game quit, bridge quit, FfbControl(3), and device disconnect.

### 11.3 In-Game Acceptance (manual, pilot-driven)
- **A1:** FSD charge produces a distinct ramp; FSDJump produces a distinct pulse.
- **A2:** Recoil is felt on weapons fire (if bound; note ED may not journal per-shot weapons fire reliably — validation required, see §14 open question OQ-2).
- **A3:** Hull damage / under attack produces judder.
- **A4:** Overheating and mass-lock produce sustained feedback that releases cleanly.
- **A5:** Total end-to-end latency feels responsive (< ~100 ms).

---

## 12. Release Milestones

### M1 — Foundation & Parsers (no hardware)
- Project skeleton, license, CI, logging.
- Journal tail + parser; Status.json monitor + Flags diff.
- Fixture-based tests (T1–T4).
- CLI to print parsed events.

### M2 — SDK Integration (requires hardware)
- Integrate MOZA SDK; device discovery/open; effect registration & global control.
- Implement core commands + effect send (T5–T8).
- Manual test of at least one constant and one sine effect on hardware.

### M3 — First Working Bridge
- Wire parsed events → effect map → SDK; ship default mapping (config-driven).
- In-game acceptance pass A1–A5.
- Config schema doc + sample config file.

### M4 — Polish & Release
- GUI configuration (optional; CLI sufficient for M3).
- Full docs (README, mapping reference, FAQ, contrib guide).
- Package installer/portable; open repository + tag v1.0.

---

## 13. Licensing & Open-Source Plan

**PR-1:** SHALL be released under **MIT** (decided 2026-12-07 — see `LICENSE`). The license covers this project's original source only; third-party components are itemized in `THIRD-PARTY.md`.
**PR-2:** Third-party components (e.g., MOZA SDK DLL) are proprietary vendor artifacts; the product SHALL clearly document their licensing and bundling terms.
**PR-3:** Contribution guide, CODE_OF_CONDUCT, issue templates, and PR process SHALL be documented.
**PR-4:** The repo SHALL include the fixture telemetry files used by tests (or a documented method to obtain them) so tests run without the game.
**PR-5:** Documentation SHALL credit the reference projects (bobhelander/EDForceFeedback © 2019 MIT, Fenris159 fork MIT, Lunch/EDHaptics © 2026 MIT, Max Roberts/tux-ffb © GPL-3.0-only — research only, not adopted) and the MOZA Flight SDK. Where reference source is vendored, it sits unmodified under `proto/community/` with its own `LICENSE`; see `THIRD-PARTY.md` and `NOTICE`.

---

## 14. Open Questions (to resolve during development)

- **OQ-1:** Confirm whether ED journals individual weapons-fire events in a way suitable for per-shot recoil, or whether the FFB engine must key recoil off combat-action events / sustained-fire state instead. (May affect G1 weapon-recoil requirement.)
- **OQ-2:** Confirm exact numeric fields available in Status.json (e.g., fuel/heat/temperature levels) for proportional continuous forces, or whether only the Flag bits are reliable.
- **OQ-3:** Confirm whether the Flight SDK's C API is direct-P/Invoke-able from C# (affects Choice in §8 not yet a design decision) or requires a C++ host with a managed shim.
- **OQ-4:** Confirm supported effect types actually delivered by a real AB6/AB9 vs the published command guide (some devices may gate certain condition forces).
- **OQ-5:** **RESOLVED 2026-12-07 — MIT.** Third-party scopes itemized in `THIRD-PARTY.md`.
- **OQ-6:** Determine whether continuous per-axis dynamic condition-force binding (aileron/elevator, params 360/363) is desirable for advanced feel, and if so its configuration exposure.

---

## Appendix A — MOZA SDK File/Folder Map (as inspected)

```
MOZA_SDK/
├── docs/
│   ├── MOZA_SDK_Developer_Guide.md
│   ├── MOZA_SDK_API_Reference.md
│   ├── Flight_Base_Force_Feedback_Command_Guide.md
│   └── CHANGELOG.md
├── examples/
│   ├── c_api_example.c
│   └── cpp_wrapper_example.cpp
├── x64-debug/   x86-debug/   x64-release/   x86-release/
│   ├── include/moza/{moza.h, moza.hpp, device_as.hpp, generated/device_as.generated.hpp, private/...}
│   ├── bin/MOZA_SDK.dll
│   ├── lib/MOZA_SDK.lib, cmake/
│   └── tools/SdkDebugTool/  (Qt debug UI)
```

## Appendix B — Command Quick Reference (from Flight Guide)

| Purpose | Repository name | ID | Request fields |
|---|---|---|---|
| Register effect | `MainCtrl_FfbNewEffect` | 603 | type, index |
| Constant | `MainCtrl_FfbConstant` | 604 | index, magnitude, duration, enableAxis, dirX, dirY |
| Ramp | `MainCtrl_FfbRamp` | 605 | index, startLevel, endLevel, duration, axis, dir |
| Periodic | `MainCtrl_FfbPeriodic` | 606 | index, magnitude, offset, phase, period, duration, axis, dir |
| Condition | `MainCtrl_FfbCondition` | 607 | index, offset, coeff, saturation, deadband, duration, axis, dir |
| Envelope | `MainCtrl_FfbEnvelope` | 608 | index, attackLevel, fadeLevel, attackTime, fadeTime |
| Effect op | `MainCtrl_FfbEffectOperation` | 609 | index, operation(0 stop/1 start/2 free) |
| Global ctrl | `MainCtrl_FfbControl` | 610 | control(0 stop/1 start/2 reset/3 stop-all) |

**Effect type codes:** 0 None, 1 Constant, 2 Ramp, 3 Square, 4 Sine, 5 Triangle, 6 Sawtooth Up, 7 Sawtooth Down, 8 Spring, 9 Damper, 10 Inertia, 11 Friction.

**Related params:** `Main_CtrlFfbEnable`(312), `Main_DynamicConditionForceBind_Aileron`(360), `Main_DynamicConditionForceBind_Elevator`(363).

## Appendix C — Reference Links

- MOZA SDK page (hosts Flight SDK download): https://mozaracing.com/pages/sdk
- MOZA US product pages: AB6 https://us.mozaracing.com/products/ab6-bundle ; MTQ https://us.mozaracing.com/products/mtq-throttle ; MTP https://us.mozaracing.com/products/mtp-throttle
- ED reference project (bobhelander): https://github.com/bobhelander/EDForceFeedback
- Fenris159 fork: https://github.com/Fenris159/EDForceFeedbackXinput
- ED journal/Status file location (official): `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`
- (Local) extracted SDK: the MOZA Flight SDK directory (docs/, examples/, headers).