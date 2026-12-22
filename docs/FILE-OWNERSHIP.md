# File ownership (single-writer map)

> Generated from real git history, not from memory. Window: last 30 days. The exact commit count and multi-card file count are reported by `python3 scripts/ownership_map.py --check docs/FILE-OWNERSHIP.md`, which fails (exit 1) whenever this table no longer matches history — do not hard-code counts here, they drift on the next commit.

Two cards whose declared `Scope` paths overlap are never allowed to run at the same time. This file records the files that **really** had multiple card writers in the last 30 days and who owns each single-writer area going forward.

## How this map was derived

Source command (run from the repo root, read-only):

```bash
git log --all --since="30 days ago" --no-merges --name-only \
  --pretty=format:"@@%H|%ad|%s" --date=short
```

A commit is attributed to a card id from, in order:

1. a `t_<8 hex>` id in the commit subject;
2. commits unique to a `wt/<card-id>` branch;
3. commits a merged `wt/<card-id>` branch brought in, read from the merge commit's parent (the merge *message* is never used, because merge subjects also name review cards that authored no commits);
4. delivery notes/`commits` recorded in the card run metadata on the board DB (read-only), plus the `W1`/`W2`/`W3` delivery commits and the `W14`/`W15`/`W16` subject tags.

Merge commits contribute no file touches and no rows. Review/QA cards that did not author commits are excluded. The card list below is "cards that touched the file", including rework cards; direct maintenance commits that name no card are not attributed to any card (38 of the multi-card files also have such unattributed commits in the window).

Rule 4 is not reproducible from git in CI, so the checker does not rely on it to protect a row: it also refuses to let this table **lose** a row whose path anything in the window still touched, or lose a card id from a surviving row unless that row retires it explicitly (`retired: t_xxxxxxxx` in the note). That removal check reads the committed copy of this table on the `feature/weapon-haptics` ref, so a deletion is reported even when history can no longer name the card. A row may drop out only once nothing in the window touches its path.

## Files touched by more than one card (last 30 days)

| File | Card ids that touched it | Ownership note |
|---|---|---|
| `.github/workflows/ci.yml` | `t_6da02fdb`, `t_b3fe07b8` | Shared CI workflow: batch edits into one card, declare the path, and keep the ownership-map drift job green. |
| `data/cue-map-20261219.json` | `t_164a891b`, `t_6da02fdb` | Cue map data is single-writer: one card owns the map per pass; change it with scripts/build-cue-map.py, never hand-edit from a non-data card. |
| `docs/FILE-OWNERSHIP.md` | `t_870dd9b1`, `t_b3fe07b8`, `t_cf045e18`, `t_d5da28a9`, `t_ea37558b` | Shared document: batch edits into one card and declare the path. |
| `docs/STORY-TEMPLATE.md` | `t_4b80baf0`, `t_d5da28a9` | Shared document: batch edits into one card and declare the path. |
| `docs/TOOLING-AND-ENVIRONMENT.md` | `t_1613ac09`, `t_164a891b`, `t_91b7005a`, `t_cf045e18`, `t_d5da28a9`, `t_ea1c11b8` | Shared environment/tooling doc: batch deploy, runtime-path, or tool changes into one card and declare the path. |
| `docs/WEAPON-ENGINE-STATUS.md` | `t_164a891b`, `t_6da02fdb` | Engine status doc: only the active engine card updates it; other cards add evidence to their own result. |
| `docs/WEAPON-HAPTICS-DESIGN-R3.md` | `t_6da02fdb`, `t_cf045e18` | As-built design doc: the engine card owns the tap/ring/cue/voice sections, the install card owns the W4 install/lifecycle section; declare the path before editing. |
| `fixtures/tap/anaconda-operator-20261220-evidence.tapcap` | `t_435679a9`, `t_6da02fdb` | Source file with multiple card writers: declare the path and merge serially. |
| `fixtures/tap/anaconda-operator-20261220a.tapcap` | `t_435679a9`, `t_6da02fdb` | Source file with multiple card writers: declare the path and merge serially. |
| `scripts/ownership_map.py` | `t_b3fe07b8`, `t_ea37558b` | Shared drift guard: one card owns a change to the derivation per pass; declare the path and never relax the check to get green. |
| `scripts/package-release.sh` | `t_1613ac09`, `t_91b7005a` | Shared tooling: one card owns the change per pass; declare the path. |
| `scripts/test_verify_release_package.py` | `t_1613ac09`, `t_ea1c11b8` | Shared tooling: one card owns the change per pass; declare the path. |
| `scripts/tests/test_ownership_map.py` | `t_b3fe07b8`, `t_ea37558b` | Shared test: the synthetic-repo attribution rules; declare the path before editing. |
| `scripts/tests/test_ownership_map_real.py` | `t_b3fe07b8`, `t_ea37558b` | Shared test: the real-document drift gate; assertions may only be strengthened. |
| `scripts/verify-package.sh` | `t_1613ac09`, `t_91b7005a` | Shared tooling: one card owns the change per pass; declare the path. |
| `scripts/verify-release-package.py` | `t_1613ac09`, `t_ea1c11b8` | Shared tooling: one card owns the change per pass; declare the path. |
| `src/EdMoza.AvaloniaUI.Tests/RefusalReasonsViewTests.cs` | `t_db9ab802`, `t_e279e9ee` | UI tests for refusal-reasons view; follow the refusal-reasons owning card. |
| `src/EdMoza.AvaloniaUI.Tests/SingleInstanceGuardTests.cs` | `t_1613ac09`, `t_ea1c11b8` | Shared test file: one card owns the edit per pass; coordinate before touching. |
| `src/EdMoza.AvaloniaUI.Tests/WeaponsPanelRenderTests.cs` | `t_164a891b`, `t_6da02fdb`, `t_a6e1e0c8`, `t_e07ce1c5` | Headless weapons-panel render tests; one UI card per pass so expectations stay consistent. `t_a6e1e0c8` (33d5d9e, CS8602 repair) is the live case: it ran while `t_e07ce1c5`'s expectations were still in flight. |
| `src/EdMoza.AvaloniaUI/EdMoza.AvaloniaUI.csproj` | `t_1613ac09`, `t_e313bf76` | Source file with multiple card writers: declare the path and merge serially. |
| `src/EdMoza.AvaloniaUI/Program.cs` | `t_1613ac09`, `t_ea1c11b8` | Source file with multiple card writers: declare the path and merge serially. |
| `src/EdMoza.AvaloniaUI/SingleInstanceGuard.cs` | `t_1613ac09`, `t_ea1c11b8` | Source file with multiple card writers: declare the path and merge serially. |
| `src/EdMoza.AvaloniaUI/ViewModels/Config.cs` | `t_037b47fe`, `t_6bd03ec5`, `t_e279e9ee`, `t_e313bf76` | Config model shared by UI and harness; one UI card owns config-schema changes. |
| `src/EdMoza.AvaloniaUI/ViewModels/ConfigureViewModel.cs` | `t_43f966d9`, `t_4e2c3eaa`, `t_eab859f7` | Configure dialog VM; one card owns dialog behaviour and its tests. |
| `src/EdMoza.AvaloniaUI/ViewModels/MainViewModel.cs` | `t_037b47fe`, `t_43f966d9`, `t_4e2c3eaa`, `t_9f673a05`, `t_e07ce1c5`, `t_e279e9ee`, `t_e313bf76` | Serialisation hotspot (7 cards in 30 days): one card at a time; prefer a feature-specific VM for new work. |
| `src/EdMoza.AvaloniaUI/ViewModels/WeaponsViewModel.cs` | `t_164a891b`, `t_8f138f68`, `t_db9ab802`, `t_e07ce1c5`, `t_e279e9ee` | Weapons VM is a serialisation hotspot (5 cards): one card at a time; declare it explicitly. |
| `src/EdMoza.AvaloniaUI/Views/DiagnosticsView.axaml` | `t_43f966d9`, `t_4e2c3eaa`, `t_db9ab802` | Diagnostics layout shared by weapons and refusal blocks; one card at a time. |
| `src/EdMoza.AvaloniaUI/Views/MainWindow.axaml` | `t_4e2c3eaa`, `t_e07ce1c5` | Shell window layout; one UI card per pass. |
| `src/EdMoza.AvaloniaUI/Views/MainWindow.axaml.cs` | `t_4e2c3eaa`, `t_e07ce1c5` | Shell window code-behind; one UI card per pass. |
| `src/EdMoza.AvaloniaUI/Views/RefusalReasonsView.axaml` | `t_db9ab802`, `t_e279e9ee` | Refusal-reasons view; follows the refusal-reasons owning card. |
| `src/EdMoza.AvaloniaUI/Views/WeaponsView.axaml` | `t_164a891b`, `t_8f138f68`, `t_e07ce1c5` | Weapons panel view; single UI card at a time. |
| `src/EdMoza.Harness/Host/HarnessHost.cs` | `t_6bd03ec5`, `t_ea1c11b8`, `t_eab859f7` | Harness composition root; one card at a time to avoid lifetime/constructor conflicts. |
| `src/EdMoza.Harness/Program.cs` | `t_6da02fdb`, `t_79621b29`, `t_ea1c11b8`, `t_eab859f7` | Harness entry point; single writer for bootstrap/CLI changes. |
| `src/EdMoza.Harness/Telemetry/LiveTelemetry.cs` | `t_6bd03ec5`, `t_8e580db0` | Live telemetry pipeline; single writer for tap/telemetry changes. |
| `src/EdMoza.Harness/Weapons/WeaponsConfig.cs` | `t_037b47fe`, `t_79621b29`, `t_e279e9ee` | Harness weapons config; single writer for config schema and bridge config. |
| `src/EdMoza.Memory.Tests/VersionedOffsetPickerTests.cs` | `t_6bd03ec5`, `t_eab859f7` | Shared test file: one card owns the edit per pass; coordinate before touching. |
| `src/EdMoza.Memory/Offsets/OffsetDataCatalog.cs` | `t_6bd03ec5`, `t_eab859f7` | Source file with multiple card writers: declare the path and merge serially. |
| `src/EdMoza.Memory/Offsets/VersionedOffsetPicker.cs` | `t_6bd03ec5`, `t_eab859f7` | Source file with multiple card writers: declare the path and merge serially. |
| `src/EdMoza.Weapons.Tests/RefusalReasonTests.cs` | `t_db9ab802`, `t_e279e9ee` | Refusal-reason tests; follow the weapons runtime owning card. |
| `src/EdMoza.Weapons.Tests/TestRepo.cs` | `t_164a891b`, `t_435679a9`, `t_6da02fdb`, `t_9f673a05`, `t_e313bf76` | Shared weapons test fixture; additive changes only, one card at a time. |
| `src/EdMoza.Weapons.Tests/VoiceProfilesHotReloadTests.cs` | `t_037b47fe`, `t_164a891b` | Voice-profile hot-reload tests; follow the profile-table owning card. |
| `src/EdMoza.Weapons.Tests/WeaponsBridgeRegistrationTests.cs` | `t_79621b29`, `t_e279e9ee` | Bridge-registration tests; follow the runtime/bridge owning card. |
| `src/EdMoza.Weapons.Tests/WeaponsRuntimeDiagnosticsTests.cs` | `t_43f966d9`, `t_9f673a05` | Runtime diagnostics tests; follow the diagnostics owning card. |
| `src/EdMoza.Weapons.Tests/WeaponsRuntimeTests.cs` | `t_164a891b`, `t_435679a9`, `t_6da02fdb`, `t_b3994a2e`, `t_e313bf76` | Core runtime test suite (5 cards): additive tests, one card at a time. |
| `src/EdMoza.Weapons/Diagnostics/WeaponsDiagnostics.cs` | `t_43f966d9`, `t_4e2c3eaa`, `t_9f673a05` | Diagnostics projection model; single writer for diagnostics readouts. |
| `src/EdMoza.Weapons/HapticSink.cs` | `t_4e2c3eaa`, `t_e07ce1c5` | Haptic sink abstraction/implementation shared by runtime and UI; one writer; coordinate interface changes. |
| `src/EdMoza.Weapons/Models.cs` | `t_164a891b`, `t_8f138f68`, `t_e279e9ee`, `t_e313bf76` | Shared weapons data models (6 cards): single-writer core card; additive record fields only. |
| `src/EdMoza.Weapons/Program.cs` | `t_037b47fe`, `t_164a891b`, `t_435679a9`, `t_6da02fdb`, `t_e313bf76` | Weapons CLI/selftest entry point; one card at a time. |
| `src/EdMoza.Weapons/Refusals.cs` | `t_db9ab802`, `t_e279e9ee` | Refusal reason types/codes; single writer for the refusals feature. |
| `src/EdMoza.Weapons/Replay.cs` | `t_e279e9ee`, `t_e313bf76` | Replay parsing/model; single writer when cue-map or attribution work touches replay. |
| `src/EdMoza.Weapons/SessionGuard.cs` | `t_164a891b`, `t_435679a9`, `t_db9ab802`, `t_e07ce1c5`, `t_e279e9ee` | Session/lifecycle guard; single writer; timing-sensitive state machine. |
| `src/EdMoza.Weapons/ShotCollapse.cs` | `t_164a891b`, `t_435679a9`, `t_b3994a2e` | Shot collapse/timing core; single writer for timing changes with matching tests. |
| `src/EdMoza.Weapons/WeaponEngine.cs` | `t_037b47fe`, `t_db9ab802`, `t_e07ce1c5` | Weapons engine dispatch loop; single writer for runtime timing and scheduling. |
| `src/EdMoza.Weapons/WeaponVoiceCatalog.cs` | `t_037b47fe`, `t_435679a9` | Voice catalog parse/voice definitions; single writer for catalog schema. |
| `src/EdMoza.Weapons/WeaponsBridgeRegistration.cs` | `t_037b47fe`, `t_79621b29`, `t_e279e9ee` | Bridge registration seam; single writer for startup wiring. |
| `src/EdMoza.Weapons/WeaponsRuntime.Diagnostics.cs` | `t_43f966d9`, `t_4e2c3eaa`, `t_9f673a05` | Runtime diagnostics partial; single writer for diagnostics snapshot fields. |
| `src/EdMoza.Weapons/WeaponsRuntime.cs` | `t_037b47fe`, `t_164a891b`, `t_435679a9`, `t_43f966d9`, `t_6da02fdb`, `t_8f138f68`, `t_db9ab802`, `t_e07ce1c5`, `t_e279e9ee`, `t_e313bf76` | Primary serialisation hotspot (10 cards in 30 days): only one card may declare it at a time; put new behaviour in its own file. |
| `src/EdMozaHarness.sln` | `t_1613ac09`, `t_6da02fdb`, `t_cf045e18` | Source file with multiple card writers: declare the path and merge serially. |

## Single-writer areas (must be declared in Scope IN)

These are the areas named by the board process; in the last 30 days each was touched by multiple cards or is a cross-cutting seam that must not be edited from a card that has not declared it:

- **Weapons runtime core** — `src/EdMoza.Weapons/WeaponsRuntime.cs`, `src/EdMoza.Weapons/WeaponsRuntime.Diagnostics.cs`, `src/EdMoza.Weapons/WeaponsRuntime.StopAll.cs`, `src/EdMoza.Weapons/WeaponEngine.cs`, `src/EdMoza.Weapons/HapticSink.cs`, `src/EdMoza.Weapons/MozaHapticSink.cs`, `src/EdMoza.Weapons/WeaponVoiceCatalog.cs`, `src/EdMoza.Weapons/VoicePlan.cs`, `src/EdMoza.Weapons/ShotCollapse.cs`, `src/EdMoza.Weapons/SessionGuard.cs`, `src/EdMoza.Weapons/Models.cs`, `src/EdMoza.Weapons/Program.cs`, `src/EdMoza.Weapons/WeaponsBridgeRegistration.cs`. One card at a time; new behaviour goes in its own file rather than growing `WeaponsRuntime.cs`.
- **Diagnostics view models and views** — `src/EdMoza.Weapons/Diagnostics/WeaponsDiagnostics.cs`, `src/EdMoza.AvaloniaUI/ViewModels/WeaponsViewModel.cs`, `src/EdMoza.AvaloniaUI/ViewModels/MainViewModel.cs`, `src/EdMoza.AvaloniaUI/ViewModels/ConfigureViewModel.cs`, `src/EdMoza.AvaloniaUI/Views/DiagnosticsView.axaml` (+ `.cs`), `src/EdMoza.AvaloniaUI/Views/MainWindow.axaml` (+ `.cs`), `src/EdMoza.AvaloniaUI/Views/WeaponsView.axaml`, `src/EdMoza.AvaloniaUI/Views/RefusalReasonsView.axaml`. One diagnostics/UI card at a time.
- **FfbControl / FFB command plane** — `src/EdMoza.Sdk/Models/FfbCommands.cs`, `src/EdMoza.Sdk/Write/CommandSink.cs`, `src/EdMoza.Sdk/Write/NamedVoiceCommands.cs`, `src/EdMoza.Sdk/MozaSdkAdapter.cs`, `src/EdMoza.Sdk/Write/LiveToWriteBridge.cs`. No card commits in the 30-day window (the 2026-12-07 legal snapshot touched these files only as context); reserve it for an FFB control-plane card and never edit it from a weapons/UI card.
- **Cue map data** — `data/cue-map-20261219.json`, `data/weapons-voices.json`, `scripts/build-cue-map.py`, `scripts/build-voices-table.py`, `data/replay-tap-*.json`. Data and generator change in the same card; one card at a time.
- **Packaging scripts** — `scripts/package-release.sh`, `scripts/verify-package.sh`, `scripts/verify-release-package.py`, `scripts/test_verify_release_package.py`. `W11-DEV` (`t_91b7005a`) authored the packaging rewrite in the window and direct commit `c0d2d67` fixed `--output` handling and the Linux apphost smoke gate; packaging changes belong to one card.
- **Shared test fixtures/runners** — `src/EdMoza.Weapons.Tests/TestRepo.cs`, `src/EdMoza.Weapons.Tests/WeaponsRuntimeTests.cs`, `src/EdMoza.Harness/Program.cs`, `src/EdMoza.Harness/Host/HarnessHost.cs`, `src/EdMoza.Harness/Telemetry/LiveTelemetry.cs`. Additive edits only while another card is running.
- **W13 memory / offsets** — `src/EdMoza.Memory/Offsets/OffsetDataCatalog.cs`, `src/EdMoza.Memory/Offsets/VersionedOffsetPicker.cs`, `src/EdMoza.Memory.Tests/VersionedOffsetPickerTests.cs` — one shared `Classify` policy; `t_6bd03ec5` and `t_eab859f7` both rewrote it. Serialize any version-classification change and declare the path.

## Declaring paths in a card (convention)

In the card body's `## Scope` section, put declared paths under `IN:`, one per line:

```markdown
## Scope
IN:
- `src/EdMoza.Weapons/WeaponsRuntime.cs`
- `src/EdMoza.Weapons/`
- `docs/FILE-OWNERSHIP.md`
OUT:
- `data/cue-map-20261219.json`
```

A trailing `/` (or `\`) on a line declares the whole directory; omit it for a single file. Do not add inline comments on path lines (a line containing spaces is treated as prose, not a path declaration).

Rules enforced by `scripts/path_conflict.py`:

- One path per line. Backticks/bullets are optional; lines containing spaces are treated as prose, not paths.
- Paths are repo-relative, `/` or `\` separators, `./` prefixes ignored, compared case-insensitively (covers Windows paths); a declared directory ends with `/` (or `\`).
- A directory conflicts with any declared file or directory beneath it. Siblings (`src/A/` vs `src/A.Tests/`) do not conflict.
- A card with **no** declared paths is **unknown scope**: it may dispatch only when no other card is running (`SKIP <id>: unknown scope while <running-id> is running`).
- Two declared cards that conflict produce `SKIP <id>: path conflict with <running-id>`; the earlier/eligible card runs, the other waits for a later tick.
- Stale running cards expire with the dispatcher's own handling: an expired claim plus a heartbeat older than 3600 s no longer blocks, so a dead worker cannot block the board forever.
- The board DB is opened read-only (`file:...?mode=ro`) and never written by `path_conflict.py`.

## Dispatcher wiring

`~/.hermes/profiles/chief/scripts/edmoza-dispatch.sh` calls `scripts/path_conflict.py` before `hermes kanban dispatch`, logs every `SKIP` line to the dispatcher log, caps the spawn count to the allowed cards, and (when a skipped card would sort ahead of an allowed one) demotes it for the duration of the pass. If the board DB is unreadable (or the check script fails), the dispatcher logs a `WARNING: path_conflict: ... allowing dispatch` line and dispatches normally — degradation is allow, never block-all.

### Enforcement runs inside the spawn path (2026-12-21)

The wrapper is not the only spawner, so the check moved into the spawn path itself.
`hermes_cli.kanban_db_dispatch` reads `kanban.pre_spawn_gates` from the config
(`<board> -> {command, timeout_seconds?, cwd?}`) and runs that command for each candidate row
**before** `claim_task`. Every spawner on this host therefore enforces the same invariant: the
gateway-embedded dispatcher (`kanban.dispatch_in_gateway`, one sweep per board per tick), a manual
`hermes kanban dispatch`, and the chief wrapper — all end in `dispatch_once`.

Gate contract:

- exit `0` allows the spawn (a gate that prints `WARNING: ...` on stderr is logged and allowed);
- exit `10` denies, and the **last stdout line** is the reason —
  `SKIP <id>: path conflict with <other>`, `SKIP <id>: unknown scope while <other> is running`,
  `SKIP <id>: story gate: missing <sections>`;
- any other exit code, a timeout or a crash fails **open** with a `WARNING:` line in the dispatcher
  log. A broken guard can never wedge the board.

This board's command is `python3 /home/scott/projects/ed-moza-ffb/scripts/path_conflict_gate.py`,
which composes the single-writer path check with the S1 story gate for cards created on/after
2026-12-21. `scripts/path_conflict.py` stays read-only and stdlib-only and its 27 frozen tests are
untouched; the adapter imports its helpers rather than duplicating them.

One deployment trap worth knowing: `kanban_db_path(board=<slug>)` resolves any slug that is not the
*current* board to the current board's file, so a gate given only `$HERMES_KANBAN_DB` can end up
reading another board's rows (candidate not found => silent allow). Both the dispatcher and the
adapter now prefer `~/.hermes/kanban/boards/<board>/kanban.db` and warn when the environment names a
different board.

Live evidence ($ hermes kanban --board s3-overlap-demo dispatch --max 2      # real dispatcher, real worker):

```
$ hermes kanban --board s3-overlap-demo dispatch --max 2      # real dispatcher, real worker
--- tick 2: dispatch with max 2 while t_bfcdf27a is running ---
Spawned:      1
  - t_bfcdf27a  ->  coader  @ /home/scott/.hermes/kanban/boards/s3-overlap-demo/workspaces/t_bfcdf27a
Skipped by pre-spawn gate: SKIP t_982d3543: path conflict with t_bfcdf27a
rc=0
# board afterwards: t_bfcdf27a running (worker_pid 297453), t_982d3543 still ready
# both cards declare src/EdMoza.Weapons/WeaponsRuntime.cs (one as ./src/...)

$ tail -3 ~/.hermes/profiles/chief/logs/edmoza-dispatch.log   # wrapper tick, checker present
=== 2026-12-21T11:36:17-05:00 SKIP t_2d778e16: unknown scope while t_6da02fdb is running
=== 2026-12-21T11:36:17-05:00 SKIP t_b9d12192: unknown scope while t_6da02fdb is running
=== 2026-12-21T11:45:17-05:00 SKIP t_6da02fdb: unknown scope while t_b3fe07b8 is running
# the same wrapper logged "WARNING: scripts/path_conflict.py missing; allowing dispatch"
# at 11:12/11:15/11:18/11:21/11:24 — it now finds the checker on its checkout.
```


## Spot-check against real history

Three independent entries, with the command a reviewer can run:

```bash
# 1) WeaponsRuntime.cs — 10 card ids in the table
git log --all --since="30 days ago" --no-merges --name-only --date=short \
  --pretty=format:"%h %ad %s" -- src/EdMoza.Weapons/WeaponsRuntime.cs
#    includes 08aab97 (t_e313bf76), feaab8a (t_43f966d9), b04e1ee (t_8f138f68),
#    4763b42 (t_db9ab802), 7cadd2e (t_e279e9ee), 16026b9 (t_164a891b),
#    1c9502d (t_435679a9), W15 016ba1c/50858dd (t_e07ce1c5), W16 3e703df/fc43a1d (t_037b47fe)

# 2) data/cue-map-20261219.json — 4 card ids in the table
git log --all --since="30 days ago" --no-merges --name-only --date=short \
  --pretty=format:"%h %ad %s" -- data/cue-map-20261219.json
#    includes 9328969 (t_77275064 / W2), 12f9396 (t_42cdaf8d / W3 range),
#    16026b9 (t_164a891b), and 6088eb0 (W17 production integration owned by t_87c4ee5c)

# 3) src/EdMoza.AvaloniaUI/ViewModels/MainViewModel.cs — 7 card ids in the table
git log --all --since="30 days ago" --no-merges --name-only --date=short \
  --pretty=format:"%h %ad %s" -- src/EdMoza.AvaloniaUI/ViewModels/MainViewModel.cs
#    includes W15 016ba1c/50858dd (t_e07ce1c5), W16 fc43a1d (t_037b47fe),
#    t_4e2c3eaa, t_43f966d9, t_9f673a05, t_e279e9ee, t_e313bf76 commits
```

## Known hotspots

- `src/EdMoza.Weapons/WeaponsRuntime.cs` — the 2026-12-21 WeaponsRuntime collision came from concurrent cards; until it is split, any card touching it needs an exclusive path claim.
- `src/EdMoza.AvaloniaUI/ViewModels/MainViewModel.cs`, `WeaponsViewModel.cs`, `Config.cs` — UI cards should prefer a feature-specific view model; if the shared VM must change, declare it and queue.
- Shared tests (`WeaponsRuntimeTests.cs`, `TestRepo.cs`) — keep additions in new test files where possible.
