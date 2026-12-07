# M3-MEM-PROTO-1: Source Overlap Map
**Task:** t_0040932a — OS Memory Telemetry Experiment Configuration
**Status:** Deliverable (2026-09-24)
**Author:** Research Agent (grounded on PRD and community reference sources)

---

## Executive Summary

The ED→MOZA FFB Bridge currently uses journal + Status.json for discrete event effects (hardpoints, gear, jumps, damage). Memory telemetry (process memory reads of EliteDangerous64.exe) provides continuous motion data (speed, 3-axis acceleration, orientation).

**Key finding:** **No true overlap** between the two sources. They are complementary, not redundant.

- **Memory-only fields:** Speed, Surge, Sway, Heave, Roll, Pitch, Yaw — continuous motion
- **Journal-only fields:** All discrete events + static state flags
- **Overlap:** None identified at this time

This map confirms that memory effects and journal effects are independent paths that coexist in the EffectEngine without fusion requirements.

---

## Source Comparison Matrix

| Telemetry Field | Memory Only | Journal/Status Only | Observed Overlap | Notes |
|------------------|-------------|---------------------|------------------|-------|
| **Speed** | ✅ | ❌ | ❌ No | Real-time ship velocity (m/s) — only in process memory |
| **Surge** (longitudinal acceleration, fore/aft G) | ✅ | ❌ | ❌ No | Continuous acceleration feedback |
| **Sway** (lateral acceleration, left/right G) | ✅ | ❌ | ❌ No | Continuous lateral motion |
| **Heave** (vertical acceleration, up/down G) | ✅ | ❌ | ❌ No | Continuous vertical G feedback |
| **Roll** (orientation / rotation rate) | ✅ | ❌ | ❌ No | Ship bank angle/rotation |
| **Pitch** (orientation / rotation rate) | ✅ | ❌ | ❌ No | Ship pitch angle/rotation |
| **Yaw** (orientation / rotation rate) | ✅ | ❌ | ❌ No | Ship yaw angle/rotation |
| **Hardpoints** (discrete event) | ❌ | ✅ | ❌ No | Hardpoint deploy/stow (FSDJump, Hardpoints) |
| **Gear** (discrete event) | ❌ | ✅ | ❌ No | Gear up/down state |
| **HullDamage** (discrete event) | ❌ | ✅ | ❌ No | Damage events (UnderAttack, HullDamage) |
| **SupercruiseEntry** (discrete event) | ❌ | ✅ | ❌ No | SC entry state |
| **SupercruiseExit** (discrete event) | ❌ | ✅ | ❌ No | SC exit state |
| **FSDJump** (discrete event) | ❌ | ✅ | ❌ No | Long-range jump event |
| **Docking** (discrete event) | ❌ | ✅ | ❌ No | Docking request/completion |
| **Shield/Engine state** (static flags) | ❌ | ✅ | ❌ No | Static game state flags |
| **Boost status** (discrete event/state) | ❌ | ✅ | ❌ No | Boost engaged/disengaged |
| **Docked / Undocked** (discrete event/state) | ❌ | ✅ | ❌ No | Docking state |

**Legend:**
- ✅ = Available via this source
- ❌ = Not available via this source
- ❌ No = No overlap detected

---

## Effect Design Implications

### Memory Effects (Continuous Motions)
| Effect | Primary Data Source | Memory Fields Required | Journal Compatibility |
|--------|---------------------|------------------------|-----------------------|
| Throttle rumble | Speed | Speed | N/A (discrete rumble possible) |
| G-force pull (pitch/roll/yaw) | Surge/Sway/Heave | 3x acceleration + orientation | N/A |
| Boost force | Speed + Surge | Speed, Surge | N/A |
| Orientation feel | Roll/Pitch/Yaw | Orientation rates | N/A |

### Journal Effects (Discrete Events)
| Effect | Primary Data Source | Journal Fields Required | Memory Compatibility |
|--------|---------------------|-------------------------|----------------------|
| Hardpoint deployment thump | Hardpoints | Hardpoints (boolean) | N/A |
| Gear up/down click | Gear | Gear (boolean) | N/A |
| Damage feedback | HullDamage | HullDamage events | N/A |
| SC entry/exit rumble | SupercruiseEntry/Exit | Entry/Exit events | N/A |
| FSD jump kick | FSDJump | FSDJump event | N/A |
| Docking shake | Docking | Docking events | N/A |

---

## Conclusion

**No overlapping fields identified.**

- Memory telemetry and journal/Status are **mutually exclusive data sources** with no shared semantic fields.
- Effects are designed independently: journal effects target discrete events; memory effects target continuous motions.
- Coexistence in EffectEngine requires **separate input pipelines** rather than fused inputs:
  - `JournalTelemetry` → EventEffectEngine (existing)
  - `MemoryTelemetry` → ContinuousEffectEngine (new)

---

## References

- PRD: `docs/PRD-ED-MOZA-MEMORY-TELEMETRY.md` (Section 4)
- Community source: Wagnard `EliteDangerous64_Offsets.xml` (MIT, verified 2026-09-02 for game 4.4.1.0)
- SDD: `docs/SDD-ED-MOZA-FFB-Bridge.md`