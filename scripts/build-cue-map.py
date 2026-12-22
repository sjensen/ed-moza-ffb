#!/usr/bin/env python3
"""Build the weapon cue map from measured captures.

Every cue in the output names the capture that justifies it. Nothing is derived from a guess:
if an id was never fired in a labelled, boundary-marked window, it does not appear here.

Source of truth for the ids: docs/WEAPON-HAPTICS-CAPTURE-2026-12-19.md
"""
from __future__ import annotations

import json
import pathlib

OUT = pathlib.Path("data/cue-map-20261219.json")

ANACONDA = "anaconda capture 2026-12-19 (tap-anaconda-mixed.log)"
FDL = "fer-de-lance capture 2026-12-19 (tap-burst-laser.log)"
KRAIT = "krait capture 2026-12-19 (tap-mc-rail.log)"

# (event_id, family, size, voice, magnitude, continuous, timeout_ms, evidence)
CUES = [
    # Beam: one object, re-posted every ~500 ms while held -> sustain, do not re-strike.
    (469651586, "beam", "large", "weapon_beam_large", 0.75, True, 700,
     f"{ANACONDA}: single hardpoint, 500 ms refresh while held, stop by silence"),

    # Plasma: three layers on one tick, tail 2.2 s later; tails must be allowed to overlap.
    (1025038093, "plasma", "large", "weapon_plasma_large", 0.80, False, 0,
     f"{ANACONDA}: 3 shots, same-tick triplet, kind=2 tail at 2.2 s"),
    (2728735419, "plasma", "large", "weapon_plasma_large", 0.80, False, 0,
     f"{ANACONDA}: same-tick triplet part 2"),

    # Frag: one id for the whole shot, 3.25 s reload.
    (908382807, "frag", "large", "weapon_frag_large", 0.70, False, 0,
     f"{ANACONDA}: 3 shots, single id, 3.25 s reload"),

    # Cannon: shot layers, then a magazine feed clunk 3.85 s later (its own voice).
    (3707292169, "cannon", "huge", "weapon_cannon_huge", 0.90, False, 0,
     f"{ANACONDA}: 3 shots, shot layer + 1.0 s tail"),
    (2451328951, "cannon", "huge", "weapon_cannon_huge", 0.90, False, 0,
     f"{ANACONDA}: 3 shots, shot layer 2"),
    (3975300138, "cannon", "huge", "weapon_cannon_huge", 0.90, False, 0,
     f"{ANACONDA}: shot layer 3"),
    (3709041249, "cannon", "huge", "weapon_cannon_huge", 0.90, False, 0,
     f"{ANACONDA}: shot layer 4"),
    (3554266277, "cannon_feed", "huge", "weapon_cannon_huge_feed", 0.35, False, 0,
     f"{ANACONDA}: magazine feed clunk 3.85 s after each shot"),

    # Pulse: even 281 ms impulse train while held - an impulse family, not continuous.
    (4082689140, "pulse", "medium", "weapon_pulse_medium", 0.55, False, 0,
     f"{ANACONDA}: 3 s hold, 281 ms cadence (~3.55 Hz)"),
    (4054162962, "pulse", "medium", "weapon_pulse_medium", 0.55, False, 0,
     f"{ANACONDA}: 3 s hold, paired layer"),

    # Burst: three rounds 78 ms apart, then ~450 ms recharge.
    (2990777456, "burst", "small", "weapon_burst_small", 0.35, False, 0,
     f"{ANACONDA}: 3 s hold, 78/78/450 ms groups"),

    # Missiles: launch only. Flight is out of scope by design (we feel the shot, not the hit).
    (2864086673, "missile", "medium", "weapon_missile_medium", 0.50, False, 0,
     f"{ANACONDA}: launch id; 3737837460 is flight, deliberately ignored"),

    # Multi-cannon, from the Krait session.
    # CORRECTED: the Krait carried three LARGE multicannons (journal), and the community route table
    # independently labels 4244644x as Multicannon/Large. My first pass guessed "medium" from cadence.
    (42446446, "multicannon", "large", "weapon_multicannon_large", 0.70, False, 0,
     f"{KRAIT}: large MC, 156 ms cadence; size corroborated by NHOE route table (not copied)"),
    (42446447, "multicannon", "large", "weapon_multicannon_large", 0.70, False, 0,
     f"{KRAIT}: large MC paired layer"),
    (608798395, "multicannon", "huge", "weapon_multicannon_huge", 0.85, False, 0,
     f"{FDL}: huge MC alone, ~250 ms cycle"),
    (1853915439, "multicannon", "huge", "weapon_multicannon_huge", 0.85, False, 0,
     f"{FDL}: huge MC alone, paired layer"),

    # Rail: staged charge then discharge. The stages are separate cues so the voice can ramp.
    # NOTE: charge stage 1 (1719607939) is deliberately NOT mapped — the ladder is felt from
    # stage 2. The discharge (2195309462) was missing from the shipped map until 2026-12-22,
    # which made the gun buzz on the charge and go silent on the shot; magnitudes below are the
    # operator-tuned values from the shipped map, not the original capture estimates.
    (2816368454, "rail", "medium", "weapon_rail_charge_2", 0.80, False, 0,
     f"{KRAIT}: charge stage 2 (t=297 ms)"),
    (2812560341, "rail", "medium", "weapon_rail_charge_3", 0.95, False, 0,
     f"{KRAIT}: charge stage 3 (t=703 ms)"),
    (2195309462, "rail", "medium", "weapon_rail_fire", 0.75, False, 0,
     f"{KRAIT}: discharge (t=1203 ms); re-confirmed live 2026-12-22 — fires only on a completed shot, absent on aborts"),

    # Burst lasers on the FDL (medium). Separate capture, so a distinct size entry.
    (913527109, "burst", "medium", "weapon_burst_medium", 0.55, False, 0,
     f"{FDL}: FG1 mount layer"),
    (997540130, "burst", "medium", "weapon_burst_medium", 0.55, False, 0,
     f"{FDL}: FG1 mount layer 2"),
    (1401296365, "burst", "medium", "weapon_burst_medium", 0.55, False, 0,
     f"{FDL}: FG1 mount layer 3"),
    (1548317505, "burst", "medium", "weapon_burst_medium", 0.55, False, 0,
     f"{FDL}: second mount layer"),
    (1418569944, "burst", "medium", "weapon_burst_medium", 0.55, False, 0,
     f"{FDL}: second mount layer 2"),
]

IGNORED = [
    (2543113820, "shared discharge layer, fires alongside frag and plasma",
     f"{ANACONDA}: present on both weapons, same object"),
    (3002790267, "heat alarm, posted once per module (ship-wide)",
     f"{ANACONDA}: 149 events across 9-11 sequential module objects"),
    (1571344762, "ship ambience (Anaconda), per-module", f"{ANACONDA}: 16 objects, periodic"),
    (1571344765, "ship ambience (Anaconda), per-module", f"{ANACONDA}: 16 objects, periodic"),
    (1701277402, "ship ambience (Krait), per-module", f"{KRAIT}: 12 objects, periodic"),
    (1701277405, "ship ambience (Krait), per-module", f"{KRAIT}: 12 objects, periodic"),
    (3380712348, "ambient loop, periodic", f"{KRAIT}/{ANACONDA}: persistent across sessions"),
    (3744774910, "ambient loop, 3000 ms periodic", f"{KRAIT}/{ANACONDA}: persistent"),
    (2350836521, "near-silent ambience", f"{KRAIT}: tagged ambience by analyse-tap.py"),
    (498222243, "UI/cockpit blip", f"{ANACONDA}: irregular, one object"),
    (3324657133, "cockpit blip", f"{ANACONDA}: irregular"),
    (3158900282, "cockpit blip", f"{ANACONDA}: irregular"),
    (1728489293, "laser layer posted on all four mounts regardless of fire group - attribution ambiguous",
     f"{FDL}: fired on 4 objects while only 2 were in the active group"),
    (3737837460, "missile flight layer - out of scope (we feel the shot, not the flight)",
     f"{ANACONDA}: follows launch, closes with kind=2 2.6 s later"),
]


def main() -> None:
    cues = []
    seen: set[int] = set()
    for eid, family, size, voice, mag, cont, timeout, evidence in CUES:
        assert eid not in seen, f"duplicate cue id {eid}"
        seen.add(eid)
        cues.append({
            "event_id": eid,
            "family": family,
            "size": size,
            "voice": voice,
            "kind": "start" if cont else "post",
            "magnitude": mag,
            "continuous": cont,
            "timeout_ms": timeout,
            "evidence": evidence,
        })

    ignored = []
    for eid, reason, evidence in IGNORED:
        assert eid not in seen, f"id {eid} is both a cue and ignored"
        ignored.append({"event_id": eid, "reason": reason, "evidence": evidence})

    doc = {
        "game_version": "Elite Dangerous Odyssey 4.33 (captures 2026-12-19)",
        "source": "capture",
        "captured_at": "2026-12-19",
        "cues": cues,
        "ignored": ignored,
    }
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(json.dumps(doc, indent=2) + "\n")
    print(f"wrote {OUT}: {len(cues)} cues, {len(ignored)} ignored ids")


if __name__ == "__main__":
    main()
