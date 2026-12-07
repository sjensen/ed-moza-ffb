# t_e1df8409 — Real-Time "Locked-Struct" Live Readout (M3-MEM-WIRE)

Status: IMPLEMENTED + VERIFIED (Round 2). Branch: `ed-moza-ffb-bridge/t_e1df8409-…`.

## What was implemented

A real-time per-tick "locked-struct" readout on the memory-motion diagnostic path.
Once the tracked structural-candidate survivor set narrows to `<= LiveReadoutMaxCandidates`
(10) it streams a live table every observed tick showing each survivor's CURRENT
Speed / Pitch / Roll / Yaw plus a `changed`/`frozen` marker, so the operator can move the
stick and WATCH which candidate's fields follow it — the direct answer to
"stop (Speed→0), pull up (Pitch), roll (Roll)?" — with the game-state alongside
for correlation.

### Data flow

- `MotionCandidateTracker.LiveReadoutTick(gameState)` — streams the live table. It reads
  the `...Now` fields (`SpeedNow/PitchNow/RollNow/YawNow`) and the `ChangedThisTick` marker.
  Header token is `game-state: "…"` (was `journal:`). The `gameState` value is the REAL
  journal-driven mode in the live host; callers without a journal MUST scope-mark it as a
  placeholder — never a Connection State/Signals relabel (Review CRITICAL 2).
- `RuntimeContracts.MemoryStatus` — extended with `LockedBase` / `CandidateReadout` /
  `GameState` (all defaulting null/absent) + `HasLockedCandidates` gate
  (`LockedBase` set AND a non-empty readout). `MemoryStatus.Off()` unchanged.
- `DiagnosticsViewModel` (`ViewModels/ConfigureViewModel.cs`) — `HasLockedCandidates` /
  `LockedCandidateReadout` / `LockedGameState`; `ApplyLocked(...)` routes them out of the
  snapshot; `Reset()` clears them.
- `MainViewModel` — passthroughs + `OnPropertyChanged`.
- `DiagnosticsView.axaml` — "Locked Struct (live)" pane (`Name="LockedStructPanel"`,
  `IsVisible={Binding HasLockedCandidates}`) rendering the game-state + live candidate table.

### Round 2 — CRITICAL 1 fix (dead seam — the tracker never ran in the GUI host)

Round 1 left `SurfaceLockedCandidates` with ZERO production callers: the tracker only ran in
the CLI `memscan`; `HarnessHost` never advanced it, so `HasLockedCandidates` could never
become true from live data. Round 2 wires the real tracker into the GUI host's live pipeline:

- `MemoryBridge` — new per-tick observer hook `OnTick` (fired at the END of every `Tick()`,
  in the background loop or a manual test drive; fault-isolated so a throwing observer can
  never kill the sampling loop).
- `HarnessHost` — the live retry branch now sets `bridge.OnTick = _ => AdvanceLockedReadout()`
  so the tracker is driven at the SAMPLE cadence via the pipeline, NOT the GUI's 500 ms timer.
  `StartMemory` also records the process name / sample Hz for the tracker.
- `AdvanceLockedReadout()` — lazily builds/observes the tracker on the first ATTACHED tick,
  narrows to `<= LiveReadoutMaxCandidates`, computes the game-state from the real
  `VehicleModeTracker.Current` (`mode=ship` / `mode=srv`), and calls `SurfaceLockedCandidates`
  — the ONE production caller of the seam. Cleared on `Stop()` (per-run boundary), rebuilt on
  `StartLive`.
- `HarnessHost` constructor — the survivor feed is the PRODUCTION config path
  (`Config.MemoryTelemetry.survivorBases` → `ConfigMapper.ParseSurvivorBases` →
  `MemoryRuntimeConfig.SurvivorBases` → `StartMemory` stores it). When set, the tracker tracks
  exactly those bases; when absent it scans the attached view's readable regions like the memscan
  CLI. The former injectable ctor `survivorBases` seam was CLOSED (round 3) — only the config
  feed reaches the host, so production carries the operator's `--bases` narrowing set.
- **Phase 4 (per-tick liveness re-gate):** the liveness re-gate is the tracker itself running
  per-tick in the pipeline — a frozen candidate flips `frozen`, a live one `changed`, and the
  readout is a live per-tick surface, not a polled snapshot.
- **Phase 5 (game-state cross-check):** the locked readout carries the REAL journal-derived
  mode (`VehicleModeTracker` fed by journal events via `LiveBridge`) — never connection
  telemetry (bridge.State/Signals are health, not a game-state).

### Round 2 — CRITICAL 2 fix (mislabeled game-state)

- `HarnessHost.AdvanceLockedReadout()` passes `mode=ship`/`mode=srv` from
  `VehicleModeTracker.Current` (the journal-driven mode). `Program.cs` memscan has NO journal
  feed, so its `LiveReadoutTick(...)` now passes an explicitly scope-marked placeholder
  `"mode=ship (memscan placeholder: no journal feed)"` instead of the old
  `$"state={bridge.State} signals={bridge.Signals}"` (connection health relabeled as a
  game-state).  Program.cs line 364 keeps `state=… signals=… ticks=…` as legitimate bridge
  attach/health telemetry.
- Header token `journal:` → `game-state:` so the emitted value is never implied to be journal
  provenance when it is a scoped placeholder.

## Verification

Release build `-warnaserror`: 0W / 0E. Full solution test suite green on Linux/net8.0
(matches CI matrix ubuntu-latest):

- EdMoza.Harness.Tests — 137/137: prior tracker `LiveReadout`/surface tests updated for
  `game-state:`; existing `state=on signals=3` stub/LockedGameState assertions updated to the
  real `mode=…` shape; new **end-to-end**
  `StartLive_Surfaces_LockedStruct_Through_Real_Pipeline_Without_CallingSeam` — drives the REAL
  live pipeline (fake `MemoryViewProvider`/`ByteArrayMemoryView` + injected survivor bases +
  `StartLive` → background `MemoryBridge` ticker → `OnTick` → `AdvanceLockedReadout` →
  `SurfaceLockedCandidates`) and asserts `Snapshot().Memory.HasLockedCandidates` / `LockedBase`
  / `game-state: "mode=srv"` WITHOUT calling the seam directly.
- EdMoza.Memory.Tests — 140/140 (unchanged)
- EdMoza.AvaloniaUI.Tests — 72/72: `LockedStructRenderTests` + `MemoryTelemetryDiagnosticsTests`
  updated for the new `game-state:`/`mode=…` tokens.

Commands used:
```
export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
dotnet build src/EdMozaHarness.sln -c Release --no-restore -warnaserror
dotnet test src/EdMozaHarness.sln -c Release --no-build --no-restore
```

## Follow-on

Verifying on a live Windows target (P/Invoke onto `MOZA_SDK.dll`) to confirm the
live per-tick table tracks the stick end-to-end through the pipeline into the Diagnostics
pane is the natural next step (manual/live, not covered by the headless harness).