# EPIC DESIGN — Named Reusable Composed-FFB Voices
**Epic:** t_20e2567c · **Status:** Design (pending operator approval) · **Date:** 2026-10-17
**Owner:** Scott / Chief (design), Judge (gate) · **Scope:** ED→MOZA AB6 engine + Configure UI + CLI test harness

## 0. HARD OPERATOR CONSTRAINTS (non-negotiable, 2026-10-17)

1. **NEVER modify/touch an existing tuned voice.** Cargo scoop, hardpoints, landing gear, SRV
   deploy/retrieve, Hyperspace sway, cargo collect, FSD charge sweep are gold-standard. The
   operator will NOT re-tune them. Any feature that changes an existing voice's behavior WITHOUT
   explicit operator opt-in is a blocker.
2. **Migrate one-for-one.** The named-voice system must reproduce every existing voice EXACTLY —
   identical primitives, sequences, directions, timing, phase offsets, and resulting feel. A
   migration test asserts byte-for-byte equivalent output (same register/send/start signal
   stream) for each migrated voice vs the current source-built one. Zero behavioral drift.
3. **Config with no rebuild.** Tuning a voice must be a config/UI edit that applies (live or on
   restart) — never a code change + rebuild + redeploy. This is what frees the operator from the
   build cycle.
4. **The Configure UI is the definitionally hard part.** A full dedicated DESIGN SESSION
   (operator + Chief) is required BEFORE implementation, centered on the voice model, editor, and
   event-assignment UX. No implementation cards until that deepened design is agreed.

## 1. Problem

Today a "voice" is a hardcoded `EffectSpec` in `EffectMap.cs` / `EffectEngine.cs`. Tuning a voice
(SRV deploy click→grind→thump, cargo scoop click→hydraulic→click, Hyperspace two-voice ∞ sway)
required editing code, rebuilding, redeploying. The compositions we built live are locked in
source. We already built the *primitive* test layer (`ffb-fire`) and per-effect *overrides*
(`recorded-defaults.json`), but neither lets Scott:

- NAME a composition and reuse it,
- compose primitives in SEQUENCE, in PARALLEL (layered), AND with PAUSES,
- bind a named voice to an event (journal/status-flag) declaratively,
- TEST a voice on the rig live without ED, before assigning it.

A single `sine 0.3 / 1500ms` is usually NOT the right feel (operator observation) — most good
voices are 2–5 primitives arranged in time. This epic makes that arrangement first-class.

## 2. What already exists (reuse, don't rebuild)

| Capability | Where | Reuse for |
|---|---|---|
| Multi-phase timeline (back-to-back on ONE block) | `ScoopPhase`, `EffectSpec.Phases`, `FireScoopSequence` (EffectEngine.cs:1585), `_scoopCadence` timer | sequences + pauses |
| Per-phase directions (dirX/dirY, phase corner) | `ScoopPhase.DirectionX/Y`, `EffectSpec.DirectionX/Y/Phase` | direction-correct primitives |
| Override-aware engine (`tuned.Magnitude > 0` wins) | `OverrideFor(cause)` + `recorded-defaults.json` overlay | voice storage reads |
| Config single-source-of-truth | `Config.MemoryForceConfig`, `ConfigMapper`, `ConfigureView.axaml` | voice persistence + UI |
| Two-voice parallel (∞ sway) | `SpaceTurbulenceVoice("x"/"y")`, phase-offset, same block | proof parallel works on one block |
| Live primitive fire + save | `EdMoza.Sdk ffb-fire`, `ffb-save` | test harness primitives |
| Literal single-slot persistence | `Config.Effects` / Configured Actions | keep (flat single effects remain supported) |

**Gap:** no named voice *model*, no data-driven *layer* (two+ blocks running different primitives
simultaneously), no *event→voice* binding, no *voice* test command, no *voice* UI.

## 3. Proposal — a "Voice" as layered tracks of timed primitives

### 3.1 Data model (the centerpiece)

```jsonc
// A named voice = one or more TRACKS, played as one labelled gesture.
{
  "voices": {
    "cargo_scoop_down": {
      "name": "Cargo Scoop Down",
      "block": "auto",                       // auto-allocate a fresh block, or a fixed slot
      "tracks": [                            // TRACKS PLAY IN PARALLEL (layered)
        {
          "seq": [                           // WITHIN a track = SEQUENCE (one after another)
            { "type": "square",  "mag": 0.25, "dur_ms": 60,  "dir_y": 18000 },
            { "type": "constant","mag": 0.0,  "dur_ms": 500, "note": "pause" },
            { "type": "triangle","mag": 0.08, "dur_ms": 2400, "period_ms": 30, "dir_y": 0 },
            { "type": "square",  "mag": 0.18, "dur_ms": 40 }
          ]
        }
      ]
    },
    "hyperspace_sway": {
      "name": "Hyperspace Sway",
      "tracks": [                            // TWO PARALLEL TRACKS = the ∞ (Lissajous)
        { "seq": [ { "type":"sine","mag":0.06,"dur_ms":0, "period_ms":400,  "dir_x":9000,  "phase":0 } ] },
        { "seq": [ { "type":"sine","mag":0.06,"dur_ms":0, "period_ms":200,  "dir_y":18000, "phase":9000 } ] }
      ]
    }
  }
}
```

**Composition rules (the three things Scott named):**
- **Sequence** = multiple primitives in one track's `seq`, played one after another (the existing
  `FireScoopSequence` cadence; a `mag:0` / `constant 0.0` entry = a pause).
- **Layered/parallel** = multiple `tracks`, each on its OWN block, started at the same time
  (generalizes the two-voice ∞-sway; parallel tracks are exactly the "on top of each other" case).
- **Pause** = a `mag:0` step that holds the block silent for `dur_ms` (already the working pattern).

Each primitive reuses every existing field: `type`, `mag`, `dur_ms`, `period_ms`, `axis`,
`dir_x`, `dir_y`, `phase`. No new primitive semantics — only a NAMING + COMPOSITION container.

### 3.2 Player (engine)

- Extend the existing cadence machinery: a voice with 1 track = today's `FireScoopSequence`.
  A voice with N tracks = N coordinated sequence-players, one per block, sharing one cadence
  timer and one gate (so a re-fire cancels all tracks of the previous voice — no stacking).
- Each track's `seq` paces by wall-clock (reuse `_clock()`-anchored cadence), phases supersede
  on the same block (no reopen).
- `Voice` playback honors `MasterGain` and the per-axis `EffectiveXDirection` fallback exactly
  like today's voices. Layered tracks must allocate distinct blocks (the base has 80).
- A named voice is resolved in this precedence: named-voice binding → per-effect override →
  flat `EffectSpec` default. So a legacy flat config row keeps working.

### 3.3 Event binding (the "use them when specific events occur" part)

- New config map: `voiceBindings: { "<event-or-flag>": "<voiceName>" }`.
- Works for journal events (`MaterialCollected`, `FSDJump`, `StartJump( Hyperspace)`, …) and
  status-flag transitions (`Gear:ON`, `CargoScoop:ON`/`:OFF`, `HardpointsDeployed`, …) — the same
  triggers the engine already consumes.
- Binding a voice to an event REPLACES that event's effect (both flat and multi-voice) — it's the
  declarative way to say "when this happens, play THIS named voice."
- Overlap/suppression rules (the MOZA takeover gates, SRV-vs-ship gating) apply identically.

### 3.4 Configure UI

- **Voices section** (new): list all named voices; open a voice to see its tracks/sequence as a
  readable timeline (not raw JSON — "Square 0.25/60ms → pause 500ms → Triangle 0.08/2400ms …").
- **Voice editor**: add/remove tracks; add/remove steps; edit type/mag/dur/period/axis/dir/phase.
  Default snapshots of the tuned compositions (Hyperspace sway, cargo scoop down, hardpoints,
  landing gear, SRV deploy/retrieve) ship as the initial voice library so Scott re-uses what we
  built, and they remain data (editable) instead of hardcoded.
- **Assignment**: dropdown per Configured Action / status flag → select a named voice (or "none").
- **TEST function** (`▶ Test` per voice + a global Test pane): fires the named voice on the rig
  live, no ED needed — reuse the `ffb-fire` SDK path but for a whole named voice.

### 3.5 CLI test harness

- `EdMoza.Sdk.exe voice-test --voice cargo_scoop_down` — plays a named voice on the base.
- `EdMoza.Sdk.exe voice-list` / `voice-save --name X --seq ...` — inspect / persist.
- Keep `ffb-fire` for raw primitives; `voice-test` is the composed-voice equivalent.

### 3.6 Migrate the tuned compositions into the library

Seed the initial voice library by converting the CURRENT tuned recipes from source consts into
voice entries: cargo scoop deploy/retract, hardpoints deploy/retract, landing gear, SRV
deploy/retrieve, Hyperspace sway (2-track), FSD charge sweep (kept as the engine's sweep seam —
it's a live-frequency build, not a fixed primitive list), cargo collect. This is the "we have
built up voices … reuse the ones we have created" requirement.

## 4. Phased implementation (decomposable into cards under the epic)

| Phase | Deliverable | Depends on |
|---|---|---|
| **V0 — Voice model + storage** | `Voice` record, JSON (de)serialization under `voices:`, config single-source-of-truth, voice library snapshots of tuned presets | design approval |
| **V1 — Sequencer + pause** | Engine plays a 1-track voice timeline (reuse FireScoopSequence); ship seed voices | V0 |
| **V2 — Parallel layers** | N-track coordinated player on distinct blocks + gate/cancel | V1 |
| **V3 — Event binding** | `voiceBindings` map, engine resolves voice-by-event, suppression/overlap parity | V0..V2 |
| **V4 — Test function** | `voice-test` CLI + UI `▶ Test` on the rig | V1..V2 |
| **V5 — Configure UI editor** | Voices list + editor + readable timeline + assignment dropdowns | V0..V4 |
| **V6 — Judge gate + live tuning pass** | Review, merge-to-develop, then operator live-tunes each library voice on the rig | V0..V5 |

## 5. Key decisions for operator sign-off

Locked by hard-constraint §0.3 (config, no rebuild): storage MUST be a config/UI-editable surface
(`config.json` `voices:` section is the default; a dedicated `voices.json` beside the overlay is
the alternative). The full design session (§0.4) will settle the remaining forks:
1. **Voice storage location:** `config.json` `voices:` vs a dedicated `voices.json` — DECIDE IN SESSION.
2. **Parallel layer block usage:** auto-allocate (safest) vs fixed slots — DECIDE IN SESSION.
3. **Binding semantic:** voice replaces the event's flat effect (default) vs stack — DECIDE IN SESSION.
4. **FSD charge:** keep as the engine's live-sweep seam (it's frequency-building) vs force into a voice — DECIDE IN SESSION.
5. **Test surface:** UI `▶ Test` + CLI `voice-test` (recommended both) — DECIDE IN SESSION.

## 6. Risks / mitigations

- **Block exhaustion:** ≤ 80 blocks; layered voices use a handful. Auto-allocate + release on voice
  end/stop; a block-per-voice cap (~ 8 concurrent) is a guardrail.
- **Regressions on existing feel:** every existing voice is preserved (flat EffectSpec default path
  unchanged until a voice is bound). Bound voices are opt-in.
- **Cadence real-time bugs:** the known multi-phase playback bug class (only phase 0 reaches the
  wire when the real timer is used) — REUSE the tested cadence seam + require the real-time
  regression test pattern already in the skill (a real default engine, ~350ms wait, assert all
  phases + release arrive in order).
- **Stale-config poisoning:** a persisted `config.json` lacking a new voice's section disables it —
  apply the existing "fresh authoritative config on deploy + reconcile older file" rule.
- **Overlay single-phase clobbering a multi-phase voice:** reuse the version-tag/reconcile rule
  (legacy single-phase record must not collapse a multi-phase voice).

## 7. Definition of Done (design level)

Operator approves the design (Decisions §5). Then the epic is decomposed into V0–V6 cards on the
board, each assigned, reviewed by judge, merged to develop with the hardened multi-phase
playback test present, and live-tuned by Scott on the rig. The visible win: Hyperspace sway and
cargo-scoop-down become NAMED, EDITABLE, TESTABLE, REASSIGNABLE voices in the UI — no rebuild to
tune or re-route them.