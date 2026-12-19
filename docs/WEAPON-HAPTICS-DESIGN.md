# Design — Weapon-Event Haptics ("Weapon Tap")

Branch: `feature/weapon-haptics`
Status: **design for review, no implementation**
PRD: `docs/PRD-WEAPON-HAPTICS.md`
Prior art: `docs/WEAPON-HAPTICS-RESEARCH-nhoe.md`
Reference inventory: `data/firegroup-modules.csv` (189 fire-group-capable modules)

---

## 1. Objective

Ship haptics for **ship weapon fire** — kinetic recoil, beam drone, plasma thump — triggered by what
the game actually fires, with no third-party dependency and no inference.

**Scope is the shot, not the hit.** We reproduce the gun going off: cadence, weight, class. Impact,
damage and kill feedback stay out; they are a different event class.

## 2. Why we have no gun haptics today

Elite's journal contains **no weapon-fire event**. Our trigger sources are journal, `Status.json`
flags and memory telemetry; none can see a shot. The authoritative source is Wwise — the audio
engine — where every weapon firing cue arrives as `AK::SoundEngine::PostEvent` with a distinct
`EventID`.

## 3. Rejected sources

| Source | Why rejected |
|---|---|
| Fire button + fitted weapons | **Rejected by Scott:** a button-driven haptic fires when the gun did not — empty magazine, no charge, hardpoint retracted. A haptic that plays when the gun is silent is wrong. |
| Memory offsets for weapon state | No public offsets; patch-fragile; would give ammo/heat deltas, not per-shot identity. |
| Audio loopback transients | Truthful in principle but classification across ~24 families with engine, music and other ships in the mix is unreliable, and WASAPI buffering adds untunable latency. |

**Decision: one source — our own Wwise tap.**

## 4. Relationship to existing requirements (FR-2 amendment)

The v1.0 PRD states **FR-2: "The product SHALL NOT require any modification to, or injection into,
the ED game client."** The tap is a load-time proxy DLL, which is injection by any honest reading.

**Required amendment (acceptance of this design accepts this text):**

> **FR-2 (amended):** The product SHALL NOT require modification of, or injection into, the ED game
> client for any core function. An **optional**, operator-installed weapon-event tap MAY be present
> as a load-time proxy DLL, subject to all of: (a) disabled by default at install time; (b) read-only
> — no game-memory writes, no input interception, no network; (c) hooks exactly one exported audio
> symbol and nothing in game logic; (d) self-disables with a status report if the symbol cannot be
> resolved; (e) removable by deleting one file; (f) all core haptics continue to work with the tap
> absent.

The same amendment is applied to `docs/PRD-ED-MOZA-FFB-Bridge.md` §8 (FR-2) and referenced in
`USER-MANUAL.md` "What gets deployed where".

## 5. Source overlap — how the tap coexists with journal, status and memory

We already emit voices for events that look adjacent to combat. The tap must not duplicate them,
and no existing trigger may ever impersonate a weapon shot.

### 5.1 Semantic map

| Signal | Existing source | Semantics | Relation to tap |
|---|---|---|---|
| `UnderAttack` → shield-hit square 200 ms | Journal | **Incoming** hit on our shields | Different semantic. Coexists. |
| `HullDamage` → hull hit | Journal | **Incoming** structural damage | Different semantic. Coexists. |
| `HeatDamage` | Journal | **Incoming** thermal damage | Different semantic. Coexists. |
| `Shields` flag edge | Status | Shield state change | Different semantic. Coexists. |
| `Hardpoints` | Journal | Deploy/retract, not fire | No overlap. |
| `ProspectedAsteroid`, `MiningRefined`, `AsteroidCracked` | Journal | Mining **outcomes** | Tap covers the *shot*; outcomes unchanged. Both may fire in the same second — intended. |
| `LaunchDrone` | Journal | Limpet ejection, not a gun | No overlap. |
| **Outgoing weapon fire** | **none** | **New** | **Tap is the only source.** |

### 5.2 Invariants (enforced in tests)

1. **No weapon voice may originate from journal, status or memory.** `WeaponSourceGuardTests`
   asserts the weapon family of voices is reachable only via `TapEventSource`.
2. **Incoming and outgoing are distinct families of voice.** No shared voice IDs between the
   `damage.*` set and the `weapon.*` set; naming prefixes are disjoint and tested.
3. **Tap absent ⇒ output byte-identical to v1.x** for the same telemetry input (golden-file test).
4. **Dedupe is per-cue**, 8 ms window — protects against duplicate PostEvent calls for a single shot
   (Wwise events can be posted more than once per frame for multi-emitter sounds).
5. **Beam release is guaranteed:** `stop`, heartbeat loss > 2 s, game exit, or feature disable all
   release the continuous voice. A beam may never be left running.
6. **Attribution required:** events not attributable to the local ship are dropped, not rendered.

### 5.3 Contention rules

- The effect engine's existing coalescing and continuous-budget rules apply unchanged; weapon voices
  are ordinary voices from its point of view (FR-W21).
- If more than 12 weapon events arrive within 50 ms (multi-mount alpha strike), they collapse into
  one composite burst with the summed magnitude clamped to the engine's continuous budget — the
  same protection that stops multicannon fire from saturating the base.
- Incoming `UnderAttack` during outgoing fire: both play, but the tap's dedupe/coalesce window keeps
  the total event rate bounded.

## 6. Architecture

```
┌──────────────────── Elite Dangerous (EliteDangerous64.exe) ────────────────────┐
│  audio thread → AK::SoundEngine::PostEvent(eventID, gameObject)                │
│                        │                                                       │
│              EdMoza.Tap.dll  ← MinHook detour (records only)                   │
│                        │  preallocated ring, no locks, no allocation           │
└────────────────────────┼───────────────────────────────────────────────────────┘
                         │  named shared memory  Global\EdMozaTap_v1
                         ▼
              ┌──────────────────────────────┐
              │  EdMoza.Harness              │
              │  TapEventSource              │
              │   ├─ WeaponCueMap (json)     │
              │   ├─ WeaponFireEngine        │
              │   ├─ HardpointDirectionMap   │
              │   └─ → existing EffectEngine │
              └──────────────┬───────────────┘
                             ▼
                    MOZA SDK (AB6 / AB9)
```

The tap is a **sensor**, never an actor. Haptics are still produced only by our engine.

## 7. Tap component

`EdMoza.Tap.dll`, x64, deployed as `dinput8.dll` in the game product folder (`d3d11` is occupied by
ED-UP; `dinput8` is free). Exports forward to the system DLL.

**Resolution order**
1. PE export table of `EliteDangerous64.exe` → `AK::SoundEngine::PostEvent`.
2. Signature scan of the QueuePostEvent thunk, validated against `.pdata` bounds and export RVAs.
3. Neither → **no hook**, write `EdMozaTapStatus` (shared memory + optional file), game untouched.

**Detour body:** copy `{event_id, game_object, tick_ms}` into the ring. No allocation, no locks, no
I/O. Every ID is recorded; classification is the reader's job.

**Unload:** unhook in `DllMain(DETACH)`, trampolines in reverse release order.

**Status contract** (shared memory header + optional `%LOCALAPPDATA%\EDMozaBridge\tap-status.json`):

```json
{ "state": "active|bypassed|stale|missing", "reason": "export-not-found|signature-mismatch|version-mismatch|null",
  "tap_version": "1.0.0", "game_build": "4.5.0.1", "hook_rva": "0x4a23790", "started_utc": "2026-12-19T21:04:11Z" }
```

## 8. IPC contract

`Global\EdMozaTap_v1` — header + 4096 slots × 64 bytes, seqlock per slot.

| Offset | Type | Field |
|---:|---|---|
| 0 | u64 | seq_version (odd = writing) |
| 8 | u64 | seq |
| 16 | u64 | tick_ms |
| 24 | u64 | unix_ms |
| 32 | u64 | game_object |
| 40 | u32 | event_id |
| 44 | u16 | kind (1 = post) |
| 46 | u16 | reserved |
| 48 | u32 | flags |
| 52 | u32 | reserved |

Header: magic `EDTAP001`, version, capacity, heartbeat_ms, dropped_count. Reader polls at 4 ms,
discards torn reads, re-attaches across restarts, treats missing heartbeat > 2 s as `Stale`.
`dropped_count` growth is surfaced in diagnostics (ring overflow = tuning problem, not silence).

## 9. Cue map — derivation pipeline

Two sources, in order. Both produce the same artifact.

### 9.1 Primary: derive from game data (no session)

1. **Unpack** the audio OVL archives in `Products/elite-dangerous-odyssey-64/Win64/` (format: `FRES`
   container with zlib-compressed archives; documented publicly). Extract embedded Wwise banks.
2. **Parse** each bank's HIRC section for `Event` objects → event IDs, and any embedded name strings.
3. **Recover names** where the bank lacks them: candidates generated from the binary's token
   vocabulary and `outfitting.csv` family names, validated by hashing — Wwise derives a ShortID as
   **FNV-1 (32-bit) of the lowercased name**, so a candidate is either right (hash matches the ID
   found in the bank) or wrong. Self-verifying, no guessing.
4. **Assign size/role** from the slot type recorded at capture/derivation time and from cue cadence
   (shot rate clusters), cross-checked against `Loadout` slot sizes.

Artefact: `data/weapon-cues-<game_version>.json` with `method: "derived"` and `evidence` fields.

### 9.2 Fallback: guided capture (only for IDs derivation cannot resolve)

- `EdMoza.Harness tapcapture --out <file>` records raw IDs with operator markers.
- The **capture wizard** (URI-5) walks the operator through one representative per family × size from
  `data/firegroup-modules.csv`, marking each step with a hotkey so labelling is automatic.
- Cadence classifies role: repeats ⇒ `shot`; paired start/stop ⇒ beam.

### 9.3 Schema

```json
{
  "game_version": "4.5.0.1",
  "derived_at": "2026-12-19",
  "method": "derived|captured",
  "cues": [
    { "event_id": 3203014093, "family": "Multicannon", "size": "Medium", "role": "shot", "evidence": "bank:ship_weapons;cadence:5.5Hz" },
    { "event_id": 4166670108, "family": "Beam", "size": "Medium", "role": "start", "evidence": "bank:ship_weapons;paired" },
    { "event_id": 4166670109, "family": "Beam", "size": "Medium", "role": "stop",  "evidence": "bank:ship_weapons;paired" }
  ]
}
```

Validation at load: schema, duplicate `event_id` rejection, family/size enums, role/family coherence
(`start`/`stop` only for continuous families), version presence. Invalid map ⇒ feature disabled with
a diagnostics reason, never a partial load.

## 10. Weapon fire engine

`WeaponFireEngine` consumes `WeaponEvent` and decides what to play.

- **Lookup:** `event_id → cue`; miss ⇒ `unmapped_count++`, drop (never fire).
- **Dedupe:** per `event_id`, 8 ms.
- **Coalesce:** > 12 events / 50 ms ⇒ one composite burst, magnitude clamped.
- **Continuous:** `start` opens a held voice keyed by `event_id`; `stop`, heartbeat loss, game exit,
  feature disable, or 2 s inactivity closes it.
- **Direction:** `HardpointDirectionMap` built at `Loadout` time from slot names
  (`SmallHardpoint1..n`, left/right pairs by ship table). Multi-mount fire within 30 ms alternates
  across fitted mounts. Direction is **derived, not observed** — flagged as an approximation in the
  user manual; a future increment can take azimuth from `SetPosition` if emitters become
  identifiable.
- **Magnitude:** category gain × size multiplier × hull attenuation (from `Loadout.Ship`).
- **Output:** named voices handed to the existing `EffectEngine`; nothing bypasses its budget.

## 11. Voice layer

One named voice per family × size. Sizes: Small, Medium, Large, Huge; Fighter and Utility where
relevant.

| Family | Composition | Intent |
|---|---|---|
| Multicannon | sawtooth 40 ms ×N + constant tail | mechanical chatter, forward kick |
| Cannon | ramp 120 ms + sawtooth thud | heavy single punch |
| Fragment | 3 × square 25 ms | brittle scatter |
| Pulse | square 35 ms | clean repeat |
| Burst | 3 × square 30 ms @ 6 Hz | grouped rip |
| Beam | continuous 22 Hz triangle, gated | sustained drone |
| Plasma | low-freq ramp 200 ms | weight, slow push |
| Railgun | freq-build charge → sharp ramp | coil whine then slam |
| Gauss | tighter, higher-freq charge + crack | precision hit |
| Shard | 5 × square 18 ms | fast brittle burst |
| Missile / Torpedo | ramp 300 ms + damper release | launch heave |
| Mine | single clunk + drop | deployment |
| Flak | thud + scatter tail | area burst |
| MiningLaser | continuous 14 Hz hum | sustained cut |
| Abrasion | 6 × square 20 ms | grinding burst |
| Seismic | charge whine → deep thump | explosive launch |
| SubSurface | ramp 120 ms | missile launch |
| Chaff | fast rattle 5 × 12 ms | ejection rattle |
| ECM | rising ramp 400 ms | discharge |
| HeatSink | single crisp clunk | mechanical eject |
| CausticSink | double clunk | mechanical eject |
| SFN | sustained 30 Hz ramp | field push |
| Scanner | double soft pulse | sweep |
| PointDefence | rapid low buzz bursts (if ever sourced) | defensive chatter |

Every voice is registered in `VoiceLibrary`, the config catalog and the Configure Actions list in the
same change (standing rule).

## 12. UI design

### 12.1 Configure — "Weapon Events" section

Placement: immediately after "Memory Telemetry" (both are opt-in telemetry sources).

Layout (top → bottom):

1. **Header:** `Weapon Events` + one-line description: "Feel your guns fire. Requires the optional
   weapon tap — read-only, never touches game memory or input."
2. **Enable** checkbox — `Config.Weapons.Enabled` (default off on first install).
3. **Status row** — icon + text + action button, one of:

| State | Text | Colour | Action |
|---|---|---|---|
| `NotInstalled` | "Weapon tap not installed" | muted | **Install tap…** |
| `Installed` | "Weapon tap installed (v1.0.0)" | green | **Remove tap…** |
| `GameRunning` | "Game is running — close Elite and the launcher to change the tap" | amber | disabled |
| `Bypassed` | "Tap installed but bypassed: export not found (game build 4.5.0.1)" | red | **Copy details** |
| `Stale` | "Tap installed, no heartbeat — is the game running?" | amber | **Copy details** |
| `Mismatch` | "Tap v1.0.0 does not match game 4.5.0.1 — haptics may be incomplete" | amber | **Open diagnostics** |

4. **Install dialog:** explains exactly two things — one file is copied to
   `<game>\Products\elite-dangerous-odyssey-64\dinput8.dll`, and Elite must restart; shows the target
   path, the file hash, and a "Remove" inverse. No silent writes.
5. **Category gains** — six rows: Kinetics, Lasers, Plasma, Ordnance, Mining, Defence. Each 0–200 %
   numeric + slider, with a **Play test shot** button per row that emits the representative voice once
   without the game (Avalonia → harness command). This is the tuning surface, usable with the game
   closed.
6. **Hull scaling** checkbox with hint: "Larger ships feel the same gun more softly."
7. **Footer link:** "Weapon tap diagnostics →" (switches to Diagnostics view, weapon panel).

Validation/UX rules:
- Enable with tap absent ⇒ allowed, but status row explains nothing will fire; the engine logs once.
- Changing the tap while the game is running ⇒ action disabled with reason (FR-W26).
- All strings in the resource dictionary; state never conveyed by colour alone (icon + text).

### 12.2 Voices view — weapons group

New collapsible group `Weapon Fire` listing every family × size voice with the same editor as other
voices (primitive, magnitude, duration, direction, frequency). Each row has **Test** and **Reset to
default**. A filter box above the group (`kinetic / laser / plasma / ordnance / mining / defence`).

### 12.3 Diagnostics — "Weapon Tap" panel

Rows: State, Heartbeat age (ms, live), Events/s (rolling 5 s), Mapped %, Unmapped count, Ring drops,
Cue map version + method (`derived`/`captured`), Tap version, Game build.

Below: **last 10 unmapped event IDs** (table: ID, count, first/last seen) with **Copy all** — this is
the feedback loop that turns a mapping gap into a card.

Buttons: **Start capture…**, **Open cue map folder**, **Export support bundle**.

### 12.4 Capture wizard (dialog, 4 steps)

1. **Setup** — checklist: game closed? ship fitted with one family per fire group? tap installed?
   Shows the number of steps for the chosen coverage tier.
2. **Walk** — one step per representative module: `1 / 24 — Medium Multicannon`. Prompt: "Fire
   continuously for 10 seconds." Live event counter + elapsed. Buttons **Mark start**, **Mark stop**,
   **Skip**, **Abort**. Aborting keeps partial data.
3. **Review** — list of steps with captured cue counts and auto-classified role/cadence; flags any
   step with zero events (likely not fired or not the right group) and offers **Re-record this step**.
4. **Finish** — writes fixture to `%LOCALAPPDATA%\EDMozaBridge\captures\<timestamp>\` and a draft
   `weapon-cues.json` marked `method: "captured"`; offers **Open folder** and "Merge into cue map".

The wizard is the *only* place that talks the operator through a session; nothing about capture
depends on the operator remembering which group they just fired.

### 12.5 Accessibility & platform

Keyboard-navigable, screen-reader labels on every status row, dark/light theme tokens from
`Theme.axaml`, no colour-only signalling, and no dependency on the tap to render any surface.

## 13. Configuration schema

```json
{
  "Weapons": {
    "Enabled": false,
    "TapPath": "",
    "HullScaling": true,
    "CueMapPath": "data/weapon-cues-4.5.0.1.json",
    "DedupeMs": 8,
    "CoalesceWindowMs": 50,
    "CoalesceMaxEvents": 12,
    "Gains": { "Kinetics": 1.0, "Lasers": 1.0, "Plasma": 1.0, "Ordnance": 1.0, "Mining": 1.0, "Defence": 1.0 }
  }
}
```

Migration: additive; absent block ⇒ defaults with `Enabled:false`. `ConfigSchemaMigrationTests` gains
a case for each older schema version.

## 14. Performance budget

| Stage | Budget |
|---|---|
| PostEvent → ring write | ≤ 2 µs |
| Ring poll (4 ms cadence) | ≤ 0.4 ms/sample |
| Lookup + dedupe + coalesce | ≤ 50 µs/event |
| Event → first force | ≤ 25 ms p95 |
| Tap CPU @ 200 ev/s | ≤ 0.5 % core |
| Reader CPU | ≤ 1 % core |

## 15. Safety and failure modes

| Risk | Mitigation |
|---|---|
| Patch breaks resolution | No hook, `Bypassed` status, game untouched |
| Proxy conflict (ED-UP, other mods) | Proxy chain: load prior `dinput8.dll` if present |
| Audio-thread stall | Preallocated ring; no locks/allocation/I-O in detour |
| Runaway beam | Auto-release on stop/heartbeat/exit/disable |
| Wrong haptics from bad map | Schema validation, version key, unmapped never fires |
| Game crash investigation | Zero game-memory writes; tap status + build recorded |
| Shared-memory squatting | Owner-only DACL; unexpected owner ⇒ refuse attach |
| User regret | `Enabled=false` or remove one file |

**Kill criteria (stop work and reassess):** if the export cannot be resolved on two consecutive game
builds, or if the tap is implicated in any game crash, the feature is withdrawn rather than patched
around.

## 16. Test plan

- **Unit:** cue-map schema/version guard, duplicate-ID rejection, role/family coherence, dedupe,
  coalescing clamp, beam release paths, hull scaling, direction alternation, config migration.
- **Invariant:** no weapon voice from journal/status/memory; tap-absent golden file identical to
  v1.x output.
- **IPC:** seqlock torn-write injection, ring wrap, heartbeat staleness, reader restart.
- **Fixture replay:** captured sessions replayed through `TapEventSource` → `EffectEngine`, asserting
  the emitted signal timeline (catches multi-phase regressions).
- **Hardware (no game):** test-shot buttons, category gain math, voice library integrity.
- **In-game acceptance:** see PRD §10.3.

## 17. Milestones (board cards)

| # | Card | Deliverable | Depends |
|---|---|---|---|
| W1 | Tap spike: DLL + hook + ring | Loads in game, resolves export, ring readable, bypass path proven | — |
| W2 | Cue map derivation | OVL/bank extractor, hash matcher, `weapon-cues` JSON + schema | W1 (needs IDs to validate) |
| W3 | Capture wizard + harness `tapcapture` | Fixture capture with operator markers, replayable in CI | W1 |
| W4 | Weapon fire engine | Lookup, dedupe, coalesce, continuous release, direction, hull scaling | W2, W3 |
| W5 | Voice library + test shots | 24 families × sizes registered, editable, testable | W4 |
| W6 | Configure section + diagnostics panel | All six tap states, gains, status, unmapped table, support bundle | W5 |
| W7 | Install/remove lifecycle | Refuse while running, hash manifest, proxy chain, uninstall | W1, W6 |
| W8 | Acceptance + docs | Pilot pass, user manual, release notes, FR-2 amendment merged | W6, W7 |

## 18. Open decisions

1. **Proxy name:** `dinput8.dll` (free slot, conventional) or `version.dll` (quieter)?
2. **Distribution:** inside the main installer (opt-in) or a separate download with manifest hash?
3. **Coverage order:** kinetics → lasers → plasma/ordnance → mining/defence, or a single broad pass?
