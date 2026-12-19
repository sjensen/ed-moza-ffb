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
| `selftest` | OK — 29 checks |
| `lint --map data/cue-map-20261219.json` | OK — 26 cues, Odyssey 4.33, captured 2026-12-19 |

`selftest` now covers the bridge as well as the engine: catalog parse (family/size), catalog refuses an
unknown family, engine accepts a registered voice, engine refuses an unregistered one, size scales the
voice level, the plasma voice carries its two-step tail, and the sink counts plays, refusals and
releases.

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

- **Per-shot gain is not applied.** The engine's voice path plays a fixed magnitude, so the catalog bakes
  size into the voice (small .55 / medium .70 / large .85 / huge 1.00 × family level). Two shots of the
  same weapon size feel identical. A per-shot level needs either a voice per level band or an engine
  change — not done, deliberately.
- **No object-to-hardpoint binding.** The engine knows a plasma fired, not which mount fired it. The
  captures show weapon objects report `d=0.0`, so this needs the per-mount object ids, not geometry.
- **Seekers and torpedoes are not captured** (never fitted), so they have no voice.
- **4,623 unmapped events** in the Anaconda capture remain unmapped and are reported, never guessed.
- The bridge has been exercised **offline only** — nothing has been felt on the stick yet.
