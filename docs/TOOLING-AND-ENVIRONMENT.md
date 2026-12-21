# Tooling & Environment — WSL vs Windows (AUTHORITATIVE)

> **READ THIS FIRST.** Every new agent/instance on this project spends wasted turns
> re-discovering which tools exist, where they run, and how they are invoked. This
> document is the single source of truth. **SUPERSEDES `docs/.net-sdk-availability-summary.md`**
> (that file is stale: it claimed .NET is unavailable — see Build below).

---

## 1. The host environment (unchangeable facts)

Scott's machine runs **Windows 11 with WSL** (Ubuntu). Both sides matter:

| Concern | Windows (`C:\` = `/mnt/c/`) | WSL (`/home/<user>/`) |
|---|---|---|
| Elite Dangerous | **Runs and lives here** (proc `EliteDangerous64`) | — |
| ED game data | `C:\Users\<user>\Saved Games\Frontier Developments\Elite Dangerous\` *(= `/mnt/c/Users/<user>/Saved Games/...`)* | readable via `/mnt/c/...` |
| ED process memory | **Only accessible from a process that sees it** (Windows or WSL-interop-spawned .exe) | — |
| The MOZA bridge / harness | **Must run here** (attaches to ED memory, P/Invoke MOZA_SDK) | source checked out here |
| Git / docs / analysis | — | **home of the repo** `/home/<user>/projects/ed-moza-ffb` |

**Rule: ED memory is per-Windows-process.** To read the live `EliteDangerous64` memory you
must run the harness as a Windows-executable. WSL CAN launch `.exe`s (Windows interop), and a
WSL-launched .exe runs as a real Windows process — so it CAN read ED memory. But a pure-Linux
process cannot.

---

## 2. Build & Tests

- **The repo builds 0-warn/0-err, warnings are errors** (`-warnaserror`). CI enforces it.
- **CI is authoritative and dual-OS**: `.github/workflows/ci.yml` runs `build` + `test` on
  **both** `ubuntu-latest` and `windows-latest`. Convention: "Linux build MUST pass."
- Solution: `src/EdMozaHarness.sln` aggregates ALL build+test projects
  (Harness, Memory, AvaloniaUI tests). **One `dotnet test` on the .sln runs every test.**
- CI command (mirror locally when dotnet is available):
  ```bash
  dotnet restore src/EdMozaHarness.sln
  dotnet build    src/EdMozaHarness.sln -c Release --no-restore -warnaserror
  dotnet test     src/EdMozaHarness.sln -c Release --no-build --no-restore
  ```

### .NET on THIS machine — the truth (was wrongly documented)
- **WSL does NOT have `dotnet`/`dotnet-sdk` on PATH.** `which dotnet` → empty; exit 127.
- **Windows DOES** host `.NET 8` — `C:\Program Files\dotnet\dotnet.exe` (SDK+Runtime).
- **Do NOT invoke `dotnet.exe` from WSL with Linux paths.** The Windows installer refuses
  to load a Linux-pathless invocation (`"The command could not be loaded"`) — Windows .NET
  does not resolve `/home/...` build inputs. That probe fails; that is expected.
- **How local build/test is actually done with confidence: rely on CI.** A local build needs
  one of: (a) a per-user WSL `~/.dotnet` SDK (Microsoft `dotnet-install.sh`, no sudo), or
  (b) `dotnet.exe` from PowerShell/cmd with `C:\` paths. Do NOT claim "can't build" — you CAN
  build via CI, and Windows can build with Windows paths.

---

## 3. The harness tool (`EdMoza.Harness`) / CLI launcher (`EdMoza.Sdk`)

Deployed `cli/` ships BOTH `EdMoza.Harness.exe` (replay/live/memscan) and
`EdMoza.Sdk.exe` (the `ffb-fire` hardware-send launcher). A bare publish of the
Harness project alone omits `EdMoza.Sdk.exe` — the Sdk project must be published
into the same cli output dir.

Built for Windows. Run it on Windows (or invoke the `.exe` from WSL via interop — it runs as a
Windows process). In-repo usage text (`src/EdMoza.Harness/Program.cs`):

```
usage:
  edmoza-harness replay <scenario.json> [--json] [--once]
  edmoza-harness live   [--dir <telemetry>] [--json]
  edmoza-harness memscan [--dir <out>] [--seconds N] [--hz H]
```
- `replay`  Feed fixture scenarios through the engine. **ZERO hardware needed** — pure logic.
- `live`    Connect to ED while it runs (tail `Journal*.log` + poll `Status.json`).
- `memscan` **SELF-VERIFY** the version-agnostic runtime memory location: attach the production
  composition to the live `EliteDangerous64`, sample it, write per-field diagnostics +
  live-gate trace to `bridge.log`. This is the **Surge-NaN / motion-struct search** tool.
- `--dir <out>`  telemetry override for `live`, or `bridge.log` output dir for `memscan`.
- `--seconds N`  memscan capture duration (default **12**).
- `--hz H`       memscan sample rate (default **20**).
- `--json`    newline-delimited JSON of signals+causes (for scripts/tests).
- `--once`    replay runs to completion and exits (default).

### Where output lands
- **Recent real capture:** `C:\edmoza_probe\outflight1\bridge.log` (= `/mnt/c/edmoza_probe/outflight1/bridge.log`)
- Probe root: `C:\edmoza_probe\` (= `/mnt/c/edmoza_probe/`) — the Windows scratch dir for live attaches.

---

## 4. ED game-state discovery (agents MUST use these — never guess)

| Source | Path (Windows) | WSL path | Readable? |
|---|---|---|---|
| Live state | `C:\Users\<user>\Saved Games\Frontier Developments\Elite Dangerous\Status.json` | `/mnt/c/Users/<user>/Saved Games/Frontier Developments/Elite Dangerous/Status.json` | ✅ yes |
| Journal | same dir, `Journal.YYYY-MM-DDTHHMMSS.01.log` (newest) | same | ✅ yes |

- **`Status.json`** = live real-time state (Flags, Pips, Fuel, Balance). Updates every few seconds.
- **Journal** = authoritative event log (`Fileheader` → `gameversion`; events like `Docked`,
  `FSDJump`, `Shutdown`). Last event tells you the current state.
- **Game-state is part of the discovery process (hard rule):** every scan pass reads
  `Status.json` + journal tail, and scores candidates against journal-verified state.
  Contradiction = reject. Deterministic predicates only: **Speed, Pitch, Roll, Yaw.**
  Surge/Sway/Heave are sim-noise (read-only once struct locked, never pass/fail).

### Memory fingerprint (ground truth — match this constellation)
7 floats at Speed base: **+0x000=Speed, +0x268=Sway, +0x26C=Heave, +0x270=Surge,
+0x288=Pitch, +0x28C=Yaw, +0x290=Roll.** Relative offsets are the lock; absolute addresses
differ per run. Wagnard Horizons geometry matches exactly (different base).

---

## 5. `HERMES_BIN` — the one runtime env every agent instance MUST know

**Problem:** the Hermes `hermes-gateway-*.service` units launch via a tools-python launcher
(`.hermes/bin/hermes`) that only makes `hermes_cli` importable *in its own process*. The kanban
dispatcher therefore spawns every worker as `tools-python -m hermes_cli.main`, and a freshly
spawned worker subprocess **cannot find `hermes_cli`** → every kanban worker crashes at boot
(`ModuleNotFoundError: No module named 'hermes_cli'`).

**Fix (already applied, do not touch):**
- **Global source:** `~/.config/environment.d/hermes.conf` → `HERMES_BIN=/home/<user>/.local/bin/hermes`
  (applies to all user systemd services; survives `hermes update`).
- **Per-unit drop-ins (redundant now):** `~/.config/systemd/user/hermes-gateway-{chief,dnd,tech,trader}.service.d/hermes-bin.conf` (same value).
- **Effect:** dispatchers spawn workers via the venv-backed launcher (`/home/<user>/.local/bin/hermes`)
  which **does** resolve `hermes_cli`. Verified working — a spawned judge worker now survives boot.
- **Any card that spawns a worker on ANY gateway (chief/dnd/tech/trader) depends on this.**
  If you ever see `ModuleNotFoundError: hermes_cli` in a worker's `worker_output`, re-check
  `HERMES_BIN` is set on the dispatching gateway before anything else.

---

### Weapons packaging — REQUIRED for a build that can actually feel weapons

A publish of the GUI or CLI alone is **not** a weapons-capable build. Two things must be shipped beside
the bridge, and both were missing from the first 2026-12-20 package:

1. **`EdMoza.Weapons.dll`** in BOTH `gui/` and `cli/`. The harness cannot reference the weapons assembly
   (it would be a dependency cycle), so it probes for the DLL beside the bridge (or `EDMOZA_WEAPONS_DLL`).
   Without it the startup line is `weapons: enabled but no EdMoza.Weapons.dll found ... weapon haptics
   off` and nothing is felt. Publish with `dotnet publish src/EdMoza.Weapons -c Release -r win-x64
   --self-contained false -o <dir>`.
2. **`data/cue-map-20261219.json`** under the app directory (`gui/data/`, `cli/data/`). A relative
   `cueMap` resolves against the working directory, which the launcher sets to the exe directory; absent
   the file the line is `cue map '...' unreadable ... weapon haptics off`.

Verify on the DEPLOYED copy, not the build output: run the CLI
`EdMoza.Harness.exe live --config ../gui/config.json` and confirm
`weapons: ACTIVE ship=<ship> cue=... tap=C:\Users\<user>\AppData\Local\EDMozaTap\tap.log`.

#### ONE command that produces a weapon-capable package (W11-DEV, t_91b7005a)

There is now a single release entry point that publishes GUI + CLI + `EdMoza.Weapons`,
stages the cue map into `gui/data/` + `cli/data/`, ships `MOZA_SDK.dll` into `gui/`
(byte-identical to the on-disk SDK source), writes a weapons-enabled `gui/config.json`,
and **runs a verification gate on the packaged output** — failing the release if
`EdMoza.Weapons.dll` is missing, the cue map is unreadable, `MOZA_SDK.dll` is not
byte-identical to source, or the packaged CLI ever fails to report `weapons: ACTIVE ship=`.

```sh
./scripts/package-release.sh                         # portable (runs on Linux via the dotnet host)
# ...or for the Windows self-contained package with the real .exe:
./scripts/package-release.sh --runtime win-x64 --self-contained true
```

`MOZA_SDK.dll` is auto-discovered on-disk (through `scripts/provision_moza_sdk.py`), or pin it
explicitly with `--moza-sdk <path>` / `$MOZA_SDK_LIB`. The gate alone is
`./scripts/verify-package.sh dist/edmoza-live-*` and can be re-run on any unpacked package;
it deliberately mutates nothing and reports a clear failure line per check.

## 6. Deploy pipeline (how builds reach Windows)

- **`dist/`** in the repo holds versioned live-deploy packages `edmoza-live-YYYYMMDD-HHMM/`
  (plus `.zip`). These are what get unpacked to Windows for real ED attaches.
- Deploy dir on Windows: `C:\Users\<user>\edmoza-live-<version>/` was the old convention;
  **current/past packages have been cleaned from C:\ to reclaim disk** — do not assume a
  package is still on disk; rebuild or re-unpack from `dist/` if needed.
- Watcher cron keys on a **new `dist/edmoza-live-*` package** (newest name lexicographically >
  previously seen, recorded in `~/.hermes/profiles/chief/scripts/.edmoza_pkg_seen`) → deploys +
  runs the harness + verifies. Script: `~/.hermes/profiles/chief/scripts/edmoza_new_pkg.py`.

### Single source of truth for FSD feel (t_sot_20261016) — MANDATORY deploy step
**Every GUI deploy MUST ship a FRESH default `config.json`** (regenerate via the actual
`new Config()` serialization, NOT copy a leftover). The FSD charge/cooldown feel voices are
single-source: authoritative values live in `src/EdMoza.Harness/Engine/EffectTuning.cs`
(charge 0.13, cooldown 0.09, turbulence 0.07); EffectEngine recipes, EffectMap, and the
AvaloniaUI `Config.DefaultEffects()` all read it. A **stale leftover `config.json` is the
root cause** of wrong FSD feel (2026-10-16: on-disk config carried 0.40/0.35 and overrode the
tuned 0.13/0.09). On load, `Config.FromPersistedJson` reconciles any config whose
`recipeVersion` is missing/older to the tuned values (shown == run == tuned); a config at the
current version is preserved as deliberate tuning. Steps:
1. Publish GUI; copy `MOZA_SDK.dll` app-local byte-identical (source + hash below).
2. Generate a fresh default config: small `dotnet run` against `new Config()` → write to
   `gui/config.json` (verified: FSDCharge 0.13, FsdCooldown 0.09, recipeVersion current).
3. Deploy `gui/` + `BUILD.txt` to `/mnt/c/Users/<user>/edmoza/<pkg>/gui/`.
4. Verify the DEPLOYED `gui/MOZA_SDK.dll` hash (read it back, not assumed).
- MOZA_SDK source: `/mnt/c/Users/<user>/Documents/MOZA_SDK_1.0.0.6/MOZA_SDK_1.0.0.6/MOZA_SDK/x64-release/bin/MOZA_SDK.dll`
  sha256 `9ea187a85461aa2562b8715991b573d6ceb593ac23d0370e636fadfc831b0c5f` (14,552,576 bytes).

### Data assets are CONTENT — a DLL publish does NOT update them (t_ea1c11b8) — MANDATORY gate
`Offsets/Data/*.xml` (and `data/*.json`) are **Content** assets: `CopyToOutputDirectory` copies them
beside the exe at publish time, and they are read from `AppContext.BaseDirectory` at runtime.
**Replacing `EdMoza.Memory.dll` alone does NOT ship a new offset table** — the old XML still sitting
beside the exe keeps being read. That exact silent failure happened 2026-12-20: the 4.5.0.2 fix
deployed a fresh DLL over a stale XML and kept reading the dead table. Rules:
1. **Every package build MUST run the gate on the PACKAGED output** (the `gui/` or full `edmoza-live-*`
   dir, not just the repo source):
   `python3 scripts/verify-release-package.py <package-dir>`
   It verifies **BOTH** required copies — `gui/Offsets/Data/EliteDangerous64_Offsets.xml` and
   `cli/Offsets/Data/EliteDangerous64_Offsets.xml` — against the repo table: exists, whole-file
   sha256, and `Offset_0` root-pointer hash. A flat `Offsets/Data/` copy at the package root is
   optional but hash-checked when present. **A package carrying only ONE of the two copies FAILS**
   (naming the missing one) — a one-dir package is the same 4.5.0.2 class of miss one directory over
   (t_1613ac09). Exit 0 = pass, 1 = stale/missing copy (mutation reported), 2 = usage or repo source
   table missing. `--self-check` proves all five layouts: fresh PASSES; mutated `Offset_0`, gui-only,
   cli-only and neither-copy all FAIL with a named reason. Tests:
   `python3 scripts/test_verify_release_package.py`.
   **The gate is WIRED INTO the pipeline** (t_1613ac09 — before this it was a script nobody called):
   - `scripts/package-release.sh` step 11 runs it on `$OUT` after `verify-package.sh`, under `set -e`,
     so a release cannot be produced with a missing/stale table;
   - `scripts/verify-package.sh` Check 5 runs it too, so invoking the weapons-completeness gate
     directly also enforces offsets.
   Wiring is asserted by `scripts/test_verify_release_package.py`
   (`test_package_release_invokes_the_offsets_gate_on_the_output`,
   `test_verify_package_invokes_the_offsets_gate`,
   `test_gate_runs_after_the_layout_checks_in_package_release`) — a gate that
   nothing calls is not a gate. Proven end-to-end on 2026-12-21: a fresh publish
   runs the gate and reports PASS; a package whose `cli/` table was mutated
   (`CopyToOutputDirectory=PreserveNewest` keeps a newer stale file, the real
   drift case) makes `package-release.sh` exit 1 at Check 5.
2. Startup tells you which table is in play: the bridge logs `mem: offsets <version> (<source>)` at
   info level (e.g. `mem: offsets 4.5.0.2 (wagnard-xml)`) on both the GUI route and the memscan CLI
   route. Grep `bridge.log` for `mem: offsets` — no scan needed to know the table.
3. `EdMoza.AvaloniaUI` is single-instance: a second launch exits 0 without opening a second engine
   and raises the running window (named mutex `Local\EdMoza.AvaloniaUI.single-instance.v1` + named
   pipe raise). Headless test suites never construct the default name, so CI is unaffected.
   **A refused launch is VISIBLE, not silent** (t_1613ac09): it writes
   `single-instance refusal: … (window raise delivered|NOT delivered; exiting 0 without starting the
   app)` at error level to the SAME `bridge.log` the running instance uses (`logging.file`, else
   `%LOCALAPPDATA%\EDMozaBridge\bridge.log` — grep it for `single-instance refusal`), and shows the
   operator a message box. If the raise could not be delivered the text says so explicitly ("could
   NOT be signalled — switch to the existing window from the task bar") instead of implying success.
   Set `EDMOZA_SUPPRESS_REFUSAL_DIALOG=1` for headless/automated runs (the log line and stderr still
   carry it). The cross-process contract is tested for real by
   `src/EdMoza.SingleInstanceProbe` (a second OS process) via
   `SingleInstanceCrossProcessTests`; those tests are **Windows-only** (`[WindowsFact]` skips with a
   reason elsewhere) because on Linux a second process does not see the held named mutex — production
   ships win-x64, and a green-but-unverified Linux run would hide a lost contract.

---

## 7. Where things physically live (quick map)

- Repo: `/home/<user>/projects/ed-moza-ffb` (WSL) — git, docs, src, tests, dist.
- Git worktrees: `.worktrees/<card-id>/` for active cards (only develop + active card long-lived).
- Harness/probe output: `/mnt/c/edmoza_probe/`, main log `bridge.log`.
- ED data: `/mnt/c/Users/<user>/Saved Games/Frontier Developments/Elite Dangerous/`.
- Hermes gateway units: `~/.config/systemd/user/hermes-gateway-*.service`.
- Board (`ed-moza-ffb` kanban) is dispatched by the **chief** gateway; judge owns review+merge.
- Dispatcher wrapper: `~/.hermes/profiles/chief/scripts/edmoza-dispatch.sh` (cron tick, WIP cap
  `EDMOZA_DISPATCH_MAX`, default 2). Before `hermes kanban dispatch` the S3 single-writer path check
  runs `scripts/path_conflict.py --db ~/.hermes/kanban/boards/ed-moza-ffb/kanban.db` (read-only).
  Overlapping declared paths log `SKIP <card-id>: path conflict with <running-card>` to
  `~/.hermes/profiles/chief/logs/edmoza-dispatch.log`; a no-path card is unknown scope and waits while
  anything runs; an unreadable board DB degrades to allow + `WARNING: path_conflict: ...`. Paths are
  declared one per line under `Scope` → `IN:`; the ownership map is `docs/FILE-OWNERSHIP.md`.

---

## 8. Standing directives

- **If you change a tool, flag level, runtime path, deploy step, or ED-path, UPDATE THIS DOC
  in the same change set.** Do not leave a stale doc to mislead the next instance.
- Never guess game state — read `Status.json` + journal.
- Judge owns review + merge; the author never self-reviews.
- Reclaim a worker before archiving a card (orphan-leak lesson).
- Working tree: only `develop` + the single active prototype card are long-lived; prune done
  worktrees/branches.