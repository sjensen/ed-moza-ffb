# t_09fec095 — Game-state as discovery evidence (Status.json + journal scored into candidate selection)

Branch: ed-moza-ffb-bridge/t_09fec095-game-state-as-discovery-evidence-journal
Date: 2026-09-26

## What this landed

The memory-struct discovery pass (memscan, t_eb9164be) previously scored candidates purely on
whether they *responded physically* to operator maneuvers. That left the frozen "Speed 1" wall
as a recurring false-positive: a structurally-plausible constant that flickers live once and can
win. This change makes the pass ALSO read the journal-verified game state as PART of the pass and
hard-reject any candidate whose Speed provably CONTRADICTS that state — deterministic and
pilot-independent.

Two new pieces:

1. `src/EdMoza.Harness/LiveConnect/GameStateReader.cs` — a pure, stateless reader that derives a
   `FlightRegime` from the two CHIEF-verified sources under the ED Saved Games dir:
   - `Status.json` (live, ~every few sec) — the PREFERRED source. Its `Flags` bitfield (bit naming
     per M1-T2 `FlagBits`) maps to a regime: Docked / Landed / Flags==0 => AtRest; Supercruise =>
     Supercruise; otherwise (ordinary in-ship flight) => NormalSpace.
   - newest `Journal*.log` tail (last 64 KB, parsed with System.Text.Json, no BCL telemetry class
     reused) — the FALLBACK. Its LAST regime-defining event is authoritative
     (Docked/Touchdown/ApproachingSettlement=>AtRest; FSDJump/SupercruiseEntry/StartJump=>
     Supercruise; SupercruiseExit/Undocked/Liftoff=>NormalSpace; `Location.Docked` handled too).
   - If neither yields a verdict => `Unknown` — and an Unknown regime NEVER rejects on speed
     (honest: we did not read the files, so we do not invent a verdict).

2. `MotionCandidateTracker` hard-reject (`IsSpeedContradicted`, applied in `PickWinner` AND
   `SurvivorsAfter`, surfaced as `reject[<regime>]` in `Report()`):
   - AtRest      -> reject when `SpeedMin > RestSpeedCeil` (0.5 m/s): it never reached ~0. The
                    frozen "Speed 1" wall and a constant cruise that never decays in a stop
                    window land here; a struct that decays to ~0 stays eligible.
   - NormalSpace -> reject when `SpeedMax < NormalCruiseFloor` (50 m/s): it never reached
                    cruise-class speed.
   - Supercruise -> never reject on Speed (FSD; the struct Speed "may not show cruise").
   - Unknown     -> never reject on Speed.
   Thresholds are the single source of truth: `RestSpeedCeil` / `NormalCruiseFloor` are public
   consts so a one-line calibration is the only edit needed.

Wiring (`Program.cs RunMemScan`): reads game state up front (new `--telemetry <dir>` override,
else the platform dir via `GameStateReader.ResolveTelemetryDir`), logs it
(`game-state regime=... verified-by=...`), prints `GAME-STATE ...`, and passes the regime into the
tracker so this pass's candidates are scored against it.

## Real-source verification (live data on the operator machine, 2026-09-26)

Read directly from `/mnt/c/Users/<user>/Saved Games/Frontier Developments/Elite Dangerous/`:

- `Status.json` Flags=16777224 = 0x01000008 => bit3 Shields + bit24 InMainShip (ED journal Flags
  layout). Neither Docked/Landed/Supercruise => an ordinary in-ship flight => **NormalSpace**.
  Pinned as `GameStateReaderTests.LiveShipFlightFlags_IsNormalSpace` (16777224 => NormalSpace).
- newest journal `Journal.2026-09-26T102718.01.log` last events were ReservoirReplenished /
  Friends — not regime-defining, so Status.json governs. Confirmed the live sources resolve and
  the reader's Status-first precedence behaves as designed.
- The prior session file referenced in the task (`Journal.2026-09-25T233452.01.log`) is present
  but no longer newest, an intentional property: the reader always picks the NEWEST journal.

## Tests

- `GameStateReaderTests.cs` (new): Flags/event derivations, Status-first precedence, journal-tail
  "last-event authoritative" (FSDJump then Docked => Docked wins), Location.Docked, newest-file
  selection, non-journal files ignored, empty/missing dirs => Unknown, and a live-flags shape.
- `MotionCandidateTrackerTests.cs` (+6): AtRest rejects the frozen Speed-1 wall and picks the
  struct that decays; AtRest with only constant non-zero speeds => winner NONE; Unknown never
  rejects (back-compat); SurvivorsAfter excludes a contradicted base; NormalSpace rejects a
  never-cruising candidate; Supercruise never rejects on low Speed.

Suite (Release `-warnaserror`, 0W/0E): Harness **168/168**, Memory **140/140**, AvaloniaUI **68/68**.

## Notes / honest caveats

- NormalSpace rejection is a floor, not a positive physical check: a pass window during a full
  stop in *open* normal space (not docked/landed) with Speed never clearing 50 m/s would reject a
  genuinely live struct. That is intentional per the requirement (NormalSpace expects cruise) and
  the operator is expected to run determinism-critical stop passes while docked/landed (AtRest);
  the doc comment and `Report()`'s `reject[NormalSpace]` tag make it visible when it happens.
- SRV/fighter flag bits (ED bits 25/26) are not specially handled; the memscan wire already pins
  `VehicleMode.Ship` and this task targets the ship motion struct. AtRest still triggers on
  Docked/Landed irrespective of vehicle.
- Reading game state once at pass start assumes a single coherent regime per pass (each pass is a
  short bounded window and the operator maneuvers within one regime); Status.json is re-polled
  next pass.