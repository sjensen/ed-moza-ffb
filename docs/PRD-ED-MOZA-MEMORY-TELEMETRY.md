# PRD — ED→MOZA FFB Bridge: Memory Telemetry for G-Force / Motion Input

Version: 0.1 (DRAFT — PRD first, per Scott)
Status: CANDIDATE — no committed implementation. Prototype requested.
Author: Chief (grounded against verified source data, 2026-09-24)

---

## 1. Context

The ED→MOZA FFB Bridge currently reads **journal + Status.json** and maps discrete
game actions (hardpoints, gear, jumps, damage) to FFB effects. That works and feels
excellent in play.

**Continuous motion** (throttle position, G-forces, ship velocity, orientation) is
NOT available in the journal or Status.json — we proved this against the official
Journal Manual v23: there is no speed/throttle/acceleration field and no keyboard
input logging. This blocks effects that depend on sustained motion (throttle-position
rumble, G-force/mass pull, sustained boost force), and it's the "boost/fire/throttle
problem" from the parking lot.

**Motion sim rigs do react to throttle and G-changes in real time.** Their method is
the key: they do NOT read the journal — they read the game's **process memory directly**
via community-maintained memory pointers.

## 2. Known solution from the sim-rig ecosystem (verified)

Three independent projects confirm the same mechanism for ED:

| Project | What it does | License | Notes |
|---|---|---|---|
| **Wagnard / EliteDangerous-Motion-Pointer** | Pointer XML (byte-offset chains) for FlyPT Mover | MIT | Active: updated 2026-09-02 for game **4.4.1.0** |
| **ashupp / EliteDangerousTelemetryProvider** | Memory-pull provider for SimFeedback/SFX-100 | GPL-3 (+ bundles rewolf-wow64ext, LGPL3) | Reference/research only — see License discipline |
| **Departed Reality / DR Sim Manager** | Uses memory pointers for motion; documented what's readable | — | Exposes Orientation (roll/pitch/yaw), Acceleration (G), Speed |

### The mechanism
ED exposes **no native telemetry API** and **no official network protocol for motion**.
These tools attach to the running `EliteDangerous64.exe` process and read float values
at fixed **pointer chains** (base pointer → sequence of byte offsets). Each telemetry
value has its own offset chain. The chains are community-maintained and **change with
every game update** — hence reissued XML after each patch.

### Verified data surface (from Wagnard `EliteDangerous64_Offsets.xml`)
Same fields for both **Horizons** and **Odyssey** sections, for **Ship** and **SRV**:

- **Speed** — ship velocity (m/s in-game units)
- **Surge** — longitudinal acceleration (fore/aft G)
- **Sway** — lateral acceleration (left/right G)
- **Heave** — vertical acceleration (up/down G)
- **Roll / Pitch / Yaw** — orientation / rotation rates

So memory reading yields a **complete continuous-motion picture** that the journal
cannot: real-time speed + 3-axis acceleration + orientation. This is exactly what
"reacts to throttle and movement" needs.

## 3. Goal

Prototype a **memory-telemetry reader** for the ED→MOZA bridge so sustained, motion-
derived FFB effects become possible — while **keeping journal/event effects intact**.

### The dual-source architecture (Scott's stated vision, confirmed)
- **Journal + Status.json = discrete EVENT effects** (hardpoints, gear, jumps, damage, supercruise entry/exit). Already done, works.
- **Memory telemetry = continuous MOTION effects** (throttle/speed rumble, G-force mass-pull, orientation feel).

Both sources feed one `EffectEngine`. A memory effect (e.g. G-force pull, boost rumble)
can coexist with an event effect (e.g. hardpoint thump).

## 4. First deliverable — SOURCE OVERLAP MAP

**Task 1 (explicitly called out by Scott): determine the overlap between the two
sources.** Deliver a concrete table:

- **Fields available ONLY in memory** (journal cannot provide them): Speed, Surge,
  Sway, Heave, Roll, Pitch, Yaw (continuous) — the motion surface.
- **Fields available ONLY in journal/Status**: all discrete game events (FSDJump,
  SupercruiseEntry/Exit, HullDamage, UnderAttack, Hardpoints, Gear, docking, etc.),
  plus static state flags.
- **Any true overlap** (same semantic available both ways): early read suggests NONE
  of the motion fields appear in Status.json — they are complementary, not redundant.
  This must be confirmed empirically, not assumed.

This map is the prerequisite for the effect design: which effects can only come from
memory, which only from journal, and whether any single effect has two feeds to fuse.

## 4b. Product decisions (Scott, 2026-09-24 — APPROVED, binding)

1. **Independent ON/OFF toggle in the UI.** The memory-telemetry path gets its own
   kill switch so it can be **disabled instantly if there is drift**. Independent from
   the journal/event path (which stays always-available).
2. **Separate, isolated force configuration.** Memory-driven forces get **their own
   config surface** — controlled as separately as possible from the discrete event
   effects. Own mapping, own intensities, own envelopes.
3. **North-star principle: we are NOT driving a sim rig — we are sending HAPTIC
   FEEDBACK to a stick.** Raw continuous G/speed data will make the stick "jump around
   all the time" if fed through naively. Memory telemetry MUST be conditioned before it
   reaches the stick:
   - **Gating/thresholding** — a sustained force only engages above a meaningful
     threshold (e.g. boost onset, significant G), never constant low-level chatter.
   - **Envelopes (attack/decay)** — forces ramp up/down rather than snap, so it feels
     like a haptic pulse, not a vibration.
   - **Damping / low-pass** — reject jitter and micro-oscillation from noisy floats.
   - **Magnitude scaling** — map G/speed ranges to subtle stick forces, not raw values.
   The effect of a memory input should be a deliberate, bounded haptic buzz/pull —
   derived from motion, but presented as feedback, never as raw telemetry.

## 5. Prototype scope (M-series proposal)

### M3-MEM-PROTO (this feature)
- **Memory reader module** (`EdMoza.Memory` or submodule of harness) that attaches to
  `EliteDangerous64.exe` and pulls the Wagnard offset fields: Ship+SRV speed, surge,
  sway, heave, roll, pitch, yaw (Horizons + Odyssey).
- **Config-driven offset table** (load offset chains from XML — mirrors the community
  format so we can adopt updated pointers without code changes).
- **Independent UI ON/OFF toggle** (drift kill-switch) + **separate config surface**
  for memory forces — isolated from the discrete event effects (per §4b decisions).
- **Haptic conditioning pipeline** (per §4b #3): gating/threshold, attack/decay
  envelope, damping/low-pass, magnitude scaling — so memory forces reach the stick as
  bounded haptic pulses, never raw continuous telemetry.
- **Zero-hardware testable**: replay/dump captured memory samples through the engine;
  deterministic verification like M2's zero-HW replay. (A process-memory call itself is
  Windows-only; tests use a captured-sample harness, not a live game.)
- **Source-overlap map** (Section 4) as an explicit deliverable of the first pass.
- Runs alongside the existing journal path — no regressions to current effects.

### NOT in prototype scope
- Physical stick force (M3-HW, hardware-gated — AB6 inbound).
- Any change to existing journal/Status effects.
- Windows CI (see Risks).

## 6. Design sketch (for the prototype)

```
ED process memory ──► MemoryTelemetry (offset chains, config-driven)
                        │  Speed, Surge/Sway/Heave, Roll/Pitch/Yaw   (continuous)
                        ▼
                   ┌─ EffectEngine (existing) ──► MBUS of effect drivers
ED journal        ─┤  discrete events (existing)
Status.json       ─┘  state flags (existing)
```

- New: `MemoryTelemetry` emits **continuous** drift/cause streams into the same
  effects pipeline the journal does, without disturbing event mapping.
- Platform seam: process-memory access is **Windows + same-machine** (the AB6 attach is
  already Windows-side hardware). Reader isolated behind an interface so tests run on
  captured samples cross-platform.

## 7. Risks & mitigations

1. **Offset fragility (high).** Offsets change every game patch. **Mitigation:** the
   community already maintains & republishes them fast (Wagnard republished for 4.4.1.0
   on 2026-09-02). Config-driven XML = adopt updated pointers, no code change. We do NOT
   reverse our own — we consume the maintained pointer set.
2. **Portability (medium).** Process-memory reading is Windows-only; harder headless CI.
   **Mitigation:** interface-separated reader + captured-sample harness for tests; live
   attach is a runtime concern, not a build/CI one.
3. **Update-breaks-existing-feel (medium).** A bad pointer could inject garbage.
   **Mitigation:** memory effects are a separate, additive path; kill-switch config; no
   impact to journal effects which stay the solid base.
4. **License discipline (carried).** Wagnard = **MIT** (safe to adopt pointers).
   ashupp/SimFeedback = **GPL-3** (+ LGPL wow64) — **reference/research only; do NOT
   copy code or offsets from it** into our MIT-able project. We read offsets from the
   MIT Wagnard set; we reference (not copy) ashupp for technique.
5. **Anti-cheat / ToS (unknown, needs a call).** Reading game process memory is what the
   motion ecosystem does, and ED is PvE-heavy, but it's a gray area vs Frontier ToS.
   **Mitigation:** surface this explicitly to Scott before production momentum commits
   us; prototype is fine to evaluate the risk.

## 8. NFRs

- **Latency:** memory effects must not add perceptible lag (real-play feel today is
  excellent — preserve it). Target ≤50ms driver tick, ≤100ms usable — consistent with
  NFR-1 intent for continuous framing.
- **Stability:** reader must not crash/hang the game; safe attach/detach, bounded reads.
- **Configurability:** offset table + effect intensity/mapping in config (consistent
  with the existing config editor).

## 9. Milestones

Research stream (executed by the `research` agent on DeepSeek, PRIOR to/alongside build;
deliverables feed PROTO-1/2 — cards `t_0040932a`, `t_bf213338`):
- **M3-MEM-RESEARCH-1** (`t_0040932a`): OS ecosystem deep-dive → `docs/MEM-ECOSYSTEM-RESEARCH.md`
  (pitfalls catalog, attach/read failure modes, what we adopt license-safe, watch-list for fixes)
- **M3-MEM-RESEARCH-2** (`t_bf213338`): DCS action→force mapping → `docs/DCS-FFB-MAPPING.md`
  (how DCS turns G-load/airspeed/control-load into stick force; recipe to replicate for each ED action)

Build stream (carried by `coader`):
- **M3-MEM-PROTO-1** (`t_b2d61349`): Overlap map (Section 4) + memory reader stub with config-driven
  offset table (fix-import capable) + independent UI toggle + separate config surface + captured-sample
  harness + test-isolation (back up/restore). Judged.
- **M3-MEM-PROTO-2**: Wire memory continuous effects into EffectEngine; apply haptic conditioning
  (gating/envelope/damping/scale, per §4b #3); verify coexist with journal effects. Judged.
- **M3-HW** (later, hardware-gated): physical AB6 force incl. motion effects.

## 9b. Git / branch discipline (mandatory — Scott, 2026-09-24)

Keep branch sprawl in check:
1. **Prefer ONE active branch per prototype.** The M3-MEM prototype lives on its
   `t_b2d61349` branch. Do not scatter related work across multiple long-lived branches.
2. **Research = docs; land promptly.** Research deliverables are markdown in `docs/` —
   open a PR to `develop` when the doc is complete, merge, delete the branch. Research
   cards must NOT accumulate long-lived branches with divergent code.
3. **Prune done work.** When a card's branch is merged into `develop`, delete the local
   branch and remove its worktree (`git worktree remove --force`, `git worktree prune`).
4. **Only these are long-lived:** `main`, `develop`, and the ONE active prototype branch.
   Everything else is short-lived, merged + deleted fast.
5. **Merge cadence:** land completed docs/features to `develop` promptly; don't let PRs
   (#9 harness, #14 parking-lot, #15 PRD) linger unmerged beyond their review.
6. **Corollary:** if a card needs rework, do it on its existing branch (amend/new commit)
   — never fan out fresh branches per iteration.

## 10. Open questions for Scott

1. **ToS acceptance** (Section 7 #5) — ✅ **APPROVED** (2026-09-24, user directed:
   "ok I approve it, lets work on it"). Prototype + production direction green-lit.
2. **Effect mapping intent** — which motion→FFB mappings matter most first (throttle
   rumble vs G-force pull vs orientation feel)? Drives proto-2 priorities. (OPEN)
3. **Windows test scope** — is the AB6 attach/DLL setup on the Windows box available for
   live-reader testing once the prototypes are judged? (Deterministic capture tests are
   cross-platform; live attach test needs the Windows/game environment.) (OPEN)

## 11. References (local, MIT/research only)

- `~/sdks/moza/community/EliteDangerous-Motion-Pointer/` (Wagnard, MIT) — offset XML
- `~/sdks/moza/community/EliteMotionTelemetry/` (DerTomDerTwitch, BSD-3) — offset JSON + LibElite submodule
- `~/sdks/moza/community/EliteDangerousTelemetryProvider/` (ashupp, GPL-3 — reference only)
- `docs/PARKING-LOT.md` — boost/fire/throttle problem this addresses
- Official ED Journal Manual v23 — proves journal cannot source motion (search: 0 hits)