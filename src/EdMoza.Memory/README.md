# EdMoza.Memory — continuous motion-telemetry surface (M3-MEM-PROTO)

Supplies the "motion surface" the journal/Status source cannot provide (PRD §2):
continuous motion channels read from the Elite Dangerous process memory, driven by
community-published pointer offsets imported as version-tagged data (not hardcoded).

## Why data, not constants

Offsets move on every ED game patch (base-pointer drift is observable between the two
community formats; Wagnard republished for game 4.4.1.0 on 2026-09-02). Consuming the
offset file as a bundled, read-only data asset makes an ED update a **data-only
fix-import**: drop a newer `*.xml`/`*.json` into `Offsets/Data/` and update
`OffsetDataCatalog.BundledVersion` to the new game tag — no code logic change. Rounds
out the M3-MEM-RESEARCH-1 lesson: never hardcode what the community republishes.

### Version tag & staleness (research §5/§8)

The community XML header carries only a date comment, never a game version. The
catalog is the version authority: `OffsetDataCatalog.BundledGameVersion()` returns the
ED build the vendored set was measured against, and `TableStaleFor(liveGameVersion)`
reports true the moment the live game differs ("can't confirm it matches" = don't
trust the pointers). This is the operator heartbeat: on each ED patch, watch Wagnard's
repo, drop the new set, bump the tag. EliteMotionTelemetry died precisely by failing to
refresh offsets (open issue since 2023) — this loop is the mitigation.

### Sanity gating (research §4.1/§4.3/§8)

A stale or drifted pointer reads as a wrong-but-plausible float with **no error
signal** (Memory.dll rounds to 2 decimals and returns 0 on failure — we do neither).
`MemoryMotionSource` gates every channel on plausibility by default
(`SanityLimits.PlaceholderDefaults()`, PROTO-1 placeholders to calibrate in PROTO-2):
out-of-domain reads reject to NaN = "no signal", so a broken import reads as silence
for the kill-switch (PRD §4b) instead of false motion. Values are never fabricated.

## License-safe sources (PRD §7 #4)

- `EliteDangerous64_Offsets.xml` — Wagnard/EliteDangerous-Motion-Pointer (MIT), vendored
  into `Offsets/Data/`.
- EliteMotionTelemetry `MotionOffsets.json` format (BSD-3) — parser is implemented; a
  JSON asset can be dropped next to the XML.
- ashupp/EliteDangerousTelemetryProvider (GPL-3) is technique-reference only; no code is
  copied.

## Chain semantics (unified, tested in `ChainWalkerTests`)

Deref a 64-bit pointer at every offset except the last, add the last offset, read a
little-endian `float32`. Both community dialects share this rule.

### Module-base anchoring (t_96bd1749 — the Odyssey `addr=0x0 raw=NaN` fix)

The bundled XML (`EliteDangerous64_Offsets.xml`) stores each chain's **first offset relative to
the game module base** — the `Base` field defaults to `0`, and `Offsets[0]` is the root slot
measured against `EliteDangerous64.exe`'s base (the "root pointer value", e.g. Odyssey
`0x05FAA950`). So a bundled table with `Base=0` is *correct as data* but reads dead if walked as
an absolute base: the walk derefs `0 + Offsets[0]` as a low absolute pointer and every field
collapses to `addr=0x0 raw=NaN`.

The live path therefore **resolves the game module base per attach and anchors the table to it
before reading**:

- `ProcessMemory.ProcessModules.Find(pid, "EliteDangerous64")` resolves the live module's base
  address + size (targets the game, not the 64K launcher stub — `ResolvePid` picks the largest
  working set among same-named processes).
- `OffsetTable.WithBase(baseAddress)` returns a cloned table whose every field `Base` is set to
  that address (immutable inputs stay untouched).
- `ChainWalker.FloatAddress` then walks `field.Base + Offsets[i]` — the anchor makes the
  module-relative root slot resolve to a real absolute address. Verified live on Odyssey 4.4.1.1
  (all six axes + Speed respond through the anchored base chain).

This is the `M3-MEM-WIRE` seam in action: chains are **module-relative, never absolute**, so the
catalog's `Base=0` tables are a data-carrier convenience, not a runtime read base.

### Game-mode section selection (t_96bd1749)

The bundled XML carries separate `<Horizons>` and `<Odyssey>` sections per vehicle. The runtime
catalog/live `memscan` path selects the table by **Wagnard section name** — `--mode odyssey|horizons`
override, and **auto-preferring Odyssey when present** (the current live build), falling back to
the first available table. This replaced the old `tables[0]`-always-Horizons pin that read every
Odyssey 4.4.1.x chain dead. Ship/SRV axis selection stays journal-driven (see below) — this is the
game-mode (Horizons/Odyssey) augmentation only.

## Layout

```
Models/MemorySample.cs         7 canonical channels + VehicleMode + Field()/Values
Offsets/Float32.cs             self-contained IEEE-754 single-precision LE codec (no BitConverter)
Offsets/Hex.cs                 self-contained hex parser
Offsets/OffsetField.cs         a named pointer chain (base + ordered offsets) (+ Find)
Offsets/SanityLimits.cs        plausibility gate: stale/garbage reads -> "no signal" (NaN)
Offsets/ChainWalker.cs         the deref rule against a MemoryView
Offsets/MemoryView.cs          MemView interface + ByteArrayMemoryView (any platform, testable)
Offsets/MotionJsonOffsets.cs   EliteMotionTelemetry-style JSON loader (4 game-mode sets)
Offsets/WagnardXmlOffsets.cs   Wagnard XML loader
Offsets/OffsetDataCatalog.cs   read-only runtime catalog over bundled data
Reading/MemoryMotionSource.cs  an engine seam: table + view → MemorySample each tick
Mapping/OverlapMap.cs          mapped ED action ↔ channel + DCS-derived force character
```

## Safety / isolation

- The catalog and loaders are read-only; no writes to game/config/process state.
- The reader stays live-ish safely: chain walking reads are bounded and non-mutating.
- Tests are offline: they exercise the codec, walker, gating, and loaders against synthetic
  buffers and the vendored data; `NoResidueTests` snapshots on-disk state (SHA256
  manifest) before and restores after, proving zero residue.
- Live attach on the game machine is subject to the same snapshot-before/restore-after
  isolation rule and is a Windows-runtime concern only (out of PROTO-1 scope). When a
  live view lands it implements `MemoryView`; the research (§4.2) pins the seam contract:
  resolve the module base of `EliteDangerous64(.exe)` PER ATTACH (chains are module-relative,
  never absolute), target the GAME not the launcher, retry attach with backoff instead of
  racing (attach ordering can crash the launcher), never assume the process is present at
  startup (menu/loading has no valid pointers), read as 64-bit (no wow64 bridge), and keep
  reads read-only + bounded for EAC tolerance. Mode is supplied by the journal caller —
  the reader never infers ship/SRV from values (zero-sum heuristic rejects silently).

## Vehicle mode is journal-driven

`MemoryMotionSource` takes an explicit `VehicleMode`; the caller derives it from the
journal we already parse (`LoadGame` Odyssey/Horizons, `InSRV`/`OnFoot`). The reader
never switches mode from the telemetry values, so the ecosystem's fragile zero-sum
heuristic (all axes == 0 ⇒ SRV) — which silently mis-modes on menu/pause/foot/stale
reads — is structurally absent. `MemoryMotionSourceTests.All_Zero_Read_Does_Not_Flip_
Vehicle_Mode` locks this in.

## Whole-struct liveness re-gate — live-steady is live (t_1165ba10, t_96bd1749)

On the live path a per-tick whole-struct liveness re-check (`LiveReGate`, wired through
`RetryingMemorySource` → `MemoryMotionSource`) verifies the locked struct is still being read
each tick, not just once at scan time. **The gate must treat a constant-but-live value as valid
telemetry, never as a frozen reject.** A docked ship or a constant-cruise ship holds every channel
bit-identical for many ticks — that value constancy is the REQUIRED FFB input (held inputs /
sustained cruise / constant G), and the engine needs it to drive the stick. So:

- `LiveReGate.Tick` returns live for any sane, present read — whole-struct constancy does **not**
  flip it to reject. Its `FrozenTicks` bit-identical counter is **diagnostic only**, never a gate.
- Genuinely unrecoverable/stale reads — misaligned/dead chain, out-of-domain value — manifest as
  NaN / `gate=reject(sanity)` and are rejected by the upstream **sanity gate** (`SanityLimits`),
  the sole rejection path. The re-gate adds **no** false reject on top of a sane, constant read.
- `LiveReGateTests` locks this in: a constant live-steady struct stays live (no no-signal).

The pre-t_96bd1749 behaviour (reject after `FreezeThreshold` consecutive bit-identical ticks)
was a confirmed operator false-positive ('that mem value is still exactly matching my speed') and
is gone.

## UI readout (Diagnostics)

The Diagnostics tab surfaces the live memory path: a Memory Telemetry area (state rung / source /
signals) and, once the tracker narrows to a winner, a **"Locked Struct (live)"** pane rendering the
per-tick live Speed/Pitch/Roll/Yaw table with the journal game-state alongside (t_e1df8409,
`DiagnosticsView.axaml` `LockedStructPanel` bound to `HasLockedCandidates`). Operators read the panel
instead of the verbose log stream; the per-field chain/addr/raw/gate sample lines are throttled and
masked in the UI by default (debug-level intent — t_6c6bb70a). See `docs/OFFSET-DETERMINATION-PROCESS.md`
for the operator procedure and per-field log format.

## Force character (research fold-in)

`Mapping/OverlapMap` per-action `ForceCharacter` + `DcsAnalog` are sourced from
`docs/DCS-FFB-MAPPING.md` (research card t_bf213338, PR #16): thump / pull / rumble /
buzz / pulse / clunk / damper, with the DCS recipe analog each derives from. The
seven channels feed the DCS recipe inputs (Speed→airspeed-stiffness, Surge→G-pull,
Heave/Sway→manoeuvre buzz, Roll/Pitch/Yaw→orientation).