# ED-MOZA FFB — Complete Action Catalog (HAVE list)

> The authoritative inventory of every FFB action this bridge emits — journal-event
> one-shots, continuous/held status-flag seams, and the memory-translation channels.
> Companion doc: `docs/FFB-DO-NOT-HAVE.md` (the gaps we do NOT emit).
> Live config authoritative source: `EffectMap.cs`, `EffectEngine.cs` seam constants,
> `Config.cs` (UI catalog), and the operator-tuned overlay
> `%LOCALAPPDATA%\EDMozaBridge\recorded-defaults.json`.

---

## 1 · Journal-event one-shots (EffectMap)

| Effect id | Type | Mag | Dur | Axis | Feel |
|:--|:--|:--|:--|:--|:--|
| StartJump / FSDCharge | sine | 0.13 | cont (0) | both | FSD charge buzz, 20→60Hz sweep (held) |
| FSDJump | ramp | 0.85 | ~600ms | y | hyperspace/SC arrival kick |
| SpaceTurbulence | sine | 0.22 | cont (0) | both | hyperspace tunnel figure-8 sway (held) |
| SupercruiseEntry | ramp | 0.85 | ~600ms | y | REAR entry ramp |
| SupercruiseExit | ramp | 0.85 | ~600ms | y | FRONT exit ramp |
| JetConeBoost | (glide burst) | tamed | 15s | both | glide-sway burst (two-voice figure-8) |
| HullDamage | square | 0.51 | per tuning | y | hard hit (envelope) |
| UnderAttack | square | 0.15 | 200ms | y | shield hit |
| Interdicted / Interdiction | sine | 0.50 | 400ms | x | interdiction start |
| EscapeInterdiction | sine | 0.55 | 500ms | x | escaped interdiction |
| Died | damper | 0.90 | 1200ms | both | death |
| CockpitBreached | damper | 0.85 | 1000ms | both | cockpit breach |
| HeatDamage | square | 0.10 | 100ms | both | urgent heat-damage pulse |
| LaunchSRV | constant | 0.35 | 200ms | y | SRV deploy |
| DockSRV | constant | 0.35 | 200ms | y | SRV dock |
| MaterialCollected | 4-phase | t1 0.25 | ~2.9s | y | thunk→pause→move→click collect gesture |
| LaunchFighter | multi-phase | t1 0.12 | ~6.1s | y | travel → end thump |
| DockFighter | multi-phase | t1 0.20 | ~5.3s | y | light thump → gentle forward push |
| LaunchDrone | square | 0.28 | 100ms | y | eject thump (any limpet) |
| **DockingGranted** | **sine** | **0.07** | **400ms** | **y** | **APPROVE chirp (operator-locked 2026-10-26: 180ms period)** |
| **DockingDenied** | **square** | **0.05** | **400ms** | **x** | **DENIED buzz (operator-locked 2026-10-26: 60ms period, dirX 9000)** |
| DockingRequested | constant | 0.20 | 150ms | x | request sent |
| DockingCancelled | constant | 0.25 | 150ms | x | request cancelled |
| DockingTimeout | constant | 0.30 | 200ms | x | request timed out |
| FuelScoop | constant | 0.25 | 150ms | y | scoop engage nudge |
| ApproachSettlement / ApproachBody | ramp | 0.30 | 500ms | x | approach cue |
| Touchdown | constant | 0.50 | 180ms | y | landing contact |
| Liftoff | ramp | 0.30 | 300ms | y | takeoff push |
| Docked | square | 0.35 | 200ms | y | docked confirmation |
| Undocked | square | 0.30 | 250ms | y | undock |

---

## 2 · Continuous / held status-flag seams (engine-owned)

| Seam | Type | Mag | Feel | Gate |
|:--|:--|:--|:--|:--|
| FsdCharging (`__fsd_charge`) | sine | 0.13 | 20→60Hz charge buzz | status flag / journal (held) |
| FsdCooldown | sine | 0.04 | decel buzz 30→90ms | status flag (held) |
| Overheating | square | 0.10 | two-layer buzz, gap 1600→75ms | status flag (buzz cadence) |
| Supercruise | sine | 0.02 | ~83Hz in-system thrust | status flag (held) |
| Scooping (FuelScoop hum) | sine | 0.05 | held ~8Hz / 125ms hum on both | status flag (held) |
| GlideMode (`__glide_infinity_x/y`) | sine | 0.18×0.5 | glide figure-8 sway 900/450ms (operator-tuned 2026-10-26) | status flag (held) |
| Gear | sine | 0.18 | ~2s deploy/retract vibration | status flag |
| Shields | sine | 0.06 | fast→slow decel chirp | status flag |
| Hardpoints | sine | 0.35 | ~1.5s deploy/retract vibration + thunk | status flag |
| CargoScoop | square | 0.30 | deploy gesture phases | status flag |
| MassLocked | inertia | 0.35 | inertia resistance | status flag |
| LowFuel | square | 0.50 | 200ms warning | status flag |

---

## 3 · Memory-translation continuous channels

| Channel | Type | Feel |
|:--|:--|:--|
| `__mem_thrust_y` | constant | surge G-pull (signed, forward/back) |
| `__mem_thrust_x` | constant | sway lateral push (signed) |
| `__atmo_drag` | spring | 0.18 space baseline → 0.40 atmo drag (both axes) |
| `__glide_sway` | constant | glide generator signed sway (legacy seam, alongside __glide_infinity) |

---

## 4 · UI catalog rows (Config.cs) — all status-flag triggers present but DISABLED in deployed config

Docked, Landed, Gear, Shields, Supercruise, FlightAssistOff, Hardpoints, InWing, Lights,
CargoScoop, SilentRunning, Scooping, SrvHandbrake, SrvUsingTurretView, SrvTurretRetracted,
SrvDriveAssist, MassLocked, FsdCharging, FsdCooldown, LowFuel, Overheating, HasLatLong,
IsInDanger, BeingInterdicted, InMainShip, InFighter, InSRV, HudAnalysisMode, NightVision,
AltitudeFromAverageRadius, fsdJump, srvHighBeam, OnFoot, InTaxi, InMulticrew, OnFootInStation,
OnFootOnPlanet, AimDownSight, LowOxygen, LowHealth, Cold, Hot, VeryCold, VeryHot, GlideMode,
OnFootInHangar, OnFootSocialSpace, OnFootExterior, BreathableAtmosphere, FsdHyperdriveCharging.
(Engine-owned seams above drive these regimes instead; the rows exist for override/UI exposure.)

---

## 5 · Operator-locked recordings (overlay: `recorded-defaults.json`)

| Id | Locked feel | Date |
|:--|:--|:--|
| GlideSway | mag 0.07, base 900ms, ratio 2 (calmer figure-8) | 2026-10-26 |
| DockingGranted | sine 0.07 / 180ms / 400ms / y | 2026-10-26 |
| DockingDenied | square 0.05 / 60ms / 400ms / x / dirX 9000 | 2026-10-26 |

> Note: `ffb-save --period` does NOT persist — use `--freq <hz>` (converted to period on save).
> The AB6 X motor only engages with a valid lateral direction corner (dirX 9000/27000); a 0
> direction renders nothing on X.
