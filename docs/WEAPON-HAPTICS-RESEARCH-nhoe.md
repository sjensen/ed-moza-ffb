# Weapon haptics in EdMoza — what EDUP-NHOE teaches us

Status: **research note, no code**. Source studied: `github.com/Fenris159/EDUP-NHOE` (v0.18.5,
read-only clone, unlicensed — see "Legal" below).

Purpose: gunfire, impacts, SRV and on-foot texture are the known gap between our engine and a
haptics mod. This note records how NHOE closes it, what is reusable, and the cheapest honest path
for us.

---

## 1. How NHOE gets per-shot events (the part we lack)

We currently use three trigger sources: journal events, `Status.json` flags, and memory telemetry.
**None of them carries weapon fire.** The journal has no "weapon fired" event at all — that is why
we mapped `UnderAttack` and `HullDamage` (incoming damage) but have nothing for our own trigger.

NHOE solves it by hooking Wwise — Elite's audio middleware:

- Injects as a **`dinput8.dll` proxy**, then uses **MinHook** detours.
- Resolves `AK::SoundEngine::PostEvent` by PE export name (with a byte-signature check on the
  thunk and `.pdata` bounds validation), plus hooks on RTPC, State request/apply, `SetPosition`,
  and the Motion path (`CAkMotionSource::Init` / `Execute`).
- Every `PostEvent` gives a **raw Wwise EventID** and a `GameObjectID`. Each weapon family and
  size has its own event IDs, so a PostEvent call *is* the shot signal.
- They also hook `GetIDFromString` to discover event IDs for new modules whose strings live in
  encrypted packages — i.e. the map is data-driven, not hardcoded per patch.

Frontier also still **authors Wwise Motion** content (four-channel: low, high, left trigger,
right trigger), and the PC client negotiates only two channels. NHOE captures the four-channel
source buffers before that reduction and re-emits them.

## 2. The taxonomy (transferable idea, not transferable table)

`include/edtrace/ship_weapon_routes.hpp` defines:

- `ShipWeaponFamily`: Beam, Multicannon, Pulse, Burst, Plasma, Repeater, Missile, Torpedo, Flak,
  Fragment, Mine, MiningLaser, MiningCharge, HeatSink, CausticSink, Chaff, Ecm,
  ShutdownNeutraliser, ManifestNeutraliser, PointDefence.
- `ShipWeaponSize`: Fighter, Small, Medium, Large, Huge.
- Per profile: `{start, stop, shot}` cue IDs, because continuous weapons (beam) are a start/stop
  pair while projectile weapons are discrete shot cues.

That **family × size** axis is the right model for us too — it maps cleanly onto our voice library
(a multicannon burst, a plasma accelerator thump, a beam start/stop drone).

They also scale by **hull size** (`ShipWeaponHullScale(size, ship_size)` against the game's
`spaceship_size_self`), so the same weapon reads heavier on a Corvette than on an Eagle. And they
expose per-category gains (`[ShipCombat.Weapons]` → beams, pulse/burst, multicannons,
plasma/repeaters, fragment/flak, missiles/torpedoes/mines, mining tools, plus defences).

## 3. Their output model — and where we are better

NHOE renders haptics as **two sine channels** (`LowFrequencyHz=20`, `HighFrequencyHz=52`) mixed per
category, capped by `[MozaAB6] StrengthLimit=10`. On a MOZA base that is a **shaker**: no
direction, no spring/damper, no per-voice waveform.

We drive the MOZA SDK directly with 11 primitives, direction vectors, conditions, and named voices.
So we should borrow their **event source and taxonomy**, not their output model. A multicannon in
our engine should be a sawtooth burst with a real direction, not a 52 Hz sine.

## 4. EVent bridge — the integration gift

`docs/EVENT-BRIDGE.md` documents `edup-nhoe-events.bin`: a file-backed **memory-mapped ring
buffer** (64-byte header + 256 × 64-byte slots) written into Elite's Saved Games journal folder
when `[Telemetry] PublishEvents=1`. Each slot carries:

`seq, tick_ms, unix_ms, game_object, event_id (raw Wwise), kind, semantic_id, flags, distance_m, azimuth`

Flags include `AttachedToPlayer`, `InsidePlayer`, `LocalVerified`, `Duplicate` — exactly the
gating we would need to feel *our* guns and not someone else's.

It is one-way, read-only, no sockets, no input modification. A C# reader is published in that doc.

## 5. Options for us, cheapest first

**A. Read the NHOE bridge file (fast, dependent).**
A `EdupBridgeSource` alongside our journal/status/memory sources, `MemoryMappedFile` read, 25 ms
poll. Map raw event IDs → our voices. Requires NHOE installed with `PublishEvents=1`. No injection
on our side, no game-version fragility. Cost: small. Risk: dependency on a one-month-old project
and its file format.

**B. Trigger-button approximation (independent, coarse).**
We already parse `Loadout`, so we know the equipped weapons and their sizes. Add a HOTAS fire
input path plus a per-family rate table (multicannon RPM, pulse interval, beam continuous). Gives
timing and rough per-family feel with zero injection. Cost: small. Risk: no hit confirmation, no
distinction between "trigger held on nothing" and "hitting", drifts if rates change.

**C. Our own Wwise hook (independent, faithful, expensive).**
Replicate their approach: our own injectable (or dinput8-chain companion) that detours
`PostEvent`. Full fidelity, per-shot and impacts, no third-party dependency. Cost: large —
MinHook, PE symbol resolution, anti-tamper surface, and a per-patch event-ID map. Risk: the exact
class of work we have avoided so far, and it puts a DLL in the game process.

**D. Audio transient detection (independent, hacky).**
WASAPI loopback on Elite's audio, detect weapon-fire transients. No injection and no memory
offsets, but weapon classification is unreliable and latency varies with buffer size.

## 6. Recommendation

1. **Phase 1 — A**, if we are willing to require NHOE as an optional companion: read the bridge,
   build `Loadout`-driven voice selection, ship gun haptics in days.
2. **Phase 2 — B as the no-dependency fallback** so the feature exists for users without NHOE.
3. **Phase 3 — C only if the dependency proves unacceptable**, using what we learned here.

Either way the design work is the same: a `WeaponFamily × WeaponSize` table in `VoiceLibrary` with
one named voice per family, hull-size scaling, per-category gains in the Configure UI, and gating
on `AttachedToPlayer`.

## 7. Legal

The NHOE repository **declares no license** — default is all rights reserved. We may study the
technique; we must not copy source, its comments, or its table wholesale. Raw Wwise event IDs are
facts about the game and can be derived independently (capture them ourselves, or from a session
log), but the compiled routes file is their work. We credit the project as prior art in our docs.

## 8. Open questions for Scott

- Is requiring NHOE acceptable for v1 of the feature, or must gun haptics work standalone?
- Which weapons matter first — multicannons/rails (kinetic), beams (continuous), or the mining set?
- Feel target per family, in his words, before any card is filed.
