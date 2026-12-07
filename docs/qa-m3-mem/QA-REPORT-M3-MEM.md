# QA REPORT — M3-MEM-WIRE + CI + Integrated Stack FINAL GATE

**Verdict: GO** (Confidence 9/10) — issue 2026-09-24 by Judge (quality gate),
after independent verification on a **fresh clone of current develop `38837cc`**.
Nothing below relies on the implementation cards' claims; every number was
reproduced by running the tools.

## Scope reviewed

Complete integrated stack AFTER all dependencies landed into develop:
- M3-MEM-WIRE (PR #19, `2d7ad81` → develop): wire MemoryMotionSource into the
  harness engine under a UI toggle + separate config surface.
- CI (PR #18, `7a33d9b`): GitHub Actions build + full test gate.
- Plus docs/research PRs #14-17 merged on top (develop head `38837cc`) — docs only.

## 1. Fresh-clone, full-solution build (never trusting cards)

Fresh clone at current develop `38837cc` (git remote = GitHub; develop head
cross-checked via `gh api repos/sjensen/ed-moza-ffb/commits/develop`).

```
dotnet build src/EdMozaHarness.sln -c Release -warnaserror
Build succeeded.  0 Warning(s)  0 Error(s)
```

## 2. Full test suite — ALL green (incl. new memory-wire + CI)

`dotnet test src/EdMozaHarness.sln -c Release --no-build --no-restore`
```
EdMoza.Memory.Tests.dll   Passed 75   Failed 0
EdMoza.Harness.Tests.dll  Passed 81   Failed 0  (incl. MemoryWireTests, MemoryOverlapTests  = NEW M3-MEM-WIRE)
EdMoza.AvaloniaUI.Tests.dll Passed 9  Failed 0  (incl. MainViewModelWiringTests config/toggle seams)
TOTAL 165 passed / 0 failed
```
Baseline before the wire was 120; the new wire tests (MemoryWireTests +308 LOC,
MemoryOverlapTests +121, ProcessMemory view/entry tests +349) are present and green.

Separate M2 SDK solution (the hardware-write path): builds 0 W/0 E; Sdk.Tests 37 +
Harness.Tests 81 = all green. (Not in the harness CI; verified separately.)

## 3. CI gate — present, active, merge-on-red

- Workflow `.github/workflows/ci.yml`: build (`-warnaserror`) + test on matrix
  `[ubuntu-latest, windows-latest]`, triggered on PR→develop and push→develop/main.
- Independently confirmed merged: PR #18 (CI) and PR #19 (M3-MEM-WIRE) both MERGED.
- Current develop-head push run **36045693325 completed/success** — `build + test
  (windows-latest)` and `(ubuntu-latest)` both ✓.
- Earlier develop push 36045133052 and wire push 36044586024 also success.
- `EdMozaHarness.sln` delegates ALL test projects (Harness.Tests, Memory.Tests,
  AvaloniaUI.Tests) so a single `dotnet test` enumerates everything; any failure
  fails the job.

## 4. UI on/off toggle + separate config surface — verified in code AND tests

- Configure tab `Memory Telemetry (PROTO-1)`: `Enabled` CheckBox two-way-binds
  `Config.MemoryTelemetry.Enabled`. Off ⇒ `ConfigMapper.ToMemory` returns
  `MemoryRuntimeConfig.Off()` ⇒ harness `StartMemory` skips the memory path entirely
  (true kill-switch, not a stub).
- Separate `Memory Force (PROTO-1)` surface: own `Enabled` + channel/axis/threshold/
  scale/maxForce/damping/attack/decay (its own `MemoryForceConfig` JSON block) —
  isolated from the discrete event effects.
- Validation (ConfigureViewModel): enabling memory telemetry requires a non-empty
  Process Name + Offset Source; sample Hz 1..200; zero enabled effects blocks start.
- Verified by `MainViewModelWiringTests` (`ConfigMapperTests`, toggle→runtime map,
  `Default_Composition_Root_Wires_Live_Memory_Provider`) and `MemoryWireTests`.

## 5. journal + Status + memory all live-fed — END-TO-END, against real captured input

- **journal + Status path**: `HarnessHost.StartLive` → `LiveBridge` tails
  `JournalTailer` + `StatusMonitor`, feeds causes into `EffectEngine`. I ran
  `harness live --dir fixtures/live` against the repo's **captured real telemetry**
  (Journal.2026-09-22T10:00:00Z.01.log + Status.json) and observed **5 correctly-mapped
  signals** (StartJump→ramp, FSDJump→sine, UnderAttack→square, HullDamage→sine,
  Docked→square), each with block#, cmdId 609, latency. Replay mode also confirmed
  cause→signal→latency end to end.
- **memory path**: `MemoryBridge` samples `MemorySampleSource` on a ticker, conditions
  through `HapticConditioner` (threshold/scale/max-force/damping/envelope), feeds
  bounded continuous `damper` force into `Engine.HandleMotionForce`. Safety gating
  (no garbage ever): version-stale→`stale`, no process→`no-process`, unknown
  channel→`no-overlap`, source-dry→`no-signal`; all silent, never fabricated.
- **Vehicle mode lock**: journal `LaunchSRV`/`Docked` drive Ship/SRV mode for the
  memory reader (reader never infers it from values).

## 6. The exact confirm-a-signal path for tonight — explicitly

(Full runbook in `TEST-PLAN-M3-MEM.md` §5.)

1. `dotnet build src/EdMozaHarness.sln -c Release -warnaserror` then run the AvaloniaUI.
2. Configure → Telemetry Directory = ED folder (default works) → **Start**.
3. Drive ED: trigger a mapped event (StartJump/FSDJump ascent, UnderAttack/HullDamage
   under fire) or a Status flag (Gear deploy, Overheating).
4. **Confirm in the Diagnostics → Live Log**: e.g.
   `signal HullDamage block#4 sine mag=0.50 300ms axis=both cmdId=609 op=start`,
   plus EngineDiagnostics counters and latency incrementing.
5. Memory (optional): toggle ON, ED running + gameVersion matches offsets; status
   `on/live`, G-force crossing emits `mem:Surge` cause + continuous `damper` register/start.

**Honest scope note (must not be skipped):** this integrated stack is a **zero-HW
signal generator** — it does NOT move the physical stick. The MOZA write path is the
separate M2 SDK (`edmoza-sdk send`, not wired into the UI); `--send` on the harness
CLI is a documented no-op. "Confirm a signal" tonight = see the correctly-mapped
signal in the UI, not stick movement. If Scott wants physical proof, that is a
separate M2 verification, correctly outside this FINAL GATE.

## Gaps (none blocking GO)

- [LOW] Diagnostics memory-path state: `MemoryStatus` is surfaced in the snapshot but
  the Diagnostics tab doesn't yet render a dedicated memory-status line (it shows
  via cause/signal counters and Live Log). Cosmetic; not a correctness defect.
- [LOW] UI Start/Stop is validated by tests at the VM+host seam, not a live GUI
  click-through (no GUI automation harness). Addressed indirectly by wiring tests.
- [INFO] develop moved from `2d7ad81` → `38837cc` while I verified (docs PRs #14-17);
  I re-verified the build+tests+CI at `38837cc`, so the verdict reflects the true
  current head, not a stale clone.

## What I did NOT verify (honest boundary)

- Physical MOZA stick movement (M2 SDK `send` requires Windows + base + service) —
  out of the integrated FINAL GATE scope; verified only as far as build+tests.
- A live ED game session (none running on this box) — verified against real captured
  journal/Status fixtures instead.

## Evidence artifacts

Fresh-clone clone: `~/.hermes/profiles/judge/cache/scratch/qa-gate-final-1790276190`
(develop `38837cc`). CI runs confirmed via `gh run view` (36045693325 et al.).
