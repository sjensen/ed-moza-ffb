# W17-DEV Hardpoint binding must resolve the shots it claims to bind

## Problem (measured, live)

Replaying the operator's live tap log with the current fit loaded:

```
capture live.tap  fit anaconda "DAUNTLESS"
mount binding: 346 shot(s) with no hardpoint - cue size + counted (unmapped)
```

About nine of every ten shots fall back to the cue's own size. The consequence is not cosmetic: both
Anaconda cannon mounts played the same huge voice, the operator reported "no diff between the cannons",
and the difference only appeared after the smaller mount's id was pinned by hand in the cue map
(commit 632d32b). That pin is a workaround, not the design.

Also visible in the same replay: `weapon_burst_medium` 135 plays vs `weapon_burst_small` 62 for a ship
whose only burst mount is SmallHardpoint1 - partial resolution, wrong size on most of them.

## Required

1. Object -> hardpoint binding must resolve for the common case: a shot whose object fired earlier in
   the session while that mount was the only one firing. Report the resolved fraction on every replay
   (`mount binding: N shot(s) with no hardpoint`) and keep it in the operator-facing status.
2. When binding cannot resolve, say which step failed (no fit, object not paired, hardpoint exhausted)
   rather than collapsing everything into one counter.
3. Remove the manual size pin on cue id 2451328951 once binding covers the cannon pair; add a replay
   assertion that the Anaconda's huge and small cannon come out as different voices WITHOUT the pin.
4. Do not regress: `LayerPair_SameTickSameObject_CollapsesToOneCommand`, the W14 capture test, and the
   `both mounts sound` assertion must all stay green.

## Evidence

- `simulate --capture /tmp/live.tap --map data/cue-map-20261219.json --journal-dir <fit>` output above.
- Operator: "no diff between the beams/cannons" until the pin; "yep those are different" after it.
