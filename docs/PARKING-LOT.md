# Ideas / Findings — Parking Lot (NOT committed implementation)

Status: CANDIDATE. Do not build until confirmed. Source: hands-on harness/UX
session (2026-09-23). Some are true limitations of ED telemetry; some are valid
feature ideas. None have an agreed implementation.

---

## 1. Weapon-fire feedback — no ED event, different-per-weapon desired
- ED emits **NO firing/trigger event** in the journal (confirmed across full log
  history: only `BuyWeapon` appears). Firing is a held HID input, not a journal row.
- "Different effects for different weapons" is the ideal.
- Potential path (UNCONFIRMED): trigger (HOTAS input) × `FireGroup` (Status.json
  does carry a FireGroup field) -> per-firegroup FFB. Requires the hardware-input
  layer (M2+). Per-gun-type (laser vs kinetic) would need weapons kept in separate
  firegroups, since ED exposes firegroup, not weapon type.
- PRIORITY: HIGH (user-confirmed desirable). STATUS: parked — implementation
  not yet decided; rides the M2 hardware-input layer (no extra infra). Per-firegroup
  effect is achievable via Status `FireGroup`; per-weapon-type needs weapons in
  separate firegroups.

## 2. Boost — likely HOTAS input, not journal
- No `Boost` event and no boost Status flag. HOTAS-bound boost is common.
- If boost lives on a stick button, reading the hardware button (same input layer
  as M2 device I/O) is the cleaner source than the journal `KeyboardInput` proxy
  (which requires enabling "Write Keyboard Input to Journal" and maps key-press,
  not true state).
- STATUS: HIGH-priority candidate, parked — directionally hardware-input, not
  settled. Rides M2 device-I/O layer; no separate infra.

## 2b. Journal keyboard-input logger — cheap fallback, sharp edges
- ED "Write Keyboard Input to Journal" setting (default OFF; OFF in all logs, 0
  events) writes `KeyboardInput {input, user}` on key presses.
- PRO: journal-native, no new input layer — good if boost/fire are KEYBOARD-bound.
- CON: (1) off by default — must enable; (2) may NOT capture HOTAS/stick buttons
  (documented as keyboard-oriented — genuine uncertainty for HID-bound actions);
  (3) records binding NAMES (custom layout, parseable but binding-dependent text).
- STATUS: DEBUNKED (2026-09-23) — NOT a real feature. Official ED Journal Manual
  (v23, 107K chars) has ZERO mention of KeyboardInput / key-press logging; community
  lore only. Confirmed at 3 levels: user logs (no event), game spec (no event),
  manual (no keyboard logging). Boost/fire/throttle CANNOT come from journal; only
  source is M2 hardware-input layer. Do not re-litigate.

## 3. Slow-accelerate / throttle position — no signal in ED telemetry
- Status.json has NO throttle-position or speed field. No continuous "slow-accel"
  force is sourceable from journal/Status. Would need stick/HOTAS input source.
- STATUS: parked — likely a documented limitation; not decided.

## 4. Supercruise edge-case events — real, unmapped today
- `SupercruiseDestinationDrop` (273 in logs) and `JetConeBoost` (95) exist as ED
  events and are NOT currently in the effect map. (Regular supercruise throttle-boost
  has no event.)
- STATUS: parked — add to effect map at some point; low-risk, no implementation doubt.

## 5. Harness latency vs NFR-1 (RESOLVED — artifact; game feel is excellent)
- Live run measured ~350-380ms vs the <=50ms NFR-1 target, and the EVENT LOG showed
  a cause/signal timebase mix (causes anchoring to the ED seconds-epoch 19:41:55
  while signals sit at 01:xx engine-clock).
- GROUND-TRUTH (2026-09-23): user reports live play feels PERFECT — "absolutely no
  noticeable delay." So the ~350ms figure is a MEASUREMENT ARTIFACT from the
  timebase mismatch (cause anchored to ED seconds-epoch vs signal on engine clock,
  so the reference itself is wrong), NOT perceived lag.
- Implication: NFR-1's <=50ms was written for continuous-force framing; for discrete
  effects (hardpoint thump, gear), tighter-than-perceptible is satisfied in play.
- ACTION: still worth fixing the anchor so the REPORTED NUMBER matches reality (a
  harness correctness card), but do NOT treat game-feel as laggy — it is not.

## 6. Harness cause-log shows ALL events (by design)
- Every journal event is logged as a `cause`; only mapped ones become `signal`s.
  User confirmed this is desired — full-fidelity, no filtering (incl. high-frequency
  `Music` events, 31,924 across history).
- STATUS: accepted behavior, no change.

---

## What's NOT in question (already proven / accepted)
- ED journal IS readable and the target-actions map IS live (Hardpoints/Shields/etc.)
- Live harness works end-to-end minus physical force (M2 + hardware pending)
- Journal telemetry is the wrong source for ANY held-input (fire/boost/throttle) —
  those need the hardware/input layer, which doesn't exist yet.