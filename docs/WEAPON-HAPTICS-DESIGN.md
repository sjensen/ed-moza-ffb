# Design — Weapon haptics in EdMoza (event-tap only)

Branch: `feature/weapon-haptics`
Status: **design for review, no implementation**
Prior art study: `docs/WEAPON-HAPTICS-RESEARCH-nhoe.md`

## 1. Objective

Ship haptics for **ship weapon fire** — kinetic recoil, beam drone, plasma thump — driven by what
the game actually fires, with no third-party dependency and no guessing.

**Scope is the shot, not the hit.** We reproduce the gun going off: cadence, weight, which mount.
Impact, damage confirmation and kill feedback are explicitly out of scope — they are a different
event class and a different (later) card if ever wanted.

## 2. Why we have no gun haptics today

Elite's journal contains **no weapon-fire event**. Our three trigger sources are journal,
`Status.json` flags and memory telemetry; none of them can see a shot. The only authoritative
source in the running game is Wwise, the audio engine: every weapon's firing cue arrives as
`AK::SoundEngine::PostEvent` carrying a distinct `EventID`.

## 3. Rejected sources

| Source | Why rejected |
|---|---|
| Fire button + fitted weapons ("trigger tap") | **Rejected by Scott:** relying on the button press fires the haptic no matter what really happened — empty magazine, no distributor charge, hardpoint retracted, no target. A haptic that plays when the gun is silent is wrong. |
| Memory offsets for weapon state | No public offsets for weapon fire; research-heavy and patch-fragile, and it would only give ammo/heat deltas, not per-shot identity. |
| Audio loopback transient detection | Truthful in principle, but classification across ~20 weapon types with engine, music and other ships in the same mix is unreliable, and WASAPI buffering adds latency we cannot tune away. |

**Decision: one source — our own Wwise tap.** One writer, one truth.

## 4. Architecture

```
┌──────────────────── Elite Dangerous (EliteDangerous64.exe) ────────────────────┐
│  game/audio thread → AK::SoundEngine::PostEvent(eventID, gameObject)           │
│                              │                                                 │
│                    EdMoza.Tap.dll  ← MinHook detour (records only)             │
│                              │  preallocated ring, no locks, no allocation     │
└──────────────────────────────┼─────────────────────────────────────────────────┘
                               │  named shared memory  Global\EdMozaTap_v1
                               ▼
                    ┌────────────────────────────┐
                    │  EdMoza.Harness            │
                    │  TapEventSource            │
                    │   ├─ WeaponCueMap (json)   │
                    │   ├─ WeaponFireEngine      │
                    │   └─ → existing EffectEngine
                    └────────────┬───────────────┘
                                 ▼
                        MOZA SDK (AB6 / AB9)
```

The tap is a **sensor**, never an actor: it records event IDs and publishes them. Haptics are still
produced only by our engine through the MOZA SDK, exactly as today.

## 5. The tap DLL

`EdMoza.Tap.dll`, x64, deployed as a `dinput8.dll` proxy in the game product folder (`d3d11` is
already occupied by ED-UP, `dinput8` is free). All exports forward to the system DLL; input
behaviour is untouched.

**Hook resolution**
1. Parse `EliteDangerous64.exe`'s export table for `AK::SoundEngine::PostEvent` (legacy Wwise
   symbol, stable across patches).
2. Fallback: signature scan for the QueuePostEvent thunk, validated against `.pdata` bounds.
3. If neither resolves: **do not hook** — write `tap-status.json` with the reason and let the game
   run untouched. A patch shows up as "tap unavailable", never as a crash.

**Detour body** — record `{event_id, game_object, tick_ms}` into the ring. No file I/O, no
allocation, no locks on the audio thread. Every ID is recorded; filtering happens in the reader, so
a new weapon is a mapping change, not a DLL change.

**Unload** — unhook in `DllMain(DETACH)`; MinHook trampolines released in reverse order.

## 6. IPC contract

Named shared memory `Global\EdMozaTap_v1` — 4096 slots × 64 bytes, seqlock per slot, header with
magic, version, capacity, heartbeat.

| Offset | Type | Field |
|---:|---|---|
| 0 | u64 | seq_version (odd = write in progress) |
| 8 | u64 | seq |
| 16 | u64 | tick_ms |
| 24 | u64 | unix_ms |
| 32 | u64 | game_object |
| 40 | u32 | event_id |
| 44 | u16 | kind |
| 48 | u32 | flags |
| 52 | u32 | reserved |

`TapEventSource` polls at 4 ms, discards torn reads, re-attaches cleanly across game restarts, and
survives the tap being absent (`Unavailable`; existing voices keep working).

No files are written into the user's Saved Games folder. A debug flag can mirror the ring to a log
for offline replay.

## 7. Building our cue map

We ship no one else's event table. We derive ours from the game.

**Capture protocol (one session, ~20 minutes at the stick):**
1. Build a ship with fire groups split **one weapon family per group**.
2. Run `EdMoza.Harness tapcapture --out tap-raw.json`.
3. Fire each group in turn: 10 s sustained, 3 s pause, 3 single presses.
4. Repeat for fitted ordnance (missile, torpedo, mine, chaff, heat sink) that cannot share a group.

**Cadence is the fingerprint** — a 5.5/s repeat is a multicannon whether or not we recognise the
ID; a start/stop pair is a beam; one cue per press is ordnance. Combined with the fire-group
labelling, that yields an unambiguous map without depending on anyone else's work.

Output `data/weapon-cues-<gameversion>.json`, version-keyed:

```json
{
  "game_version": "4.5.0.1",
  "captured_at": "2026-12-19",
  "cues": [
    { "event_id": 3203014093, "family": "Multicannon", "size": "Medium", "role": "shot" },
    { "event_id": 4166670108, "family": "Beam",        "size": "Medium", "role": "start" },
    { "event_id": 4166670109, "family": "Beam",        "size": "Medium", "role": "stop"  }
  ]
}
```

**Size** comes from the fitted `Loadout` at capture time (`Slot: MediumHardpoint3` → Medium;
`Item` → family). Unmapped IDs at runtime are counted in Diagnostics and **never fire** — a mapping
gap must never become wrong haptics.

## 8. Voice layer

One named voice per family, scaled by size, driven by our existing primitives:

| Family | Composition | Intent |
|---|---|---|
| Multicannon | sawtooth burst 40 ms × N + constant tail | mechanical chatter with forward kick |
| Cannon | ramp 120 ms + sawtooth thud | heavy single punch |
| Railgun | freq-build charge → sharp ramp on shot | coil whine then slam |
| Fragment | 3 × square 25 ms | brittle scatter |
| Pulse | square 35 ms per shot | clean repeat |
| Burst | 3 × square 30 ms at 6/s | grouped rip |
| Beam | continuous 22 Hz triangle, start/stop gated | sustained drone |
| Plasma | ramp 200 ms, low frequency | weight, slow push |
| Ordnance | ramp 300 ms + damper release | launch heave |
| Mining | laser hum / abrasion grind / seismic charge | distinct from combat |

Rules:
- **Direction** from a `{game_object → hardpoint slot}` map built at ship change from `Loadout`, so
  left and right mounts push opposite ways. Never `direction = 0` on X (existing rule).
- **Hull scaling:** same weapon reads lighter on a Corvette than an Eagle.
- **Category gains** in Configure: kinetics / lasers / plasma / ordnance / mining, 0–200 %.
- Every voice lands in `VoiceLibrary`, the config catalog and the Configure Actions list in the
  same change (standing rule).

## 9. Configuration surface

```ini
[Weapons]
Enabled=1
HullScaling=1
KineticsGain=1.00
LasersGain=1.00
PlasmaGain=1.00
OrdnanceGain=1.00
MiningGain=1.00
```

Configure view: tap status line (`installed / absent / signature mismatch`), the five gains, and an
"unmapped cues" counter in Diagnostics.

## 10. Safety and failure modes

| Risk | Mitigation |
|---|---|
| Game patch breaks the tap | Symbol/signature check fails → no hook, status file, game untouched |
| Proxy conflict | Proxy-chain option (load any previous `dinput8.dll` first) |
| Audio-thread stall | Preallocated ring only; no locks, allocation or I/O in the detour |
| Wrong haptics from bad mapping | Unmapped IDs never fire; map is version-keyed; capture is cadence-verified |
| User wants none of it | `Enabled=0`, or no DLL installed — game behaves exactly as today |

Read-only guarantee: the tap never writes game memory and never touches input.

## 11. Test plan

- **Unit:** cue-map version guard, seqlock reader under injected torn writes, cadence classifier
  against synthetic event streams, config round-trip.
- **Harness replay:** real captures replayed through `TapEventSource` → `EffectEngine`, asserting the
  emitted signal timeline matches the expected voice sequence (catches the multi-phase regression
  class we have been bitten by).
- **Live rig:** one session per family; tune magnitudes via `ffb-fire`, then bake defaults.
- **Regression:** weapons disabled ⇒ byte-identical signal output to today's build.

## 12. Milestones

| # | Card | Deliverable |
|---|---|---|
| W1 | Tap spike | DLL loads, resolves `PostEvent`, ring readable by harness, self-disable path proven |
| W2 | Event capture | `tapcapture` + one labelling session → `weapon-cues` JSON |
| W3 | Fire engine | event → voice dispatch, dedupe, hardpoint direction, hull scaling |
| W4 | Voice library | family × size voices wired into Configure + Diagnostics |
| W5 | Live tuning | feel pass on the rig, defaults saved, docs updated |

Nothing meaningful ships before W2 — that is the card that turns a hook into data.

## 13. Open decisions

1. **Proxy name:** `dinput8.dll` (free slot, conventional) or `version.dll` (quieter)?
2. **First coverage:** kinetics / lasers / plasma / ordnance, or include mining from the start?
3. **Delivery:** manual copy with an "Enable weapon tap" button in Configure, or a separate
   download with its own instructions?
