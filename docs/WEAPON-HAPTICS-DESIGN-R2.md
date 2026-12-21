# Weapon Haptics — Design Revision 2 (2026-12-19)

Supersedes §5 (invariants), §7 (hook), §8 (IPC), §9 (cue map), §12.1 (states) and §17
(milestones) of `WEAPON-HAPTICS-DESIGN.md`. Everything else in that document stands.
Driven by two inputs: the adversarial review (4 blockers, 13 high) and the NHOE study
(`GUIDEPOST-NHOE-LESSONS.md`).

> **Superseded in part by `WEAPON-HAPTICS-DESIGN-R3.md` (2026-12-21).** R3 replaces §R2.4
> (install and state machine, re-scoped) and the §R2.6 milestone table, and records the
> as-built corrections from the W1–W17 live work. Read R3 for anything install- or
> status-related.

## R2.1 Attribution is a stage, not a filter

The review's blocker was correct: a `PostEvent` tap proves a sound played. It does not prove
the local ship fired it. R2 inserts an attribution stage that runs *inside the tap*, where the
data lives:

```
Wwise PostEvent ─┐
Wwise SetPosition ─┼→ SpatialCache ─→ AttributedEvent ─→ ring ─→ bridge ─→ Voice
RegisterGameObj ─┘      (listener + emitters)
```

**SpatialCache.** Listener identified by Wwise listener id 1 (verified at attach; if
`SetDefaultListeners({1})` is not observed, attribution is `Unavailable` and the bridge says so
rather than guessing). Emitter positions kept in a 4096-bucket lock-free table keyed by
GameObject. Transform layout pinned to Wwise v135 (front[3], top[3], position[3] = 36 bytes) and
validated at run time. Right vector = `Top × Front` (left-handed frame); azimuth =
`dot(offset, right)/distance`, clamped [-1, 1]. Non-finite positions never enter the cache.

**Attribution predicate** — an event is `LocalVerified` only when all hold:

1. spatial sample exists (`distance_m >= 0`),
2. distance ≤ `localRadiusM` (default 30 m, configurable),
3. the emitter is not flagged NPC/other-player (flag from the tap's object registry),
4. it is not a duplicate within `dedupWindowMs` for the same emitter,
5. the event arrived within `freshnessMs` (default 2500 ms) of the position sample.

Absent any of those the event is published with `LocalVerified=0` and a reason code, and the
bridge does not fire a weapon voice. **Fallback is silence, never assumption.**

### R2.1 as-built notes (2026-12-21, t_e279e9ee)

The shipping bridge evaluates this predicate itself (the tap only publishes the raw fields), and
four points are settled here so code and spec cannot drift apart:

- **Predicate #1 is deliberately lenient.** The bridge refuses `NO_SPATIAL` only when the tap
  reports no listener / no spatial sample (tap flags bit1 or bit6). `distance_m < 0` *alone*
  does **not** refuse: 33 events in the operator capture carry `d=-1` with `fl=0`, and the
  established replay baselines fire them. Refusing them would change what the stick does, and
  diagnostics must never do that. A strict `distance_m >= 0` gate is therefore *not* what
  ships; this paragraph is the record of that decision (pinned by
  `AttributionSemanticsTests.OperatorCapture_Legacy_NoSpatial_Leniency_Is_Deliberate_And_Unchanged`).
- **`localRadiusM` is configurable.** `weapons.localRadiusM` (config.json, both the GUI and the
  harness read the same section) sets it; the default stays 30 m. Zero, negative, NaN or
  infinite values fall back to 30 (`AttributionGate.RadiusOrDefault`). The tap's own far flag
  (> 200 m) remains authoritative above whatever radius is configured.
- **`LocalVerified` is derived, not the flag word.** It means "the tap positioned this emitter
  (bit0) AND every predicate above holds at the effective radius". The tap flag word is a
  bitfield, so `fl=2` ("no listener") must read as *not* verified — the pre-t_e279e9ee parser
  treated any non-zero word as true and could show `NO_SPATIAL … yes`.
- **Classification bits 3..5 have no producer in this repo yet.** Bit 3 NPC, bit 4 duplicate,
  bit 5 stale are the protocol contract for the external tap's object registry. The bridge
  consumes them and every code renders in the reasons view, but until the tap publishes those
  bits the field counters for `NPC` / `DUPLICATE` / `STALE` read zero; real data today can only
  reach `FAR` and `NO_SPATIAL`. They are exercised end-to-end by tests with synthetic flag
  words, so the day the tap publishes them nothing else needs to change.
- **The reasons view's count chips are window-scoped.** Rows and chips both come from the same
  retained last-50 buffer, so the caption says so; the chips are not lifetime totals.

Consequence: FR-2's honesty statement changes from "hooks exactly one audio symbol" to
"hooks the audio engine's PostEvent plus the position/listener calls required for spatial
attribution, and patches code bytes in those prologues; it writes no game data structures."

## R2.2 Ring contract v2 (single producer, single consumer)

File-backed, `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous\edmoza-tap.bin`,
so a reader in another process (or a VM guest) can map it and a crashed writer leaves a
timestamped file rather than a zombie section.

**Header, 64 B:** `magic "EMTP"`, `protocol_version=2`, `header_bytes`, `slot_bytes`,
`capacity` (256; NHOE's working value — 4096 was unexamined), `game_pid`, `session_id`
(pid + process start time), `write_index` (monotonic u64, latest committed), `heartbeat_ms`,
`overflow_policy` (1 = drop newest), `flags` (bit 0 = active), reserved.

**Slot, 64 B:** `seq_version` (seqlock; odd = writing), `seq` (1-based), `tick_ms` (monotonic),
`unix_ms`, `game_object`, `event_id` (u32), `kind` (u16), `semantic_id` (u16),
`flags` (u32: playing, attached, inside, docked, has_spatial, local_verified, duplicate),
`distance_m` (f32, -1 = non-spatial), `azimuth` (f32, -1..+1), reserved.

**Reader rules (each becomes a test):**

- attach at `write_index` (tail) — never replay history on connect;
- `session_id` change ⇒ reset cursor and discard the old run;
- `write_index - last > capacity` ⇒ count the gap as dropped, jump forward;
- bounded retry (4) on torn reads, verifying `seq_version` before/after and `seq == target`;
- `seq_version` advances monotonically across restarts (never reset to 0) to defeat ABA;
- magic/version/header_bytes/slot_bytes/capacity checked before any slot is trusted.

`semantic_id` is resolved **in the producer** from a reviewed table, so the reader never hashes
event names and never needs the game's banks.

## R2.3 Cue map is capture-first

Derivation (OVL → bank → FNV-1 name) is demoted to an offline *validator*; it is not on the
critical path and cannot block a release. The shipping map is produced by capture:

1. `tapcapture` (harness command, not a wizard) records raw tap sessions to `.tapcap` with
   session id, game build, ship, and module fit.
2. Operator marks each burst with a global hotkey (RegisterHotKey, with the ED conflict list
   documented) and a 3-2-1 audible countdown; no clicking in VR.
3. The map is generated from marked windows, one row per event id, with `evidence` = capture
   id + ship + module + timestamp. **No row may ship without evidence.**
4. `lint` refuses duplicates, empty families, magnitudes outside 0..1, and missing evidence.

First coverage: multicannon, cannon, pulse, beam, plasma, railgun × small/medium/large.
Everything else is unmapped and reported as such — that is a feature, not a gap.

## R2.4 Install and state machine

- Resolve the directory containing `EliteDangerous64.exe` at install time; never hardcode a
  path, never assume `Win64`.
- Elevation when required; write to temp + atomic rename; back up any existing `dinput8.dll`
  to a manifest-tracked name; restore on uninstall; verify the written file's hash.
- Refuse to install if another `dinput8.dll` is present (no proxy chaining — ED-UP occupies
  `d3d11.dll`, so the chain workstream was invented).
- **States, each with its own copy and action:** `NotInstalled`, `InstalledNotLoaded` (file
  present, no heartbeat ever observed), `InstallFailed`, `AccessDenied`, `Running`,
  `Stale` (>2 s no heartbeat), `ProtocolMismatch`, `MapStale` (map older than game build,
  warning only), `AttributionUnavailable` (no listener transform — haptics off, reason shown).

## R2.5 Safety, precedence, and claims

- **Reader-side caps:** ≤20 starts/s, ≤3 concurrent continuous voices, token bucket in the
  bridge — not only in the tap.
- **Watchdog:** if the reader misses its deadline, release all weapon voices and call
  `FfbControl(3)`; a always-visible "Stop all forces" control does the same on demand.
- **Runtime guard:** `PlayVoice` refuses any weapon-family voice whose source is not the tap,
  and logs the refusal. Config-bound journal events cannot impersonate a weapon voice. The
  structural test stays as a secondary check.
- **Precedence:** weapon voices join the existing overlap registry (`MEM-SOURCE-OVERLAP`),
  with the MOZA-native profile's hardpoint events declared to lose to the tap.
- **Claims become measurable:** golden artifact = recorded FFB command stream (effect id, op,
  magnitude, timestamp), not bytes; latency = tap ring-write timestamp → bridge SDK send,
  p50/p95 from the harness; crashes = WER events whose faulting module is `EdMoza.Tap.dll`.

## R2.6 Milestones (single numbering — PRD §11 is superseded by this table)

| ID | Work | Exit criterion |
|----|------|----------------|
| W1 | Tap spike: `dinput8` proxy, PostEvent + SetPosition hooks, spatial cache, ring v2, status file | 10 minutes of flight with zero crashes; ring readable by an external process; listener observed |
| W2 | Capture: `tapcapture`, hotkey marking, `.tapcap` format, evidence-bearing map for 6 families × 3 sizes | map lints clean; every row cites a capture |
| W3 | Engine: classification, dedupe, caps, continuous pairing, voice library | preview timeline matches a captured session; caps proven by test |
| W4 | Install/lifecycle: exe-dir resolution, elevation, atomic write, backup/rollback/repair, all nine states | install→fly→uninstall leaves no residue; each failure state reproducible |
| W5 | Feel tuning + acceptance: magnitudes, hull attenuation, golden FFB stream, latency p95 ≤25 ms | golden stream matches within tolerance; p95 measured, not asserted |
| W6 | Diagnostics: `Stop all forces`, attribution reasons in UI, unmapped-event report | every refusal a user can see and explain |

**Shipped today (pre-W1):** `EdMoza.Weapons` — R2.3 §4 pipeline as a runnable preview
(`dist/weapons-preview-20261219.zip`), selftest + lint + timeline, 34 MB self-contained
Win x64. It proves the rules; it does not touch the game.
