# Community References — ED → MOZA FFB

Open-source projects pulled for reference. **Licenses respected — see each folder** (and the
inventory in `../../THIRD-PARTY.md`). These are reference/research material, vendored
unmodified; no code from them is merged or compiled into the product. Production code is
C#/.NET per SDD §2.

## Project goal
A configurable desktop tool that translates **Elite Dangerous actions** (journal events + Status) into **Force Feedback for a MOZA flight base (AB6/AB9)**. User-configurable parameters + a basic config UI. Intended to be open-sourced if it turns out well.

## References

### `EDForceFeedback/` — MIT · C# · bobhelander/EDForceFeedback
The closest architecture to ours: watches ED journal logs and plays FFB effects on game events (hardpoints deploy/retract, landing gear, etc.).
- **Reusable:** journal-tailing + event→effect mapping logic, event configuration schema
- Targets MSFFB2 / XInput (older gear), NOT MOZA — the write path differs, but the ED telemetry→effect logic is directly transferable.
- MIT — source may be read/referenced.

### `EDHaptics/` — MIT · LunchAndVR/EDHaptics
ED haptics & FFB for XInput / gamepad / bHaptics suits. Early alpha.
- **Reusable:** confirms the ED event set worth surfacing (boost, hardpoint firing, damage) as feedback triggers.
- Not a flight base target, but the event catalog informs our effect mapping.

### `tux-ffb/` — GPL-3.0 · robertswillmax/tux-ffb
**Linux-native configurator for MOZA AB6/AB9 flight bases.** Reverse-engineered the MOZA serial protocol (USB CDC-ACM) that MOZA Cockpit uses; reads/writes settings + runs cogging calibration with no MOZA software.
- **Reusable as RESEARCH:** proves the MOZA flight-base protocol is crackable and documents the force/intensity command surface. This is the strongest signal that our P/Invoke → MOZA write path is feasible.
- **GPL-3.0 caveat: do NOT copy its code** into our C# project. Read it for protocol knowledge only.
  Its tree is vendored here unmodified under GPL-3.0-only (© Max Roberts); that license covers
  this directory and does not extend to the rest of the repo, nor does our MIT license extend to it.
- Python; our production is C#, so this is reference-only regardless.

## License handling
- MIT projects (`EDForceFeedback` © 2019 bobhelander, `EDHaptics` © 2026 Lunch): source may be
  read, referenced, and redistributed with the license intact; per-line attribution in any derived work.
- GPL-3.0-only (`tux-ffb` © Max Roberts): protocol research only — vendored unmodified, never
  merged or compiled into our tree. A fork must keep its terms or drop the directory.

Full per-component inventory, including file counts and upstream URLs: `../../THIRD-PARTY.md`.

## Notes
- Official MOZA Flight SDK (commands 603–610, 11 effect types) lives under `~/sdks/moza/` and is NOT here (it's external, non-redistributable-in-this-form).
- FFB-Bridge (Rohsam) is **proprietary — explicitly excluded**, not pulled.