# Test Plan — M3-MEM-WIRE + integrated FINAL GATE (for Scott's live test)

Scope: the behavior a human can and cannot confirm in the **integrated stack at
current develop head** (`38837cc` on 2026-09-24), after M3-MEM-WIRE (PR #19) and
CI (PR #18) merged. This is the operator's runbook for tonight, written by Judge
after independently running the suite (see `QA-REPORT-M3-MEM.md` for results).

## 0. What the integrated stack is (honest scope)

- The AvaloniaUI + Harness is a **zero-hardware signal-generation** stack. It
  tails real ED telemetry (journal + Status.json), feeds it through the effect
  engine, and **displays the exact signals** (`register`/`send`/`start`/`release`,
  effect block #, cmdId 603/609, magnitude, latency) in the Diagnostics tab +
  Live Log.
- It does **NOT write to the physical stick**. The MOZA write path lives in the
  **separate** EdMoza.Sdk (`edmoza-sdk send`, M2), which is NOT wired into the UI.
  `--send` on the harness CLI is a documented no-op.
- ⇒ For tonight, "confirm a signal" means: **see a correctly-mapped signal appear
  in the UI Diagnostics/Live Log when the corresponding ED event happens**, not "stick
  must move." Stick movement is a separate M2 verification scope (not part of this
  FINAL GATE and correctly out of it).

## 1. Environment / prerequisites

- .NET 8 SDK on the Windows box (`.NET 8.0.x`, currently 8.0.425). Build from repo
  root, git remote = `origin` (GitHub sjensen/ed-moza-ffb), on `develop`.
- Telemetry dir: default `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`
  (that's where ED writes `Journal*.log` + `Status.json`). Or set `EDMOZA_TELEMETRY_DIR`.

## 2. Automated gate (already run by Judge — re-run to confirm)

```bash
dotnet build src/EdMozaHarness.sln -c Release -warnaserror   # expect 0 W / 0 E
dotnet test  src/EdMozaHarness.sln -c Release --no-build --no-restore  # expect 165 passed / 0 failed
# Memory 75 + Harness 81 + AvaloniaUI 9 = 165
```

CI (`.github/workflows/ci.yml`) runs the same on ubuntu + windows, on every PR to
develop and every push to develop/main. Both jobs must stay green (merge-on-red).

## 3. Zero-hardware signal confirmation (safe, no stick)

1. Build the harness CLI: `dotnet build src/EdMoza.Harness`
2. Replay a bundled scenario and watch cause→signal mapping + latency:
   ```
   dotnet run --project src/EdMoza.Harness -- replay fixtures/scenarios/breakdown.json
   ```
   Expect: StartJump→ramp, FSDJump→sine, Overheating:ON→sine(cont), HullDamage→sine,
   Overheating:OFF→release, Docked→square, each with a block#, cmdId 609, latency ms.
3. Live mode against the repo's **captured** telemetry fixture (no ED needed):
   ```
   dotnet run --project src/EdMoza.Harness -- live --dir fixtures/live
   ```
   Expect 5 signals (StartJump/FSDJump/UnderAttack/HullDamage/Docked) mapping to
   distinct effects. (The reported latency is large only because the fixture is
   historically dated vs the wall clock — not a real-live latency number; the
   scripted-clock tests show ~12 ms.)

## 4. UI on/off toggle + separate config surface (live check)

- Configure tab → **Memory Telemetry (PROTO-1)** section: `Enabled` checkbox toggles
  `Config.MemoryTelemetry.Enabled` (two-way bind). Off ⇒ the harness receives
  `MemoryRuntimeConfig.Off()`; **no memory reads happen at all** (kill-switch).
- Separate **Memory Force (PROTO-1)** section: its own `Enabled`, channel/axis/
  threshold/scale/maxForce/damping/attack/decay — an isolated force surface distinct
  from the discrete event effects.
- Memory telemetry cannot be saved while enabled unless a non-empty Process Name and
  Offset Source are present (SDD validation); zero enabled event effects also blocks
  save-start.
- With the checkbox OFF, Start/Stop + journal + Status signals still work normally
  (memory path simply absent). With it ON and no ED process running, the memory path
  reports `no-process` and stays silent — it never fabricates a force.

## 5. Tonight's confirm-a-signal path (exact steps)

1. Launch the AvaloniaUI app (the shipped GUI): `dotnet run --project src/EdMoza.AvaloniaUI`.
2. Configure tab → set Telemetry Directory to the ED folder (or leave default).
   Leave Memory Telemetry ON only if you intend to test the memory read; otherwise OFF.
3. **Start**. Diagnostics tab populates: `Engine running`, mode `live`, running totals.
4. In ED, trigger a **mapped journal event** (e.g. charge a jump → StartJump / arrive →
   FSDJump; get shot → UnderAttack / HullDamage) — or a **status flag** (deploy
   landing gear → Gear; overheat → Overheating).
5. Confirm in the **Live Log** (bottom of Diagnostics) a line like:
   `signal HullDamage block#4 sine mag=0.50 300ms axis=both cmdId=609 op=start`.
   EngineDiagnostics counters (`Total causes` / `Signals`) increment; latency appears.
6. That signal is the confirmation. (Physical stick movement is NOT part of this
   stack; use `edmoza-sdk send` from the M2 path if hardware proof is wanted.)

## 6. Memory-path confirmation (optional, needs ED running + offsets)

- Requires: an ED process matching `EliteDangerous64` (or configured Process Name),
  a `gameVersion` matching the vendored offset table (or it reads `stale` → silent),
  and a `channel` that resolves in the overlap map (Surge etc.).
- Memory status in diagnostics: `on/live` when attached+sampling, `stale` if the
   game version moved, `no-process` if ED isn't found, `no-signal` if the source runs
   dry. Any non-`on` state = silent, never a garbage force (by design).
- If it reads, wait for G-force/threshold crossing while flying to see a
   `mem:Surge` cause and a continuous `damper` register/start/send in the log.

## 7. Pass criteria (this FINAL GATE)

- Solution builds 0 warn / 0 err with `-warnaserror` (Release).
- `dotnet test` on the solution: all green (165), including the new memory-wire
  (`MemoryWireTests`, `MemoryOverlapTests`) and CI-relevant wiring tests.
- CI workflow present at `.github/workflows/ci.yml`; latest develop push run green on
  ubuntu + windows.
- UI toggle + separate config surface present and functionally validated; journal +
  Status + memory inputs all live-fed (proven against captured fixtures).
