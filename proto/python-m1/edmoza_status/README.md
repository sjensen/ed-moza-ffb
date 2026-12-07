# edmoza_status — Status.json monitor & Flags diff (M1-T2)

Part of the **ED-MOZA Force-Feedback Bridge** (see PRD `PRD-ED-MOZA-FFB-Bridge.md`,
§8.2, §9.1, §11.1). This module watches Elite Dangerous' `Status.json`, parses the
`Flags` bitfield plus numeric fields, detects writes, and emits **ON/OFF state-transition
events** for the 21 tracked flags.

* No hardware required. Stdlib-only runtime. Cross-platform (Windows primary target,
  works under any POSIX too). No network path (PRD NFR-7).

## Architecture

```
edmoza_status/
├── flags.py      Canonical 21-flag registry (bit -> name), flag_bits() expansion
├── monitor.py    StatusMonitor (poll ~1 Hz), StatusSnapshot, FlagTransition, parse_status()
├── cli.py        CLI: print snapshot + live transitions
└── __init__.py   Public API surface
tests/
├── conftest.py   Fixture plumbing helpers
├── fixtures/     status_full.json, status_allclear.json, status_torn.json
├── test_flags.py Parser & registry tests
└── test_monitor.py Monitor behavior, diffing, trace-write tolerance, threads
```

## Usage

```python
from edmoza_status import StatusMonitor

def on_transition(tr):
    print(tr.name)              # e.g. "Overheating:ON"  /  "MassLocked:OFF"

monitor = StatusMonitor(path, poll_interval=1.0, on_transition=on_transition)
monitor.start()   # background thread, ~1 Hz
# ...
monitor.stop()

# Synchronous use (no thread) — handy for tests and embedding:
transitions = monitor.poll_once()
snap = monitor.snapshot          # StatusSnapshot: flags, raw, numeric accessors
```

CLI (continuous print of state + transitions):

```
python -m edmoza_status.cli --path <Status.json> [--interval 1.0]
python -m edmoza_status.cli --path <Status.json> --once
```

## Event model

A `FlagTransition` carries: `flag`, `on` (new state), `previous`, `read_at`, the
owning `snapshot`, and a canonical `name` of the form `"<Flag>:ON"` / `"<Flag>:OFF"`
(e.g. `Overheating:ON`) as in PRD §9.1/FR-13. One event per changed flag per read.

Tracked flags (PRD §9.1, bit -> name):

```
0  Docked                    11  Scooping
1  Landed                    12  SrvHandbrake
2  Gear                      13  SrvTurret
3  Shields                   14  SrvNearShip
4  Supercruise               15  SrvDriveAssist
5  FlightAssist              16  MassLocked
6  Hardpoints                17  FsdCharging
7  Winging                   18  FsdCooldown
8  Lights                    19  LowFuel
9  CargoScoop                20  Overheating
10 SilentRunning
```

## Trace-write tolerance (FR-14)

ED rewrites `Status.json` in place; on disk it can transiently appear empty,
truncated, or malformed. Policy:

* An **invalid read is never applied.** We skip it, log a warning, keep the
  previous consistent snapshot, and force a re-read on the next tick.
* We only ever diff two **valid, consistent** snapshots, so a torn write can
  never manufacture a spurious transition.
* The **first valid read establishes the baseline silently** (nothing to diff
  against). Every subsequent read diffs flags and emits transitions.

## Write detection (FR-11)

Polling compares an `(mtime_ns, size)` fingerprint each tick (target and source
is Windows, so polling not inotify). A change triggers a re-read and fires the
`on_write` callback.

## Numeric fields (FR-12)

Full parsed payload is available as `snapshot.raw`; convenience accessors cover
`Fuel.FuelMain`, `Fuel.FuelReservoir`, `Cargo`, `Altitude`, `Latitude`,
`Longitude`, `Heading`, `Pips`, `LegalState`, `BodyName` (temperature is not
present in `Status.json` — see PRD OQ-2; heat arrives via journal events).

## Running the tests

```
python -m pytest -q
```

28 tests: registry integrity against the PRD table, parser validation (valid,
torn, empty, non-object, missing/non-int Flags), baseline establishment, ON/OFF
and multi-flag transitions, all-21-on/off, trace-write skip + recovery,
file-absent/restored, snapshot preservation on delete, write-detection callbacks,
threaded ~1 Hz loop, and argument validation. Fixtures in `tests/fixtures/`.

## Integration notes for the M1 judge

This module is **self-contained and dependency-free** to avoid collision with the
parallel M1 parser and config tasks. To fold it into a shared package in M3, the
public surface to preserve is:
`StatusMonitor(path, poll_interval, on_transition, on_write)` and
`StatusMonitor.poll_once() -> list[FlagTransition]`, plus `FlagTransition.name`.
The FFB engine should subscribe via `on_transition` and, for continuous forces,
read `monitor.snapshot` (e.g. `snapshot.flags["Overheating"]`) each ~1 Hz.