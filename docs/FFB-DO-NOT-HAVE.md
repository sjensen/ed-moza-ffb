# FFB — What We Do NOT Emit (don't-have catalog)

> Verified 2026-10-19 by Chief against the shipped source + live config
> (`EffectMap.cs`, `EffectTuning.cs`, `Recipes.cs`, `recorded-defaults.json`).
> Listed first-class per Scott: "start with the different vectors."

## 1 · Vectors we read but do NOT emit

The memory scan (`MotionPatternScanner.cs`) reads all SIX motion channels.
We emit continuous voice on exactly TWO:

| Channel | Meaning | Read? | Emit? |
|:--|:--|:--|:--|
| Surge | forward/back linear accel | ✅ | ✅ sine X |
| Sway | left/right linear accel | ✅ | ✅ sine Y |
| Heave | up/down linear accel (Z) | ✅ | ❌ |
| Pitch | rotational, X-axis | ✅ | ❌ |
| Roll | rotational, Y-axis | ✅ | ❌ |
| Yaw | rotational, Z-axis | ✅ | ❌ |

**Not emitted:** Heave + Pitch + Roll + Yaw — 4 of 6 channels.

Additional vector-space items with no action:
- Combined-axis feel (diagonal banking = pitch+roll together) — no composite voice
- Per-thruster directionals (each of the ship's 6 thruster groups as a separate channel) — we only render the 2-axis resultant
- **High-G compression envelope** (gravitational gradient feel, distinct from surge) — no signal source
- **Rotational velocity** (turn rate as sustained force) — no recipe

## 2 · Journal events with NO mapped action

> (filters: ED journal events that DID appear in Scott's real journals but
> have **zero effect-map references** — i.e. they cannot currently drive FFB.)
> Combat-relevant subset listed; the full sweep lives in the audit.

| Event | In-game? | Mapped? | Notes |
|:--|:--|:--|:--|
| ShipTargeted (enemy locks you) | ✅ | ❌ | |
| FSSSignalDiscovered (honk) | ✅ | ❌ | logged; no voice |
| UnderAttack / UnderAttack flag | ✅ | ✅ | shield-hit — HAVE |
| HullDamage | ✅ | ❌ | one-shot — gap |
| MaterialCollected | ✅ | ✅ | HAVE |
| Interdicted (you) | ✅ | ✅ | HAVE (kick) |
| Interdiction (you interdict) | ✅ | ✅ | HAVE |
| EscapeInterdiction | ✅ | ✅ | HAVE |
| DockSRV / LaunchSRV | ✅ | ✅ | HAVE |
| Docked / Undocked | ✅ | ✅ | HAVE |
| Liftoff / Touchdown | ✅ | ✅ | HAVE |
| Gear | ✅ | ✅ | HAVE |
| LowFuel | ✅ | ✅ | HAVE |

_(The full verified 31-mapped / N-unmapped diff is in t_eaaff8df-ua audit; this doc lists the feel-relevant candidates.)_

## 3 · Status flags without an effect

| Bit | Flag | Mapped? |
|:--|:--|:--|
| 9 | CargoScoop | ❌ (CargoScoop has no effect; CargoScoopRetract HAS) |
| 20 | Overheating | ✅ (Esp) |
| 19 | LowFuel | ✅ |
| 11 | Scooping | ✅ |
| 2,3,4,6 | Gear/Shields/Supercruise/Hardpoints | ✅ |
| bit10,12,13,14,15,16,17,18 | emissions vs. null | verify |
