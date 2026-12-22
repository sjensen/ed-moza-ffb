# Weapon Haptics — Design Revision 3 (2026-12-21)

Supersedes R2 §R2.4 (install and state machine) and the R2.6 milestone table.
Everything else in R2 (attribution, ring v2, capture-first cue map, safety) carries forward
with the as-built corrections recorded here.

R3 exists because R1/R2 were written before the tap flew. W1–W17 then landed across two days
of live sessions (2026-12-19/20) and the built system differs from the paper design in six
ways that matter for the remaining install work (W4) and feel acceptance (W5). This revision
records what the code actually does, and re-scopes W4 against it.

## R3.1 What the tap does now (supersedes R2 §7 hook list)

`src/EdMoza.Tap/tap.c` — a 441-line x64 DLL loaded as `dinput8.dll` from the game's exe
directory. It forwards `DirectInput8Create` to the system DLL, then MinHook-patches **six**
Wwise entry points:

| Hook | Why |
|------|-----|
| `PostEvent` (numeric id) | one-shot weapon events: shots, dry clicks |
| `ExecuteActionOnEvent` (numeric id) | how continuous weapons STOP (a beam opens and never closes without it) |
| `PostEvent` (NAME overload) | newer Frontier ships post by name; the numeric hook alone misses them |
| `ExecuteActionOnEvent` (NAME overload) | same, for beam stop |
| `SetPosition` | per-object transform for distance/azimuth |
| `SetDefaultListeners` | which game object is the listener (the player) |

**Name-based events have no numeric id.** The tap publishes an FNV-1a 32-bit hash of the name
as the event id and logs the name beside the hash, so the cue map keys on the hash like any
other id and the operator can still read what fired. `tap.log` carries the name on the same
line. Both overloads are counted separately in the tap's status counters.

Attack surface statement (unchanged in spirit, wider in fact): the tap patches code prologues,
reads arguments, and writes only to `%LOCALAPPDATA%\EDMozaTap\`. It writes no game data, no
input state, no network traffic.

**The tap never unhooks.** R2/FR-W7 said "unhook cleanly on DLL unload"; live testing showed
unhooking at process exit crashes the game. Exit-time unhooking is abandoned deliberately —
the honest claim is "leaves no hooks once the process ends, and requires no unload."

## R3.2 Ring as built

File-backed mapping at `%LOCALAPPDATA%\EDMozaTap\` (R2 §R2.2 named the Saved Games path; the
implementation moved it, and the move is what fixed the first run's `ERROR_PATH_NOT_FOUND` —
a mapping NAME is not a filesystem path).

- magic `EMTP`, `protocol_version=2`, 256 slots, 512 object slots, single producer/single consumer
- seqlock per slot; reader attaches at `write_index` (tail) and never replays history
- `heartbeat_ms` refreshed on every publish; the bridge reports `Stale` after 2 s
- mirror log cap raised **40 000 → 250 000 events per session** (~45 MB): a full evening of
  combat plus capture marking, since the earlier cap truncated long sessions mid-flight

## R3.3 Cue map and voice model as built

The shipped map is `data/cue-map-20261219.json`, capture-derived, and carries:

- **28 cues over 11 families**: beam, burst, cannon, cannon_feed, frag, missile, multicannon,
  plasma, pulse, rail, repeater × sizes small/medium/large/huge
- **14 voices**, each with **4 level bands** (force scales by band, not by a single magnitude)
- **`kind` markers** (`start` / `stop` / `one-shot`) so a single trigger press cannot play twice
- **`continuous` + `timeout_`** per cue, so a held beam refreshes rather than restarts
- **`stride`** so a twin-barrel weapon feels like one hit rather than a machine-gun stutter
- **`gain_trim_by_family`** — force is trimmed per family (cannon at 0.75) instead of editing
  every band row
- **16 ignored ids**, counted and reported, never fired

Engine rules (`WeaponEngine.Options`, all measured, not asserted):

| Rule | Value | Note |
|------|-------|------|
| dedupe window | 8 ms | same event + same emitter |
| starts per second | 40 | was 20; a full Anaconda salvo posts >20 events/s |
| concurrent continuous voices | 3 | token bucket, bridge-side |
| continuous release | 600 ms silence | a held beam re-posts every ~500 ms, so 600 ms is the shortest window that cannot cut a held beam; the shipped beam cue therefore carries NO `timeout_ms` override (it used to say 5000, which left the stick buzzing five seconds after the trigger came up) |
| tap poll | 8 ms fixed | a FileSystemWatcher wake is OS-scheduled and jitters by tens of ms, which is audible on a 156 ms autocannon cadence |

Unknown ids are reported as unmapped; they are never silently dropped.

## R3.4 Voice profiles: family × size table (W16)

Feel is data, not code. `VoiceProfileTable` holds one row per `family × size`:

```json
{"family":"cannon","size":"huge","gain":0.50,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}
```

- `gain` is the LITERAL force (0..1), never a band index
- `shape` is one of `constant`, `sine`, `ramp`
- `dirY` uses the engine's corner encoding (0 = forward, 18000 = back)
- `size: "*"` is a family-wide wildcard row
- resolution order is strict: exact → wildcard → compiled default
- the whole table is validated before swap; an invalid table is rejected whole, so a typo can
  never silently change one weapon's feel
- the table is hot-reloaded on save; no restart

## R3.5 Per-family feel, settled on the rig (2026-12-20)

These are operator-confirmed, not synthesized. Each is the current shipped shape:

- **cannon** — one press = one sharp thump; duplicate shot layer dropped; family trim 0.75
- **multicannon** — 18–30 ms sharp pop, released by the scheduler (never left held)
- **plasma** — push only (no synthetic sine tail), one band under the cannon
- **beam** — buzz, 30/40–45 ms variants; two emitters alternate; dips at each emitter switch;
  stops with the trigger; lets go on its own tick; base starts silent
- **pulse** — one strike per shot (not two); 12 → 18 ms waveform
- **rail** — uses the game's OWN charge staging: buzz on stage 2, instant kick on stage 3;
  discharge is crack then punch; the charge lead applies to the discharge only
- **missile** — slow push, up one band, finishing before the missile leaves
- **frag** — the cannon punch, shortened
- **repeater** — recoils backward like every other gun; both barrels felt (stride 1);
  SRV plasma repeater mapped; F63 Condor fighter plasma repeater voiced on the real shot id
  **3798205069**. `760220200` is NOT a shot id: commit `79442d4` removed it from the map because it
  turned out to be in-flight rounds (the projectile, not the muzzle), and a cue on it fired once per
  round in flight — later, and at the wrong force. Only measured shot ids belong in a cue row.
- **mount size** scales force, not just the label; size comes from the JOURNAL hardpoint the
  object was bound to, not from the capture hull

## R3.6 Runtime, diagnostics, and packaging as built

- `WeaponsRuntime` starts from the bridge app when `weapons.enabled` is true (W10); a false or
  absent gate means the bridge behaves exactly as before. Ship-change aware via the journal
  `Loadout` fit; every failure path logs one clear line and never throws.
- It tails the tap log incrementally, gates each cue through `JournalFit` → `SessionGuard` →
  `VoicePlan` → `HapticScheduler` → `IHapticSink`, at an 8 ms poll.
- Engine trace covers **every** weapon voice; timestamps use the engine clock; 30 s live
  counters are published for status and the UI.
- **Weapons panel (W15)**: per-family status, voice audition, live counters, and the
  `Stop all forces` control (W6 diagnostics requirement).
- **Packaging (W11)**: a weapon-capable build ships `EdMoza.Weapons.dll` + `data/cue-map-*.json`
  beside the bridge in **both** `gui/` and `cli/`, and `BUILD.txt` carries a `weapons:` line.
  `scripts/package-release.sh` + `scripts/verify-package.sh` gate the package; a missing DLL or
  map fails the gate rather than shipping silently weapons-off.

### W6 unmapped report — bounded, thread-safe, per-session (t_3ea650e5)

The Diagnostics/Weapons "unmapped events" report answers "which tap id did the game fire that the
cue map does not know, and what did the raw tap line look like?". It is one row per **distinct**
unmapped event id — first-seen wall clock, the exact raw tap line of the FIRST sighting, and the
number of occurrences folded into that row — ordered by first-seen (ties by id).

- **Bounded memory.** `UnmappedReportLog.Capacity = 10` rows, matching PRD URI-4 ("last 10 unmapped
  IDs"). Eviction policy: the report keeps the 10 most recent distinct ids **by first-seen**; when a
  new distinct id arrives and the report is full, the row with the **oldest first-seen** (ties: the
  lowest id) is evicted and the eviction count increments. A re-sighting of a still-retained id is a
  count update only — it never re-sorts the row and never evicts. Rows are published in first-seen
  order, ties by id, whatever order they arrived in. This mirrors the sibling `RefusalLog` (same
  lock, oldest-dropped) rather than introducing a second convention; only the capacity differs,
  because the two feeds answer different requirements.
- **No silent truncation.** The aggregate `Unmapped` counter is the engine's own and counts **every**
  occurrence, including ids whose rows were evicted. The report header states
  "showing the last N of M distinct unmapped ids (K older ids evicted — this report is truncated)"
  whenever K > 0, and points at the counters-grid row for the occurrence total. There is exactly one
  aggregate total on screen; the report never prints a competing one.
- **Thread safety.** The report is read and written behind one lock (`UnmappedReportLog`), so
  `WeaponsRuntime.SnapshotStatus()` — the UI refresh path — cannot throw while the reactor records
  unmapped traffic. Before this, enumerating the live dictionary threw `ArgumentException` under
  load, the panel logged `weapons: panel refresh failed`, and the panel silently stopped updating:
  the exact silent-state failure W6 exists to prevent.
- **Lifetime: per runtime session, deliberately.** The report is in-memory only. It is cleared on
  runtime start and by `ResetCounters()`, exactly like the counters, and it is never persisted. A
  restart at the live `StartAtTail=true` convention therefore shows 0 rows and 0 counter; replaying a
  capture re-stamps first-seen from the replay. The reason is the same one that governs the rest of
  the diagnostics surface: the runtime reports only what it actually observed, and a persisted report
  would show unmapped ids from a session this runtime never ran — state the operator could not
  reconcile with the live tap stream.

## R3.7 Offsets and single-instance (W12, W13)

Version drift is the top failure mode in this project, so startup now proves the table matches
the game:

- `GameVersionProbe` reads the live version from the newest journal's `Fileheader` — it never
  opens or touches the game process.
- `VersionedOffsetPicker` selects in order: (a) an offsets doc in the data dir whose root
  version equals the live version, (b) a version-keyed doc in the local-app-data cache,
  (c) the bundled table. A downloaded table is adopted ONLY after it re-reads live with sane
  values; a dead/NaN read is discarded and never replaces a working bundled table.
- A bounded fetch (one attempt per version per session) is the only network path, and the
  picker itself performs no I/O and never throws.
- A single-instance guard prevents a second bridge from owning the base (a second writer while
  the engine holds the base is an AccessViolation, not a second UI).

## R3.8 Install and state machine — RE-SCOPED (supersedes R2.4)

W4 as originally written assumed a standalone proxy DLL install and nine states. Three things
changed: the tap is now the only installed artifact, the runtime lives inside the bridge
package, and offsets/versioning (R3.7) added failure states the operator must be told about.
The state machine is therefore **twelve** states, all of them operator-visible.

### What "install" means now

1. **Two artifacts, one installer.** The tap (`dinput8.dll`) is copied into the directory that
   contains `EliteDangerous64.exe`, resolved at install time — never a hardcoded path, never an
   assumed `Win64`. The weapons runtime is not installed separately; it ships inside the bridge
   package and is enabled by config.
2. **Elevation only when the write demands it.** Write to a temp file in the target directory,
   verify the hash, then atomic rename. A failed verify or a failed rename leaves the previous
   state untouched.
3. **Back up before replacing.** Any pre-existing `dinput8.dll` is preserved to a
   manifest-tracked name and restored verbatim on uninstall. The manifest records path, hash,
   timestamp, and the tap version written.
4. **Refuse, do not chain.** If another `dinput8.dll` occupies the slot (a proxy of unknown
   provenance), installation refuses with `ProxyConflict`. No proxy chaining: ED-UP occupies
   `d3d11.dll`, so a chain was never a real path.
5. **Uninstall deletes the tap, restores the backup, verifies absence.** No registry key, no
   service, no driver. Deleting the file by hand must also work — if it does not, the installer
   is over-built.
6. **Bypass is a stated outcome, not a failure to hide.** Where the hooks cannot resolve, the
   tap installs nothing, writes a machine-readable status (`Bypassed` + reason), and the game
   runs unmodified. Silence in the UI must never look like a working tap.

### The twelve states (each needs its own copy, icon, and action)

| State | Meaning | Operator action |
|-------|---------|-----------------|
| `NotInstalled` | tap file absent | Install |
| `InstalledNotLoaded` | file present, no heartbeat ever seen | launch the game; if it persists, check the version log |
| `Running` | heartbeat fresh (<2 s) | none |
| `Stale` | heartbeat older than 2 s | game closed or tap hung; restart the game |
| `InstallFailed` | write/verify/rename failed | retry; details in the install log |
| `AccessDenied` | elevation refused or denied | relaunch as administrator |
| `ProxyConflict` | another `dinput8.dll` present | remove the other proxy or skip the tap |
| `ProtocolMismatch` | ring header version ≠ bridge expectation | reinstall the matching tap |
| `MapStale` | cue map older than the live game build | warning only; haptics still run, new ids report unmapped |
| `AttributionUnavailable` | listener transform never observed | haptics off; reason shown (R2.1 fallback = silence) |
| `GameVersionUnknown` | journal version unreadable (W13) | offsets assumed latest; warning shown |
| `SecondInstance` | another bridge already owns the base (W12) | close the other instance |

**Icon caveat (W15/UI):** W4 implements each state's copy (Description + Action + severity) in
`TapStateReadout`; the card's "own icon" per state is a UI concern and is **not** implemented here —
the pre-existing UI renders a severity badge. Wiring a distinct icon per state belongs to W15.

### Acceptance for W4

- install → fly → uninstall leaves **no residue**: no file, no registry, no service, backup restored byte-identical
- every one of the twelve states is reproducible on demand and renders its own copy
- no state ever reports `Running` without a heartbeat, and no state reports a cause it did not observe
- uninstall works on a machine where the game has been moved or reinstalled since install

### W4 as built (2026-12-21)

`src/EdMoza.Install` (library) + `src/EdMoza.Install.Tests` (115 tests), both in
`EdMozaHarness.sln`:

- `GameInstallLocator` — finds the **exe**, never a folder name: explicit path → `EDMOZA_GAME_DIR` →
  the recorded install directory → known roots (program dirs, Steam `libraryfolders.vdf`, user
  profile), each searched depth-bounded (4) with every candidate returned as evidence. Not-found
  invents nothing.
- `TapInstaller.Install / Uninstall / Status` — one written artifact, `dinput8.dll` in the game
  directory. Temp file `dinput8.dll.edmoza-tmp-<guid>` is written beside the slot, read back,
  compared by SHA-256, then renamed onto the slot. A verify or rename failure restores the previous
  bytes and leaves neither a temp file nor a stale backup.
- Backup name: `dinput8.dll.edmoza-backup-<yyyyMMddTHHmmssZ>-<sha256[..8]>`; manifest
  `install-manifest.json` and status `tap-status.json` live under `%LOCALAPPDATA%\EDMozaTap`
  (`TapStatePaths`). The manifest carries exe path, directory, tap path/hash, tap protocol version,
  timestamp, and the backup path/hash.
- Proxy policy: refuse by default (`ProxyConflict`, file untouched). `ProxyPolicy.Adopt` is the
  explicit operator override that creates the tracked backup and takes the slot. Only a **foreign**
  dll adopted from the slot is a restorable backup: upgrading a tap the manifest already tracks
  replaces it without a restorable backup and carries the existing backup path/hash forward, so
  uninstall never restores our own previous tap (that would leave a `dinput8.dll` behind). Uninstall
  deletes only a slot whose hash the manifest recorded, restores the backup byte-identical, verifies
  absence, then removes the manifest; the backup is also found beside the slot when the game was
  moved (name preserved).
- Uninstall after a move it cannot resolve: when the recorded directory is gone and re-resolution
  finds no game, the tap may still be on disk somewhere this process cannot observe. The installer
  therefore reports `InstallFailed` ("not removed") and **keeps the manifest** rather than claiming
  `Uninstalled` and destroying the only record that could find the tap — re-run with the game
  directory to finish. The manifest is cleared only for an absence that was actually observed
  (directory exists, tap absent).
- A failed record is a failed install, not a half-installed one. The manifest write goes through the
  same file surface as the tap write, and if it fails the slot is put back exactly as it was before
  the attempt — the previous tap's bytes for an upgrade (via the same temp + verify + rename), the
  adopted dll for an adoption, nothing for a fresh install — and only then is `InstallFailed`
  reported with "the previous state was restored". The post-rename verify obeys the same rule (a
  rename that lands wrong bytes restores the previous tap). The detail text claims a restore only
  when a hash comparison observed it; if the restore itself fails the outcome says so, reports
  `Changed`, and names the unrecorded file instead of claiming a rollback.
- Elevation is requested only after an `UnauthorizedAccessException` from the file surface, never up
  front; declined/unavailable map to `AccessDenied` with distinct reasons.
- `Bypassed` is published (`TapStatusFile.WriteBypass`, compact JSON) from the tap's own log line
  `N/4 hooks installed (+M/2 name-based)`; the last load in the append-only log wins, missing exports
  are named, and an unreadable log never yields a bypass verdict. The pre-flight check is opt-in
  (`TapInstallOptions.RefuseWhenLastLoadResolvedNothing` + `TapInstallRequest.TapLogPath`) so a log
  from an older build cannot veto a later install.
- `AttributionUnavailable` is derived from the ring slot `flags` bit0 (positioned): events were
  published and none was positioned. `TapRingEvents` reads the same 64-byte header / 64-byte slot
  layout as `tap.c`, skips odd `seq_version` slots, and claims nothing from an absent or foreign ring.
- `TapStateMachine.Derive` is the single place the twelve states are decided (blocking observation >
  warning; warnings ride along as warnings; no observation → no state, never a healthy default);
  `InputsFor(tag)` reproduces each state on demand and `ToFacts` hands it to `TapStateReadout`.
- Structural guard: a test asserts the library references no registry, service, management or
  event-log assembly and declares no such type.
- Not wired here: installer CLI verbs. The elevation command line already names
  `tap-install --tap … --game-dir … --manifest …`; giving `EdMoza.Weapons` a CLI verb for the
  install/uninstall/status calls belongs to W15/W11 packaging work, not this card.

## R3.9 Milestone status (supersedes R2.6)

| ID | Work | Status |
|----|------|--------|
| W1 | Tap spike: proxy, PostEvent + SetPosition hooks, spatial cache, ring | done |
| W2 | Capture: tapcapture, hotkey marking, `.tapcap`, evidence-bearing map | done — see the claim checks below |
| W3 | Engine: classification, dedupe, caps, continuous pairing, voice library | done — see the claim checks below |
| W4 | Install/lifecycle — **re-scoped above**, twelve states | done (branch) — see "W4 as built" above |
| W5 | Feel tuning + acceptance: golden FFB stream, latency p95 ≤25 ms, panic stop | open (hardware gate) |
| W6 | Diagnostics: Stop all forces, attribution reasons, unmapped report | done |
| W7 | Wire the weapons pipeline into the live bridge (config-gated) | done |
| W8 | Land approved W7 into the feature branch | done |
| W9 | Round-2 QA: catalog fix closes the feed/rail/staged rework | done |
| W10 | Start the weapons runtime from the bridge app | done |
| W11 | Release publishing must be weapons-complete + package verification gate | done (branch) |
| W12 | Single-instance guard + offsets in the package | done (branch) |
| W13 | Version-matched offsets at startup | done (branch) |
| W14 | One shot = one thump; size from the journal hardpoint | done |
| W15 | Weapons panel: status, audition, counters | done (branch) |
| W16 | Per-weapon voice settings: family × size table, hot-reloaded | done (branch) |
| W17 | Hardpoint binding resolves the shots it binds | done |

"done (branch)" means the work is complete and reviewed on its branch but is **not yet merged**
into the weapons mainline (`feature/weapon-haptics`). They must be integrated in dependency
order — W12 → W13 → W16 → W11 → W15 — with the full suite green on each merge. A build cut
before that integration does not contain them.

### What "done" has to mean for W2 and W3

Audit `t_8dd1cec9` failed both of those rows as they were written: they claimed "done" while the
command, the marks and two of the four limits did not exist. Every claim below is checkable from a
clean checkout; none of them is a comment.

- **W2 — capture tooling.** `tapcapture` is a harness command
  (`src/EdMoza.Harness/Weapons/TapCaptureCommand.cs`) with two modes: LIVE (tail the tap log, F9 marks
  the burst start, F10 the end, F12 finishes) and IMPORT (`--source --mark from-to[:label]`, so a
  fixture can be rebuilt offline). It writes `.tapcap` v1: `#tapcap v1`,
  `#session id=… started=… game_build=… ship=… source=…` (ship and hardpoints from the journal
  `Loadout` when the journal is available), `#fit "…"`, `#note "…"` when provenance needs stating,
  `#hotkeys mark=F9 end=F10 finish=F12`, `#mark tick=… wall=… kind=… label=… source=…` rows, every
  `ev` line byte-for-byte, `#end events=… marks=…`. `--source-label` keeps the header's provenance a
  repo-relative path a reader can resolve, never the importer's absolute build path.
  Marking uses `RegisterHotKey` with `MOD_NOREPEAT` and refuses the keys ED flies with (alphanumerics,
  Escape/Tab/Space/Enter, F1–F4), so a capture session cannot steal a flight control; a 3-2-1 audio cue
  gives the operator a beat before the window opens. `tapcapture --inspect <file>` prints the header and
  every mark with its ms offset and provenance.
  The shipped fixtures under `fixtures/tap/` were written by this command:
  `anaconda-mixed-20261219.tapcap` (24,176 events, 18 marks), `anaconda-operator-20261220a.tapcap`
  (9,796 events, 14 marks), `tap-burst-laser-20261219.tapcap` (3,053 events, 6 marks),
  `krait-mc-rail-20261219.tapcap` (6,851 events, 8 marks) and `anaconda-operator-20261220-evidence.tapcap`
  (21 events, 2 marks — the operator-mark format example).
  **Mark provenance is stated, not implied (rework t_6da02fdb).** The big sessions' windows are
  `source=derived`: each runs from the first to the last shot of the labelled family, measured from the
  capture by `scripts/build-tap-fixtures.py`, which re-validates that every window contains the labelled
  family before writing. They are *not* operator hotkey boundaries and the `#note` header says so; the
  raw taps (`evidence/tap-capture-20261219/*.log`) also ship, so a row can be checked from the checkout.
  The 21-event excerpt keeps one `source=operator` window to demonstrate the hotkey/`--mark` path.
  `TapCaptureTests` pins the header fields, the mark round-trip, and that replay still parses every
  event line.
- **W3 — engine limits.** The four limits are pinned by `WeaponEngineLimitsTests`: dedupe on both sides
  of 8 ms (7 ms deduped, 8 ms fired), 40 starts in one second then a capped 41st, then a start at
  +1001 ms that fires; five continuous cues at one tick → exactly 3 fired / 2 rate_capped; a continuous
  cue released at 601 ms of silence and NOT at 600 ms. `scripts/verify-limit-mutations.sh` re-runs each
  mutation (3→2, 3→4, 600→60000, 600→500, 8→7, 8→9, 40→39, 40→20) and the suite fails on every one.
  A family with no measured recipe is planned as `null` and reported on the unmapped path — never
  voiced by a guessed default impulse (`VoicePlanUnmappedTests`).

## R3.10 What is deliberately NOT in scope

- No trigger-tap phase; event tap only.
- No proxy chaining and no `version.dll` variant.
- No unloading hooks at game exit.
- No third-party cue tables; every row cites a capture.
- Non-shipped state, stated plainly: W5 (feel acceptance) requires the operator at the stick;
  no headless run substitutes for it.
