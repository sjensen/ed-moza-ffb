# Live-Test Observations (ed-moza-ffb) — CANONICAL

> **Purpose:** Every live operator test surfaces findings (acceptance rules, offset truth,
> defects, evidence). Record them here, dated + build-identified, so any FUTURE agent —
> worker, judge, or chief — reasons from the same ground truth instead of re-discovering it.
> **If you record a live observation, add it here in the same change/session.**
> Reference this file from kanban cards: `docs/live-test-observations.md`.

---

## 2026-10-14 — AB6 FFB effect-type rendering (hardware, harness-validated)

**Build:** `edmoza-gui-ffb-20261014` @ worktree `t_f255ee6e` (uncommitted)
**Method:** single-process CLI harness (`EdMoza.Sdk.exe ffb-hold` / `ffb-test`) driving the MOZA AB6 directly, no GUI, no ED.

### CORRECTED (2026-10-14, revised after user re-test + SDK docs §5.1)
- **Constant (604) DOES render — as a steady directional push/reaction**, not a pulse.
  Confirmed by user: `ffb-hold --raw 32767 --axis y` — pushing against it produced **strong
  full-deflection push-back** (the 10-13 "signed magnitude" validation, still valid).
  - A constant is a HOLD/REACTION force: you feel it when you push against it, it does NOT
    "jump" the way ramp/periodic do. Earlier "nothing" readings were WRONG expectation
    (looking for a pulse) + idle stick (no mutual push to feel).
  - SDK §5.1 recipe (verbatim): `magnitude`(int16), `duration`(ms), `enableAxis.field0/1=X/Y`,
    `field2=DirectionEnable`, `directionX/Y`=0 — exactly what the vector path (t_1d7927b1,
    SignedMagnitude ±32767, axis-packed) builds.
- **Ramp (605)** renders — felt (StartJump jump).
- **Periodic (606)** renders — felt (gear jump).
- A **duration-0 waveform renders nothing** regardless of type (kept).
- **CONCLUSION: the base renders ALL effect types.** The vector-matched FFB pipeline
  (continuous signed constant) is built on a working mechanism.

### OPEN (the real FSD-charge problem)
- In-game FSD-charge "no feel" was NOT a base limitation. It is a per-effect setup question:
  magnitude / axis / duration / expectation. Rework FSD-charge feel per user design (see below).

### USER DESIGN PREFERENCE (queued)
- FSD charge = **vibration** during charge, then a **jump** at the actual jump. Aligns with
  periodic/sine buzz (renders) + one-shot ramp kick (renders).

### TEST COMMANDS (when back at the rig)
- GUI live test: launch `EdMoza.AvaloniaUI.exe`, engine start, one FSD jump. Expect rising x ramp.
- Harness sanity: `EdMoza.Sdk.exe ffb-hold --mag 0.40 --hold 5000 --axis x` (now ramp? no — ffb-hold
  is constant-only; use `ffb-test` to feel ramp/periodic). For charge, rely on GUI live jump.

**Build:** `edmoza-live-20260929-1138` @ `develop` `55a1d59`
**Run:** GUI `gui/EdMoza.AvaloniaUI.exe`; durable log `%LOCALAPPDATA%\EDMozaBridge\bridge.log`

### Result: SRV chain validation PASSED (disk-backed)
- Reader provably on **SRV chain** `[5FAA950,10,10,20,...]` — **302 SRV reads, 0 ship reads**.
- **At-rest floor (a):** Speed/Surge/Sway/Heave = **0**.
- **Drive phase (b/c):** `sample surge=-0.649 (at/over 0.15 threshold) speed=1.1` →
  FFB `block#7 damper mag=0.27 cmdId=607 op=send` — non-zero, tracking, stick force generated.
- This clears prior evidence gaps (G1/G2/G3) that had blockstacked t_e6606be2.

### Discriminator (c) — "no freeze on stop" is PER-AXIS (operator-confirmed)
- **Speed / Surge / Sway / Heave** (linear motion) must return to **0** on stop (a real non-zero stuck = defect).
- **Pitch / Roll** (rotational tilt) legitimately hold a **NON-ZERO CONSTANT at rest** on non-level ground — they
  reflect the SRV's tilt on the terrain and persist while stopped.
- **Yaw** (rotational heading) changes as the SRV's yaw orientation changes, BUT **typically returns to 0 when
  stopped** — unlike Pitch/Roll, it does NOT persist a non-zero offset. (So: Yaw ≠ pinned at 0 the whole time; it
  moves with heading and settles back toward 0 at rest.)
- A steady non-zero **Pitch/Roll** at rest is CORRECT, not a frozen read. A steady non-zero **Yaw** at rest is the
  unusual case and worth a closer look.
- Observed on-slope at rest: **Roll −4.12, Pitch −0.56** (constant), Speed/Surge/Sway/Heave 0.

### DEFECT: Mode indicator disagrees with actual chain (single-source violation)
- Indicator read **SHIP** while the reader was provably on the SRV chain + driving.
- Filed: **t_1a72c0e9** (assigned coader). **Do NOT trust the on-screen Mode indicator until fixed;
  verify chain via bridge.log offsets instead.**
- Design claimed single-source (VehicleModeTracker.Current → both chain selection and MemorySample.Mode),
  so this is a real divergence, not a misread.

### SRV offset truth (Odyssey/current)
- Base `5FAA950 → 10 → 10 → 20` →
  - Speed `418→920`, Surge `418→960`, Sway `418→918`, Heave `418→91C`
  - Roll `9F8→3B0`, Pitch `9F8→3AC`, Yaw `418→980`
- Ship chain for contrast: `5FAA950 → 8 → 2A0 → 420` (Speed `650`, Surge `8F0`, Sway `8E8`, Heave `8EC`, Roll `910`, Pitch `908`, Yaw `90C`)

---

## Standing practices (repeat every live test)
1. **Record Mode + actual chain together**, verified against `bridge.log` in the same second — never memory.
2. **Every live dir carries `BUILD.txt`** (branch @ commit, build date) so results tie to an exact build.
3. **Capture the durable log + save diagnostics** during the drive phase — on-disk ground truth.
4. **Log the game location** (system/body, planet-side, landed) with every observation.
5. Route defects to a card immediately; keep this file in the same change.
6. **Default log verbosity LOW** — the per-sample `lifecycle mem field=...` dump is DEBUG-only, gated behind an elevated level (off by default). Only raise it when deep telemetry is needed. (Operator directive 2026-09-29; UI-side done in t_6c6bb70a, durable-log follow-on card t_9428733f.) Raise on demand: GUI → Configure → Logging → Level = `debug` (or edit `logging.level` in the config file); memscan → `--verbose` / `--log-level debug`. With the level raised, the same `field=/chain=/raw=` lines needed to prove vehicle/chain are emitted — the offset-evidence standard in `docs/OFFSET-DETERMINATION-PROCESS.md`.)

### 2026-09-29 (continued) — Stop→Start in SRV: t_de46df71 fix verified
- Operator-confirmed (Scott): restarting the engine while in the SRV **restores SRV-chain reads** (does NOT reset to Ship).
- Disk-backed: bridge.log kept reading `[5FAA950,10,10,20,...]` with **0 ship-chain reads** across the Stop→Start.
- This validates t_de46df71 (journal-history seed at Start, PR #54) in build edmoza-live-20260929-1138.
- NOTE: use the log for this check, not the Mode indicator (indicator defect t_1a72c0e9).

### 2026-09-29 (continued) — Ship re-anchor after DockSRV (resolves G2)
- Operator boarded the ship again (DockSRV); reader flipped back to ship chain `[5FAA950,8,2A0,420,...]`.
- **Re-anchored to a LIVE address** — 2,182 ship-chain reads, **0 with addr=0x0 (dead)**. The earlier
  "persistent dead ship pointer after SRV→Ship flip" concern (judge G2) is resolved in build
  edmoza-live-20260929-1138.
- Ship values reading live (gate=pass): Speed/Surge/Sway/Heave/Pitch/Roll/Yaw all non-NaN on live addrs.

### 2026-09-29 (continued) — Docked-null gate verified at station
- Operator docked at the station (journal `DockingRequested` → `Docked`).
- While docked: reader stayed on **ship chain** (live addrs, gate=pass), linear motion at rest floor, and **0 motion FFB effects (`signal __mem_motion ... op=send`)** sent to the stick.
- Confirms docked-null gate (t_f8ea1ddd) suppresses output while parked — no spurious stick force at the station.

### 2026-09-29 (final) — Game-exit-to-menu journal burst: DO NOT ACT ON IT
- Operator observed: closing the game down (or exiting to menu) produces a **flurry of journal
  entries**. The reader must NOT act on these (no FFB, no mode flips, no spurious samples).
- Rule for journal tailing: ignore/absorb exit-noise events; treat exit-to-menu and clean close
  as session boundaries, not live state transitions. Tracked as hardening card (see board).

### 2026-09-29 — RESOLVED: exit-burst suppression hardening (card t_db04bb99)
- Implemented the session-boundary suppressor the card formalizes (see "Exit signature
  captured" below): the canonical session-end marker is the **`Shutdown`** event (confirmed —
  it is the terminal event at game exit). Once it is seen, every trailing journal event is
  absorbed as a teardown artifact — it is NOT logged as a cause, does NOT mutate
  VehicleModeTracker / AtmosphereStateTracker, and produces NO FFB — until the next session
  starts (a new journal file's **`Fileheader`**, or a **`LoadGame`**), at which point live
  processing resumes. This covers exit-to-menu WITHOUT a restart (session continues), where
  the closed game/ship could otherwise re-drain teardown as live transitions.
- The "bogus samples" half is confirmed enforcement-by-sanity-gate (see below): every
  exit-frame dead-pointer NaN is `gate=reject(sanity)`, zero leaked to the stick. The new
  journal-side guard is belt-and-suspenders for the journal→FFB / journal→mode path.
  Verified: 10 new tests (pure guard + LiveBridge burst/resume wiring), full solution
  631 pass, 0 warn/0 err.

### 2026-09-29 (final) — Exit signature captured (sanity gate swallows the dead-pointer NaN burst)
- Journal at game exit (16:03:13Z, terminal event = `Shutdown`): Docked(Jensen Gateway) → NpcCrewPaidWage → RefuelAll → RepairAll → Music → `Shutdown`. No post-exit journal burst in-file.
- bridge.log on game close: memory unmap → reader goes DEAD-POINTER — rapid burst of `addr=0x0 raw=NaN` (~30+ samples) for all fields, then `engine STOP`.
- **Safety net CONFIRMED:** every exit-frame NaN is `gate=reject(sanity)`. Zero leaked to the stick (no FFB motion effect fired during/after close).
- This verifies the operator requirement ("do not act on the exit-time noise") is enforced by the sanity gate; hardening card t_db04bb99 formalizes not acting on exit noise.
## 2026-09-29 (SECOND SESSION) — SRV drive CONCLUSIVELY captured (operator "one last time")

RESULT: **The metrics ARE SRV.** Conclusive + reproducible.

### Evidence (locked live, rotation-proof poller)
- SRV-chain reads (5FAA950,10,10,20,...): **30,963 lines** captured live at/after journal `LaunchSRV`.
- Drive phase on the SRV chain: **2,148 non-zero Speed** + **1,719 non-zero Surge** samples (e.g. Speed ~2.9-3.2 m/s, Surge -0.18 to -0.60 responding to accel/decel; Roll spikes on turns).
- Exact SRV offset match to source of truth (EliteDangerous64_Offsets.xml): Speed 5FAA950,10,10,20,418,920 · Surge ,418,960 · Sway ,418,918 · Heave ,418,91C · Roll ,9F8,3B0 · Pitch ,9F8,3AC · Yaw ,418,980.
- Raw evidence copied to `docs/evidence/srv_drive_capture_20260929.log` (31,007 lines).

### GUI correspondence (operator-confirmed)
- Operator confirmed the GUI displayed the same SRV values (Speed ~3, Surge responding) as the log.

### The ONLY defect: Mode LABEL reads "SHIP" (t_1a72c0e9)
- The deployed build `edmoza-live-20260929-1138` predates the t_1a72c0e9 Mode-indicator fix, so the label stays "SHIP" while the reader+values are provably SRV.
- Code: Live Values bind `MemorySample s` (LiveValuesLine: Yaw/Pitch/Roll/Surge/Sway/Heave/Speed); Mode label = `s.Mode==Srv?"SRV":"SHIP"`. s.Mode is set from the SAME `_mode` that drives chain selection. So displayed VALUES are the sample the log shows as SRV; only the label is buggy in this build. With t_1a72c0e9 deployed, the label will read correctly.

### Discriminator (b) — RESOLVED
- Drive sign/speed matching: the SRV chain produced genuine non-zero Speed/Surge tracking, replacing the prior NHV; (a)/(c)/(d)/(e) previously accepted by judge stand.

---

## 2026-10-14 (EVENING SESSION) — Vector FFB: Y-axis surge LANDED + X/aileron mechanism identified

**Build:** `edmoza-gui-ffb-20261014` @ worktree `t_f255ee6e` (committed end-of-session)
**Method:** live ED (4.4.1.1, pid attach) + single-process GUI + direct harness (`ffb-hold`), all driving MOZA AB6.

### LANDED — Y-axis surge force works and feels tuned (operator-confirmed)
- **Continuous force now RENDERS and HOLDS.** Root cause of prior "nothing on the stick": the engine's continuous path emitted `duration=0` constants, which the AB6 does NOT render. Fix: every continuous send carries a real duration (now **60000 ms**) and the engine **re-sends on a 400 ms keep-alive** independent of the 2% magnitude gate.
- **Hardware fact (validated live):** a `604` parameter re-send updates the effect's **magnitude but does NOT extend its duration countdown** — the base ends the effect when the *first-sent* duration hits zero. So the duration itself must outlast any single sustained input (60 s covers boost/FSD bursts; ED never sustains flat G for a minute).
- **DirectionEnable is REQUIRED and correct on the wire** (field2=1; AxisBits y=(0,1,1), both=(1,1,1)). Direction is angle·100 as uint16; magnitude sign carries direction (+32767 fwd / −32767 back, hardware-validated).
- **Surge direction validated:** `directionY=18000` reverses the Y push (stick moved backward). Final design: translator emits a **signed magnitude** — forward G (surge>0) pushes the stick BACK against the pilot, braking pushes forward. Threaded through translator → engine (`signedOutput:true` on `HandleTranslationForce`) → wire (`SignedMagnitude`).
- **Final calibration (operator "pretty good"):** Surge voice = `MagnitudeScale 0.75, Exponent 2.0, MaxForce 0.85, Threshold 0.15, Attack 120ms / Decay 350ms`. Curve: 0.3G=0.050, 0.5G=0.141, 1.0G=0.562, 1.33G=knee→0.850, 2+G=0.85. (Earlier 1.0-scale builds saturated ≥1G at cap ⇒ no cruise/boost separation ⇒ "felt the same"; scale<1 is required so cruise sits mid-curve.)
- **Tests green:** Harness **308/308**, AvaloniaUI **153/153** (carried), Sdk 59/59 (carried).

### X/aileron axis — mechanism IDENTIFIED (next workstream, NOT a lost cause)
- Generic `FfbConstant` (604) with `field0=1` (X enable) does NOT render X on the AB6 — full-scale X constants (all direction angles, both-axes sweep) produced zero roll torque (Cockpit `TorqueOutX` flat at ~0.0134). It renders on Y/elevator only.
- **Root cause: X/aileron is a SEPARATE SDK API family** — dynamic condition-force bind: `360` bind-aileron (uint8, 0=unbound, 1-80=registered spring effect), `361` enable, `362`/`365`/`366` variable-point-curve (aileron positive-back / positive / back). Documented in generated header `device_as.generated.hpp` (lines ~3872-3917). Elevator uses the parallel family (363/364/367-369).
- So driving sway/heave → X requires: register a spring effect → bind to aileron (360) → enable (361) → drive the curve (362/365/366). Distinct card (`t_...` to be created).

### FSD jump — surge stays ~0 (confirmed)
- Frameship/supercruise FSD does NOT generate a Surge readout on this ship, so the G channel can't drive an FSD force. Would need a journal-event trigger (`FSDJump`/`FSDCharge` → ramp hold), a separate recipe voice (matches the earlier FSD-charging ramp design, still awaiting rig test).

### Reload discipline (re-confirmed)
- Publish of a new DLL is BLOCKED while the GUI holds it (`Access denied` on copy). Operator closes `EdMoza.AvaloniaUI.exe`; republish clean. Always confirm GUI closed before publish.

## 2026-10-15 — MOZA native ED events & the single FFB-source decision (t_c2893dab + t_85278799)

**Build:** worktree `wt/moza-ed-events-ui` (task `t_85278799`), following the single-source
decision merged in `t_c2893dab`.

### AUTHORITATIVE MOZA-supplied ED event list (2026-10-15, operator-verified)

MOZA Cockpit ships a fixed set of Elite Dangerous force-feedback events that it fires
**natively** (no input from our pipeline). Since MOZA's list is closed and cannot be
extended, our catalog's recipes for the SAME in-game moments must not double-fire. These
are the eight events, their stable MOZA identity tokens, and the OUR-catalog effect ids
they overlap:

| # | MOZA event (UI label) | MOZA token | Our catalog ids it overlaps (suppressed) |
|---|-----------------------|-----------|-------------------------------------------|
| 1 | FSD Startup           | `fsdStartup`          | `StartJump`, `FsdCharging`, `FSDJump` |
| 2 | Hyperspace Jump       | `hyperspaceJump`      | `FSDJump`, `StartJump` |
| 3 | FSD Shutdown          | `fsdShutdown`         | `SupercruiseExit`, `FsdCooldown` |
| 4 | Orbital Cruise        | `orbitalCruise`       | `Supercruise` |
| 5 | Ship Landing Gear Motion | `landingGear`      | `Gear` |
| 6 | Overheat Warning      | `overheatWarning`     | `Overheating` |
| 7 | System Shutdown       | `systemShutdown`      | `Died`, `CockpitBreached` |
| 8 | Weapon Hardpoint Deployment | `weaponHardpoint` | `Hardpoints` |

### Complementary-model scope change (t_85278799): BOTH sources coexist

- The Configure tab no longer offers a source switch. MOZA Cockpit fires all eight
  predefined ED events **natively** (its list is closed and cannot be extended), so
  our catalog's recipes for the SAME in-game moments must not double-fire. The two
  sources are NOT a stack — running both on the same moment would double the feedback.
- Since `t_85278799` the eight MOZA toggles are **ALL OFF BY DEFAULT**
  (`MozaEventConfig`). The operator opts IN per event. With everything off our engine
  **suppresses every overlapping recipe** (FSDJump, Gear, Overheating, ...) — MOZA
  already fires those moments natively, so ours must not double-fire them. Enabling a
  toggle takes that event OVER from MOZA: its overlaps are removed from the suppressed
  set and OUR engine fires them instead.
- Suppression is **per-event**: enabling e.g. *FSD Startup* suppresses its own overlaps
  (`StartJump`/`FsdCharging`/`FSDJump`) and leaves every other catalog recipe intact.
- A continuous effect already held when its toggle is enabled is still released on the
  next OFF transition (the fire-point gate releases a held block rather than stranding
  a constant force on the stick).

### Where the no-double-fire guarantee is enforced

1. **`ConfigMapper.ToRuntime`** drops suppressed specs from the engine override list so
   the UI "Configured Actions" table agrees with what reaches the engine.
2. **`EffectEngine` fire-point gate** (`SetSuppressedEffects` → `IsSuppressed` check
   before `OverrideFor(...) ?? EffectMap.ForJournalEvent/ForFlag(...)`): this is the
   authoritative seam — a suppressed cause cannot fire even through the `EffectMap`
   hardcoded fallback (which would otherwise re-emit the default recipe).

### Persistent / UI notes

- The enabled set is persisted on the same config surface as the MOZA event toggles
  (`Config.MozaEvents` → save/load/restart round-trips).
- The toggles and the grep-out indication update live: flipping a toggle re-evaluates
  the suppressed rows immediately (ConfigureViewModel refreshes on the toggles).
- **No CJK in any UI string or artifact (Scott directive).**

---

## 2026-10-15 (MORNING SESSION) — MOZA NATIVE ED FFB VERIFIED RENDERING + full event map

**State change vs 2026-10-14 conclusion:** MOZA's own built-in ED telemetry FFB **now renders** on the AB6 (Cockpit tailing the live journal + `Status.json`; operator-confirmed feel). The 2026-10-14 "zero force" verdict is superseded — the base does render these presets.

**Build:** MOZA Cockpit **1.1.5.35**, Device Service **1.1.0.25**, game **4.4.1.1** Odyssey. Logs: `%LOCALAPPDATA%\MOZA Cockpit\logs\*2026_1015_093755*` (`Common.log`, `HF_sendffb.log`), `%LOCALAPPDATA%\MOZA Device Service\Logs\*`.

### The exact FFB effect set MOZA fires (all `SINE_*`, render on AB6)
| Effect | Meaning (zh) |
| --- | --- |
| `SINE_FSD_ENGINE_ROTOR_ROTATING` | motor rotation — FSD motor rotation buzz |
| `SINE_FSD_ENGINE_ROTOR_VIBRATION` | motor vibration — FSD motor vibration |
| `SINE_FSD_ELECTRICITY` | electric-current vibration — FSD electric-charge crackle/vibration |
| `SINE_HIGH_SPEED_SHAKE` | high-speed shake — sustained high-speed (supercruise) travel shake |

NOTE: `HF_sendffb.log` effect names are BLANK (`""`) — the trigger identity is recorded ONLY in `Common.log` (the `"NAME - zh"  "start"/"stop"` lines). Correlate via timestamp; MOZA processes the journal burst as a batch (e.g. multiple journalLog entries resolved in one pass).

### Event → effect mapping (operator-confirmed, 10:41:17–33 timeline)
- **`StartJump` (JumpType Supercruise)** → fires 3 together: `ROTOR_ROTATING` + `ROTOR_VIBRATION` + `ELECTRICITY` (the FSD-charge buzz). Marked in log: `"------------------triggerstart jump"` + `engineRotorRotatingStartFinally`.
- **Charge completes → high-speed supercruise** (~5s later, before `SupercruiseEntry` logs) → `ELECTRICITY` stops, `HIGH_SPEED_SHAKE` starts; rotors chirp then stop.
- **`SupercruiseExit` / drop** → `HIGH_SPEED_SHAKE` stops (rotors brief start then stop).
- **Unlabeled `start/stop` pulses are present** in `HF_sendffb.log` throughout (independent of the discrete themed effects), but their CAUSE IS UNIDENTIFIED — NOT characterized. Do not attribute them to any ship-motion/ambient force; that was an unfounded inference.

### Replication relevance
- MOZA's `StartJump` charge feel (rotor+electricity buzz during charge) **matches Scott's queued FSD-charge design**: "vibration during charge, then a jump at the actual jump." This is the reference feel to replicate in our journal-event recipe voice.
- Our write path is parallel-capable: we already render Y-axis surge (604 constant, signed, 60 s hold) and ramp/periodic — need the FSD-charge **periodic/electricity** voice keyed to `StartJump`/`FSDCharge` + ramp kick at `FSDJump`.
- Candidate card: replicate MOZA StartJump charge voice (rotor/electrical periodic during charge, ramp at jump). → FILED as **t_90bac8f4** (coader).

### Gear + hardpoint assessment (operator-confirmed 2026-10-15)
- **Gear = a ~2s slight vibration ending at a 'landing gear limit' stop — fires on BOTH deploy and retract.** Operator-confirmed + isolated single-variable window (2026-10-15, 11:07:25 anchor, ship parked, hardpoints up): deploy started FFB 11:07:37 → gear-limit line 11:07:39 → cut; retract started 11:07:46 → gear-limit 11:07:48 → cut. Operator feel: "just a slight vibration." **Replicable**: ~2s mild vibration → limit-cut, keyed to `LandingGearDown` flag bit2 rise AND fall / `LandingGearDown` journal event once flushed.
- **Hardpoints = a REAL discrete effect, but deploy/retract ONLY — NO weapon-fire recoil.** Operator-confirmed (2026-10-15, fired-verify test): firing the weapons (multis+rails, hold ~3s) produces **NO effect**; only **deploy and retract** of hardpoints produces force. The feel is a **vibration (~1.5 s) then a soft thunk**. Confirmed distinct single-variable window (11:01:51 anchor, 11:02:04–21 pulses): deploy/retract produced UNLABELED `start/stop` sends (11:02:04/05/07, 11:02:11/12/14, 11:02:18/20 — short pulse + ~1.5s vibration cluster) with **zero named effect in Common.log** (only Status events — no named theme). Driven by Status flag transitions / unlabeled path, not a journal themed preset.
  - Replication: **vibration-then-soft-thunk** on `HardpointsDeployed` flag rise (bit6=64) AND fall (deploy and retract both trigger) / `HardpointDeployment` event once journal flushes.
  - **No weapon-fire recoil exists in MOZA** — confirmed by operator fire test. We design that ourselves if wanted.

### JOURNAL LAG WARNING (2026-10-15, operator-normally-fine)
- The ED **journal file stalled on disk at 10:44:12** (size 44786, no rotation, no new file) while `Status.json` kept updating every ~5s in the same folder and MOZA processed live events. Journal event writes were buffered/lagging in this session despite MOZA's events continuing.
- **Risk for our journal-driven recipe voices (FSD-charge, gear, hardpoint)**: if ED's journal write path lags, a journal-keyed trigger inherits that latency. Our live-path currently keys motion off Status/memory; event themes must handle journal write delay or key off Status flag transitions where possible. (Exact flush cadence / cause unconfirmed — monitor on next session.)

### Orbital entry / landing — NO dedicated MOZA theme (operator-confirmed 2026-10-15)
- Sequence: `StartJump`(10:51:54)→charge buzz→`SupercruiseEntry`(10:52:00)→`HIGH_SPEED_SHAKE`→`ApproachBody`(10:52:19, unlabeled start×2)→`SupercruiseExit`(10:52:55, SHAKE off)→gear deploy(10:53:54, `qiluo jia xianwei (landing gear limit)` pulse).
- **Orbital entry, descent, and landing have NO named MOZA preset** — the entry/landing force Scott feels is the same **continuous Status-flag-driven** path as hardpoint deploy (`start/stop` unlabeled), plus the gear-limit pulse on deploy.
- MOZA emitted a harmless internal bug during ApproachBody: `QObject::startTimer: Timers cannot have negative intervals` (their Qt timer bug; ignore).

### COMPLETE MOZA-native ED effect map (2026-10-15, full session)
**Named themes (render on AB6):** 4 FSD (ROTOR_ROTATING, ROTOR_VIBRATION, ELECTRICITY → StartJump charge; HIGH_SPEED_SHAKE → supercruise high-speed) + `qiluo jia xianwei (landing gear limit)` gear limit pulse.
**No 'ambient/continuous ship-motion force' claim (removed 2026-10-15 — unfounded; operator does not feel one & it was not verified).** What IS operator-verified: hardpoint deploy/retract (vibration->soft thunk) and gear (vibration->limit cut) are real discrete effects. Full MOZA supported-set UNKNOWN.
**NOT present in MOZA's set:** weapon-fire recoil (continuous), landing/touchdown pulse, SRV-specific (untested). If we want these, we design them ourselves.

### AUTHORITATIVE MOZA-supplied ED event list (8, all enabled) + test status (2026-10-15)
Provided by operator (ground truth, not docs):
1. **FSD Startup** — TESTED/confirmed (charge buzz: rotor+electricity on StartJump).
2. **Hyperspace Jump** — TESTED/confirmed: charge buzz, then during the hyperspace tunnel a DISTINCT named effect `SINE_SPACE_TURBULENCE_SHAKE` (space turbulence) fires — the operator-felt "slight stick swaying" (operator: "really nice"). Turbulence on at tunnel entry, off at `FSDJump` arrival. NEWS: supercruise and hyperspace are NOT identical; hyperspace adds the turbulence effect.
3. **FSD Shutdown** — TESTED (supercruise drop, 2026-10-15 window 11:28:18): SupercruiseExit -> brief ~60ms FSD-end rotor chirp (ROTOR_ROTATING+ROTOR_VIBRATION start/stop) + HIGH_SPEED_SHAKE off. Operator feel: "just a bump". Quick one-shot, not violent. (Dedicated module-shutdown may differ; common supercruise drop = this bump.)
4. **Orbital Cruise** — TESTED/confirmed (2026-10-15, isolated window 11:22:31): a single unlabeled FFB `start` fires at ApproachBody/orbital-cruise entry (11:24:07) and HOLDS as a sustained slight vibration during the descent (no stop logged while cruising). Operator feel: "slight vibration". NO named theme (Common.log shows only ApproachBody event, no named effect). Same unlabeled-family as hardpoint.
5. **Ship Landing Gear Motion** — TESTED/confirmed (~2s vibration -> landing-gear-limit cut, deploy + retract).
6. **Overheat Warning** — TESTED/confirmed (2026-10-15, isolated window 11:16:51): journal `HeatWarning` at 11:18:04 -> MOZA sends a repeating ~1s buzz pulse (start/stop ~120ms, cycling 1/s, 11:18:06->11:18:13). Operator feel: "a buzz during overheat". UNLABELED (no named theme). 
   - Fuel scoop: `FuelScoop` event fired (11:17:28) but NO FFB send accompanies it — no dedicated scoop effect. The "very slight sway" Scott felt while scooping is NOT log-supported (likely the ongoing supercruise high-speed shake). Do NOT claim a scoop force without log evidence.
7. **System Shutdown** — TESTED (2026-10-15 window 11:30:03): NO MOZA FFB force. Sequence UnderAttack->RebootRepair(5:32:19)->ShieldState; MOZA processed RebootRepair/ShieldState in common.log but fired ZERO named effect and ZERO FFB send for the shutdown. Operator: "did not seem to do anything". MOZA renders nothing for System Shutdown (processes event, no force).
8. **Weapon Hardpoint Deployment** — TESTED/confirmed (vibration -> soft thunk, deploy + retract only, no fire recoil).

### NEW named effect from Hyperspace Jump test (2026-10-15)
- `SINE_SPACE_TURBULENCE_SHAKE` (space turbulence shake) — fires DURING the hyperspace tunnel only. Distinct from supercruise. Operator feel: slight stick swaying, "really nice". Full hyperspace timeline: 11:14:01 FSD spin-up (rotors) -> 11:14:16 StartJump(Hyperspace) charge buzz (rotor+vib+electric) -> 11:14:21 tunnel: SPACE_TURBULENCE_SHAKE + HIGH_SPEED_SHAKE on, charge off -> 11:14:35 FSDJump (Jumukun) arrival: turbulence off.
- Named effect set is now SIX: ROTOR_ROTATING, ROTOR_VIBRATION, ELECTRICITY, HIGH_SPEED_SHAKE, SPACE_TURBULENCE_SHAKE + gear `qiluo jia xianwei (landing gear limit)`.


### GLIDE GAP — a glide-sway voice does NOT exist in MOZA (judge round 1, filed t_90bac8f4)
**Phenomenon (2026-10-15 observed):** during the orbital-cruise→glide descent into a planet (the 10:52:19 `ApproachBody` → 10:52:55 `SupercruiseExit` window), MOZA fired only a brief rotor chirp + the stopped high-speed shake, and even that was hard to tell apart / slight. The in-game glide descent is violent, and MOZA has **NO dedicated glide force** — so a meaningful glide-sway voice must be **our design**, not a MOZA replication.

**Trigger decision (coader, reconciled t_a5017a23):** ED has **no `Glide` journal event and no altitude field in Status.json**, so altitude-based gating is not implementable in the existing live path. The authoritative discriminator is the Odyssey **Status.json `Flags2` bit 12 `Glide Mode`** flag, read live alongside `Flags` and surfaced as a `GlideMode` transition into a dedicated `GlideStateTracker` (see `docs/STATE-EFFECT-DESIGN.md` §3 and `src/EdMoza.Harness/Engine/GlideStateTracker.cs`). No altitude/journal/telemetry inference ⇒ cannot false-fire in normal supercruise or normal flight. (An earlier journal-window trigger — ARM on `ApproachBody`, ENGAGE on `SupercruiseExit` — was superseded by the flag-based one so exactly ONE path emits to `__glide_sway`.)
- Effect **`__glide_sway`**, a signed **`constant`** directional push (not a texture sine), low-frequency ~0.5 Hz sway, amplitude **0.30**, axis **`y`**, attack **400 ms** / decay **800 ms** — holds for the whole glide descent and eases out on flag-clear, never a hard bump. Tune via **`GlideSwayConfig`** (armed by `ConfigMapper` arming the channel by default), not a Configure UI row — the old "Glide" effect row was removed.
- **Verified NOT to fire** during normal supercruise or the FSD-charge window (StartJump/FSDCharge/FsdCharging never engage it), gated **solely** by the Odyssey **`Flags2` bit-12 `GlideMode`** flag — `ApproachBody`/supercruise events no longer trigger or arm glide sway — so it cannot collide with the FSD-charge buzz or the space-turbulence tunnel sway.
- Tested in EdMoza.Harness.Tests/GlideSwayTests.cs (tracker, flag bits, status-monitor Flags2, generator, bridge). Full suite: 345 harness + 200 memory + 164 AvaloniaUI passed.

### FINAL SURGE (Y-force) CALIBRATION (operator-accepted 2026-10-15)
- MagnitudeScale dialed 0.715 -> **0.7** (operator: feels right for combat - less stick fighting). MaxForce 0.85, Exponent 2.0, Threshold 0.15, Attack 120ms/Decay 350ms unchanged.
- CODE CHANGE PENDING MERGE: src/EdMoza.Harness/Engine/MotionTranslationConfig.cs SurgeVoice 0.715->0.7. Deployed live to edmoza-gui-ffb-20261014. Needs a card/worktree PR to develop (branch-isolation guard; judge review).

### SWAY TOO STRONG + SHARED-ENVELOPE BUG + TELEMETRY (2026-10-16, t_swaysoft / t_logflood)
**Build:** `edmoza-gui-swsof-20261016-1439` @ develop 01ee970 @ 2026-10-16 14:39 (waiting on operator stick test)
**Operator feedback:** "diagonal spike fixed" (1G cap), but "sway (X/lateral) still too strong"; then "Y seems LESS, X is the SAME" — the opposite of the intended SwaySoftScale.
**Root cause (code, not hardware):** `MotionTranslator.StepThrust` computed BOTH axis envelopes with a SINGLE shared `_lpState`/`_current` on the voice. The X envelope pass overwrote the state Y had just set (and vice-versa), so both axes converged to a middle ground ~0.4384 (measured): Y got dragged DOWN (operator: "Y seems less"), X pulled UP (operator: "X is the same"). The 0.6 SwaySoftScale was defeated.
**Fix:** split the envelope+low-pass into INDEPENDENT per-axis state (`AxisEnvelope[2]`, [0]=Y/surge, [1]=X/sway). After fix, steady-state constant 0.8/0.8 diagonal: Y=0.4949, X=0.2970, X/Y=0.600 — surge keeps FULL calibration, sway genuinely 0.6x softer. Operator's "Y weaker, X same" symptom gone by construction.
**Also added (t_logflood):**
- Thrust telemetry line, change-gated (mag moves >0.01 or 25-tick heartbeat), routed via EventLog (durable file + Live Log): `thrust: surge=.. sway=.. -> tgt Y=.. X=.. wire Y=.. X=.. (resolved X=.. Y=..) [push BACK/LEFT]`. Gives live X-vs-Y to tune sway.
- Spring/condition (607) trace gating: the 400ms keep-alive re-sends an IDENTICAL payload; now logged CHANGE-ONLY + 10s heartbeat (`ShouldLogAtmo`). FFB block untouched; only duplicate LOG lines dropped.
- Per-axis enable flags `EnableThrustX`/`EnableThrustY` + `ThrustExponent`, serialized as `thrustVectors` json (renamed from `memoryForces`; legacy key auto-migrates); GUI "Memory Force" section renamed to "Thrust Vectors" with a plain-English exponent explanation.
**Tests:** EdMoza.Harness.Tests 387 green (adds SwaySoftScale behavioral X<Y, telemetry end-to-end, per-axis enable, exponent). GUI Tests +210/218 (only 8 pre-existing MozaEvent default-toggle failures remain — the code default is all-ON/Takeover per ConfigureView docs vs old all-OFF assertion).

### FSD ENTRY/EXIT KICKS re-lock: 0.65/800ms -> UNIDIRECTIONAL RAMP 0.85/600ms (2026-10-17, v3.2)
**Build:** `edmoza-gui-v3.2-20261017-0000` @ build/v3.2-fsd-ramp-085-600 (178d7fa on base 03f890c)
**Operator (real FSD jump):** ENTRY was 'yes' (locked); EXIT "same thing exit only other dir". Both
kicks changed magnitude 0.65->0.85 AND duration 800->600. Entry dir(0,18000)=REAR, Exit dir(0,0)=FRONT
(opposite), both UNIDIRECTIONAL RAMP (605) — NEVER square (604, which is BIDIRECTIONAL = the felt
'forward push then weakish backward push').
**Change:** confined to EffectTuning FsdEntryKick/FsdExitKick Magnitude (0.85) + DurationMs (600);
directions + RAMP write path unchanged from verified v3.1. Entry still sequenced lead-in BEFORE the
infinity-sway; SupercruiseExit standalone.
**Verified:** deployed cli `ffb-fire --type ramp --mag 0.85 --dur 600 --axis y --dir 0,18000` → exit 0,
log shows `MainCtrl_FfbRamp` reply (single-direction ramp, NOT FfbSquareActuator).
MOZA_SDK.dll byte-identical (9ea187...) gui+cli+source. Harness 455 / Sdk 80 / Memory 200 all green.

### SRV SURGE SCALE: tunable dampener (2026-10-17, v3.4)
**Build:** `edmoza-gui-v3.4-20261017-1634` @ build/v3.4-srv-surge-scale (8b61a86 on base 3dc330e)
**Operator (SRV hard maneuvers):** raw surge in the SRV reads 11+ on hard maneuvers and the
old Y mapping (|surge| x 0.7) slams the 0.85 ceiling -> the surge->Y gain runs too hot.
**Fix (v3.4):** new SRV-ONLY surge scale, authoritative source = GUI Thrust Vectors
"SRV Surge Scale" knob (Config.MemoryForces.srvSurgeScale). It multiplies the surge->Y gain
ONLY when the harness sees a VehicleMode.Srv sample; X/sway stays at SwayGain, Ship +
supercruise untouched. Applied independent of the flight-regime/game-state gate so SRV
damping always applies for SRV samples.
**STARTING DEFAULT = 1.0 (v3.3 feel / no change).** A fresh config with no srvSurgeScale key
also falls back to 1.0, so v3.3 behaviour is preserved until the knob is moved. Operator
live-tune suggestion: start ~0.25 to bring SRV surge from 11+ comfortably under the 0.85
ceiling, then retune live.
**Tuning live (no rebuild):** GUI knob, or `cli/EdMoza.Sdk.exe ffb-save --srv-thrust <scale> [--path config.json]`
writes the SAME config.json field (GUI config authoritative on load; CLI is a secondary writer).
**Verified tests:** Harness 458 (incl. SRV-vs-Ship Y gain, X/sway untouched, default 1.0
no-change round-trip) / Sdk 80 / Memory 200 all green. Pre-existing AvaloniaUI MozaEventSuppression
(8) failures unchanged and unrelated. MOZA_SDK.dll byte-identical (9ea187...) to live v3.3.

### FRESH-START SRV MODE SEED + SRV X/sway scale knob (2026-10-17, v3.4.1)
**Build:** `edmoza-gui-v3.4.1-20261017-1700` @ build/v3.4.1-srv-mode-seed (51c45b1 on base 8b61a86 / v3.4)
**Operator (v3.4 regress, 2026-10-17):** if the engine STARTS while the player is ALREADY in the
SRV, the Diagnostics Mode indicator reads SHIP for the whole session. The v3.4 SRV surge scale
(gated on sample.Mode == VehicleMode.Srv) never engages and the memory reader stays on the Ship
offset chain -> dead surge scale + zero SRV FFB.
**Root cause:** on a FRESH Start (no resume watermark) the fresh-start fix opens the JournalTailer
at the LIVE END of the newest journal and never re-drains pre-bridge history (the boot-stick-jump
protection). But the state-tracker seed (SeedStateFromJournalHistory) only ran on the resume-watermark
path, so a LaunchSRV that occurred BEFORE the engine launched was never folded into VehicleModeTracker
-- mode stayed Ship from frame one. (The tailer skipping history + the seed skipping history = the
pre-launch LaunchSRV was lost on BOTH paths.)
**Fix:** SeedStateFromJournalHistory now seeds on a FRESH start too, using the live-end byte position
of the newest journal as the seed boundary -- the exact journal history the tailer will NOT re-read
(same source-of-truth mapping, folded through the trackers' OWN HandleEvent; journal-driven, never
inferred from telemetry values). Seed is STATE-ONLY: it never fires FFB / never sends effects, so the
boot stick-jump protection for effect fire is intact. A Stop->Start resume still seeds from the carried
watermark (unchanged).
**Also v3.4.1:** GUI Thrust Vectors gains "SRV Sway Scale (X)" (Config.MemoryForces.srvSwayScale) --
the lateral mirror of v3.4's SRV Surge Scale. Dampens the sway->X gain ONLY when driving an SRV;
Y/surge + Ship + supercruise untouched. Default 1.0 = current feel.
**HOW TO VERIFY:** start the engine while ALREADY in the SRV (do not launch the engine, then board the
SRV). The Diagnostics Mode indicator must read SRV (not SHIP) from the very first frame, and the SRV
surge + sway scales must both engage. The seed is state-only, so no boot stick-jump on that start.
**Verified tests:** Harness 465 / Sdk 80 / Memory 200 all green. Pre-existing AvaloniaUI
MozaEventSuppression (8) unchanged and unrelated (identical on pristine v3.4). MOZA_SDK.dll
byte-identical (9ea187...) to live v3.4.

### CARGO-COLLECT voice wired to MaterialCollected (2026-10-17, v3.4.3)
**Build:** `edmoza-live-20261017-1812` @ build/v3.4.3-cargo-collect (a66b1d9 on base 75e5f06 / v3.4.2)
**Operator finding (2026-10-17):** picking up cargo / a material canister gave ONLY the
scoop-deploy click (scoop open) but NO collection feel. Grep of the v3.4.2 tree confirmed
the journal event `MaterialCollected` (ED emits it on EVERY cargo canister / material scoop
pickup) had zero voice wired anywhere.
**Recipe (FINAL LOCKED by operator, live on the rig):** a 4-phase multi-phase gesture played as
ONE contiguous timeline on ONE block (same machinery as fighter/scoop/gear -- never per-phase opens):
  - phase1 square   0.25 /   60ms   THUNK            (dirY 18000 BACK -- the initial grab pulls to the back, operator-requested)
  - phase2 constant 0.00 /  500ms   PAUSE            (silent gap)
  - phase3 triangle 0.08 / 2400ms @30ms (~33Hz) MOVE  (dirY 0 FORWARD -- long high-freq smooth hydraulic stroke)
  - phase4 square   0.18 /   40ms   END CLICK
  TOTAL = 3.0s (60+500+2400+40 = 3000ms). Each phase carries its OWN DirectionY (thunk BACK, move FORWARD, click),
  mirroring the operator-approved feel.
**Wiring:** journal event keyed in EffectMap (EffectTuning.MaterialCollectedSpec); deliberately NOT in
ShipClassJournalEvents (collection fires for whatever vehicle scoops -- ship OR SRV) and not in any
MOZA-overlap suppression set (config default all-toggles-off does not list it).
**Overlay re-tune:** cli/EdMoza.Sdk.exe ffb-save --seq MaterialCollected <phases> (multi-phase
overlay seam; t_sotgap rejects a stale single-phase record in favor of the compiled multi-phase default).
**HOW TO VERIFY:** scoop a cargo canister or material -- you should feel THUNK (back) -> ~0.5s silence ->
long high-freq hydraulic triangle push (forward) -> END CLICK, ~3.0s total, all in one continuous gesture
(not three separate bumps). Works in the ship AND the SRV (MaterialCollected has no ship-class gate).
**Verified tests:** Harness 470 (incl. new MaterialCollectedVoiceTests: exact 4-phase timeline + per-phase
dirs + 3.0s total, real-timer one-block playback, stale-overlay/override non-clobber, SRV-mode firing) / Sdk 80
/ AvaloniaUI 234 (the 8 pre-existing MozaEventSuppression failures unchanged and unrelated). MOZA_SDK.dll
byte-identical to v3.4.2 live (14,552,576 bytes), in BOTH gui/ and cli/.

---

## v3.5 ED Auto-Detect + Auto-Connect (2026-10-17, build/v3.5-ed-detect @ 8aee77c)

**What changed:** the GUI now auto-detects Elite Dangerous and auto-connects. On launch a ~2.5s
background supervisor polls "is the ED process running AND is a live journal present?" (the same
ProcessMemory.ResolvePid process resolution and LiveBridge.ResolveTelemetryDir the engine actually
binds). Until ED + journal are both present the status is RED 'not connected -- waiting for Elite
Dangerous'; the moment both appear the engine auto-starts (same Start a manual click does: attach
the FFB write path + start the live harness) and the status flips GREEN 'connected -- engine started'.

**UI:** new colored status indicator in the toolbar -- RED (waiting / latched stopped), AMBER
(detected but connecting / FFB write path pending), GREEN (engine + FFB write path live) -- plus a
human readout beside the dot. Manual Start/Stop buttons are unchanged.

**Manual-Stop latch semantics:** a manual Stop LATCHES auto-connect off -- the supervisor keeps
polling and showing the readout but will NOT restart the engine (it must not fight the user). It
resumes only on an explicit Start click (which clears the latch) or an app relaunch. Connected is
DERIVED from real engine state (IsRunning && FfbWritePathActive), never a drifiting bool; a
double-tick on an already-connected engine is a no-op (no double start).

**HOW TO VERIFY on the rig:**
- Launch the GUI with ED closed -> status dot is RED, readout 'not connected -- waiting for Elite
  Dangerous', and it KEeps polling (no manual load).
- Start ED (let a Journal write) -> within ~one 2.5s cadence the dot goes GREEN and the readout
  reads 'connected -- engine started' WITHOUT touching Start (engine + FFB write path auto-live).
- Press Stop manually -> dot goes RED with a 'stopped ...' readout and the engine stays stopped even
  though ED is still running (latch held).
- Click Start -> latch clears, engine starts, dot goes GREEN again.
- (Regression guard) quit ED entirely -> dot RED again; restart ED -> auto-reconnects.

**Known/expected:** none specific to this feature. The 8 pre-existing MozaEventSuppression
AvaloniaUI test failures are unchanged and unrelated; LiveValuesRestartRepro remains timing-flaky.
MOZA_SDK.dll byte-identical to v3.4.3 live (9ea187a8, 14,552,576 bytes) in BOTH gui/ and cli/;
cli/ ships EdMoza.Sdk.exe + .dll + deps.json + runtimeconfig.json + MOZA_SDK.dll (all five present).

## v3.6 FSD entry/end kick 3s start-delay + FSD Thrust Scale knob (2026-10-17, build/v3.6-fsd-kick-delay @ 415ca86)

**Build:** `edmoza-live-20261017-2058` @ build/v3.6-fsd-kick-delay (415ca86 on base d339df0 / v3.5)

**Operator directive (verbatim):** "the hyperspace and FSD bump occur too early. they need to
wait 3 sec then fire." AND separately "I also want the thrust vector GAIN for FSD exposed in
the UI. I believe we reduced it. This should be configurable."

**FSD entry/end kick 3s start-delay (t_fsdkickdelay):**
- The hyperspace-ENTRY jolt (FireHyperspaceEntryKick -> HyperspaceEntryRecipe on a hyperspace
  StartJump) and the FSDJump end-kick ('FSD bump', fired on the FSDJump journal event) no longer
  hit the base the instant their event is observed. Their register/send/start is DEFERRED
  EffectTuning.FsdKickDelayMs = 3000ms after the event, then plays the exact same single-block
  emit unmodified.
- New guarded `StartDelayMs` seam on EffectSpec (default 0 = every other voice byte-for-byte
  unchanged). FireOneShot routes StartDelayMs>0 through a background cadence timer mirroring the
  scoop-timeline pattern: same lock/timer/landfall discipline, a re-fire cancels the pending
  delayed fire (no double-fire), and the base block is allocated at LANDFALL not schedule time.
- ONLY these two entry/end kicks carry the delay. Confirmed by test `Hyperspace_And_FsdJump_
  Recipes_Resolve_3000ms_Delay` + `Hyperspace_StartJump_Entry_Jolt_Is_Deferred...` and
  `FSDJump_Exit_Kick_Is_Deferred_Release_Stays_Immediate`: the charge buzz, the space-turbulence
  sway, supercruise entry/exit kicks, gear/hardpoints/cargo-scoop, combat impacts, docking,
  overheat, fuel-scoop, launch — all resolve StartDelayMs 0 (fire immediately, unchanged).

**FSD Thrust Scale GUI knob:**
- Configure > Thrust Vectors now has an 'FSD Thrust Scale' NumericUpDown (0..2, increment 0.05)
  beside the SRV Surge/Sway knobs. It writes MemoryForceConfig.FsdThrustScale -> ConfigMapper
  (clamped [0,2]) -> MotionTranslationConfig.FsdThrustScale, which MemoryBridge applies to the
  in-system Supercruise surge->Y gain. Default 0.6 = the authoritative SupercruiseThrustScale.
- Couples ONLY to the Supercruise surge pull (test: FsdThrust_Scale_Applies_To_Supercruise_Not_
  NormalSpace; FsdThrust_Scale_Does_Not_Damp_Srv_Surge; FsdThrust_Scale_Does_Not_Touch_X_Sway);
  Hyperspace FSDJump and NormalSpace stay full, SRV surge and X/sway untouched.

**HOW TO VERIFY on the rig:**
- Hyperspace charge/frame: charge buzz + tunnel sway fire immediately as before; the rear FSD
  bump should now land ~3s AFTER the jump completes (FSDJump), and the hyperspace entry jolt
  ~3s after StartJump — not instantly. Watch bridge.log cause <StartJump>/<FSDJump> then the
  delayed `signal <id> block#N ramp ... op=start` for __hyperspace_entry / FSDJump.
- Configure > Thrust Vectors: drag 'FSD Thrust Scale' to 1.0 and the Supercruise surge should
  feel harder (full) while in a system; 0 silences the in-system Supercruise thrust pull; SRV +
  ship NormalSpace/hyperspace feel unchanged.

**Known/expected:** the 8 pre-existing MozaEventSuppression AvaloniaUI failures are unchanged and
unrelated; LiveValuesRestartRepro remains timing-flaky. MOZA_SDK.dll byte-identical to v3.4.3
live (14,552,576 bytes) in BOTH gui/ and cli/; cli/ ships EdMoza.Sdk.exe + .dll + deps.json +
runtimeconfig.json + MOZA_SDK.dll (all five present).

---

## 2026-10-20 — FSD jump: fires too early AND wrong direction (operator defect, triage deferred)

**Build:** `edmoza-live-20261017-2058` @ v3.6-fsd-kick-delay @ 415ca86 (2026-10-17 20:59 EDT)
**Status:** ✅ RESOLVED — operator confirmed (2026-10-26) the FSD-jump item is addressed in the current
build `edmoza-live-20261020-1835` @ 65e0f8d. The three fixes were carried in that BUILD (and verified
in-tree): `42b2d60` supercruise single-REAR (no dual-REAR double-fire), `7072f76` unified
one-on-enter / one-on-leave FSD jump rule (both types), `65e0f8d` leading-fsdJump:ON race fix.
Recorded as resolved by operator, 2026-10-26. Original triage record retained below for history.

**Operator report (verbatim intent, Scott 2026-10-20, during offset-recovery session):**
- "FSD jump happens too early and is going in the wrong dir."
- Referenced note for a bug: "FSD jump happens too early and is going in the wrong dir. We can
  triage later, just now."

**Two independent symptoms, both on the FSD-jump kick:**
1. **Fires too early** — the jump kick lands before it should (cf. the documented FSD entry/end
   kick StartDelayMs work just above; this reports the timing is still off in the operator's feel,
   i.e. the deferred onset reads premature, not the expected ~3s/5s after the event).
2. **Wrong direction** — the kick pushes in the wrong direction. Recall entry vs exit intentionally
   differ: ENTRY = rear dirY 18000 (deferred), EXIT (FSDJump end) = front dirY 0, no delay
   (operator-settled 2026-10-19). This report may mean one of the two fires on the wrong side or
   that the direction threading (Signal.DirectionX/Y must ride end-to-end; a direct-dirY fold can
   drop the value) is broken for the jump kick. Not yet determined which.

**Not investigated yet:** StartDelayMs value vs feel; direction end-to-end threading for the jump
entries; whether this predates or postdates the 4.4.2.0 offset recovery. All pending triage.

---

## 2026-10-26 — v3.7 fresh build deployed (develop @ 282f29e)

**Build:** `edmoza-live-20261026-1914` @ develop @ 282f29e (2026-10-26 19:14 EDT). GUI+CLI+SDK
self-contained, self-contained runtime confirmed (coreclr/hostfxr present). MOZA_SDK.dll
byte-identical 14,552,576 bytes in BOTH gui/ and cli/, verified vs known-working
`edmoza-live-20261020-1835`. Operator live `gui/config.json` preserved across deploy (4,4223 bytes).

**Carries past v3.6:** fuel-scoop engage hum (t_0e334aa7), JetConeBoost→glide-sway (t_8170d4b5),
CLI voice-bind (t_37ed93ce), FSD kick fix cluster (single-REAR supercruise / unified one-on-enter+leave
/ leading-ramp race), named-voice editor width, Sdk handle-guard, MOZA events default-on, OD base
05FADAB0 (4.4.2.0).

**Installer:** `EDMoza-Setup-3.7.exe` built via Inno Setup from this build dir (59,574,443 bytes).
ISS pulls canonical SDK dll explicitly for gui.

**Deploy:** `C:\Users\<user>\edmoza\edmoza-live-20261026-1914\` copied from dist; exes + BUILD.txt +
config.json verified on Windows. Deploy watcher marker advanced to this package (no legacy v2 dir, safe).
**Live in-flight validation NOT yet performed** — operator not flying at build time; verification pending
a real session (supercruise/Fuel Scoop/glide). Build identity + presence verified only.

---

## 2026-10-26 — STUCK-FORCE DEFECT: held effects do not release on their OFF edges (confirmed)

**Operator-confirmed live session (2026-10-26):** FSD charge buzz continued THROUGH the hyperspace
jump into arrival and never stopped; ended only by process restart. Overheat warning engaged once
actual overheating started and did NOT release with the flag — 24s-late release to `block# 0`
(wrong block). 

**bridge.log evidence (two hyperspace jumps + overheat):**
- `__fsd_charge` start at 23:52:27 (block#17) and 00:03:54 (block#43); **ZERO release signals ever emitted**.
  Both jump sequences completed — `FSDJump` fired (ramp kick), `FsdCharging:OFF` / `FsdHyperdriveCharging:OFF`
  cause lines all present — yet no `__fsd_charge` release in the log.
- `Overheating` start 00:07:36 (block#57 square 0.10/120ms), release 00:08:01 → ~24s late, and the release
  signal carried `block# 0` (wrong block — base's real block #57 kept running).
- Second charge START on a NEW block (#43 vs #17) proves the effect was NOT held in `_active` by the
  second jump — something cleared the registration without emitting a release.

**Code direction (not yet root-caused):** release paths in EffectEngine live inside suppression-guarded
status-flag handlers (`IsSuppressed` branches) that can discard/return-null without emitting the SDK stop;
`ReleaseFsdCharge` returns null when `_active` does not contain the name, AND that null is swallowed by
callers that ignore the return. Fix MUST guarantee a physical stop is emitted to the MOZA base on every
OFF edge / jump arrival regardless of suppression or engagement route. Regression tests needed for:
FSD jump (hyperspace + supercruise), overheat warning OFF, and any other continuous status-flag seam.

**Status:** OPEN — dispatched for fix (2026-10-26). Priority defect; do not treat live glides as clean
until this lands. Operator escaped via engine restart (correct behavior — stuck force persists until process kill).

## 2026-10-30 18:40 — Session: LFT 509 Halloween event (settlement Silver Six Observatory, B 3 b)
Operator: "another successful session. Only issue was a long left push that lasted a min or so."
- Game: ED 4.4.2.1 (journal Fileheader r334925). Offsets XML on rig verified ≤4.4.2.0 (Sep 27, Wagnard, t_96bd1749) — version drift candidate.
- Log scan (all bridge.logs + adapter-trace): NO sustained high-magnitude __mem_thrust_x window (>=0.10 for 30s = 0 windows; >=0.03 for 30s = 1 window of 30.8s). Adapter LEFT (dirX=9000) constant(604) sends are all tiny mag (~35/32767 ≈ 0.001) — trace-level, not a felt push.
- Observed: __atmo_drag spawned MANY distinct blocks (11,21,62,27,55,6,57,41...) each held hundreds of seconds — orphaned-block pattern (stuck-force class) worth watching, but it's a spring (reactive), not a directional left push.
- Prime suspect for a felt ~60s LEFT push: memory thrust X/sway channel decoding a wrong-but-readable offset leaf (stale chain vs 4.4.2.1) → phantom constant lateral force. Standing fix = memscan data-fix-import (re-verify 4.4.2.1 chain into cli/ + gui/ Offsets XML, no code change).
- Status: ⏸ TRIAGE — needs memscan re-verify against 4.4.2.1 (operator flies one lateral drift) to confirm/deny offset drift before any change.

## 2026-12-22 — SRV motion read NaN: Embark SRV=true never locked SRV mode

**Build:** live `edmoza-live-20261221-1100` (hot-patched `EdMoza.Harness.dll` from `f95d65c`)
**Operator report:** "the sway and other forces are reading nan for the srv".

**Not an offset problem.** Every SRV motion chain in the shipped
`EliteDangerous64_Offsets.xml` matches Wagnard's 2026-12-17 set byte for byte, so the
chains were correct. The `autoUpdateOffsets` feed had nothing to fix.

**Root cause — the mode lock.** `VehicleModeTracker` moved to `VehicleMode.Srv` only on
the `LaunchSRV` journal event. Re-boarding an ALREADY DEPLOYED SRV emits
`Embark SRV=true` and **no `LaunchSRV` at all**, so the tracker stayed on Ship. The
reader then resolved the SHIP Sway/Surge/Heave chains while the operator sat in the SRV,
read the wrong cell, `SanityLimits` correctly rejected it as implausible, and
`MemoryMotionSource.Field()` returned NaN by design — silence, not a crash.

Journal proof (`Journal.2026-12-22T224015.01.log`): `LoadGame` 03:40:55,
`Embark SRV=true` 03:42:08, `Disembark` 03:42:57, `Embark SRV=true` 03:44:13 — and no
`LaunchSRV` anywhere in that file. The SRV had been deployed at 03:26:47 in the
PREVIOUS session, so that session never saw a LaunchSRV.

Log proof: across all four `bridge.log` rotation files, `chain=[6073E38,10,10,20...]`
(the Odyssey SRV chain prefix) appears **zero times**. The SRV pointer set was never
used for a single read. The only NaNs in the logs were the 16:48 `addr=0x0` burst with
the game closed — the documented shutdown path, not drift.

**Fix (`f95d65c`):** `JournalEvent.SrvFlag()` exposes the Embark SRV flag;
`VehicleModeTracker.HandleEvent(eventName, srv)` maps `SRV=true` -> Srv,
`SRV=false` -> Ship, missing flag -> unchanged; `LiveBridge` passes it on the live path
and on the journal-history seed, so a restart while seated in the SRV also recovers SRV
mode. Three regression tests added; harness suite 607 passed / 0 failed.

**Lesson:** vehicle mode MUST come from every journal event that names the vehicle, not
just the launch event. `Embark` is the re-board path and is the common case when a
session opens with an SRV already on the surface.
