# File ownership (single-writer map)

> Generated from real git history, not from memory. Window: last 30 days (2026-12-07 .. 2026-12-21 UTC, 118 non-merge commits, 42 files touched by more than one card).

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
3. delivery notes/`commits` recorded in the card run metadata on the board DB (read-only);
4. the recorded delivery commits for the early `W1`/`W2`/`W3` cards and the `W14`/`W15`/`W16` subject tags.

Merge commits are excluded. Review/QA cards that did not author commits are excluded. The card list below is "cards that touched the file", including rework cards; direct maintenance commits that name no card are not attributed to any card (26 of the multi-card files also have such unattributed commits in the window).

## Files touched by more than one card (last 30 days)

| File | Card ids that touched it | Ownership note |
|---|---|---|
| `data/cue-map-20261219.json` | `t_164a891b`, `t_42cdaf8d`, `t_77275064`, `t_87c4ee5c` | Cue map data is single-writer: one card owns the map per pass; change it with scripts/build-cue-map.py, never hand-edit from a non-data card. |
| `docs/TOOLING-AND-ENVIRONMENT.md` | `t_164a891b`, `t_91b7005a`, `t_ea1c11b8` | Shared environment/tooling doc: batch deploy, runtime-path, or tool changes into one card and declare the path. |
| `docs/WEAPON-ENGINE-STATUS.md` | `t_164a891b`, `t_42cdaf8d`, `t_77275064` | Engine status doc: only the active engine card updates it; other cards add evidence to their own result. |
| `scripts/build-cue-map.py` | `t_42cdaf8d`, `t_77275064` | Cue-map generator is single-writer with data/cue-map-20261219.json; schema and generated output change together. |
| `src/EdMoza.AvaloniaUI.Tests/RefusalReasonsViewTests.cs` | `t_db9ab802`, `t_e279e9ee` | UI tests for refusal-reasons view; follow the refusal-reasons owning card. |
| `src/EdMoza.AvaloniaUI.Tests/WeaponsPanelRenderTests.cs` | `t_164a891b`, `t_a6e1e0c8`, `t_e07ce1c5` | Headless weapons-panel render tests; one UI card per pass so expectations stay consistent. `t_a6e1e0c8` (33d5d9e, CS8602 repair) is the live case: it ran while `t_e07ce1c5`'s expectations were still in flight. |
| `src/EdMoza.AvaloniaUI/ViewModels/Config.cs` | `t_037b47fe`, `t_6bd03ec5`, `t_e279e9ee`, `t_e313bf76` | Config model shared by UI and harness; one UI card owns config-schema changes. |
| `src/EdMoza.AvaloniaUI/ViewModels/ConfigureViewModel.cs` | `t_43f966d9`, `t_4e2c3eaa` | Configure dialog VM; one card owns dialog behaviour and its tests. |
| `src/EdMoza.AvaloniaUI/ViewModels/MainViewModel.cs` | `t_037b47fe`, `t_43f966d9`, `t_4e2c3eaa`, `t_9f673a05`, `t_e07ce1c5`, `t_e279e9ee`, `t_e313bf76` | Serialisation hotspot (7 cards in 30 days): one card at a time; prefer a feature-specific VM for new work. |
| `src/EdMoza.AvaloniaUI/ViewModels/WeaponsViewModel.cs` | `t_164a891b`, `t_8f138f68`, `t_db9ab802`, `t_e07ce1c5`, `t_e279e9ee` | Weapons VM is a serialisation hotspot (5 cards): one card at a time; declare it explicitly. |
| `src/EdMoza.AvaloniaUI/Views/DiagnosticsView.axaml` | `t_43f966d9`, `t_4e2c3eaa`, `t_db9ab802` | Diagnostics layout shared by weapons and refusal blocks; one card at a time. |
| `src/EdMoza.AvaloniaUI/Views/DiagnosticsView.axaml.cs` | `t_4e2c3eaa`, `t_4f492df8` | Diagnostics code-behind; one card at a time. |
| `src/EdMoza.AvaloniaUI/Views/MainWindow.axaml` | `t_4e2c3eaa`, `t_e07ce1c5` | Shell window layout; one UI card per pass. |
| `src/EdMoza.AvaloniaUI/Views/MainWindow.axaml.cs` | `t_4e2c3eaa`, `t_e07ce1c5` | Shell window code-behind; one UI card per pass. |
| `src/EdMoza.AvaloniaUI/Views/RefusalReasonsView.axaml` | `t_db9ab802`, `t_e279e9ee` | Refusal-reasons view; follows the refusal-reasons owning card. |
| `src/EdMoza.AvaloniaUI/Views/WeaponsView.axaml` | `t_164a891b`, `t_8f138f68`, `t_e07ce1c5` | Weapons panel view; single UI card at a time. |
| `src/EdMoza.Harness/Host/HarnessHost.cs` | `t_6bd03ec5`, `t_ea1c11b8` | Harness composition root; one card at a time to avoid lifetime/constructor conflicts. |
| `src/EdMoza.Harness/Program.cs` | `t_79621b29`, `t_ea1c11b8` | Harness entry point; single writer for bootstrap/CLI changes. |
| `src/EdMoza.Harness/Telemetry/LiveTelemetry.cs` | `t_6bd03ec5`, `t_8e580db0` | Live telemetry pipeline; single writer for tap/telemetry changes. |
| `src/EdMoza.Harness/Weapons/WeaponsConfig.cs` | `t_037b47fe`, `t_79621b29`, `t_e279e9ee` | Harness weapons config; single writer for config schema and bridge config. |
| `src/EdMoza.Weapons.Tests/RefusalReasonTests.cs` | `t_db9ab802`, `t_e279e9ee` | Refusal-reason tests; follow the weapons runtime owning card. |
| `src/EdMoza.Weapons.Tests/TestRepo.cs` | `t_164a891b`, `t_435679a9`, `t_87c4ee5c`, `t_9f673a05`, `t_e313bf76` | Shared weapons test fixture; additive changes only, one card at a time. |
| `src/EdMoza.Weapons.Tests/VoiceProfilesHotReloadTests.cs` | `t_037b47fe`, `t_164a891b` | Voice-profile hot-reload tests; follow the profile-table owning card. |
| `src/EdMoza.Weapons.Tests/WeaponsBridgeRegistrationTests.cs` | `t_79621b29`, `t_e279e9ee` | Bridge-registration tests; follow the runtime/bridge owning card. |
| `src/EdMoza.Weapons.Tests/WeaponsRuntimeDiagnosticsTests.cs` | `t_43f966d9`, `t_9f673a05` | Runtime diagnostics tests; follow the diagnostics owning card. |
| `src/EdMoza.Weapons.Tests/WeaponsRuntimeTests.cs` | `t_164a891b`, `t_435679a9`, `t_87c4ee5c`, `t_b3994a2e`, `t_e313bf76` | Core runtime test suite (5 cards): additive tests, one card at a time. |
| `src/EdMoza.Weapons/Diagnostics/WeaponsDiagnostics.cs` | `t_43f966d9`, `t_4e2c3eaa`, `t_9f673a05` | Diagnostics projection model; single writer for diagnostics readouts. |
| `src/EdMoza.Weapons/EdMoza.Weapons.csproj` | `t_42cdaf8d`, `t_79621b29` | Weapons project file; only runtime or packaging owners add references and files. |
| `src/EdMoza.Weapons/HapticSink.cs` | `t_42cdaf8d`, `t_4e2c3eaa`, `t_e07ce1c5` | Haptic sink abstraction/implementation shared by runtime and UI; one writer; coordinate interface changes. |
| `src/EdMoza.Weapons/Models.cs` | `t_164a891b`, `t_77275064`, `t_87c4ee5c`, `t_8f138f68`, `t_e279e9ee`, `t_e313bf76` | Shared weapons data models (6 cards): single-writer core card; additive record fields only. |
| `src/EdMoza.Weapons/MozaHapticSink.cs` | `t_037b47fe`, `t_42cdaf8d` | MOZA sink implementation; single writer for low-level effect code. |
| `src/EdMoza.Weapons/Program.cs` | `t_037b47fe`, `t_164a891b`, `t_42cdaf8d`, `t_435679a9`, `t_77275064`, `t_87c4ee5c`, `t_e313bf76` | Weapons CLI/selftest entry point; one card at a time. |
| `src/EdMoza.Weapons/Refusals.cs` | `t_db9ab802`, `t_e279e9ee` | Refusal reason types/codes; single writer for the refusals feature. |
| `src/EdMoza.Weapons/Replay.cs` | `t_77275064`, `t_e279e9ee`, `t_e313bf76` | Replay parsing/model; single writer when cue-map or attribution work touches replay. |
| `src/EdMoza.Weapons/SessionGuard.cs` | `t_164a891b`, `t_42cdaf8d`, `t_435679a9`, `t_87c4ee5c`, `t_db9ab802`, `t_e07ce1c5`, `t_e279e9ee` | Session/lifecycle guard; single writer; timing-sensitive state machine. |
| `src/EdMoza.Weapons/ShotCollapse.cs` | `t_164a891b`, `t_435679a9`, `t_87c4ee5c`, `t_b3994a2e` | Shot collapse/timing core; single writer for timing changes with matching tests. |
| `src/EdMoza.Weapons/VoicePlan.cs` | `t_42cdaf8d`, `t_87c4ee5c` | Voice plan/attribution logic; single writer for voice-selection rules. |
| `src/EdMoza.Weapons/WeaponEngine.cs` | `t_037b47fe`, `t_77275064`, `t_db9ab802`, `t_e07ce1c5` | Weapons engine dispatch loop; single writer for runtime timing and scheduling. |
| `src/EdMoza.Weapons/WeaponVoiceCatalog.cs` | `t_037b47fe`, `t_42cdaf8d`, `t_435679a9` | Voice catalog parse/voice definitions; single writer for catalog schema. |
| `src/EdMoza.Weapons/WeaponsBridgeRegistration.cs` | `t_037b47fe`, `t_79621b29`, `t_e279e9ee` | Bridge registration seam; single writer for startup wiring. |
| `src/EdMoza.Weapons/WeaponsRuntime.Diagnostics.cs` | `t_43f966d9`, `t_4e2c3eaa`, `t_9f673a05` | Runtime diagnostics partial; single writer for diagnostics snapshot fields. |
| `src/EdMoza.Weapons/WeaponsRuntime.cs` | `t_037b47fe`, `t_164a891b`, `t_435679a9`, `t_43f966d9`, `t_87c4ee5c`, `t_8f138f68`, `t_db9ab802`, `t_e07ce1c5`, `t_e279e9ee`, `t_e313bf76` | Primary serialisation hotspot (10 cards in 30 days): only one card may declare it at a time; put new behaviour in its own file. |

## Single-writer areas (must be declared in Scope IN)

These are the areas named by the board process; in the last 30 days each was touched by multiple cards or is a cross-cutting seam that must not be edited from a card that has not declared it:

- **Weapons runtime core** — `src/EdMoza.Weapons/WeaponsRuntime.cs`, `src/EdMoza.Weapons/WeaponsRuntime.Diagnostics.cs`, `src/EdMoza.Weapons/WeaponsRuntime.StopAll.cs`, `src/EdMoza.Weapons/WeaponEngine.cs`, `src/EdMoza.Weapons/HapticSink.cs`, `src/EdMoza.Weapons/MozaHapticSink.cs`, `src/EdMoza.Weapons/WeaponVoiceCatalog.cs`, `src/EdMoza.Weapons/VoicePlan.cs`, `src/EdMoza.Weapons/ShotCollapse.cs`, `src/EdMoza.Weapons/SessionGuard.cs`, `src/EdMoza.Weapons/Models.cs`, `src/EdMoza.Weapons/Program.cs`, `src/EdMoza.Weapons/WeaponsBridgeRegistration.cs`. One card at a time; new behaviour goes in its own file rather than growing `WeaponsRuntime.cs`.
- **Diagnostics view models and views** — `src/EdMoza.Weapons/Diagnostics/WeaponsDiagnostics.cs`, `src/EdMoza.AvaloniaUI/ViewModels/WeaponsViewModel.cs`, `src/EdMoza.AvaloniaUI/ViewModels/MainViewModel.cs`, `src/EdMoza.AvaloniaUI/ViewModels/ConfigureViewModel.cs`, `src/EdMoza.AvaloniaUI/Views/DiagnosticsView.axaml` (+ `.cs`), `src/EdMoza.AvaloniaUI/Views/MainWindow.axaml` (+ `.cs`), `src/EdMoza.AvaloniaUI/Views/WeaponsView.axaml`, `src/EdMoza.AvaloniaUI/Views/RefusalReasonsView.axaml`. One diagnostics/UI card at a time.
- **FfbControl / FFB command plane** — `src/EdMoza.Sdk/Models/FfbCommands.cs`, `src/EdMoza.Sdk/Write/CommandSink.cs`, `src/EdMoza.Sdk/Write/NamedVoiceCommands.cs`, `src/EdMoza.Sdk/MozaSdkAdapter.cs`, `src/EdMoza.Sdk/Write/LiveToWriteBridge.cs`. No card commits in the 30-day window (the 2026-12-07 legal snapshot touched these files only as context); reserve it for an FFB control-plane card and never edit it from a weapons/UI card.
- **Cue map data** — `data/cue-map-20261219.json`, `data/weapons-voices.json`, `scripts/build-cue-map.py`, `scripts/build-voices-table.py`, `data/replay-tap-*.json`. Data and generator change in the same card; one card at a time.
- **Packaging scripts** — `scripts/package-release.sh`, `scripts/verify-package.sh`, `scripts/verify-release-package.py`, `scripts/test_verify_release_package.py`. `W11-DEV` (`t_91b7005a`) authored the packaging rewrite in the window and direct commit `c0d2d67` fixed `--output` handling and the Linux apphost smoke gate; packaging changes belong to one card.
- **Shared test fixtures/runners** — `src/EdMoza.Weapons.Tests/TestRepo.cs`, `src/EdMoza.Weapons.Tests/WeaponsRuntimeTests.cs`, `src/EdMoza.Harness/Program.cs`, `src/EdMoza.Harness/Host/HarnessHost.cs`, `src/EdMoza.Harness/Telemetry/LiveTelemetry.cs`. Additive edits only while another card is running.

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

### Enforcement: the gate lives in the spawn path (closed 2026-12-21)

The wrapper is not the only spawner: the gateway's embedded dispatcher
(`kanban.dispatch_in_gateway`, default on) sweeps every board each tick and calls
`dispatch_once` directly. A wrapper-side SKIP is therefore advisory. The invariant is
enforced **inside `dispatch_once`**, before the claim, so every spawner — the embedded
dispatcher, `hermes kanban dispatch`, and the cron wrapper — consults the same gate.

Mechanism: `kanban.pre_spawn_gates.<board>.command` in `config.yaml`. The command runs
per candidate card with `HERMES_KANBAN_TASK_ID`, `HERMES_KANBAN_BOARD` and
`HERMES_KANBAN_DB` in its environment.

| exit | meaning |
|---|---|
| `0` | allow the card to be claimed and spawned |
| `10` | deny; the last stdout line is the reason (logged and written as a `skipped_gate` task event, e.g. `SKIP t_abc: path conflict with t_def`) |
| anything else / timeout | fail open with a `WARNING … allowing spawn` log line |

The configured guard for this board is
`~/.hermes/profiles/chief/scripts/kanban-pre-spawn-gate.py`, a read-only per-card adapter
that runs both gates in one place:

- **S3 single-writer path ownership** — the same normalisation and conflict rules as
  `scripts/path_conflict.py` (whose 27 tests stay frozen), evaluated against the cards
  that are *currently running* with the dispatcher's own stale-claim expiry;
- **S1 story gate** — `scripts/story_lint.py` (`lint_any`, so review cards keep their own
  shape) for cards created on/after `KANBAN_STORY_GATE_SINCE` (default
  `2026-12-21T00:00:00Z`); older cards are debt, not a spawn blocker.

A denied card stays `ready` and is re-gated on the next tick, so it resumes by itself as
soon as the blocking writer finishes. `DispatchResult.skipped_gate` carries the denials
(the tick summary gains `pre_spawn_gate=N`), and the reason is appended to the card's
event log as `skipped_gate`.

The wrapper keeps its own pre-check as a belt-and-braces fast path, but its stale
`scripts/gate-ready-cards.sh` call is removed: that script was retired in favour of
`scripts/story_lint.py`, so the call had been silently no-oping.

The core hook is a local patch to `hermes_cli/kanban_db_dispatch.py` (marker
`hermes-local:pre-spawn-gate`). `~/.hermes/profiles/chief/scripts/kanban-prespawn-gate.sh
--check` verifies it is present and re-applies it from the saved diff after an upgrade;
if re-application fails it exits non-zero so the wrapper logs a `DISPATCH PROBLEM` line.
`kanban.pre_spawn_gates` is set in both the active profile config and the machine config,
so `hermes kanban dispatch` under any profile consults the same guard.

A running gateway imports the dispatcher module at boot, so the hook reaches that process
only after `hermes gateway restart`. Until then its embedded dispatcher keeps the
pre-patch behaviour; the cron wrapper and any CLI `dispatch` use the patched code at once.

Verified 2026-12-21 on an isolated board holding two `ready` cards whose Scope declared
`src/EdMoza.Weapons/WeaponsRuntime.cs` and `./src/EdMoza.Weapons/WeaponsRuntime.cs`.
`dispatch_once` (the shared spawn path) and `_KanbanDispatcher.tick_once_for_board` (the
gateway path) each spawned exactly one card and logged
`SKIP t_d3a00001: path conflict with t_d3a00002`, appending a `skipped_gate` event. A card
created after the story gate cut-off with none of the seven headings was denied with
`SKIP t_d3a00003: story gate: missing Objective, Scope, …` by the same guard, so S1 and S3
share one enforcement point.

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
