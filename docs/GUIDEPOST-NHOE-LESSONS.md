# Guidepost: what EDUP-NHOE already solved (and what we take from it)

Read of the NHOE source at `/home/scott/.hermes/profiles/chief/cache/scratch/nhoe` (commit
`63d566b`), focused on the three things our design was missing: **attribution**, the **ring
contract**, and **classification**. NHOE is unlicensed, so this document records *mechanisms
and evidence*, not code or tables. Every claim below cites the file and line it came from.

## 1. Attribution — the part we had no mechanism for

The review's D01 was right: a `PostEvent` tap tells you a sound played, not whose gun fired it.
NHOE solves it with a **spatial cache** built from Wwise position calls, and the solution is
smaller than it looks.

- **The listener has a known, stable id.** Elite registers IDs 1..8 and calls
  `SetDefaultListeners({1}, 1)`; NHOE hard-codes `kPlayerListenerId = 1`
  (`include/edtrace/spatial_cache.hpp:37-39`), verified against the binary, not guessed.
- **`SetPosition` is hooked, not inferred.** `UpdateSingle(object, transform)` stores the
  listener transform when `object == 1`, and every other object in a 4096-bucket table
  (`spatial_cache.hpp:52-96`). `UpdateMultiple` picks the transform *nearest the listener*
  when an emitter has several positions (`:98-125`) — exactly what multi-hardpoint ships do.
- **Distance and azimuth come from the transforms.** Distance is Euclidean; azimuth is the
  dot product of the offset with the listener's **right** vector, clamped to [-1, 1]
  (`:146-157`). The right vector is `Top × Front` because Wwise's frame is left-handed
  (`:60-80`) — a detail that silently inverts left/right if you guess it.
- **Transform layout is fixed and checked.** `AkTransform` is 36 bytes:
  front[3], top[3], position[3] (`spatial_cache.hpp:15-20`). Wwise v135 is pinned.
- **Non-finite positions are dropped** (`FiniteVec3`, `:185-187`) — a guard we would otherwise
  forget and then wonder why the base slammed once in a while.
- **The cache is lock-free and allocation-free** via seqlock + bucket hash, because
  `SetPosition` fires at emitter rate and must never queue behind event processing
  (`:28-34`, `:198-267`).

**Consequence for us:** attribution is a *precondition*, not a filter. If the spatial cache has
no listener transform, the correct behaviour is `Unavailable` — not "assume local". NHOE makes
the same choice by only setting `kEventFlagHasSpatial` when `distance_m >= 0`
(`include/edtrace/event_bridge.hpp:73`, `:114-115`).

## 2. The ring contract — file-backed, with session identity

Our §8 described a slot, not a ring. NHOE's is a complete contract worth learning from
(`include/edtrace/event_bridge.hpp:77-137`):

**Header (64 B, one cache line):** magic, version, header_bytes, slot_bytes, capacity,
**game_pid**, **session_id** (unique per launch), **write_seq** (latest committed 1-based
sequence), **heartbeat_ms**, flags (bit 0 = active), 3 reserved words.

**Slot (64 B):** `seq_version` (seqlock, odd = being written), `seq`, `tick_ms` (monotonic),
`unix_ms`, `game_object`, `event_id` (u32), `kind` (u16), **`semantic_id` (u16)**,
`flags` (u32), `distance_m` (f32, -1 = non-spatial), `azimuth` (f32, -1..+1), reserved.

Reader rules that matter (`:249-316`):

- **Attach from the tail by default** — a late-attaching reader must not replay the last 256
  events on connect.
- **Session change resets the cursor.** `if (session != session_id_) { session_id_ = session; last_seq_ = 0; }`
  — this is precisely the stale-run guard our FR-W10 promised and did not implement.
- **Gap accounting:** if `write_seq - last_seq_ > capacity`, count the difference as dropped and
  jump forward. Overflow policy is explicit, not implied.
- **Bounded retry on torn reads** (4 attempts), and a version check on magic/version/slot
  bytes/capacity before trusting anything.
- **`seq_version` is never reset to zero across restarts** (`:168-188`) — it advances
  monotonically so a reader already mapped through a game restart cannot be fooled by ABA.
  This is a subtle bug we would have shipped.

**File vs section:** NHOE uses a *file* in Saved Games (`edup-nhoe-events.bin`, `:15`) so the
reader can map it from another process or a VM guest. We planned `Global\EdMozaTap_v1` — a
global named section is the wrong tool: it is machine-wide, has no session identity, and a
crashed writer leaves a zombie. Adopt the file-backed approach with our own name, or a
`Local\` section keyed by pid **plus** `session_id` in the header.

## 3. Classification — resolve once, in the producer

NHOE publishes **two** ids: the raw Wwise `event_id` and a stable `semantic_id`
(`:27-66`, `:112`). The semantic enum is a compile-time contract (`MiningRigDeployBarStart`,
`FuelScoopStart`, …), so downstream consumers never need a name table, never hash strings, and
never guess. `semantic_id = 0` means "raw, unclassified".

That kills our circular OVL→name→FNV-1 derivation as a *dependency*: classification belongs at
the producer, where the event is still known, and the reader gets a stable id. Derivation
becomes an offline tool for building the producer's table, exactly as the review recommended.

NHOE also carries explicit quality bits per event (`:69-75`):

| bit | meaning |
|---|---|
| 0 | `Playing` — Wwise returned a non-zero playing id |
| 1 | `AttachedToPlayer` — emitter attached to the player |
| 2 | `InsidePlayer` — player inside the emitter |
| 3 | `DockedInShip` |
| 4 | `HasSpatial` — distance valid and finite |
| 5 | `LocalVerified` — passed local ownership/proximity/dedup |
| 6 | `Duplicate` — inside the dedup window |

The verification suite states the acceptance rules in executable form
(`verification/event_bridge.cpp:204-246`): a spawn is `LocalVerified` only when it is positioned,
within 2.5 s, closer than ~30 m, not a duplicate within 500 ms, and not an NPC emitter. Distant,
stale, failed, and NPC events are explicitly *not* verified. That is the test we should copy in
spirit: assert the negatives.

## 4. What we adopt, and what we deliberately do not

**Adopt (mechanism):**
1. Listener id = 1, verified at runtime; transform layout pinned; distance + azimuth computed
   from transforms with the left-handed right vector.
2. A spatial cache separate from the event queue, lock-free, with finite-value guards.
3. Header carries session_id + pid + write_seq + heartbeat; reader attaches at tail, resets on
   session change, accounts for gaps.
4. Producer resolves a stable semantic id; readers never hash names.
5. Quality bits per event, with `LocalVerified` meaning "positioned, near, fresh, not duplicate".
6. A verification suite that asserts the negative cases (far, stale, NPC, duplicate).

**Do not adopt:**
- NHOE's exact slot layout or flag numbering — ours must be independently derived for this
  project's needs (and to keep the provenance claim true).
- Its semantic id table — that is Frontier content, and its ids are NHOE's invention.
- A machine-global section name.
- Hooking more than we need: NHOE also hooks SetPosition/SetListenerPosition. We need those for
  attribution, and that expands the honesty statement in FR-2 from "one audio symbol" to
  "one audio symbol plus the position calls for spatial attribution". Say so plainly.

## 5. Consequences for our design (folded into Revision 2)

- **Attribution becomes a first-class stage:** `Tap → SpatialCache → AttributedEvent →
  CueMap → Voice`. No spatial sample = `Unavailable`, and no haptic.
- **Slot grows:** `semantic_id` (u16), `distance_m` (f32), `azimuth` (f32), `flags` →
  `LocalVerified` is a bit, not a field.
- **Reader contract** gets the tail-attach, session-reset, gap-accounting rules, and a
  restart test in W1 exit criteria.
- **Cue map becomes capture-first**; offline derivation is an optional validator.
- **Hooks:** `PostEvent` + `SetPosition`/`SetMultiplePositions` (+ `RegisterGameObj` for
  lifecycle). Each one is named in FR-2's amendment, with the code-patch disclosure.

## 6. Open questions this raised

1. Does Elite post a distinct dry-fire / empty-magazine cue? NHOE's map does not answer it, and
   the capture must — it is D03's blocker.
2. Is `SetDefaultListeners({1})` stable across 4.5.x builds, or must we resolve the listener id
   per session? NHOE pins it; we should verify at attach and fall back to "unavailable".
3. NHOE publishes 256 slots — do we need 4096? Its capacity choice is evidence that 256 is
   enough for discrete post events at fire rates; our 4096 was unexamined.
