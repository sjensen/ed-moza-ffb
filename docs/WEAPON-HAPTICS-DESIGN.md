# Design — Weapon haptics in EdMoza (no third-party dependency)

Branch: `feature/weapon-haptics`
Status: **design for review, no implementation**
Prior art study: `docs/WEAPON-HAPTICS-RESEARCH-nhoe.md`

## 1. Objective

Give EdMoza authoritative-feeling haptics for **ship weapon fire** — kinetic recoil, beam drone,
plasma thump — driven by what is actually firing, without requiring the user to install another
project.

Non-goals for this design: on-foot and SRV texture (same architecture later), incoming-damage
refinement (already covered by `UnderAttack` / `HullDamage`), and any change to the existing
thrust / FSD / mechanical voice behaviour.

## 2. Why we have no gun haptics today

Elite's journal contains **no weapon-fire event**. Our three trigger sources are journal,
`Status.json` flags, and memory telemetry. None of them can see a trigger pull. The only
authoritative source in the running game is Wwise — the audio engine — where every weapon's firing
cue arrives as an `AK::SoundEngine::PostEvent` call carrying a distinct `EventID`.

So the feature requires a fourth source. There are exactly three ways to get one:

| Source | Authority | Injection | Verdict |
|---|---|---|---|
| Wwise `PostEvent` tap (ours) | Exact — real event ID per shot | Yes, one DLL | **Phase B** |
| Trigger state + fitted weapons | Approximate — timing yes, identity inferred | No | **Phase A** |
| Memory offsets for weapon state | Unknown — no public offsets, research-heavy | No | Rejected |

Phase A ships first because it costs little, needs no install step, and gives immediate feel.
Phase B replaces its inference with truth and keeps the same voice layer underneath.

## 3. Architecture

```
                ┌───────────────────────── Elite Dangerous ─────────────────────────┐
                │  game thread → AK::SoundEngine::PostEvent(eventID, gameObject)    │
                │                          │                                        │
                │            EdMoza.Tap.dll (Phase B)  ← MinHook detour            │
                │                          │                                        │
                └──────────────────────────┼────────────────────────────────────────┘
                                           │  named shared-memory ring (seqlock)
                                           ▼
   Phase A ──────────┐        ┌──────────────────────────────┐
   DirectInput poll  │        │  EdMoza.Harness              │
   (fire buttons)    ├───────►│  WeaponEventSource           │
   Loadout journal   │        │  ├─ WeaponCueMap (json)      │
   (fitted weapons)  │        │  ├─ WeaponTriggerEngine      │
                     │        │  └─ → existing EffectEngine  │
                     │        └──────────────────────────────┘
                     │                    │
                     └────────────────────┤  voices: family × size
                                          ▼
                                   MOZA SDK (AB6/AB9)
```

Everything downstream of `WeaponEventSource` is shared by both phases, so Phase B is a source
swap, not a rewrite.

## 4. Phase A — Trigger Tap (no injection)

### 4.1 Fire input

A `FireInputSource` in the harness reads the pilot's fire buttons with **DirectInput**
(`DISCL_NONEXCLUSIVE | DISCL_BACKGROUND`, so the game keeps exclusive control of the stick). It
enumerates devices, remembers the chosen one by GUID, and exposes
`PrimaryDown/PrimaryUp/SecondaryDown/SecondaryUp`.

Buttons are **user-bound**, not assumed: the Configure UI gets a "Learn" row per fire button, the
same way we already handle HOTAS binds. No guessing about which button is trigger 1 on a MOZA grip.

### 4.2 Weapon set

`Loadout` is already parsed (`VehicleModeTracker`, `AtmosphereStateTracker`). It gives **both
halves** of what we need, which is better than parsing the item string alone:

```json
{ "Slot":"MediumHardpoint3", "Item":"hpt_multicannon_gimbal_medium" }
{ "Slot":"SmallMiningHardpoint1", "Item":"hpt_mining_abrblstr_fixed_small" }
```

- **Family** comes from `Item` (`multicannon`, `beamlaser`, `railgun`, `mininglaser`, `plasma`…).
- **Size** comes from the `Slot` prefix (`Small…`, `Medium…`, `Large…`, `Huge…`), which is more
  reliable than the item suffix.
- **Position** comes from the slot name and index — `MediumHardpoint3` is a distinct mount, so a
  multi-hardpoint build can alternate recoil across mounts instead of thudding on one axis.

Unlisted modules fold to `{ Other, Medium }` and still get a generic voice rather than silence.

### 4.3 Cadence model

Per family, a rate table drives a repeating recoil while the button is held:

| Family | Behaviour | Default cadence |
|---|---|---|
| Multicannon | repeated shots | 5.5 /s |
| Cannon | heavy, slow | 0.6 /s |
| Fragment | repeated | 2.0 /s |
| Pulse | repeated | 1.2 /s |
| Burst | 3-shot group | 6 /s bursts, 0.45 s gap |
| Plasma | single | 0.4 /s |
| Railgun | single, charged | 0.4 /s |
| Beam | continuous while held | start/stop pair |
| Missile / Torpedo / Mine | one per press | 0.5 s minimum |

Fire groups are not exposed in the journal, so Phase A blends the **fitted** set: primary button
drives the fastest fitted non-beam family, secondary drives beams/ordnance. This is an
approximation and is labelled as such in the UI.

### 4.4 What Phase A deliberately does not claim

- It cannot tell a hit from a miss.
- It cannot tell which hardpoint fired.
- It fires while the trigger is held at empty space, which is correct behaviour for a gun feel but
  is not "impact" feedback.

## 5. Phase B — EdMoza.Tap (our own Wwise hook)

### 5.1 The DLL

`EdMoza.Tap.dll`, x64, deployed as a **`dinput8.dll` proxy** in the game product folder
(`dinput8` is free — ED-UP occupies `d3d11`). All exports forward to the system DLL; no input
behaviour changes.

- Resolve `AK::SoundEngine::PostEvent` from the game PE export table (legacy Wwise symbol, stable
  across patches). If the export is missing, fall back to a signature scan of the QueuePostEvent
  thunk with `.pdata` bounds validation, exactly the belt-and-braces pattern the prior art uses.
- Hook with MinHook (permissive licence, vendored). Store trampolines, unhook on unload.
- Record `{event_id, game_object, tick_ms}` from the detour. Never block, never allocate on the
  audio thread: write into a preallocated ring.

### 5.2 IPC contract

Named shared memory `Global\EdMozaTap_v1`, 4096 slots × 64 bytes, seqlock per slot:

| Offset | Type | Field |
|---:|---|---|
| 0 | u64 | seq_version (odd = writing) |
| 8 | u64 | seq |
| 16 | u64 | tick_ms |
| 24 | u64 | unix_ms |
| 32 | u64 | game_object |
| 40 | u32 | event_id |
| 44 | u16 | kind (1 = post) |
| 48 | u32 | flags (playing / local / duplicate) |
| 52 | u32 | reserved |

Header carries magic, version, capacity, heartbeat_ms. Reader (`WeaponEventSource`) polls at 4 ms,
skips stale heartbeats, and re-opens cleanly across game restarts.

Deliberately **file-free** — no writing into Saved Games, unlike the prior art, because we do not
need cross-process/Proton support and we do not want to own files in the user's journal folder. A
debug option can mirror the ring to a log file for offline replay.

### 5.3 Building our own cue map (no copying)

We do not ship anyone else's event table. We derive ours:

1. `EdMoza.Harness tapcapture --seconds 120 --out tap-raw.json` runs while Scott fires each fitted
   weapon in turn, logging every distinct event ID with counts and timestamps.
2. A labelling pass assigns `{family, size, role}` to each observed ID; the result is
   `data/weapon-cues-<gameversion>.json`, keyed by game version.
3. Unknown IDs at runtime are counted and logged (never fired) so a patch shows up as a mapping
   gap in the diagnostics view rather than as wrong haptics.

Schema:

```json
{
  "game_version": "4.5.0.1",
  "captured_at": "2026-12-19",
  "cues": [
    { "event_id": 3203014093, "family": "Multicannon", "size": "Medium", "role": "shot" },
    { "event_id": 4166670108, "family": "Beam",        "size": "Medium", "role": "start" }
  ]
}
```

## 6. Voice layer (shared by both phases)

One named voice per `family`, scaled by `size`:

| Family | Primitive composition | Feel intent |
|---|---|---|
| Multicannon | sawtooth burst 40 ms × N + constant tail | mechanical chatter, forward kick |
| Cannon | ramp 120 ms + sawtooth thud | heavy single punch |
| Railgun | charge (freq build) → sharp ramp on shot | coil whine then slam |
| Fragment | 3 × square 25 ms | brittle scatter |
| Pulse | square 35 ms per shot | clean repeat |
| Beam | continuous 22 Hz triangle while held, no direction | sustained drone |
| Plasma | ramp 200 ms, low freq | weight, slow push |
| Ordnance | ramp 300 ms + damper release | launch heave |

Rules:

- **Direction** comes from the firing hardpoint when known (Phase B `game_object` → hardpoint
  slot map). In Phase A the shot index walks the fitted hardpoints in slot order, so a
  multi-mount build alternates left/right rather than stacking on one axis. Never
  `direction = 0` on the X axis (existing rule).
- **Hull scaling:** `size` × ship class (from `Loadout` `Ship`) attenuates large-ship haptics —
  the same weapon reads lighter on a Corvette than on an Eagle.
- **Category gains** in Configure UI: `[Weapons] kinetics / lasers / plasma / ordnance / mining`,
  each 0–200 %, default 100 %.
- Every voice lands in `VoiceLibrary`, the config catalog, and the Configure Actions list in the
  same change (standing rule — a voice the UI cannot show is not done).

## 7. Configuration surface

```ini
[Weapons]
Enabled=1
Source=Trigger          ; Trigger | Tap
PrimaryButton=-1        ; learned in GUI
SecondaryButton=-1
HullScaling=1
KineticsGain=1.00
LasersGain=1.00
PlasmaGain=1.00
OrdnanceGain=1.00
MiningGain=1.00
```

Plus a `Weapons` section in the Configure view: source selector, button learn rows, per-category
sliders, "Tap installed / not installed" status line, and an "Unknown cues" counter in Diagnostics.

## 8. Safety and failure modes

| Risk | Mitigation |
|---|---|
| Game patch breaks the tap | Export/signature check fails → tap self-disables, writes status, game runs untouched |
| Tap DLL conflicts with another proxy | Ship a proxy-chain option (load previous DLL first) like the prior art |
| Audio-thread stall | Preallocated ring only; no locks, no allocation, no file I/O in the detour |
| Wrong haptics from mis-mapped cues | Unknown IDs never fire; captured map is version-keyed |
| User wants none of it | `Enabled=0` leaves the game untouched; uninstall = delete one DLL |

Read-only guarantee: the tap never writes to game memory and never touches input.

## 9. Test plan

- **Unit:** family folding from `Loadout` symbols, cadence state machine (press/release/dedupe),
  cue-map version guard, ring reader seqlock (torn-write injection), config round-trip.
- **Harness replay:** capture real event streams to JSON and replay them through
  `WeaponEventSource` → `EffectEngine`; assert the emitted `bridge.log` signal sequence matches the
  expected voice timeline — this catches the multi-phase/cadence class of regression we have been
  bitten by.
- **Live rig:** one controlled session per family; Scott judges feel; tune magnitudes via
  `ffb-fire` first, then save as defaults.
- **Regression:** with weapons disabled, assert byte-identical signal output to today's build.

## 10. Milestones

| # | Card | Deliverable |
|---|---|---|
| W1 | Trigger source spike | DirectInput button read + `Loadout` folding, harness trace only |
| W2 | Weapon voice library | family × size voices, hull scaling, config + UI rows |
| W3 | Trigger engine | cadence state machine, per-category gains, dedupe |
| W4 | Tap DLL | proxy, hook, IPC ring, self-disable path |
| W5 | Capture + mapping | `tapcapture`, labelling pass, version-keyed cue JSON |
| W6 | Live tuning | feel pass on the rig, defaults saved |

W1–W3 ship usable gun haptics with no install step. W4–W5 make it truthful.

## 11. Open decisions

1. **Proxy name** for the tap: `dinput8.dll` (free slot, but the common choice for this kind of
   mod) or `version.dll` (quieter, less likely to be claimed).
2. **Phase A at all,** or go straight to the tap and ship nothing until it is authoritative?
3. **First weapon coverage:** kinetics only (multicannon / cannon / railgun), or the full table
   including mining?
