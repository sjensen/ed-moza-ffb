# M3-MEM-SOURCE-OVERLAP — Source Overlap Map (PROTO-1 Deliverable 1)

**Card:** t_b2d61349 — M3-MEM-PROTO-1
**PRD:** docs/PRD-ED-MOZA-MEMORY-TELEMETRY.md §3
**Conformance:** `EdMoza.Memory.Tests/OverlapMapTests.cs` + `Mapping/OverlapMap.cs`

Confirms the dual-source design (PRD §3, "concrete table"): what each source provides,
and whether any field truly overlaps (same semantic available from both). Enforced by
the conformance test `OverlapMapTests` and the runtime `OverlapMap`.

---

## 1. Fields available ONLY in memory (journal cannot provide them)

The continuous **motion surface** (PRD §3, §7). Read from the Elite Dangerous process
via the community pointer chains (Wagnard XML, MIT) — Ship + SRV, Horizons + Odyssey:

| Field | Meaning (PRD §2) | Domain |
|---|---|---|
| **Speed** | velocity magnitude | m/s |
| **Surge** | longitudinal (fore/aft) acceleration | G |
| **Sway** | lateral (left/right) acceleration | G |
| **Heave** | vertical (up/down) acceleration | G |
| **Roll** | roll orientation / rotation rate | rate |
| **Pitch** | pitch orientation / rotation rate | rate |
| **Yaw** | yaw orientation / rotation rate | rate |

These are exactly the seven canonical channels (`MemorySample.Fields`). The ED Journal
Manual v23 (PRD §10 source) has **zero** entries for any of them — the journal cannot
source motion. This is the entire reason the memory path exists.

## 2. Fields available ONLY in journal/Status

All discrete game events plus static state flags (the existing journal/event path —
unchanged by PROTO-1):

- **Discrete events:** FSDJump, SupercruiseEntry / SupercruiseExit, HullDamage,
  UnderAttack, Hardpoints, Gear, DockingRequested / DockFDVFighter / Docked /
  Undocked, Interdiction / EscapeInterdiction, StartJump, LiftOff / Touchdown,
  ApproachBody, ApproachSettlement, LaunchSRV / DockSRV, CargoScoop, etc.
- **Static state flags:** Supercruise, FsdCharging, FsdCooldown, Scooping, MassLocked,
  Overheating, etc.

The continuous motion fields are **absent** from Status.json — Status carries discrete
flags with fixed magnitudes, not per-tick motion telemetry.

## 3. TRUE overlap (same semantic both ways)

**Confirmed: NONE.** No motion field (Speed, Surge, Sway, Heave, Roll, Pitch, Yaw)
appears in Status.json or any journal event at the same semantic (a continuous value
the haptic path can sample per tick). The two sources are **complementary, not
redundant** (PRD §3 early read, now stated as the confirmed map):

- The journal path supplies *events + flags* (what happened, when).
- The memory path supplies *continuous motion* (the live signal magnitude).

## 4. Why the OverlapMap still exists

Although the raw fields do not overlap, the *actions* the journal path already maps
(DCS research card t_bf213338, PRD §4) *do* have natural continuous correlates in the
seven memory channels. `Mapping/OverlapMap.cs` is that **action → channel** table
(e.g. Supercruise → Speed, FSDJump → Surge, HullDamage → Sway), each row carrying the
DCS-derived `ForceCharacter` (Thump/Pull/Rumble/Buzz/Pulse/Clunk/Damper) + `DcsAnalog`
from `docs/DCS-FFB-MAPPING.md`. That is the mapping the effect layer (M3-MEM-PROTO-2)
will use to drive continuous haptic feel from memory — distinct from the fixed-pulse
discrete effects. It is associative metadata (conservative "best motion correlate"),
not a causation claim, and does not change or replace the journal path.

## 5. Conformance

`OverlapMapTests` asserts the surface invariants at compile/test time:

- every entry references one of the seven canonical channels (`IsValid`);
- all seven channels are covered; rotation + translation channels each have correlates;
- known flag/event lookups resolve; unmapped actions / wrong-kind lookups return null;
- no duplicate `Kind|ActionKey` keys;
- every entry carries a research-derived `DcsAnalog` + the recipe force-character set
  is spanned.

This is the same guarantee `Mapping/OverlapMap.cs` enforces for any consumer of
`OverlapMap.Listing()` / `ForAction()` / `ForSignal()`.

## 6. Source-of-truth note

Version tags and pointer chains for the memory fields in §1 live in the community
offset data (`Offsets/Data/`), not in this table — see `EdMoza.Memory/README.md`
("Version tag & staleness") and the M3-MEM-RESEARCH-1 deliverable for the fix-import
maintenance loop.