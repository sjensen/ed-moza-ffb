# Software Design Document
## Elite Dangerous → MOZA Force-Feedback Bridge ("ED-MOZA Bridge")

- **Version:** 1.0
- **Date:** 2026-10-11
- **Author:** ED-MOZA FFB Bridge team (tech agent)
- **Status:** Release v1.0 (Complete)
- **Supersedes / clarifies:** PRD v1.0 (§8/§9/§10/§11) and resolves PRD Open Question OQ-3.
- **Companion docs (sourced):** the MOZA Flight SDK package documentation + SDK bundle (docs/, examples/, headers).

This document defines the architecture, tech-stack decision, components, interfaces,
data flow, complete event→FFB mapping, concurrency model, device lifecycle, config
schema, and testing strategy for the bridge. Every MOZA SDK claim is grounded in the
shipped SDK package: `docs/MOZA_SDK_Developer_Guide.md`, `docs/MOZA_SDK_API_Reference.md`,
`docs/Flight_Base_Force_Feedback_Command_Guide.md`, `include/moza/moza.h`,
`include/moza/generated/device_as.generated.hpp`, and `examples/c_api_example.c`.

---

## 1. Architecture Overview

### 1.1 System Context

```
                    ┌──────────────────────────────────────────────────────────────┐
                    │                    Elite Dangerous (ED)                        │
                    │   writes telemetry files (game-side, no mod / no injection)   │
                    └───────┬───────────────────────────────────────────────┬───────┘
                            │ writes (1..N)                     writes (~1 Hz)│
                            ▼                                             ▼
                    ┌──────────────────┐                     ┌──────────────────┐
                    │  Journal*.log    │                     │  Status.json     │
                    │  (per session,   │                     │  (Flags bitfield │
                    │   JSON-per-line) │                     │   + numeric fd)  │
                    └────────┬─────────┘                     └────────┬─────────┘
                             │  tail + rotation                        │  poll / mtime
                             ▼                                         ▼
   ┌───────────────────────────────────────────────────────────────────────────────────┐
   │                         ED-MOZA Bridge (Windows x64)                               │
   │                                                                                   │
   │  ┌──────────────┐   events   ┌──────────────┐   effects   ┌──────────────┐        │
   │  │ Telemetry    │──────────▶ │ Event Bus    │───────────▶ │ FFB Effect   │        │
   │  │ Reader       │            │ (pipeline)   │             │ Engine       │        │
   │  └──────────────┘            └──────────────┘             └──────┬───────┘        │
   │                                                            │ SDK-level effect/   │
   │                                                            │ param updates       │
   │                                                            ▼                     │
   │  ┌──────────────┐  Moza_* calls   ┌──────────────────┐        ┌──────────────┐    │
   │  │ MozaSdk      │───────────────▶ │ MOZA_SDK.dll     │──HID──▶│ MOZA AB6/AB9 │    │
   │  │ Adapter      │ (C API bound)   │ (vendor, FFB cmd)│        │ (stick)      │    │
   │  └──────────────┘                 └──────────────────┘        └──────────────┘    │
   │  ┌──────────────┐   ┌──────────────┐   ┌──────────────┐                            │
   │  │ ConfigLoader │   │ Logger       │   │ DeviceMgr     │                            │
   │  └──────────────┘   └──────────────┘   └──────────────┘                            │
   └───────────────────────────────────────────────────────────────────────────────────┘
```

- **ED** is an existing, unmodified game. It only ever *writes* telemetry files (FR-2, FR-3).
- The **Bridge** is a standalone Windows desktop process that *reads* those files and *drives*
  the MOZA flight base through the vendor `MOZA_SDK.dll`. The base is a separately-addressed
  device, so the bridge never hides or reorders ED's input devices (NFR-9).
- **MOZA base** is a command-response device (FFB command family); the bridge holds the
  flight-control logic and sends effect commands (PRD §6.3).

### 1.2 Component Decomposition

| Component            | Role                                                        | Key responsibilities                                              |
|----------------------|-------------------------------------------------------------|--------------------------------------------------------------------|
| **TelemetryReader**  | Persistence watcher                                         | Tail active `Journal*.log`, follow rotation; poll `Status.json`; detect ED quit. Emits raw parsed records to the bus. |
| **EventBus**         | Decoupled pipeline                                          | Thread-safe channel reader→engine; zero-copy handoff; coalescing keyed on logical effect. |
| **FFB Effect Engine**| Rules / effect computation                                  | Translate bus events to effect descriptors; manage effect-block index space; continuous-state tracking; gain/per-effect scaling. |
| **MozaSdkAdapter**   | HTTP-free device I/O boundary                               | Owns `MOZA_SDK.dll` binding; init/shutdown, enumerate/open/close, command-by-name lookup, send sync/async, param get/set, event callback. |
| **DeviceMgr**        | Lifecycle owner                                            | Tracks connect/disconnect, re-enumeration, FFB-enable gate, emits lifecycle states. |
| **ConfigLoader**     | Configuration surface                                      | JSON load / validate / merge defaults; typed access.             |
| **Logger**           | Observability                                              | Rotating local log, levels (debug/info/warn/error), event trace.  |

Execution is **two worker threads** (reader + engine) plus the vendor SDK's callback thread
(see §6). The main thread owns startup, config, and lifecycle orchestration.

---

## 2. Tech-Stack Choice & Rationale (RESOLVES OQ-3)

### 2.1 The Decision

**Recommendation: Option A — C#/.NET for the host application, with EliteAPI for ED
telemetry parsing and P/Invoke bindings to `MOZA_SDK.dll` for device I/O.**

The SDK ships **no C# binding** (PRD §6.2: C API + C++ wrapper only). This is by design,
not a gap: the Developer Guide expressly recommends the C API for "ABI-stable integration
layers" and "language bindings" (Developer Guide §5.1). Therefore P/Invoke onto the C API
is the *supported* cross-language path, not a workaround.

### 2.2 Requirements driving the choice

| Driver                      | Requirement                                              | Why it favors A (C#) or B (C++)                          |
|-----------------------------|----------------------------------------------------------|-----------------------------------------------------------|
| ED parsing (largest risk)   | FR-7..FR-15, T1, T2                                       | **A**. EliteAPI is maintained, battle-tested against real ED files, and already used by the ED reference projects (PRD §6.1). Removes the largest correctness risk for free. |
| Open-source contributor      | PR-1..PR-5, personas                                      | **A**. Lower barrier to entry, testable headless, rich ecosystem. |
| Low latency ≤100ms (≤50ms)  | NFR-1, A5                                                 | Neutral. P/Invoke adds ~10–50 µs per call, far under budget; continuous forces are update-rate-bound, not per-event-bound. |
| SDK command correctness      | FR-21..FR-25, T6, T7                                      | **B edge**. The C++ typed accessors (`cmdMainCtrlFfbConstant()` etc.) are nicer, but the C API exposes the same commands by ID/name with a documented field order. A is viable; isolate all raw marshaling behind the adapter. |
| SDK P/Invoke feasibility     | OQ-3 (PRD §14) — resolved here                            | **A**. C API uses packed structs (`#pragma pack`) + `MOZA_VALUE` variant, all P/Invoke-friendly. No unions with trailing alignment pitfalls beyond what we enumerate. |

### 2.3 Rationale (why not pure C++)

- Pure C++ (option B) would force us to hand-roll or vendor a tolerant ED journal/JSON
  parser and file-watching — the exact thing EliteAPI already does well. Parser bugs are a
  top acceptance risk because a single malformed line must not stall the pipeline (FR-14).
- The generated C++ wrapper's convenience (RAII handle auto-close, typed requests) is real
  but not decisive: we already route all command access through `Moza_DeviceCommandGetInfoByName`
  + `Moza_DeviceCommandSend[Sync]` (FR-24, survives accessor renames), which is C-API-native.
- `.NET` is a first-class Windows desktop runtime (FR-5, Win10/11 x64); the FFB engine and
  lifecycle are easier to unit test with the standard xUnit toolchain.

### 2.4 Mitigations (Option A risk control)

1. **Isolate the native boundary.** All `Moza_*` symbol access lives in `MozaSdkAdapter`;
   one module, reviewed once. Variant/struct marshaling is explicit and unit-tested against
   the SDK's documented field order (Command Guide §5, generated header).
2. **Resolve commands/params by name** (`Moza_DeviceCommandGetInfoByName`,
   `Moza_DeviceParameterGetInfoByName`) at startup and cache the IDs (Developer Guide §6.5,
   FR-24). Never hard-code a removed numeric ID as the sole path.
3. **Keep a compile-time C++ probe (optional, M2)** that prints the SDK's typed request
   layouts / command list via `ApiDebugTool.exe` parity, so the C# marshaling stays honest
   to the real device protocol if a vendor revision shifts field order.
4. Runtime DLL `MOZA_SDK.dll` is bundled and documented as proprietary vendor artifact
   (PR-2). `.NET` version pinned and self-contained where possible.

### 2.5 Language / toolchain summary

| Concern            | Choice                                                                     |
|--------------------|---------------------------------------------------------------------------|
| Language           | C# (host engine), small native shim omitted — P/Invoke straight to C API  |
| Build              | .NET (x64), MSBuild / Gradle-agnostic, CI on Windows                       |
| ED parsing         | **EliteAPI** (MIT) — journal events + Status.json Flags + numeric fields   |
| JSON for config    | System.Text.Json (std) or EliteAPI's own                                   |
| Logging            | Structured JSON lines via `Logger`; rotating file                          |
| Native binding     | JNA/P/Invoke declarations over `Moza_*.dll` C ABI                          |
| Test               | xUnit (unit/fixture), CTest-free; hardware tests gated behind an env flag  |
| UI framework       | **Avalonia UI** (XAML, C#/.NET) — resolves FR-41..46                       |

> **UI framework decision (2026-09-22, resolves UI stack):** The Configure + Diagnostics
> views (FR-42) are built with **Avalonia UI**, not WPF. Rationale: WPF targets
> `net8.0-windows` + the Windows Desktop workload, which **cannot be built or verified in
> the WSL/Linux build environment** used for autonomous development. Avalonia is
> XAML-based (WPF-like authoring model, SDD-consistent C#/.NET), **builds + unit-tests on
> Linux/WSL**, and deploys as a **native Windows desktop app** — satisfying FR-5 (Win10/11
> x64) and FR-46 (runs without a connected base). One shared shell hosts both views.
>
> **UI captures (2026-09-28):** screenshots of the running Configure view and Diagnostics view are in the PRD §8.5.1 (built from this design) — see the PRD for the visual.

---

## 3. Core Components

### 3.1 TelemetryReader

- Locates ED telemetry dir: `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`
  (FR-7), overridable via config (FR-8).
- **Journal:** opens the newest `Journal*.log`, reads from end (tail), follows appended lines,
  and **follows rotation** to a new `Journal*.log` (new session) (FR-9). Each line parsed as
  JSON; malformed lines are counted, logged at warn, and skipped (FR-14, NFR-10).
- **Status.json:** event-driven ingest (t_277c3858) — watched via FileSystemWatcher so
  a write raises ingest immediately; a fixed internal 200ms poll remains as a
  reliability fallback (FR-11). Parses `Flags` bitfield + numeric fields
  (FR-12). Emits **Flag transition** records (bit ON/OFF) only when a bit's value changes
  (FR-13), and emits numeric telemetry snapshots (heat, FSD charge, fuel) for proportional
  continuous forces where available (OQ-2 / FR-34).
- Emits: `JournalEvent(id, name, jsonPayload, wallTs)` and `StatusDelta(bit, old, new, ts)`
  and `StatusSnapshot(numerics, ts)`.
- **ED-quit detection:** journal stops advancing AND Status.json mtime stops (grace period,
  e.g. 5 s idle) → emits `Lifecycle(EdQuit)` (FR-31, NFR-4).

### 3.2 EventBus (pipeline)

- Thread-safe, bounded channel between reader thread and engine thread (NFR-3: reader must
  not block engine, engine must not block reader).
- Records carry a **coalesce key** (logical effect id). On overflow / burst, the engine
  applies **latest-wins** per key (NFR-6) — e.g., a rapid burst of `HullDamage` collapses to
  the latest, keeping the stick from thrash.
- Designed for 100k+ events/sec peak; typical ED load is <1 kHz, so headroom is ample.

### 3.3 FFB Effect Engine

- Consumes bus records, consults the mapping table (§5) + per-effect config, and emits
  SDK-level *effect commands* for the adapter to send.
- **Effect registry:** maintains logical effect → effect-block index (1–80) mapping and a
  free-index allocator (FR-22, FR-26).
- **One-shot vs continuous:** one-shots register/param/start, auto-stop at duration; continuous
  effects track live state and are updated at a controlled interval, and require an explicit
  release condition (OFF transition or max-duration) (FR-28, FR-35).
- **Update coalescing:** sends effect-parameter commands only when parameters change or at a
  controlled interval (FR-25) to avoid duplicate high-frequency sends.
- **Scaling:** master Gain multiplies every magnitude (FR-36); per-effect overrides for
  magnitude/duration/axis/dir/envelope/enable (FR-37). Normalized internal magnitudes map to
  the SDK's native int ranges (§4.8).
- **Suppression:** dedupes a state represented by both a journal event and a Status Flag —
  defaults prefer one representation (FR-33).

### 3.4 MozaSdkAdapter

- Single module owning the `MOZA_SDK.dll` native interface. Covers: `Moza_Initialize`,
  enumeration, `Moza_DeviceOpen/Close`, hold an open handle, resolve commands/params by name,
  `Moza_DeviceCommandSend[Sync]`, `Moza_DeviceParameterGetValueSync/SetValueSync`, and the
  global event/log callback (Developer Guide §7, §13).
- Translates `MOZA_ERRNO` → typed result/exception (error handling §7).
- Offers FFB-specific convenience: `registerEffect(type,index)`, `sendConstant(...)`,
  `sendPeriodic(...)`, `setCondition(...)`, `sendEnvelope(...)`, `effectOperation(index,op)`,
  `control(ctrl)`, `readFfbEnable()`.
- Command lookup by name + cached ID (FR-24) with a fallback to numeric IDs as a documented
  last resort.

### 3.5 ConfigLoader

- JSON schema (documented in §8); validation with helpful messages (NFR-11); typed accessor;
  merge defaults for any unset field (T3). Overrides ED dir for fixtures (FR-8).

### 3.6 Logger

- Rotating local log (NFR-12), levels debug/info/warn/error. Startup line reports: device
  detected, connected status, resolved telemetry dir, active mapping count (NFR-13).
- Also forwards nothing externally; **no network send path** (NFR-7).

---

## 4. Data Flow & Interfaces

### 4.1 End-to-end flow

```
Journal*.log / Status.json
   → TelemetryReader (tail / poll) ── JSON parse ──┐
                                                  ▼
                                EventBus(pipeline)  ── coalesce key
                                                  ▼
                       FFB Effect Engine (mapping + registry + scaling)
                                                  ▼
                              effect commands (typified)
                                                  ▼
                       MozaSdkAdapter ── Moza_DeviceCommand* ──▶ MOZA_SDK.dll ──▶ AB6
```

### 4.2 Interface: TelemetryReader → EventBus

```text
enqueue(JournalEvent { eventName: string; payload: Blob/json; wallTs: int64 })
enqueue(StatusDelta  { bit: int; oldValue: bool; newValue: bool; ts: int64 })
enqueue(StatusSnapshot{ numerics: map<string, double>; ts: int64 })
enqueue(Lifecycle    { kind: EdStart|EdQuit|TelemetryLost })
```

### 4.3 Interface: EventBus → FFB Effect Engine

```text
poll/await(timeout) → batch of records for the engine
ack(key)            → engine consumed; latest-wins per key
```

### 4.4 Interface: FFB Effect Engine → MozaSdkAdapter (effect-level)

```text
startEffect(logicalId, type: EffectType, params: EffectParams, env?: Envelope)
updateEffect(logicalId, params: EffectParams)      // in-place by block index
stopEffect(logicalId)                              // operation=Stop
freeEffect(logicalId)                              // operation=Free
flushContinuous()                                  // controlled-interval continuous state
```

Where `EffectParams` is a discriminated union over the command payloads the SDK defines
(Command Guide §5): constant `{magnitude,duration,enableAxis,dirX,dirY}`, ramp
`{startLevel,endLevel,duration,axis,dirX,dirY}`, periodic
`{magnitude,offset,phase,period,duration,axis,dirX,dirY}`, condition
`{centerPointOffset,positiveCoefficient,negativeCoefficient,positiveSaturation,
negativeSaturation,deadBand,duration,axis,dirX,dirY}`, envelope
`{attackLevel,fadeLevel,attackTime,fadeTime}`.

### 4.5 Interface: MozaSdkAdapter → MOZA_SDK.dll (C ABI)

Maps each effect command onto the SDK command family, resolved by name at startup:

| Logical op          | SDK command (repo name / id)      | Request fields (SDK order)                                   |
|---------------------|-----------------------------------|--------------------------------------------------------------|
| registerEffect      | `MainCtrl_FfbNewEffect` / 603     | `type, index` (1–80, or omit for auto-alloc → returns 1–80) |
| sendConstant        | `MainCtrl_FfbConstant` / 604      | `effectBlockIndex, magnitude(int16), duration(ms,uint16), enableAxis, directionX, directionY` |
| sendRamp            | `MainCtrl_FfbRamp` / 605          | `index, startLevel, endLevel, duration, enableAxis, dirX, dirY` |
| sendPeriodic        | `MainCtrl_FfbPeriodic` / 606      | `index, magnitude(int16), offset, phase, period, duration, enableAxis, dirX, dirY` |
| setCondition        | `MainCtrl_FfbCondition` / 607     | `index, parameterBlockOffset, centerPointOffset, posCoeff, negCoeff, posSat, negSat, deadBand, duration, enableAxis, dirX, dirY` |
| sendEnvelope        | `MainCtrl_FfbEnvelope` / 608      | `index, attackLevel, fadeLevel, attackTim, fadeTime` |
| effectOperation     | `MainCtrl_FfbEffectOperation`/609 | `effectBlockIndex, operation(0=Stop,1=Start,2=Free)`        |
| control             | `MainCtrl_FfbControl` / 610       | `control(0=stop-calc,1=start-calc,2=reset/free-all,3=stop-all)` |

Enums verified from `generated/device_as.generated.hpp` (EffectType 0..11; Operation Stop/Start/Free)
and Command Guide §3/§6. Related params: `Main_CtrlFfbEnable`=312, `Main_DynamicConditionForceBind_Aileron`=360,
`Main_DynamicConditionForceBind_Elevator`=363 (Command Guide §2).

### 4.6 Interface: DeviceMgr → Adapter events

SDK delivers events via `MOZA_SetEventCallback` (Developer Guide §13). Adapter copies out
pointers (valid only during callback) and forwards typed events:

```
onDeviceConnected(deviceId) / onDeviceDisconnected(deviceId)
onParameterValueChanged(parameterId, name, value)   // e.g. Main_CtrlFfbEnable
onCommandReplied / onCommandErrorOccurred
```

### 4.7 Interface: DeviceMgr → Engine lifecycle

```text
onDeviceReady()   → engine may start effects (post FFB-enable gate)
onDeviceLost()    → engine suspends all effects, adapter sends FfbControl(3)
onEdQuit()        → engine stops all, adapter sends FfbControl(3)
onConfigReload()  → re-apply gain/per-effect changes live
```

### 4.8 Normalized → SDK magnitude mapping (FR-39)

- Internally all magnitudes are normalized `m ∈ [0,1]`.
- SDK magnitude for Constant/Periodic is `int16`; legacy gain scale is 0–10000 (PRD §5).
  Map `m` to an **unsigned magnitude = round(m · 10000)**, clamped to `[0, 10000]` — safely
  inside int16 range and matching MOZA tooling conventions.
- Direction: `directionX/directionY` are **angle·100 (uint16)** degrees. Axis selection uses
  the `enableAxis` bits: X, Y, and DirectionEnable (Command Guide §5.1 →
  `MainCtrlFfbConstantRequestEnableAxis{field0,field1,field2}`).
- Duration `uint16` ms (0..65535). Envelope attack/fade are `uint32` ms (generated header).
- Document this mapping verbatim in the implementation's README (FR-39).

---

## 5. Complete Event → FFB Effect Mapping

Magnitude `M` is normalized 0–1 before §4.8 scaling. `Dur` in ms. `Axis` = X / Y / Both.
Defaults are **safe / not startling** on first run (FR-40). Values are config-overridable
(§8) — the table is the *default mapping*, per PRD §9 preamble.

### 5.1 Status.json Flag → Effect (ON/OFF transitions)

| Bit | Flag            | State | Effect type        | Axis | M    | Dur   | Notes                                        |
|-----|-----------------|-------|--------------------|------|------|-------|----------------------------------------------|
| 0   | Docked          | ON    | (none / subtle)    | —    | —    | —     | Default none; journal `Docked` preferred (FR-33). |
| 1   | Landed          | ON    | (none)             | —    | —    | —     | Landing cue is journal `Touchdown`.          |
| 2   | Gear            | ON    | Square (pulse)     | Y    | 0.35 | 120   | gear actuation pulse                        |
| 3   | Shields         | ON    | Constant (impulse) | X    | 0.30 | 100   | shield-up impulse; OFF → none               |
| 4   | Supercruise     | ON    | Constant (sustain) | Y    | 0.12 | ∞*    | state-dependent force while on (FR-34).     |
| 5   | FlightAssist    | —     | (hook only)        | —    | —    | —     | state hook, no effect default               |
| 6   | Hardpoints      | ON    | Square (deploy)    | X    | 0.40 | 150   | deploy pulse                               |
| 6   | Hardpoints      | OFF   | Constant (retract) | X    | 0.25 | 120   | retract pulse                              |
| 7   | Winging         | —     | (hook only)        | —    | —    | —     |                                                  |
| 8   | Lights          | —     | (none)             | —    | —    | —     |                                                  |
| 9   | CargoScoop      | ON    | Square (deploy)    | Y    | 0.30 | 150   | deploy pulse                               |
| 9   | CargoScoop      | OFF   | Constant (retract) | Y    | 0.20 | 120   | retract pulse                              |
| 10  | SilentRunning   | —     | (hook only)        | —    | —    | —     | optional subtle rumble if enabled           |
| 11  | Scooping        | ON    | Periodic (low)     | Both | 0.15 | ∞*    | continuous feed feel while on; OFF releases |
| 12  | SrvHandbrake    | —     | (hook only)        | —    | —    | —     |                                                  |
| 13  | SrvTurret       | —     | (hook only)        | —    | —    | —     |                                                  |
| 14  | SrvNearShip     | —     | (hook only)        | —    | —    | —     |                                                  |
| 15  | SrvDriveAssist  | —     | (hook only)        | —    | —    | —     |                                                  |
| 16  | MassLocked      | ON    | Condition (damper) | Both | 0.35 | ∞*    | raised damper while on; OFF releases (FR-34/35) |
| 17  | FsdCharging     | ON    | Ramp (throb)       | X    | 0.40 | ∞*    | charge ramp while on, M scales w/ FSDCharge if numeric (FR-34) |
| 18  | FsdCooldown     | ON    | Periodic (med)     | X    | 0.35 | ∞*    | cooldown vibration; OFF releases            |
| 19  | LowFuel         | ON    | Square (spike)     | Y    | 0.50 | 200   | low-fuel warning pulse                      |
| 20  | Overheating     | ON    | Periodic (med-hi)  | Both | 0.45 | ∞*    | sustained vibration; M scales w/ Heat if numeric (FR-34) |

`∞*` = continuous loop effect with an explicit release (OFF transition or max-duration cap).
Every continuous row **SHALL** have a release handler (FR-35, NFR-5): the OFF transition of
the same bit stops/frees the block.

**Flag suppression (FR-33):** bits 0 (Docked) and 1 (Landed) default to effect-free because the
journal emits richer `Docked`/`Touchdown`/`Landed` one-shots; this avoids doubling.

### 5.2 Journal Events → Effect (one-shot unless noted)

**Travel / FSD**

| Event              | Effect type        | Axis | M    | Dur   | Notes                                     |
|--------------------|--------------------|------|------|-------|-------------------------------------------|
| `StartJump`        | Ramp               | X    | 0.45 | 800   | jump charge / initiation ramp             |
| `FSDJump`          | Sine (pulse)       | X    | 0.55 | 400   | jump arrival pulse                        |
| `SupercruiseEntry` | Constant (pulse)   | X    | 0.40 | 250   | entry pulse                               |
| `SupercruiseExit`  | Constant (pulse)   | X    | 0.40 | 250   | exit pulse                                |

**Combat**

| Event                  | Effect type        | Axis | M    | Dur   | Notes                                          |
|------------------------|--------------------|------|------|-------|------------------------------------------------|
| `HullDamage`           | Sine (judder)      | Both | 0.50 | 300   | damage judder; coalesced latest-wins (NFR-6)   |
| `UnderAttack`          | Square (alert)     | Y    | 0.60 | 400   | attack warning pulse                          |
| `Interdicted`          | Sine (pulse)       | X    | 0.50 | 400   | interdiction pulse                            |
| `Interdiction`         | Sine (pulse)       | X    | 0.50 | 400   | resolution pulse                              |
| `EscapeInterdiction`   | Sine (pulse)       | X    | 0.55 | 500   | escape resolution pulse                       |
| `Died`                 | Condition (damper) | Both | 0.90 | 1200  | heavy feedback                                |
| `CockpitBreached`      | Condition (damper) | Both | 0.85 | 1000  | heavy feedback                                |

**Deployment / Docking / SRV / Fighter**

| Event                      | Effect type          | Axis | M    | Dur   | Notes                                     |
|----------------------------|----------------------|------|------|-------|-------------------------------------------|
| `LaunchSRV`                | Constant (pulse)     | Y    | 0.35 | 200   | deploy pulse                              |
| `DockSRV`                  | Constant (pulse)     | Y    | 0.35 | 200   | dock pulse                                |
| `LaunchFighter`            | Constant (pulse)     | Y    | 0.35 | 200   | deploy pulse                              |
| `DockFighter`              | Constant (pulse)     | Y    | 0.35 | 200   | dock pulse                                |
| `DockingRequested`         | Constant (pulse)     | X    | 0.20 | 150   | confirmation pulse                        |
| `DockingGranted`           | Sine (pulse)         | X    | 0.40 | 250   | grant pulse                               |
| `DockingDenied`            | Square (alert)       | Y    | 0.45 | 300   | denial alert                              |
| `DockingCancelled`         | Constant (pulse)     | X    | 0.25 | 150   | cancel pulse                              |
| `DockingTimeout`           | Constant (pulse)     | X    | 0.30 | 200   | timeout pulse                             |
| `FuelScoop`                | Constant (pulse)     | Y    | 0.25 | 150   | scooping contact pulse (one-shot kick)    |
| `ApproachSettlement`       | Ramp (approach)      | X    | 0.30 | 500   | approach feedback                         |
| `ApproachBody`             | Ramp (approach)      | X    | 0.30 | 500   | approach feedback                         |
| `Touchdown`                | Constant (bump)      | Y    | 0.50 | 180   | touchdown bump                            |
| `Liftoff`                  | Ramp (release)       | Y    | 0.30 | 300   | liftoff release                           |
| `Docked`                   | Square (lock)        | Y    | 0.35 | 200   | docked/lock pulse (ShipLanding recipe)    |
| `Undocked`                 | Square (lock)        | Y    | 0.30 | 250   | undock pulse                              |
| `SystemsShutdown`          | Constant (pulse)     | Both | 0.40 | 400   | in-game systems power-down (Thargoid shutdown field / weapon kill) — SystemShutdown recipe (t_25373a37) |

**MOZA-mirror recipes (t_25373a37)** — MOZA's native ED module (9 checkbox
effects) surfaced 4 events we did not map distinctly. Each is delivered as a
named, configurable recipe in `Recipes.cs` (driver-visible) wired to its cause:

| Recipe name    | Cause(s)                  | Source      | Feel                                 |
|----------------|---------------------------|-------------|--------------------------------------|
| `OrbitalCruise`| `ApproachBody`            | journal §5.2 | near-planet supercruise approach shimmy |
| `SystemShutdown`| `SystemsShutdown`        | journal §5.2 | in-game systems power-down (Thargoid shutdown field / weapon kill) |
| `ShipLanding`   | `Docked`, `Touchdown`     | journal §5.2 | landing / dock lock cue |
| `FsdShutdown`   | `FsdCooldown` flag ON/OFF | §5.1 bit 18 | FSD cooldown/shutdown vibration, released on OFF |

> **NOTE on System Shutdown wiring (t_25373a37, judge r1):** ED's journal has
> two distinct "shutdown" events. The plain `Shutdown` event marks the CLEAN
> GAME-CLIENT teardown (exit-to-menu / game close). The SessionBoundarySuppressor
> (t_db04bb99) absorbs it and the trailing teardown burst by design — binding an
> effect to it would be dead in the live/replay path, and it is deliberately left
> unmapped. The SystemShutdown recipe is instead wired to the `SystemsShutdown`
> journal event — the REAL in-game power-down moment (a Thargoid shutdown field
> or weapon kill cutting the ship's systems) — which the suppressor does NOT
> absorb, so a distinct tactile cue genuinely reaches the pilot when their ship
> systems go down mid-game.

Configuration (type/magnitude/duration) is keyed on the cause (source), so each
mirror event is reconfigurable from the Configure UI exactly like every other
action.

### 5.3 Continuous / proportional drives (FR-34, FR-35)

| Driver source        | Effect      | Behavior                                                     |
|----------------------|-------------|--------------------------------------------------------------|
| Overheating flag ON  | Periodic    | M base 0.45; scales toward 0.7 proportionally as Heat/400 rises if `Heat` numeric present; release on OFF. |
| FsdCharging flag ON  | Ramp        | StartLevel/EndLevel scale with FSDCharge % if parsed; release on OFF. |
| MassLocked flag ON   | Damper      | Fixed raised damper; release on OFF.                         |
| Scooping flag ON     | Periodic    | Low sustained feed; release on OFF.                          |

---

## 6. Concurrency Model

- **Reader thread** (owner: TelemetryReader): blocks on file tail/poll; parses; enqueues to
  bus. Never touches the SDK (NFR-3).
- **Engine thread** (owner: FFB Effect Engine): `await` on bus; applies mapping; holds the
  effect registry + index allocator (single-threaded ownership → no registry locks); computes
  updates; calls adapter to send. Sends at a controlled interval and only on change (FR-25).
- **DeviceMgr / main thread**: startup, config, lifecycle transitions, and graceful shutdown.
- **SDK callback thread** (vendor-owned): `MOZA_SetEventCallback` delivers events serially
  (Developer Guide §13.1). The adapter's callback **only copies data out** and enqueues —
  never blocks or sends FFB from inside the callback (long callback delays later events).
- **Synchronization:**
  - Reader→Engine: one bounded MPSC channel (EventBus); backpressure via bound + latest-wins.
  - Engine→Adapter: single-producer (engine thread) so the native handle is only ever used
    from one thread; adapter keeps an internal send mutex so sync sends + lifecycle sends
    (e.g. `FfbControl(3)` from a lifecycle path) never interleave mid-command.
  - Engine registry: owned by engine thread only.
  - Shutdown: `AtomicBool stop` read by reader/engine; main waits both, then adapter
    `FfbControl(3)` + `Moza_DeviceClose` + `Moza_Shutdown`.

---

## 7. Error Handling & Device Lifecycle

### 7.1 SDK / native errors

- Every `Moza_*` call returns `MOZA_ERRNO` (moza.h §MOZA_ERRNO). Adapter converts to typed
  results. Central handling:
  - `MOZA_ERR_NOT_INITIALIZED` → attempt re-init once.
  - `MOZA_ERR_TIMEOUT` / `MOZA_ERR_BUSY` / `MOZA_ERR_PENDING` → **retry / backoff**, never
    treat as final (Developer Guide §16).
  - `MOZA_ERR_SERVICE_NOT_FOUND` / `MOZA_ERR_SERVICE_VERSION_MISMATCH` → log clearly: install /
    update the MOZA service (Developer Guide §3 / FAQ Q1), surface to user, do not spam.
  - `MOZA_ERR_PARAMETER_READ/WRITE_COMMAND_ERROR` → log + surface; disable that effect.
  - `MOZA_ERR_DEVICE_NOT_FOUND` / `MOZA_ERR_DEVICE_NOT_OPEN` / `MOZA_ERR_INVALID_HANDLE` →
    trigger device re-enumeration path.
- `MOZA_VALUE` lifetime: values from sync APIs are caller-owned and must be
  `Moza_ValueDestroy`'d; values in event data are SDK-owned / valid only during callback
  (Developer Guide §15, moza.h). Adapter centralizes this.

### 7.2 Device lifecycle state machine

```
                    ┌────────────────────────────────────────────┐
   Moza_Initialize  │  DISCOVERING ──enumerate──▶ NO_DEVICE   ◀──┐ │
                    │        │                                 │  │ re-enum (poll)  │
                    │        ▼                                 │  │
                    │  FOUND_AS (± retry/backoff)              │  │
                    │        │ Moza_DeviceOpen                 │  │
                    │        ▼                                 │  │
                    │  OPEN ──▶ read Main_CtrlFfbEnable ──▶ 0 ─┼──┘ (gate off → wait)
                    │        │ enabled                        │
                    │        ▼                                 │
                    │  FFB_READY (register effects, start)     │
                    │        │ DEVICE_DISCONNECTED event       │
                    │        ▼                                 │
                    │  LOST ── FfbControl(3) ──▶ re-enum       │
                    └────────────────────────────────────────────┘
```

- **Connect:** on `FfbControl(3)` reset-flow per Command Guide §4: `FfbControl(2)` (reset/free
  all) → `FfbControl(1)` (start calc) → `FfbNewEffect` per effect → write dynamic condition
  bindings if used → begin updates.
- **FFB-enable gate (FR-21/FR-31):** read `Main_CtrlFfbEnable` (312); while `0`, do **not**
  enter real-time FFB updates. On transition 1→0, send `FfbControl(3)` (Command Guide §6.2).
- **Disconnect (NFR-5):** `MOZA_ET_DEVICE_DISCONNECTED` → notify engine to release all, send
  `FfbControl(3)` (or clear on next) — no effect leak (T8); re-enumerate/reconnect without app
  restart (bounded backoff, e.g. 1 s … 5 s).
- **ED quit (FR-31/NFR-4):** TelemetryReader emits `EdQuit` → engine stops all →
  `FfbControl(3)`; stick returns neutral.
- **Bridge exit (graceful):** `FfbControl(3)` → `DeviceClose` → `Moza_Shutdown` (Command Guide
  §6.2 last step). Also a signal handler / try-finally guarantees `FfbControl(3)` on abnormal
  exit where OS allows.
- **After Reset(2):** re-register all effects before reuse (Command Guide §8 note); engine's
  registry resets and re-registers (FR-32).

---

## 8. Configuration Schema (JSON) & Defaults

```jsonc
{
  "telemetryDir": "%USERPROFILE%\\Saved Games\\Frontier Developments\\Elite Dangerous",
  "masterGain": 1.0,
  "engine": {
    "continuousUpdateIntervalMs": 20,
    "burstCoalesceMs": 50,
    "maxContinuousMs": 0,
    "indexStart": 1,
    "indexEnd": 80
  },
  "device": {
    "preferredName": "",
    "autoReconnectMs": [1000, 5000],
    "ffbEnableParam": "Main_CtrlFfbEnable"
  },
  "logging": {
    "file": "%LOCALAPPDATA%\\EDMozaBridge\\bridge.log",
    "level": "info",
    "maxBytes": 1048576,
    "backupCount": 3
  },
  "effects": [
    {
      "id": "HullDamage",
      "enabled": true,
      "type": "sine",
      "mag": 0.50,
      "durationMs": 300,
      "axis": "both",
      "direction": [0, 0],
      "envelope": { "attackLevel": 0.4, "fadeLevel": 0.2, "attackMs": 30, "fadeMs": 60 }
    }
  ]
}
```

- **Validation (T3):** each effect must have valid `type` (one of constant, ramp, square,
  sine, triangle, sawtoothUp, sawtoothDown, spring, damper, inertia, friction), `mag` ∈ [0,1],
  `axis` ∈ {x,y,both}, `durationMs` ∈ [0, 65535]. Any unset field merges defaults; invalid
  values raise a clear error rather than silently running.
- The `effects` array is the mapping-table override surface (FR-37); a missing entry uses the
  §5 default. `masterGain` multiplies all (FR-36). `telemetryDir` override enables fixture
  testing (FR-8).
- Effects are looked up by `id` (logical name); the reserved id space spans flag-driven ids
  (`Overheating`, `MassLocked`, `FsdCharging`, `Scooping`, `Gear`, `Hardpoints`, `Shields`,
  `CargoScoop`, `LowFuel`, `FsdCooldown`, `Supercruise`) and journal ids (`StartJump`,
  `FSDJump`, …, `Undocked`).

---

## 9. Testing Strategy

### 9.1 Unit / Offline (no hardware) — Milestone M1

| ID | Scope                                            | Method                                          |
|----|--------------------------------------------------|-------------------------------------------------|
| T1 | Journal parser respect valid/rotated/malformed   | Fixture `Journal*.log` files; assert events + rotation follow; malformed lines skipped + warned (FR-14). |
| T2 | Status Flags diff → ON/OFF transitions           | Fixture Status.json variants; assert bit deltas. |
| T3 | Config validation/defaults merge                  | Bad values rejected; defaults merged; clear errors (NFR-11). |
| T4 | Effect coalescing latest-wins under burst         | Inject `HullDamage` bursts; assert collapsed to latest (NFR-6). |

All parser tests run on pure fixtures in CI with no game → open-source contributors can
run the suite without hardware (PR-4, persona).

### 9.2 Hardware-enabled integration (requires AB6/AB9) — Milestone M2

| ID | Scope                                            | Method                                          |
|----|--------------------------------------------------|-------------------------------------------------|
| T5 | Device enumeration finds the base                | Gated test: enumerate, assert an AS wheelbase/stick present (moza.h AS types). |
| T6 | FFB-enable gate gates updates                    | Assert no real-time FFB sent while `Main_CtrlFfbEnable==0` (FR-21). |
| T7 | Each supported effect type fires perceivably     | Constant, sine, ramp, damper fired at defined mag/dur; pilot confirms (FR-38). |
| T8 | No effect leak (neutral stick)                   | Assert neutral after: game quit, bridge quit, `FfbControl(3)`, device disconnect (NFR-4/5). |

### 9.3 In-game acceptance (manual, pilot) — Milestone M3 (A1–A5)

- **A1** FSD charge → distinct ramp; **FSDJump** → distinct pulse.
- **A2** Recoil on weapons fire (validated subject to OQ-1).
- **A3** Hull damage / under attack → judder.
- **A4** Overheating & mass-lock sustained, releases cleanly.
- **A5** End-to-end latency feels responsive (< ~100 ms).

### 9.4 Verification tooling

- A headless `--ffb-test` CLI that fires each supported effect (no game) to validate the
  hardware integration and print results — "testing tools that can validate FFB output without
  running the full game" (PRD §2.1).

---

## 10. Open Questions & Risks

### 10.1 Open questions (from PRD §14, updated)

| ID   | Question / status                                                                                        | Design impact                       |
|------|----------------------------------------------------------------------------------------------------------|-------------------------------------|
| OQ-1 | Does ED journal per-shot weapons fire? (recoil)                                                           | Fallback: key recoil off combat/under-attack patterns; mapping table has no per-shot entry until confirmed. |
| OQ-2 | Confirm numeric Status.json fields (Heat/FSDCharge/Fuel) availability                                      | Continuous scaling is designed guarded: if a field is absent the effect uses base M and only the flag. |
| OQ-3 | **RESOLVED:** C API is direct-P/Invoke-able from C# (Developer Guide §5.1) → Option A selected.             | Tech stack fixed (§2).             |
| OQ-4 | Which effect types a real AB6/AB9 actually delivers vs command guide                                      | All mapped types may not be perceivable; M2 T7 verifies each; table is config-adjustable. |
| OQ-5 | License final text (MIT vs Apache-2.0)                                                                    | **RESOLVED 2026-12-07:** MIT (`LICENSE`); third-party scopes in `THIRD-PARTY.md`. |
| OQ-6 | Dynamic per-axis condition-force binding (aileron/elevator, params 360/363) value for "advanced feel"    | Designed as **optional** feature flag; not in default mapping (§5) — low priority for M3. |

### 10.2 Risks

| Risk                           | Likelihood | Impact | Mitigation                                                        |
|--------------------------------|-----------|--------|-------------------------------------------------------------------|
| P/Invoke marshaling mismatch vs real device protocol | Med | High | Isolate in one adapter; validate with ApiDebugTool parity probe; M2 hardware tests. |
| Vendor SDK field-order drift on update (auto-alloc index etc.) | Med | Med | Resolve commands by name + cache IDs (FR-24); regenerate binding from docs on vendor update. |
| Continuous effects can feel overpowering / leak | Med | Med | Safe defaults (FR-40); explicit release on every continuous row (FR-35); T8 leak tests. |
| EliteAPI may lag ED file-schema changes | Low-Med | Med | Tolerant parser (FR-14); keep parser unit behind fixture so a schema drift is caught and patched. |
| `.NET` runtime not present / version mismatch on Win10 | Med | Low | Self-contained/portable build; document pinned runtime; CI matrix on Win10+Win11. |
| ED telemetry path varies in non-default installs | Low | Med | Config override (FR-8) + auto-detection by glob. |
| Duplicate FFB (one-shot + continuous) on same logical event | Med | Med | Central suppression map by logical id (FR-33); unit test for each overlap. |

---

## Appendix — Ground-truth references (SDK package)

- `docs/MOZA_SDK_Developer_Guide.md` — API surface, event model, C-vs-C++ guidance, workflows (§2, §5, §7, §9–§14, §16).
- `docs/Flight_Base_Force_Feedback_Command_Guide.md` — command family 603–610, field order, effect types, registration & control flow (§2–§8).
- `docs/MOZA_SDK_API_Reference.md` — types and error codes.
- `include/moza/moza.h` — C ABI: `Moza_*` functions, `MOZA_ERRNO`, `MOZA_DEVICE_INFO`, event structs, `MOZA_VALUE` ownership.
- `include/moza/generated/device_as.generated.hpp` — typed request structs (`MainCtrlFfb*Request`), effect-type enum, operation enum, command id constants (603–610).
- `examples/c_api_example.c` — canonical init → enumerate → open → param/command list → close flow.