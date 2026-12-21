# Motion-Struct Offset Determination — WORKING PROCESS (AUTHORITATIVE)

> **STATUS: WORKING DOC — this is a living playbook.** The exact offset-location procedure is
> still being flushed out as we learn. Update THIS document in the same change-set whenever the
> process or tooling changes. If you discover a step that doesn't match reality, fix the doc
> AND the tooling together — do not leave a stale procedure for the next instance.
>
> This is the canonical answer to *"how exactly do we determine the offset?"* for the memory
> motion-telemetry path (Surge/Speed/etc. read from the live EliteDangerous64 process). Agents
> that ask this must read this document end-to-end before doing anything.

---

## 0. Ground truth you must know cold

- The motion struct is **7 floats at one base address**: **+0x000=Speed, +0x268=Sway,
  +0x26C=Heave, +0x270=Surge, +0x288=Pitch, +0x28C=Yaw, +0x290=Roll.**
- The `+0x268..+0x290` spacing is the **lock fingerprint** — a real struct arranges 7 fields into
  this exact constellation (two contiguous 4-apart triples around the Speed anchor).
- **Absolute addresses differ every run/game-version.** Only the *relative* offsets are stable.
- **ED auto-updates silently.** The community pointer repo (Wagnard) LAGS the live build. So a
  version-locked static table is inherently stale-prone; the runtime-locate path exists precisely
  because of this.
- **DO NOT trust "geometry matches Wagnard" as proof.** The scan's own matching template IS that
  geometry, so any candidate reproduces it by construction — it is circular. Proof requires base
  stability + physical plausibility + live response to maneuver (below).

---

## 1. The three methods, in order of authority

| Method | What it establishes | Operator needed |
|---|---|---|
| **A. Find-what-accesses (community, Cheat-Engine-class)** | Definitive offset from the *write instruction* (`mov ecx,[esi+0x12C]` → 0x12C) | No (but needs a running ED + a debugger/prober) |
| **B. Restart-persistence (community)** | A real pointer chain survives an ED relaunch; a coincidental heap cluster doesn't. **Strongest pure discriminator.** | No |
| **C. Deterministic maneuver disambiguation (Scott's method)** | Pilot runs known maneuvers; only the genuine struct tracks ALL deterministic predicates → collapse 216→1 | **Yes — pilot at the stick** |

**The winning combination is A+B as the discovery gate, then C only if still ambiguous (or to
confirm).** Do NOT start with float-signature guessing — it produces ~216 plausible false
candidates.

---

## 2. THE EXACT PLAYBOOK (agent, follow in order)

### Phase 0 — Prepare & verify game state (NEVER guess)
1. Read `Status.json` + the newest `Journal.*.log` at
   `C:\Users\<user>\Saved Games\Frontier Developments\Elite Dangerous\`
   (WSL: `/mnt/c/Users/<user>/Saved Games/Frontier Developments/Elite Dangerous\`).
2. Journal last event (e.g. `Shutdown`, `Docked`, `FSDJump`) + Status Flags tell you the state.
3. For a **signature/maneuver** pass the pilot must be FLYING with nonzero Speed
   (parked menu = Speed 0 = scanner locks nothing). For a menu/hangar state, only A/B (debugger,
   restart) methods apply — the scanner will not lock at rest.

### Phase 1 — Community discovery (preferred; minimal pilot input)
1. **Find-what-accesses:** attach to `EliteDangerous64`, locate a known value (e.g. cruise
   speed), capture the WRITE instruction that updates it → that yields the definitive final
   offset (the `[esi+0x12C]` → `0x12C` step). This is the community method that produces the
   Wagnard XMLs.
2. **Pointer-chain scan:** from that offset, pointer-scan for the chain (4-byte refs building
   the address path).
3. **Restart-persistence (THE discriminator):** persist the candidate path, relaunch ED once,
   and re-check. **A real chain survives; a coincidental one breaks.** One clean restart beats
   a dozen maneuver passes — and needs NO pilot.
4. Save the surviving chain. Derived all 7 axes from the single located base + fixed relative
   offsets (chain-gives-all: walk once to the parent struct base, each axis float sits at
   `base + delta`).

### Phase 2 — Narrowing signature fan (if A/B inconclusive)
1. Run the harness scan to enumerate ALL candidate structs
   (`EdMoza.Harness.exe memscan --dir C:\edmoza_probe\out --seconds N --hz 20`).
2. Narrow with **machine-parseable single-axis survivor passes** — one channel per pass, printed
   as `SURVIVORS <channel> count=N: <bases>`. Typical fan: full 256 → pitch 44 → roll 8 → yaw 3.
3. **Signature pass is only trustworthy if re-reads are LIVE.** If ships are bit-identical
   frozen (tickState=0) or the final pass drops even the real candidate, suspect a PINNED
   span-read (bulk ReadBytes return a frozen view). Prove re-reads differ BEFORE re-running the
   maneuver series.
4. Tighten the speed bound to the physical envelope — a 0..3000 m/s gate accepts implausible
   garbage. Expect the operator's real cruise (~346 m/s).

### Phase 3 — Deterministic maneuver disambiguation (pilot at the stick)
Only for the survivor ≤~10 set (or to confirm the Phase-1 chain). Script the ENTIRE sequence
into ONE autonomous timed run — **never prompt the pilot between passes** (alt-tabs break the
maneuver timing).

Predicates (DETERMINISTIC axes only):
- come to a stop → **Speed** reads ~0
- pull up → **Pitch** moves
- roll → **Roll** moves
- yaw → **Yaw** moves

**NEVER predicate on Surge/Sway/Heave** — they are nondeterministic sim noise. Read them only
AFTER the struct is locked (they feed FFB), never to disambiguate.

**Surge physics correction:** Surge is *longitudinal acceleration*. A frozen Surge≈0 during
straight constant-velocity cruise is CORRECT, not a false-winner. A real Surge spike only
appears on direction change / throttle change (cruise straight → then on signal bank/throttle
and HOLD ~3s to push a distinguishable spike).

Timed window cadence (fixed wall-clock per pass; pilot flies off their own HUD clock):
`PITCH ~14s / ROLL ~14s / YAW ~14s / STOP-AT-REST ~18s`.

Only the genuine struct satisfies the FULL maneuver set. Garbage candidates match one float but
never all four. Save the survivor address.

### Phase 4 — Liveness re-gate (REQUIRED for claiming done)
ONCE A STRUCT IS LOCKED, **re-check liveness EVERY tick on the locked table, not once at scan
time.** A struct that froze after lock (Speed sweeping +2.7..-7.3 while Surge sat frozen
-0.9857 for 18s) is a false winner. Per-tick: base stable, Speed non-negative + physically
bounded near the operator's HUD, at least one channel reacting to a maneuver.

**Live-steady is LIVE (t_1165ba10, t_96bd1749 — do not regress this).** The whole-struct liveness
re-check must treat a **constant-but-live** value as valid telemetry, not as a frozen reject. A
docked ship or a constant-cruise ship holds every channel bit-identical for many ticks — that
value constancy is the REQUIRED FFB input, not a stall signature. The `LiveReGate`
(`src/EdMoza.Memory/Reading/MemoryMotionSource.cs`) therefore does **not** reject on whole-struct
constancy: its bit-identical counter is diagnostic only (`FrozenTicks`), and the gate always
returns live for a sane, present read. Genuinely unrecoverable/stale reads — misaligned/dead
chain, out-of-domain value — manifest as NaN / `gate=reject(sanity)` and are caught by the
upstream **sanity gate** (`SanityLimits`), which is the sole rejection path. Rule: only dead-stale
rejects; constant-but-valid passes and keeps feeding the haptic engine.

### Phase 5 — Game-state cross-check (every pass, hard reject)
Every scan pass scores candidates against journal-verified ground-truth state:
- Docked / Flags:0 → expect Speed ≈ 0
- flying normal-space → expect ~346 cruise
- Supercruise → FSD (motion-struct Speed may not show cruise)
A candidate whose Speed CONTRADICTS the journal state is a HARD REJECT. This makes sanity
deterministic and pilot-independent.

### Phase 6 — Version-gated cache
Once located, cache the 7-axis table keyed to journal `Fileheader.gameversion`. Serve it on
matching version and SKIP the scan; re-scan only on version drift. Double the sanity gate as the
staleness backstop (a cached table reading NaN in flight = version drift → re-scan once).

Implemented (`VersionGatedCache`, t_b97cc78a): the KNOWN bundled chain is the primary read path
ALWAYS; the float-signature scanner is a recovery tool ONLY. The authoritative cache key is the
journal `Fileheader.gameversion`; the table is served on a matching version and the scan is
skipped. The ONE autonomous re-scan trigger is the conjunction (a new version is observed) AND
(the known offsets read NaN in flight); it is bounded to ONE per source lifetime. A point release
(4.4.1.0 → 4.4.1.1) whose chain a live trace proved still reads true is NOT re-scanned (live read
fails the AND). A same-version transient NaN is never a re-scan (no new version). A blank/unknown
journal version is "assume latest", NOT a confirmed new version → no autonomous re-scan. The
explicit discovery tools (memscan / pointerscan) are exempt and keep the once-bounded recovery on
any NaN. No eager re-scan loop.

### Phase 6b — Service gate on the LIVE version (t_eab859f7 — do not regress this)
The journal `Fileheader`/`LoadGame` version is the AUTHORITY for whether any offset table may be
served; the config text box is only the fallback when no journal is readable. One classification of
(live version, table version) — `OffsetDataCatalog.Classify` — is shared by the picker verdict, the
host gate, the memscan route and the Diagnostics readout, so they can never disagree:

| Live vs table | Verdict | Service |
|---|---|---|
| same build tag (trailing zeros tolerated) | `match` | serve, VERIFIED |
| same major.minor.patch, trailing segment differs (4.5.0.3 vs 4.5.0.2) | `point-drift` | serve with runtime per-field validation, marked UNVERIFIED in `MemoryStatus` |
| no usable live version (blank/unparseable journal) | `assume-latest` | serve bundled, marked UNVERIFIED |
| major/minor/patch differ (4.6.0.1 or 5.0.0.0 vs bundled 4.5.0.2) | `stale` | **REFUSE** — no memory source is constructed (`MemoryStatus` state=`stale`, `Source=none`, `StatusDetail` names the live and rejected table versions) |

A version with no table never gets the stale bundled offsets "because it is all we have": loading it
produces wrong forces. `autoUpdateOffsets` only schedules ONE bounded background fetch per version; it
does not lift the refusal, and a fetched table is CACHED — it applies to the NEXT memory start, never
a running source.

Mid-session, a changed `Fileheader`/`LoadGame` re-runs the pick. A servable table is swapped onto the
RUNNING `RetryingMemorySource` (`AdoptTable` drops the attach so the next tick re-anchors against the
new offsets — the next read uses them); a version with no table calls `Refuse`, which stops sampling
and logs that a RESTART is required after updating offsets. Never log an adoption that was not applied
to the live source.

---

## 3. The judge's bar for "this IS the struct" (all in ONE capture, ONE locked base)

Judge rejects spliced/frozen/heap-coincidence narratives. A passing submission must show, all in
one coherent capture:
- **stable base** across many ticks (5 distinct bases in a 3s window = non-proof)
- **Speed non-negative AND physically bounded near the operator's HUD** (787 vs 346 = implausible)
- **a genuine changing Surge** — but ONLY DURING A MANEUVER (cruise-flat is correct)
- **≥1 channel reacting to a real maneuver**
- **Never splice values from different captures** into one "the struct does X" claim. Report only
  what co-occurs in one capture.

---

## 4. Tooling map (what runs where)

| Tool | Purpose | Runs on |
|---|---|---|
| `EdMoza.Harness.exe memscan [--dir] [--seconds] [--hz] [--mode odyssey\|horizons]` | Self-verify runtime memory location (section-aware Horizons/Odyssey selection — auto prefers Odyssey — + module-base anchored signature scan + narrowing fan + live-gate trace → `bridge.log`) | Windows (interop-launchable from WSL) |
| `EdMoza.Harness.exe replay <scenario> [--json]` | Fixture replay, zero hardware | Windows |
| `EdMoza.Harness.exe live [--dir] [--json]` | Connect to running ED (tail journal + poll Status.json) | Windows |
| `git`, build, docs | version control, CI build, analysis | WSL |
| **Debugger / find-what-accesses** (Cheat Engine / prober) | Definitive write-instruction offset (community method A) | Windows (attaches to ED) |

Build is CI-authoritative (ubuntu + windows both must pass), 0-warn/0-err. See
`docs/TOOLING-AND-ENVIRONMENT.md` for the full environment map.

---

## 5. Standing rules (do not violate)

- **Never guess game state** — read `Status.json` + journal.
- **Reorder by authority:** find-what-accesses (A) > restart-persistence (B) > maneuver (C).
  Signature-first is a last resort, and only with liveness proven.
- **Deterministic predicates only:** Speed/Pitch/Roll/Yaw. Surge/Sway/Heave are read-only.
- **Script maneuvers back-to-back;** never make the pilot stop to answer a prompt.
- **Liveness re-gates every tick.** Stable base + bounded speed + live channels or it's not done.
- **A worker that says "it found something" is not done** — judge must read the capture back
  from the durable log (`bridge.log`) and it must meet §3.
- **A runner script MUST NOT name its duration variable `SECONDS`** — it's a reserved,
  auto-incrementing bash variable (seconds since shell start) that silently overwrites the
  assignment every tick, so the memscan `--seconds` window balloons with script age (a 14 s
  intent became 24 s on check 1 and 423 s on check 2). Name it `DURATION` (or similar).
- **The memscan confirmation fan (2026-09-26, live run, fresh develop @439af4d) found NO
  struct.** Restart-persistence: the only pre-restart survivor (a heap-coincidence cluster,
  angular maxima E+32/E+34) was eliminated by relaunch (`winner NONE` post-restart). The
  maneuver fan re-anchored to the same scan base `68177EA5B4` every capture yet the trace
  winner hopped per check — and unrelated maneuvers returned identical winners (cruise & roll
  both `68177E6200`; stop & pitch both `68177ECCE4`), the signature of coincidental heap floats,
  not a tracking struct. No capture met §3 (no Speed near ~346 HUD cruise, axis-of-interest
  pinned not reacting, no coherent/bounded/single-axis read; game-state NormalSpace cross-check
  passed every run — ED state was never the culprit). The runtime-locate tracker (candidate
  anchoring + axis attribution) is the suspect. NOTE: this "next step is Method A" branch was
  SUPERSEDED on 2026-09-27 — the anchored Wagnard-chain method (below) delivered the definitive
  offset, so Method A is belt-and-braces only, not a blocker.
- **A pinned live-watch of the top recon-survivor bases (2026-09-26) confirmed they are NOT
  live structs.** Running `memscan --bases <4 survivors>` while the pilot flew varied
  maneuvers kept every tracked base `[frozen]` the whole window (never `changed`), with flat
  implausible speeds (170.9/165.3/171/927) that did NOT follow the HUD, field reads of
  `raw=NaN gate=reject(sanity)`/`surge=NaN (misread)`, and `winner NONE`. Recon survivors are
  static coincidental heap floats, not a tracking motion struct. Watch for `[frozen]` vs
  `[changed]` in the `live` stream — a real struct's candidate must flip to `changed` as the
  stick moves it.
- **The anchored Wagnard-chain method DELIVERED the definitive offset (2026-09-27).** The
  module-base-anchored Wagnard chains are live-verified on ED Odyssey 4.4.1.1 (t_96bd1749,
  merged to develop as d2802ed): ship + SRV + fighter read live through
  `moduleBase + 0x5FAA950 → 8 → 0x2A0 → 0x420 → <leaf>` (Speed 0x650, Sway 8E8, Heave 8EC,
  Surge 8F0, Pitch 908, Roll 910, Yaw 90C), Speed tracks the HUD to 0.005 m/s, restart-resilient
  (new base re-resolved, leaf address changes), axes verified responding to stick input, and the
  validated build runs off the version-gated cache (c825d43). **Method A (write-instruction) is
  now belt-and-braces provenance only, NOT a blocker.**
- **Method A (find-what-accesses) is ENVIRONMENT-blocked on this machine as of 2026-09-26, and
  remains so.** A definitive write-instruction offset REQUIRES a debugger with hardware
  write-breakpoints (Cheat Engine, x64dbg, WinDbg/cdb) or a from-scratch write-watchpoint
  prober. A full machine audit found **none installed**: no Cheat Engine, x64dbg, WinDbg/cdb,
  gdb-win, IDA, or `/c/tools` anywhere reachable; the repo's own tooling (`EdMoza.Harness`)
  does **read-only** memscan/replay/live only with no write-instruction capture path; Windows
  `dotnet.exe` is **runtime-only** ("No .NET SDKs were found"). Standing up a from-scratch
  hardware-watchpoint prober against the operator's **live, actively-flown** ED session is an
  invasive attach that must not be done autonomously. So **Method A cannot produce the offset
  here; do not fabricate one.** It is superseded by the anchored Wagnard-chain method above;
  pursue it ONLY if write-instruction provenance is ever wanted (belt-and-braces), and only with
  a debugger installed or a pilot-stand-down prober run authorized.
- **This doc is living.** Change the process or the tooling → update it in the same diff.