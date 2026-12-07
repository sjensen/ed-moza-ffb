# ED-MOZA FFB Diagnostics Harness (M1-HARNESS)

The "show me it works" tool for the ED→MOZA FFB bridge. It makes the bridge's
internals visible while you fly and proves the event→signal→latency pipeline
end-to-end — **with zero hardware required** for the core diagnostics.

The harness shows, live, the same pipeline the real C#/.NET bridge (SDD §2)
will drive onto a MOZA AB6/AB9 base. Everything below the stick is real: the
journal parser behaviour, the Status.json Flags diff, the SDD §5 event→FFB
mapping, effect-block allocation, and the cause→send latency measurement.
Only the final `Moza_DeviceCommand*` hand-off to hardware is deferred (M2),
and that path is optional/flagged.

---

## What it shows (the four requirements)

1. **Live signal viewer** — every signal the bridge would send: effect type,
   magnitude, duration, axis, effect-block index and FFB command id, timestamped.
2. **Source visibility** — the triggering input sits next to each signal,
   e.g. `FSDJump -> FSDJump (sine mag=0.55 400ms axis=x block#2 cmdId=609)`.
   Cause → effect in one view.
3. **Latency** — live ms value, a bar against the budget, and a rolling
   sparkline + p50/p95/mean. Budgets: **≤50ms target, ≤100ms desired (NFR-1)**.
4. **Event log** — append-only record of every parsed cause + sent signal,
   filterable and resettable (see `EventLog`).

## Modes

| Mode     | Command                                         | Needs hardware? |
|----------|-------------------------------------------------|-----------------|
| **REPLAY** | `dotnet run --project src/EdMoza.Harness -- replay fixtures/scenarios/combat.json` | No |
| **LIVE**   | `dotnet run --project src/EdMoza.Harness -- live`                              | No |
| **LIVE + fixture dir** | `... live --dir fixtures/live`                                   | No |

- **REPLAY** walks a scripted scenario (cause timeline with latency per step)
  through the engine on a **scripted clock**, so results are deterministic and
  reproducible without ED or a stick. Great for demos, CI, and proving the
  logic.
- **LIVE** connects to a running ED telemetry directory (default
  `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`, or
  `EDMOZA_TELEMETRY_DIR`), event-watches `Journal*.log` and `Status.json`, and
  shows **real** parsing → mapping → signals. It never writes to hardware.

Drop `--json` to stream cause+signal records as newline-delimited JSON for
scripts and tests. `--send` is accepted now as a documented no-op (the M2 SDK
adapter will honour it); the core diagnostics never need it.

## Running the harness (Scott)

Prereqs: the .NET 8 SDK. Then, from the repo root:

```bash
dotnet build src/EdMoza.Harness
# Quick zero-hardware demo (no ED running):
dotnet run --project src/EdMoza.Harness -- replay fixtures/scenarios/breakdown.json
# While flying, with ED open:
dotnet run --project src/EdMoza.Harness -- live
# Or point explicitly at your telemetry dir:
dotnet run --project src/EdMoza.Harness -- live --dir "$USERPROFILE/Saved Games/Frontier Developments/Elite Dangerous"
```

While flying in VR you can keep the harness on a second monitor / desktop
window and glance at it between flight phases. Watch the **latency** line —
if it stays green (≤50 ms) the bridge is comfortably inside the NFR-1 budget.

## Tests

```bash
dotnet test src/EdMozaHarness.sln
```

Covers: latency math (percentiles, rolling window, NFR-1 budgets), the SDD §5
mapping (journal + flag → effect), the engine (one-shot vs continuous,
effect-block allocation, release semantics), fixture replay (deterministic,
cause→effect→latency), and the live telemetry layer (journal tail/rotation,
Status.json flag diff, torn-write tolerance).

## Layout

```
src/EdMoza.Harness/
  Program.cs            CLI (replay / live / list)
  Models/EffectSpec.cs  effect + signal definitions
  Mapping/EffectMap.cs  SDD §5 event→FFB mapping (single source of truth)
  Engine/EffectEngine.cs  cause → typed signals + effect-block allocation
  Engine/FlagBits.cs      canonical 21-flag registry
  Diagnostics/LatencyTracker.cs  latency math + rolling history
  Diagnostics/EventLog.cs       append-only, filterable, resettable log
  Replay/ReplayDriver.cs scenario parser + scripted-clock replay driver
  LiveConnect/LiveBridge.cs  event-watch journal + Status.json → engine
  Telemetry/LiveTelemetry.cs  JournalTailer + StatusMonitor (BCL only)
  Viewer/Dashboard.cs   pure terminal dashboard renderers
src/EdMoza.Harness.Tests/  xUnit suite (32 tests)
fixtures/
  scenarios/            bundled replay scenarios (breakdown, combat, flightops)
  live/                 sample Journal + Status fixture for live-mode testing
```

Python reference (M1-T1/T2/T3 logic) is archived read-only at
`proto/python-m1/`; this C# harness mirrors that behaviour per SDD §2.