# Product Requirements Document
## Weapon-Event Haptics for ED-MOZA Bridge ("Weapon Tap")

**Version:** 1.0 (draft for review)
**Date:** 2026-12-19
**Author:** ED-MOZA FFB Bridge team, with research assistance
**Status:** Design review pending
**Companion:** `docs/WEAPON-HAPTICS-DESIGN.md` (SDD), `docs/WEAPON-HAPTICS-RESEARCH-nhoe.md` (prior art)

---

## 1. Executive Summary

The bridge currently emits force feedback for jump, supercruise, damage, docking, scooping and
continuous flight motion — but **not for the pilot's own weapons**, the most-touched control in
combat. Elite's journal contains no weapon-fire event, so no file-based source can supply it.

This product adds a second, opt-in telemetry source: a small load-time proxy DLL (`EdMoza.Tap.dll`)
that observes Wwise's `PostEvent` calls inside the game process and publishes weapon firing events
to the bridge over named shared memory. The bridge maps those events to family- and size-specific
force-feedback voices on the MOZA base.

Scope is deliberately narrow: **the shot, not the hit.** We reproduce the gun going off — cadence,
weight, mount — and nothing about damage, kills or impacts.

---

## 2. Scope

### 2.1 In Scope
- Ship-mounted weapon fire from hardpoints: multicannons, cannons, fragment cannons, pulse/burst/
  beam lasers, plasma accelerators, railguns, Guardian gauss/shard, missiles, torpedoes, mines,
  flechette, extraction missile, nanite torpedo.
- Mining tools fired from a fire group: mining lasers, abrasion blaster, seismic charge launcher,
  sub-surface displacement missile.
- Fire-group countermeasures and utilities: chaff, ECM, heat sink, caustic sink, shutdown field
  neutraliser, cargo/manifest/kill-warrant/wake/xeno scanners, pulse wave analyser, data link
  scanner.
- The optional tap component, its install/remove lifecycle, and its failure handling.
- Offline derivation of the event-ID map from the game's own data, plus a guided capture path when
  derivation is incomplete.
- Configuration, diagnostics, capture wizard and documentation.

### 2.2 Out of Scope
- Hit confirmation, damage feedback, kill/bounty feedback (incoming damage stays on the existing
  journal path).
- Other ships' or NPC weapon fire as a haptic source (spatial gating keeps them silent).
- SRV and on-foot weapons — a separate, later product increment; the tap must not preclude it.
- Audio replacement, modding, or any change to game assets.
- Anti-cheat circumvention. The tap is read-only and hook-free of game logic.
- Non-Windows platforms.

---

## 3. Target Users & Personas

| Persona | Description | Needs |
|---|---|---|
| **Primary Pilot** | Retired pilot flying ED in VR with a MOZA AB6 + MHG grip. Wants gunfire he can feel, distinguishable by weapon class. | Truthful trigger (never fires when the gun did not), clean feel, no installation friction, easy tuning, no interference with existing voices. |
| **Open-source contributor** | Developer without ED, or ED player without MOZA hardware. | Deterministic tests from captured fixtures, no hardware needed for CI, clear data formats. |
| **Maintainer / reviewer** | Cares about trust, safety, licensing. | Read-only hook, self-disable on failure, documented blast radius, no third-party code in the shipped binary. |

---

## 4. Goals & Non-Goals

### 4.1 Goals
- **G1 — Truthful weapon feel:** every haptic is caused by a real firing event; no haptic may be
  produced from button state, timing assumptions or inference.
- **G2 — Coverage:** a voice exists for every module that can be assigned to a fire group (189
  modules, ~45 distinct family × size voices).
- **G3 — Non-interference:** with the feature disabled or the tap absent, behaviour is byte-identical
  to v1.x. With it enabled, existing journal/memory voices are unchanged and never duplicated.
- **G4 — Safe failure:** a game patch, missing export, version mismatch or crash of the tap must
  degrade to "no weapon haptics", never to a broken game or a silent bridge.
- **G5 — Operator-tunable:** per-category gains, hull scaling, and per-family voices editable from
  the existing Configure surface.
- **G6 — Reproducible data:** the cue map is derived from game data or captured evidence, versioned,
  and reviewable — never hand-typed guesses.

### 4.2 Non-Goals
- Modelling recoil physics (mass, momentum, mount recoil travel).
- Matching Frontier's authored controller rumble note-for-note.
- Providing haptics for other players' ships in a firefight.

---

## 5. Terminology

| Term | Meaning |
|---|---|
| **Tap** | `EdMoza.Tap.dll`, the optional proxy DLL that publishes Wwise events. |
| **Cue** | One Wwise event ID, classified by family, size and role (shot / start / stop). |
| **Family** | Weapon class: Multicannon, Cannon, Fragment, Pulse, Burst, Beam, Plasma, Railgun, Gauss, Shard, Missile, Torpedo, Mine, Flak, MiningLaser, Abrasion, Seismic, SubSurface, Chaff, ECM, HeatSink, CausticSink, SFN, Scanner. |
| **Size** | Small / Medium / Large / Huge / Fighter / Utility. |
| **Role** | `shot` (discrete), `start` / `stop` (continuous beam-type). |
| **Cue map** | Version-keyed JSON mapping event IDs to `{family, size, role}`. |
| **Capture** | A recorded session of raw event IDs with operator-marked boundaries. |

---

## 6. Reference Data Sources & Provenance

| Source | Use | Provenance |
|---|---|---|
| `EliteDangerous64.exe` export table | Resolve `AK::SoundEngine::PostEvent` | Facts about the installed binary |
| Game OVL archives / Wwise banks | Derive event IDs and names offline | Player-owned game data |
| EDCD FDevIDs `outfitting.csv` | Inventory of fire-group-capable modules | Public, MIT-licensed reference data |
| Prior art (EDUP-NHOE, MIT-less) | Technique study only — no code, tables or comments copied | `docs/WEAPON-HAPTICS-RESEARCH-nhoe.md` |
| MOZA Flight SDK | Existing, unchanged effect output | Vendor SDK (existing dependency) |

**Licensing rule:** the shipped cue map must be derived by us and provenance-recorded in
`data/weapon-cues-<version>.json` (`derived_by`, `method`). No third-party table is vendored.

---

## 7. Functional Requirements

### 7.1 Tap Component
- **FR-W1:** The tap SHALL be an optional x64 DLL deployed beside `EliteDangerous64.exe`, installed
  only on explicit operator action.
- **FR-W2:** The tap SHALL forward every export of the system DLL it replaces; input behaviour SHALL
  remain unchanged.
- **FR-W3:** The tap SHALL resolve `AK::SoundEngine::PostEvent` from the game's export table; where
  that fails, it SHALL attempt a signature-based fallback with PE section validation.
- **FR-W4:** Where neither method resolves, the tap SHALL NOT install a hook, SHALL write a
  machine-readable status (`Bypassed` + reason), and the game SHALL run unmodified.
- **FR-W5:** The tap SHALL record `{event_id, game_object, tick_ms, unix_ms}` for every observed
  `PostEvent` into a preallocated ring in named shared memory (`Global\EdMozaTap_v1`).
- **FR-W6:** The tap SHALL NOT allocate, lock, or perform file I/O inside the detour.
- **FR-W7:** The tap SHALL unhook cleanly on DLL unload and SHALL leave no residual hooks.
- **FR-W8:** The tap SHALL publish a heartbeat at ≥ 1 Hz; a missing heartbeat for 2 s SHALL be
  reported as `Stale` by the bridge.
- **FR-W9:** The tap SHALL be removable by deleting the file; no registry, service or driver.

### 7.2 Bridge Consumption
- **FR-W10:** The bridge SHALL attach to the ring when present and detach cleanly across game
  restarts, resume-from-sleep, and tap version changes.
- **FR-W11:** Torn reads SHALL be detected (seqlock) and discarded; the reader SHALL NOT stall the
  effect engine.
- **FR-W12:** Event IDs absent from the active cue map SHALL be counted in diagnostics and SHALL NOT
  produce haptics.
- **FR-W13:** The bridge SHALL apply a per-cue deduplication window to suppress duplicate cues
  arriving within 8 ms.
- **FR-W14:** Continuous cues (`start`/`stop`) SHALL be released automatically after 2 s without a
  matching `stop` or any heartbeat, and on game exit.
- **FR-W15:** Weapon haptics SHALL be produced only for events attributed to the local player's ship;
  where attribution is unavailable, the event SHALL be dropped rather than guessed.
- **FR-W16:** The bridge SHALL NOT emit any weapon-fire voice from journal, status or memory sources.
  This SHALL be enforced by an automated test.

### 7.3 Voice Mapping
- **FR-W17:** Voices SHALL be defined per `family × size` and exposed as named voices in the voice
  library, editable like existing voices.
- **FR-W18:** Each weapon voice SHALL carry a direction derived from the firing hardpoint where the
  map provides it, otherwise from the fitted hardpoint sequence.
- **FR-W19:** Ship-hull scaling SHALL attenuate weapon voice magnitude for larger hulls using the
  ship identifier from `Loadout`.
- **FR-W20:** Per-category gains (kinetics, lasers, plasma, ordnance, mining, defence) SHALL be
  configurable 0–200 %, default 100 %.
- **FR-W21:** Rendered output SHALL pass through the existing effect engine's coalescing and
  continuous-budget rules unchanged.

### 7.4 Data Pipeline
- **FR-W22:** The bridge SHALL ship a version-keyed cue map (`data/weapon-cues-<game_version>.json`)
  validated against a JSON schema at load time.
- **FR-W23:** A mismatch between the game version and the newest available map SHALL produce a
  warning in diagnostics, not a failure.
- **FR-W24:** The harness SHALL provide `tapcapture` to record raw event streams with operator
  markers into a replayable fixture.
- **FR-W25:** A recorded fixture SHALL be replayable through the pipeline in CI without the game or
  hardware.

### 7.5 Lifecycle & Safety
- **FR-W26:** Install and remove of the tap SHALL be refused while the game or launcher is running.
- **FR-W27:** The operator SHALL be able to disable weapon haptics without removing the tap.
- **FR-W28:** The bridge SHALL verify the deployed tap's hash against the shipped manifest and
  report an unexpected file in diagnostics.

---

## 8. UI Requirements

Reference: §UI in the SDD (screen-by-screen). Summary of the four surfaces:

- **URI-1 Configure — Weapon Events section:** enable toggle, tap status line, Install/Remove action
  with restart guidance, six category gains, hull-scaling toggle, "Open diagnostics" link.
- **URI-2 Configure — Tap status states:** `Not installed`, `Installed`, `Installed (game running)`,
  `Bypassed — reason`, `Version mismatch (tap 1.2 / game 4.5.0.1)`, `Stale — no heartbeat`. Each has
  distinct colour, copy and available actions; no state may be silent.
- **URI-3 Voices — weapons group:** every family × size voice listed, editable, with a "Test shot"
  button that emits the voice once without the game.
- **URI-4 Diagnostics — Weapon tap panel:** heartbeat age, events/s, mapped/unmapped counters, last
  10 unmapped IDs with copy-to-clipboard, cue-map version, and a "Start capture" entry point.
- **URI-5 Capture wizard:** step list generated from the fire-group inventory, per-step prompt,
  progress, hotkey marking, live event counter, finish → writes fixture and opens a summary.

Non-UI requirements: every UI string SHALL be present in the Avalonia resource dictionary; no state
may rely on colour alone; the section SHALL be reachable without the tap installed.

---

## 9. Non-Functional Requirements

### 9.1 Performance
- Weapon event → haptic onset ≤ 25 ms end-to-end at 95th percentile on the reference rig.
- Tap CPU cost ≤ 0.5 % of one core at 200 events/s.
- Bridge reader cost ≤ 1 % of one core; no blocking of the effect loop.
- Memory: ring 256 KB fixed; no per-event allocation in either process.

### 9.2 Reliability & Safety
- Zero game-side crash attributable to the tap in 50 hours of play; any tap fault must be reported,
  never fatal.
- No haptic may be emitted from a dropped, stale or unattributed event.
- Continuous beam voices must always terminate (no runaway forces).

### 9.3 Compatibility
- Game builds: current Live/Update 19 class (4.5.x); the map is version-keyed and forward-tolerant.
- ED-UP (`d3d11.dll`) present — must coexist; proxy chain required where both load.
- MOZA AB6/AB9 via existing SDK path; no SDK changes.

### 9.4 Operability
- All states visible in diagnostics; log lines carry `weapon.` prefix and cue IDs.
- Support bundle includes tap status, cue-map version, unmapped-ID histogram.

---

## 10. Testing & Acceptance Criteria

### 10.1 Offline (CI, no game/hardware)
- Cue-map schema + version guard; seqlock torn-read handling; dedupe window; beam auto-release;
  category gain math; hull scaling; "no weapon voice from journal path" invariant; fixture replay
  asserting the emitted signal sequence.

### 10.2 Hardware (AB6, no game)
- Tap absent → all weapon surfaces show `Not installed`, zero output change.
- Voice test buttons emit each family once, measured magnitude within tolerance.

### 10.3 In-Game Acceptance (pilot)
- Fire each family once: haptic present, class-distinguishable, direction plausible.
- Empty magazine / no distributor charge / hardpoint retracted / no target ⇒ **no haptic**.
- Ten-minute combat: no runaway forces, no crackle from duplicate cues, existing voices unaffected.
- Uninstall tap: game runs, diagnostics shows `Not installed`.

---

## 11. Release Milestones

| # | Milestone | Contents |
|---|---|---|
| W1 | Tap spike | DLL loads, resolves hook, ring readable, self-disable proven |
| W2 | Cue map | OVL/bank derivation + capture wizard; version-keyed JSON |
| W3 | Fire engine | Event → voice dispatch, dedupe, direction, hull scaling, gating |
| W4 | Voice library | Family × size voices, test buttons, category gains |
| W5 | UI + diagnostics | Configure section, tap states, diagnostics panel, capture wizard |
| W6 | Acceptance + docs | Pilot acceptance pass, user manual section, release note |

---

## 12. Licensing & Open-Source Plan

- Our code: existing project license, unchanged.
- Tap binary: built from our source in-repo (`src/EdMoza.Tap/`), no third-party code except
  MinHook (BSD-2) vendored with notice in `THIRD-PARTY.md`.
- Cue map: derived by us, provenance recorded; no third-party tables.
- Explicit prior-art acknowledgement of EDUP-NHOE in `NOTICE` as technique inspiration only.

---

## 13. Open Questions

1. **Proxy name:** `dinput8.dll` (free slot) vs `version.dll` (quieter)? — decision needed before W1.
2. **Distribution:** tap shipped inside the bridge installer vs a separate signed download?
3. **Coverage order:** kinetics → lasers → plasma/ordnance → mining/defence, or one pass across all?
4. **Unknown-cue policy:** silent count (current proposal) vs opt-in "beep" voice for unmapped events
   during development builds.
