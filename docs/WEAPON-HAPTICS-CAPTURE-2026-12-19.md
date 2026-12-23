# Weapon event capture — first live session (2026-12-19)

Sensor: `EdMoza.Tap` v0 (dinput8.dll proxy, `AK::SoundEngine::PostEvent` detour, built with zig +
MinHook). Ship: Krait Mk II "RIGHTEOUS ANGER" (SJ-08). Flat screen. Solo.

Raw evidence: `evidence/tap-capture-20261219/tap.log` (3,571 events, 146 distinct ids, 539 s). The
raw taps in that directory now ship with the repo (the `.gitignore` un-ignores them), so every cue-map
row can be checked from a clean checkout instead of citing a file the clone does not have.
Statistics: `data/tap-stats-20261219.json` (via `scripts/analyze-tap.py`).

## How a session capture is recorded (`.tapcap`)

The raw `tap.log` is what the proxy writes; it carries no session identity and no operator markers, so
by itself it cannot justify a cue row — `*.log` is gitignored, which is how the audit found the map
citing files a clean checkout does not have. Captures are therefore wrapped with the harness command:

```
dotnet run --project src/EdMoza.Harness -- tapcapture --out fixtures/tap/<name>.tapcap
#   LIVE   : tails the tap log; F9 = mark burst start, F10 = burst end, F12 = finish
#   IMPORT : --source <tap.log> --source-label <repo path> --mark from-to[:label] ...   (offline)
```

The result is a container, not a log copy: `#tapcap v1`, a `#session` header (id, start time, game
build, ship and hardpoints from the journal `Loadout`, source), `#fit "<fit as flown>"`, an optional
`#note` (mark provenance), `#hotkeys`, one
`#mark tick=<ms> wall=<iso> kind=<burst-start|burst-end> label=<name> source=<hotkey|operator|derived>`
row per window, the `ev` lines byte-for-byte, and `#end events=<n> marks=<n>`. Marking keys use
`RegisterHotKey` with `MOD_NOREPEAT` and refuse the keys ED flies with (alphanumerics,
Escape/Tab/Space/Enter, F1-F4), so a capture session cannot take a flight control away mid-fight; a
3-2-1 audio cue warns the operator before the window opens. `tapcapture --inspect <file>` prints the
header and every mark's offset and provenance. `--source-label` keeps the header's `source` a
repo-relative path rather than the importer's absolute build path.

The session captures referenced by the map ship this way:

| fixture | events | marks | mark provenance |
|---|---|---|---|
| `fixtures/tap/anaconda-mixed-20261219.tapcap` | 24,176 | 18 | derived burst windows |
| `fixtures/tap/anaconda-operator-20261220a.tapcap` | 9,796 | 14 | derived burst windows |
| `fixtures/tap/tap-burst-laser-20261219.tapcap` | 3,053 | 6 | derived burst windows |
| `fixtures/tap/krait-mc-rail-20261219.tapcap` | 6,851 | 8 | derived burst windows |
| `fixtures/tap/anaconda-operator-20261220-evidence.tapcap` | 21 | 2 | operator-declared (format example) |

**Marks are provenance-labelled, not assumed.** The big sessions' windows carry `source=derived`: each
runs from the first to the last shot of the labelled family, measured from the raw capture by
`scripts/build-tap-fixtures.py`, which refuses to write a window that contains no shot of its label.
They are not operator hotkey boundaries, and each fixture's `#note` says so. Ship ambience and other
ignored ids appear between shots inside a window — that is why they are in the map's `ignored` list,
not a labelling error. The 21-event excerpt keeps one `source=operator` window to demonstrate the
hotkey/`--mark` path. Every window is therefore a range this repository can show and re-validate, not
a log path it cannot.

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

## Third session — Anaconda, isolated weapons

Tap v1, Anaconda *DAUNTLESS*: huge cannon, large beam (thermal vent), large slugshot/frag, large
plasma accelerator, medium pulse, medium dumbfire missiles, small burst laser, small cannon.
Evidence: `evidence/tap-capture-20261219/tap-anaconda-mixed.log` (24,176 events, 747 ids, 2,412 s;
shipped as `fixtures/tap/anaconda-mixed-20261219.tapcap`).

Each weapon was fired alone behind a recorded boundary, which is the only reason these are labelled.

### Beam laser (confirmed)

`469651586` on **one** object, repeating every **~500 ms** while held, each cycle carrying one
`kind=1` and one `kind=2`. A held beam is therefore **not** an open/stop pair: the game restarts the
loop every half second. Stop = the absence of the next refresh (~600 ms of silence), not an event.

Feel note from the owner: the beam model has two emitters that alternate, and the haptic should
**cycle at that rate** — a gentle, high-frequency electrical buzz, modulated at ~2 Hz, low amplitude.
It is the quietest voice in the set by design.

### Plasma accelerator (confirmed, twice)

Three ids on three objects, all on the same tick, then one `kind=2` **2.2 s later**:

```
1025038093 (obj …37984) + 2543113820 (obj …23328) + 2728735419 (obj …96224)
+2.2 s: 2728735419 kind=2   ← bolt tail expiring
```

Two-shots-then-reload; ~3.8 s between volleys. The 2.2 s tail means the voice must linger and be
re-triggerable without cutting the previous one.

### Frag / slugshot (confirmed)

`908382807` on its own object plus the shared `2543113820`, three shots at 3.25 s intervals (reload).
**One id for the whole shot** — no pellet fan-out in the audio.

### Shared discharge layer

`2543113820` fired alongside frag, slugshot and plasma, on the same object each time. It is not a
weapon id; exclude it from the cue map.

### Correction: the "other ships" theory was wrong

An earlier version of this document claimed that noisy captures were caused by NPC weapons sharing the
stream. That was wrong, and the owner identified the real cause: **overheating**.

`3002790267` appears 149 times across 9-11 objects — and those objects are **sequential addresses**,
i.e. the ship's own modules. The heat alarm is posted once per module. The 16-object ambience ids
(`1571344762/765` on the Anaconda, `1701277402/405` on the Krait) are the same phenomenon: ship-wide
audio spread across module objects.

**The rule that actually works:** ids appearing on many sequential objects are **ship-wide systems**
(ambience, alarms, module damage). A player weapon touches **one to three** objects. Filter by object
spread, not by hope.

This also makes the heat alarm a legitimate future cue — it is exactly the kind of thing a haptic
should convey.

### Huge cannon (confirmed, 3 shots)

```
3707292169 (obj …95008) + 2451328951 (obj …90144) + 3975300138/3709041249 (obj …97440)
+1.0 s   3707292169 kind=2   ← tail
+3.85 s  3554266277          ← magazine feed clunk
```

Consistent across three shots. The feed clunk is a distinct, delayed impulse the voice should carry.

### Pulse laser (medium, confirmed by a 3 s hold)

`4082689140` + `4054162962` on one object, repeating every **281 ms (~3.55 Hz)** for as long as the
trigger is held. The haptic is a bright impulse **train**, not a single shot.

**Retraction:** these same two ids were earlier written down here as the small burst laser, from three
1.1 s windows that were mistaken for three-round bursts. They were short holds of the pulse. The lesson
is a method rule: a short capture cannot distinguish "fires a fixed burst per press" from "repeats
while held" — **hold for 3 s** before labelling either.

### Burst laser (small, confirmed — 3 s hold)

`2990777456` on one object. Structure: **three rounds 78 ms apart, then ~450 ms recharge**, repeating
while held (~600 ms per cycle):

```
gaps: 78, 78, 450 | 78, 78, 437 | 78, 78, 453 ...
```

That grouping is what separates it from the pulse laser's even 281 ms train. The earlier label was
wrong for a different reason than "wrong weapon" — the capture was too short to show the group
structure at all.

### Not mapped — do not guess

- Seeker missiles / torpedoes — not fitted on this hull.

### Still open

- One id per mount, or several ids per mount with different roles? The burst capture shows 4 ids on 4
  objects; whether `913527109` is "shot" and `1728489293` "tail" needs a labelled single-mount test.
- Object ids are session-scoped: they must be re-learned per game launch, not persisted as constants.
- Whether engineering (thermal vent, efficient) changes ids at all — untested, and the reason to keep a
  baseline capture per fit.

## Cannon size discrimination — alternating test, 2026-12-22

Method: operator fired small, large, small, large on the Anaconda with nothing else. The
alternation is what makes it unambiguous — shots 1/3/5 are one mount, 2/4 the other.

**Small cannon — single layer:**
```
3707292169  obj …299968  az 0.0
```

**Large cannon — multi layer:**
```
3707292169 + 3709041249 + 3975300138  obj …760768  az ±90
2451328951                            obj …320640
```

So the discriminator is LAYER COUNT / OBJECT, not the event id: the small cannon posts one
id on one object, the large posts three ids across objects. `3707292169` is shared by both,
which is why keying on it alone collapses them.

**Why the sizes felt identical:** the cue map routes `3707292169` -> `weapon_cannon_huge` and
IGNORES `3709041249` / `3975300138` as a "duplicate shot layer". Those ignored layers are
precisely what distinguishes the large cannon. Every cannon shot therefore played the one
huge voice.

**Routing that follows from this:** resolve the mount from the game_object (session-scoped,
learned at runtime from the Loadout), then play `weapon_cannon_<size>`. Do not key on the
shared `3707292169`.

**Caveat:** the tap.log is a rolling append file that retains events from earlier game
sessions. Filter by tick_ms against the current session start before analysing, or a marker
seq will pull in hours of stale events and make the pattern unreadable.

## Small cannon isolated capture — 2026-12-22 (EVENING, corrected loadout)

Purpose: the small cannon had never been fired alone behind a labelled boundary, so its
emitter object id was unknown. This capture closes that gap.

Ship: Anaconda DAUNTLESS SJ-09, session Journal.2026-12-22T214916.01.log, Loadout at
2026-12-23T03:05:54Z. Loadout THIS session (changed by operator):

    HugeHardpoint1    hpt_multicannon_gimbal_huge      <- MULTICANNON, not cannon
    LargeHardpoint1   hpt_beamlaser_fixed_large
    LargeHardpoint2   hpt_cannon_fixed_large           <- LARGE CANNON (new; absent yesterday)
    LargeHardpoint3   hpt_plasmaaccelerator_fixed_large
    MediumHardpoint1  hpt_pulselaser_gimbal_medium
    MediumHardpoint2  hpt_advancedtorppylon_fixed_medium
    SmallHardpoint1   hpt_beamlaser_fixed_small
    SmallHardpoint2   hpt_cannon_gimbal_small          <- SMALL CANNON (test target)

Method: operator fired the small cannon only, nothing else, ~1 s cadence.

Result — 10 events, ALL on a single emitter object:

    obj=2470649297920   az=-90.0  x1
    obj=2470649297920   az= 90.0  x8
    obj=2470649297920   az= 90.1  x1

CONCLUSION: the small cannon's emitter object is **2470649297920**, azimuth ~+90 (the
single -90.0 is the first event of the burst; the object is identical, so this is a sign
convention on the opening sample, not a second mount). One object = one hardpoint, as the
12/19 capture established.

BUG CONFIRMED LIVE in the same burst: every event resolved to

    22:11:27.571 id=3707292169 voice=weapon_cannon_huge disp=fired
    22:11:30.182 id=3707292169 voice=weapon_cannon_huge disp=fired
    22:11:32.772 id=3707292169 voice=weapon_cannon_huge disp=fired
    22:11:35.650 id=3707292169 voice=weapon_cannon_huge disp=fired

i.e. the small cannon plays the HUGE voice. Attribution by event id cannot separate it,
because `3707292169` is shared. Attribution by emitter object can.

STILL NEEDED for the attribution acceptance test: the same labelled capture for the
**large cannon** (LargeHardpoint2, hpt_cannon_fixed_large), which is fitted this session
but was absent on 12/22 daytime. Two sizes of one family on one hull is the minimum
needed to prove the binding works.

NOTE: object ids are session-scoped. 2470649297920 is valid only for this game session and
must be re-learned on the next launch.

## Large cannon isolated capture — 2026-12-22 evening (same session)

Immediately after the small-cannon burst, operator fired the LARGE cannon
(LargeHardpoint2, hpt_cannon_fixed_large) alone, nothing else, ~1 s cadence.

Result — 10 events, ALL on a second, distinct emitter object:

    obj=2470649322240   az ~-90  (5x -89.9, 2x -90.0, 1x -89.5, 1x -87.2; one stray +89.7)

### TWO-SIZE COMPARISON — SAME HULL, SAME SESSION, SAME EVENT ID

| cannon | emitter object      | azimuth | voice played (observed) |
|--------|---------------------|---------|--------------------------|
| small  | 2470649297920       | ~ +90   | weapon_cannon_huge       |
| large  | 2470649322240       | ~ -90   | weapon_cannon_huge       |

Both fire event id `3707292169`. Both currently play `weapon_cannon_huge`.

CONCLUSION: the discriminator works and is unambiguous on this hull. Two sizes of the same
family, sharing one event id, separate cleanly by emitter object AND happen to sit at
opposite azimuths (+90 vs -90). Attribution by game_object resolves them; attribution by
event id cannot.

This is the two-size evidence the attribution card required. The binding logic can now be
written and validated against: small -> 2470649297920, large -> 2470649322240.

Both bursts in one continuous firing sequence, so the session-tick filter is safe across
both (275260031 .. 275351062).

Session-scoped: these two object ids are valid only for this game session.
