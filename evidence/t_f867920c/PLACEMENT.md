# t_f867920c — weapons diagnostics + voices folded into the existing screens

Placement change only. The fourth top-level **Weapons** tab is gone; the tab strip is exactly
**Configure**, **Voices & FFB**, **Diagnostics**. Every panel the old tab carried is reachable
from the screen a user already opens for that subject, and nothing was dropped.

## Panel moves

| Old Weapons-tab panel | New home | Evidence |
|---|---|---|
| Enable toggle (`Weapons enabled`) | **Configure** → Weapons Haptics | `1-configure.png` |
| Hardpoint list (Slot / Item / Family / Size) | **Voices & FFB** → Hard Points | `2-voices-ffb.png` |
| Voice audition (one button per cue family) | **Voices & FFB** → Voice Audition | `2-voices-ffb.png` |
| Per-weapon settings (family × size: voice id, Level, Test) | **Voices & FFB** → Per-Weapon Settings | `2-voices-ffb.png` |
| Master gain | already on **Voices & FFB** (same `Config.MasterGain`; the old panel's copy was the same value) | `2-voices-ffb.png` |
| Pipeline status (badge, cue map, fit, tap log/age) | **Diagnostics** → Weapons Pipeline — Status | `4-diagnostics-weapons-pipeline.png` |
| Live counters + unmapped report | **Diagnostics** → Live Counters | `4-diagnostics-weapons-pipeline.png` |
| Attribution refusal reasons | **Diagnostics** → Attribution Refusals | `5-diagnostics-refusal-reasons.png` |

## Verification

* `dotnet test src/EdMoza.AvaloniaUI.Tests/EdMoza.AvaloniaUI.Tests.csproj --no-restore -p:SatelliteResourceLanguages=en`
  * before the consolidation (`669c8c8^`): **522 passed / 0 failed**
  * after (this branch): **529 total, 528 passed, 1 failed** — the single failure is the
    pre-existing `LiveLogDecouplingTests.One_Independent_UI_Drain_Renders_The_Whole_Event_Burst_In_Order`
    flake (passes in isolation; documented in the project skill). The consolidation's own
    tests are green.
* `WeaponsPlacementConsolidationTests` mounts the real `MainWindow`, selects each tab and counts
  realized panel instances: exactly one `WeaponsView` (Diagnostics), exactly one
  `WeaponsSettingsView` (Voices & FFB), the enable checkbox on Configure, and zero copies on the
  other tabs. Mutation check: adding a second `WeaponsView` to Diagnostics fails the test with
  `Expected: 1 / Actual: 2`.
* Screenshots are headless-Skia renders of the real `MainWindow` (real App, compiled XAML,
  Fluent theme) at 1200×800 — this host has no X11 session-management libs (`libICE`/`libSM`)
  so the desktop backend cannot start; the headless Skia frame is the rendered pixels.
