# t_eb9164be — SURGE-NaN live-locate: narrowing-passes findings (Phase 2)

Branch: fix/live-scan-bulk-exit-t_eb9164be
Date: 2026-09-25 (evening session, interactive operator drive)
ED build: 4.4.1.1, EliteDangerous64.exe (restarted mid-session; PID 28980 -> 4584)

## What this phase proved

The narrowing pipeline works *mechanically*: a fan of short passes, each restricted
to the previous pass's survivors and each keyed to ONE independent operator maneuver
(pitch, roll, yaw, stop), now runs inside the wall-clock budget and prints a machine
parseable "SURVIVORS <channel> count=N: <bases>" line per pass.

  - Full scan (pitch pass): 256 structural-match candidates tracked
  - Just pitch  -> 44 survivors
  - Just roll   ->  8 survivors
  - Just yaw    ->  3 survivors
  - Stop (speed)->  0 survivors   (no candidate's speed dropped toward 0 in-window)

This is a real step forward from the earlier blocker: the tracker-driven memscan that
previously overran the wall clock at 20 Hz / 45-120 s windows now finishes a 12-18 s
pass easily, because the candidate reads were batched into ONE contiguous span read
per observed tick instead of one ReadBytes P/Invoke per candidate per tick.

## Capture artifacts (authoritative)

  out/narrow-pitch/stdout.txt   --channel pitch   SURVIVORS pitch count=44
  out/narrow-roll/stdout.txt    --channel roll    SURVIVORS roll  count=8
  out/narrow-yaw/stdout.txt     --channel yaw     SURVIVORS yaw   count=3
  out/narrow-stop/stdout.txt    --channel speed   SURVIVORS speed count=0

Each stdout also holds the full per-candidate response table (base | speedMin..speedMax
| |pitch|max | |roll|max | |yaw|max | tickState) and the bridge.log per-field lines.

## Why no single winner was reached (honest result)

The survivor chain never collapsed to ONE base, and the final stop pass eliminated
EVERY candidate, including the one plausible real struct.

Key observations from the yaw pass report (out/narrow-yaw/stdout.txt):

  - SURVIVORS yaw count=3  =>  588EEE5588 588EEE55F8 588EEEA0E8  -- ALL read speed=1..1,
    the SAME constant "Speed 1" signature that has been the false-positive all along.
    588EEE5588 / 588EEE55F8 are an 8-byte twin pair (offset 0x8 apart); A0E8 is near-
    identical. These look like the frozen-wall family, not a live motion struct.
  - The only physically-valid candidate, 588EEE4B00 (speed=739.2..739.2 = real cruise,
    tickState=0 live), DID respond to pitch (pitchMax 0.857-0.900) and roll (rollMax
    0.907-0.913) and held a physically-bounded constant speed, but showed yawMax=0 and
    was therefore DROPPED by the just-yaw pass. It is the strongest candidate seen this
    phase and likely the real (or near-real) struct.
  - The stop pass: every surviving candidate held a CONSTANT speed through the window
    (4B00=739.2, A050=950.2, DEE0/E190=7760, walls=1). None showed a decay toward 0,
    so SURVIVORS speed count=0. Either the brake-to-stop was not captured in the 15 s
    window, or the field reads are themselves pinned by the same stale-constellation
    issue that produces "Speed 1".

Interpretation: the static 7-float constellation at these bases is NOT moving the way a
real flight-motion struct should — the "responders" on pitch/roll are coincidental
(near-identical constant structs at many offsets), and the yaw/stop passes reject them.
The yaw pass notably chose the frozen-wall family over the one real-speed struct, which
echoes the ORIGINAL bug (a false "Speed 1" winner over the real struct).

## Commits landed this phase (all on fix/live-scan-bulk-exit-t_eb9164be)

  cee2775  fix(memscan): bulk-read signature scan + constant-wall rejection
  92225b6  tracker discriminator: track ALL structural-match candidates
  960c27c  track speed+directional channels only (Speed/Pitch/Yaw/Roll); decimate reads
  7392538  memscan --bases/--channel narrowing survivor passes
  e29fb9a  batch tracker candidate reads into ONE span read per observed tick

Test status: Harness 132/132, Memory 140/140 green, AvaloniaUI green — clean build passes `-warnaserror` (0W/0E).
Published exe (current): dist/edmoza-live-narrow-232838/cli/EdMoza.Harness.exe

## Next steps (suggested, not started)

1. Prefer the ONE-STRUCT + liveness discriminator over mechanical maneuver narrowing:
   the real struct is identifiable by a stable, physically-bounded speed (739 m/s)
   combined with live change on pitch AND roll, NOT by matching the frozen-wall yaw.
   Feed the "real" candidates explicitly and verify speed decouples on a FULL stop held
   for the ENTIRE window -- a 15 s stop window that begins already at rest, not a
   cruise-to-stop mid-window.
2. Investigate whether the read itself is pinned (the speed stays 739.2..739.2 bit-
   identical with tickState=0), i.e. whether the bulk span read is returning a frozen
   view -- this would also explain the "Speed 1" walls persisting.
3. Re-run against a fresh ED launch and a longer, single full-stop captured window.