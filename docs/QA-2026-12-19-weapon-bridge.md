# QA run — weapon haptics, bridge binding (2026-12-19)

Run before the commit that adds `WeaponVoiceCatalog` + `MozaHapticSink`. Everything below was
executed; nothing is projected or assumed.

## Build

| Project | Result |
| --- | --- |
| `EdMoza.Weapons` (with new `ProjectReference` to `EdMoza.Harness`) | build succeeded, 0 warnings, 0 errors |
| `EdMoza.Harness` | build succeeded, 0 warnings, 0 errors |

## Weapon CLI suite

| Gate | Result |
| --- | --- |
| `selftest` | OK — 32 checks |
| `lint --map data/cue-map-20261219.json` | OK — 26 cues, Odyssey 4.33, captured 2026-12-19 |

`selftest` now covers the bridge as well as the engine: catalog parse (family/size), catalog refuses an
unknown family, engine accepts a registered voice, engine refuses an unregistered one, size scales the
voice level, the plasma voice carries its two-step tail, the sink counts plays/refusals/releases, and the
level bands split the magnitude range (0.10→g1, 0.55→g2, 0.80→g3, 1.00→g4) with the engine holding a
voice for every band.

## Per-shot level (voice per band)

The engine plays a fixed magnitude per voice, so each weapon voice is registered four times
(`<id>_g1`..`<id>_g4`) and the sink selects the band from the cue's measured magnitude. Band centres are
0.25 / 0.50 / 0.75 / 1.00; size stays in the id as a label only — in banded mode the level comes from the band, and a staged rail charge scales it so the ramp builds stage by stage.

Real distribution from the Anaconda capture — all four bands in use, so this is not a single-level feel
with extra plumbing:

```
level bands: g1:31  g2:245  g3:27  g4:49
```

## Replay / simulate (real captures)

| Capture | Commands | Voices | Suppressed | Confirmed ids | Sink traffic |
| --- | --- | --- | --- | --- | --- |
| `tap-anaconda-mixed.log` | 354 | 9 | 64 | 18 | 356 entries — 354 started, 15 refreshed-not-restarted, 2 stopped |
| `tap-burst-laser.log` | 108 | 1 | 0 | 5 | 108 started |
| `tap-mc-rail.log` | 0 | 0 | 321 | 0 | none |

`tap-mc-rail` producing **zero** commands is the guard working, not a failure: that capture was flown in
the Krait (multicannon + rail), the journal's newest Loadout is the Anaconda, and the Anaconda carries no
multicannon. Every one of its hits is therefore suppressed.

## Capture-vs-fit verification

```
verify --capture tap-anaconda-mixed.log --map cue-map-20261219.json
  ! family 'multicannon' fired 64x but the ship carries no multicannon
  1 mismatch(es)      exit=1
```

The mismatch is expected and correct: that log spans two ships (Fer-de-Lance session, then Anaconda).
The verifier's whole job is to say so instead of silently trusting ids from another hull. Exit code is 1
— confirmed unpiped, not through `tail`.

## Test suites

| Suite | Result |
| --- | --- |
| `EdMoza.Memory.Tests` | Passed — 200 |
| `EdMoza.Sdk.Tests` | Passed — 128 |
| `EdMoza.Harness.Tests` | Passed — 578 |
| **Total** | **906 passed, 0 failed** |

`EdMoza.AvaloniaUI.Tests` was **not** run: it needs the desktop UI toolkit and is unrelated to these
changes. Stated here rather than counted as passing.

## Known limits carried into this commit

- **Per-shot level is quantised to four bands, not continuous.** A shot at magnitude 0.62 and one at
  0.74 land in the same band once the cue map's own resolution is accounted for. Going finer means more
  registered voices per weapon; four was chosen as the point where the difference is felt without
  flooding the block list.
- **No object-to-hardpoint binding.** The engine knows a plasma fired, not which mount fired it. The
  captures show weapon objects report `d=0.0`, so this needs the per-mount object ids, not geometry.
- **Seekers and torpedoes are not captured** (never fitted), so they have no voice.
- **4,623 unmapped events** in the Anaconda capture remain unmapped and are reported, never guessed.
- The bridge has been exercised **offline only** — nothing has been felt on the stick yet.

## Round 2 — judge found a MAJOR bridge defect (W6-QA, verdict REWORK)

Judge's finding, reproduced here because it is the reason this round exists: `WeaponVoiceCatalog.Parse`
assumed every id was `<family>_<size>`. Five of the fifteen cue-map voices are not:

    weapon_cannon_huge_feed     size sits in the MIDDLE of the id
    weapon_rail_fire            no size token at all
    weapon_rail_charge_1..3     a trailing charge stage

None of them built a voice, so at the real bridge `PlayVoice` returned null, the sink counted a refusal,
and the rail ramp/discharge plus the cannon-feed clunk produced **no haptic at all**. The offline gates
could not see it: `simulate` uses `RecordingSink` (never touches the catalog) and `selftest` installed
only the four voices that happened to parse.

Fix: `ParseFull` takes the id apart (trailing stage number, size token anywhere in the id, `_fire`
folded onto the rail recipe) instead of assuming an order; a staged charge also scales the band so the
ramp is felt building. `Parse` is kept as the two-field view.

Guard against the whole class: a selftest now loads `data/cue-map-20261219.json` and asserts **every**
cue voice builds and yields a full band set.

Mutation check (the test must bite): renaming the `cannon_feed` recipe makes it fail with
`unbuildable cue voice: weapon_cannon_huge_feed` and exit 1; restoring makes it green again.

Also surfaced in this round: `simulate` now prints the engine's own counters (fired, deduped,
rate-capped, ignored, unmapped), which judge flagged as silently dropped in the end-to-end path.

Re-run after the fix: build 0/0, selftest OK (38 checks), lint OK, simulate 354 commands / 9 voices /
64 suppressed / 15 refreshed-not-restarted / bands g1:31 g2:245 g3:27 g4:49, verify exit=1 (expected
cross-ship mismatch), suites 906 passed / 0 failed.
