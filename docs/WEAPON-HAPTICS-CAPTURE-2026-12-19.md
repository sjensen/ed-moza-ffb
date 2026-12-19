# Weapon event capture — first live session (2026-12-19)

Sensor: `EdMoza.Tap` v0 (dinput8.dll proxy, `AK::SoundEngine::PostEvent` detour, built with zig +
MinHook). Ship: Krait Mk II "RIGHTEOUS ANGER" (SJ-08). Flat screen. Solo.

Raw evidence: `evidence/tap-capture-20261219/tap.log` (3,571 events, 146 distinct ids, 539 s).
Statistics: `data/tap-stats-20261219.json` (via `scripts/analyze-tap.py`).

## Method

Every experiment was captured as a window with silence on both sides, and analysed only after a
sequence boundary was recorded, so menu and loading audio could not be mistaken for gunfire. That
discipline mattered: the first analysis I ran (before the user entered the cockpit) produced a
plausible-looking "multi-cannon signature" that was entirely menu audio. It was retracted, not
reinterpreted.

## Fitted weapons (from the journal `Loadout`, authoritative)

| Slot | Module | Engineering |
|---|---|---|
| Large1 | MC gimballed | Overcharged 5, Corrosive Shell, 77-round clip |
| Large2 | MC gimballed | Overcharged 5, Auto Loader, 77-round clip |
| Large3 | MC gimballed | Overcharged 5, Incendiary Rounds, RateOfFire 6.33 |
| Medium1 | Railgun fixed | Long Range 4, Oversized |
| Medium2 | Railgun fixed | Long Range 5, Oversized |

## Verified cycles

### Multi-cannon

- Shot loop: event ids `42446446` and `42446447`, **156 / 141 ms alternating cadence** (≈6.4 shots/s).
  Both ids fire on the same tick, one event each — these are two different mounts or two ammo
  variants, not two layers of one shot (see "Open questions").
- Trigger-down transient: `2929496922` / `2929496923`, once each at the burst start.
- Fire-loop end (trigger released **or** magazine empty): `2533983260` / `2533983261`, per mount,
  arriving ~157 ms after the last shot. The same ids appeared on both events, which is why they
  must be modelled as "loop ended", not "dry fire".

### Railgun

Four ids, each appearing on **both** rail mounts at the same tick:

```
250 ms   1719607939   charge begins
297 ms   2816368454   charge loop
703 ms   2812560341   charge at full
1203 ms  2195309462   discharge
```

≈950 ms from charge start to shot, with three ascending stages — a usable wind-up ramp rather than
an instantaneous event.

### Ambience to exclude

Ids present across the whole capture on many objects, unaffected by firing:
`1701277402` and `1701277405` (12 objects, 1,109 events each — the largest source of noise in the
stream), plus `3380712348` and `3744774910` (single object, ~3 s cadence).

## Open questions (do not assume)

1. **Is an id bound to a mount, a weapon variant, or a sound bank?** Within the MC burst window,
   `42446446` touched one object and `42446447` another. Across the whole capture, `42446446` touched
   two. Both readings fit the data. The safe model is: learn ids per ship + hardpoint from a capture,
   label them from the journal, and never hardcode "id X means MC".
2. **Beams are untested.** Continuous weapons likely open with `PostEvent` and stop via
   `ExecuteActionOnEvent` / `ExecuteActionOnPlayingID`, both exported by the binary. Hooking
   `PostEvent` alone may show an open with no close. This is a hypothesis, not a finding.
3. **Id stability across builds.** These ids come from the installed game build (4.33.x). A patch may
   renumber them; the cue map must be re-verifiable, which is why every entry carries a capture
   session and the journal fit it was learned under.
4. **Attribution is still absent.** Every event in this capture carries a `game_object` that varies
   per sound source but is not documented as a hardpoint. Spatial attribution (`SetPosition` +
   `SetDefaultListeners`, both exported) remains the next step.

## What this changes in the design

- Dedupe must be **per (event id, game object) within a window**, not per id: the same id recurs
  every 156 ms legitimately, and multiple ids fire on the same tick for one shot.
- Voices need an explicit **stop** path keyed on the loop-end ids; a voice that only starts will
  stick on when a gun runs dry.
- Charge weapons need a **ramp**, not a single impulse, and the rail's three stages give the timing.

## Second session — burst lasers and the geometry question

Tap v1 added `ExecuteActionOnEvent`, `SetPosition` and `SetDefaultListeners`. Ship: Fer-de-Lance
*VENGEANCE*, four medium burst lasers. Evidence: `evidence/tap-capture-20261219/tap-burst-laser.log`.

**Result: four independent mounts, and the action path works.**

```
38546 ms  ids 913527109 / 997540130 / 1548317505 / 1728489293 — four distinct game objects, same tick
38640 ms  1548317505  kind=2   ← ExecuteActionOnEvent fired
40078 ms  same set again       ← next burst, +1.56 s
41640 ms  same set again
```

So a burst laser pull produces a set of ids on **each** hardpoint's own object, and the stop path is
observable. Continuous and burst weapons no longer need a guess.

**Geometry: measured, and not usable for attribution.**

`SetPosition` is hooked and populated (menu-era objects carried real offsets like `d=1.4`, `az=-89.5`),
but every **weapon** object reports `d=0.0` — the ship's position, not the mount's. Distance and azimuth
therefore carry no hardpoint information. The azimuth numbers printed for weapon events are noise and
must not be used.

**What replaces it: object identity.** Each hardpoint has its own `game_object`, stable within a session
and consistent across repeated bursts. Attribution is therefore a lookup, not a geometry problem — the
spatial stage is demoted from "required" to "optional, for later effects" (e.g. off-axis rumble, distance
attenuation for explosions).

### Still open

- One id per mount, or several ids per mount with different roles? The burst capture shows 4 ids on 4
  objects; whether `913527109` is "shot" and `1728489293` "tail" needs a labelled single-mount test.
- Object ids are session-scoped: they must be re-learned per game launch, not persisted as constants.
- Whether engineering (thermal vent, efficient) changes ids at all — untested, and the reason to keep a
  baseline capture per fit.
