#!/usr/bin/env python3
"""W16 (t_037b47fe): generate data/weapons-voices.json — the shipped DEFAULT voice profile
table, reproduced exactly from the feel the operator just approved.

For every measured (family x size) combo the profile gain is the force the stick actually felt
today:
  * impulse families -> the band level the measured magnitude x mount size falls into
    (cannon huge 0.55*1.00 -> band 2 -> 0.50; plasma large 0.34*0.85 -> band 1 -> 0.25);
  * beam (continuous) -> the literal measured level x mount size (the continuous path honours
    the command gain directly, so it was never banded);
  * rail_charge -> the band base; the literal builder still scales stages so the ramp builds.

shape/duration/dirY come from the family recipe; tail stays null (plasma's bolt-in-flight sine
must NOT come back). Unmeasured combos fall to the compiled default at resolve time.

Mirrors WeaponVoiceCatalog.BandLevels/BandOf/SizeScale/Families/RecoilDirY in EdMoza.Weapons.
Re-run after a new capture; `python3 scripts/build-voices-table.py`.
"""
import json, sys, os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CUE_MAP = os.path.join(ROOT, "data", "cue-map-20261219.json")
OUT = os.path.join(ROOT, "data", "weapons-voices.json")

BAND_LEVELS = [0.25, 0.50, 0.75, 1.00]

def band_of(gain):
    if gain < 0.375: return 1
    if gain < 0.625: return 2
    if gain < 0.875: return 3
    return 4

def size_scale(size):
    return {"small": 0.55, "medium": 0.70, "large": 0.85, "huge": 1.00}.get(size, 0.70)

# family -> (shape, dur_ms)  [recipe, matching Families (type, mag, durMs, periodMs) - mag unused here]
FAMILIES = {
    "pulse":       ("sine",     60),
    "burst":       ("sine",     70),
    "multicannon": ("sine",     90),
    "cannon":      ("constant", 95),
    "cannon_feed": ("sine",     120),
    "frag":        ("constant", 200),
    "plasma":      ("constant", 350),
    "rail":        ("constant", 260),
    "rail_charge": ("ramp",     950),
    "missile":     ("constant", 250),
    "beam":        ("sine",     500),
}

RECOIL = {"cannon", "cannon_feed", "multicannon", "frag", "plasma", "rail", "missile"}
DIRY_BACK = 18000

def main():
    data = json.load(open(CUE_MAP))
    cues = data["cues"]
    seen = {}                       # (family, size) -> cue row (first appearance order)
    for cue in cues:
        key = (cue["family"], cue["size"])
        if key not in seen:
            seen[key] = cue

    voices = []
    for (family, size), cue in seen.items():
        mag = round(cue["magnitude"] * size_scale(size), 2)
        gain = mag if family == "beam" else BAND_LEVELS[band_of(mag) - 1]
        (shape, dur) = FAMILIES[family]
        dir_y = DIRY_BACK if family in RECOIL else 0
        voices.append({
            "family": family,
            "size": size,
            "gain": gain,
            "shape": shape,
            "durationMs": dur,
            "dirY": dir_y,
            "tail": None,
        })

    with open(OUT, "w") as f:
        json.dump({"voices": voices}, f, indent=2)
        f.write("\n")

    # The card's two pinned reproductions must hold.
    by_key = {(v["family"], v["size"]): v for v in voices}
    cannon = by_key[("cannon", "huge")]
    plasma = by_key[("plasma", "large")]
    assert cannon["gain"] == 0.50 and cannon["durationMs"] == 95, cannon
    assert plasma["gain"] == 0.25 and plasma["durationMs"] == 350, plasma
    for v in voices:
        assert 0.0 <= v["gain"] <= 1.0, v
    print(f"wrote {OUT}: {len(voices)} measured combos")

if __name__ == "__main__":
    sys.exit(main())