"""Generate configs/edmoza.default.json from the schema default map.

Run from the workspace root:  python3 scripts/gen_default_config.py
The emitted JSON is the canonical, human-editable default config shipped to
users (FR-40) and doubles as a validation fixture.
"""
import json
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "src"))
import edmoza.config as config

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "configs", "edmoza.default.json")


def effect_to_dict(effect):
    d = {
        "enabled": effect.enabled,
        "type": effect.type,
        "magnitude": effect.magnitude,
        "duration_ms": effect.duration_ms,
        "axis": effect.axis,
        "direction": effect.direction,
        "period": effect.period,
    }
    if effect.envelope is not None:
        d["envelope"] = {
            "attack_ms": effect.envelope.attack_ms,
            "fade_ms": effect.envelope.fade_ms,
            "attack_level": effect.envelope.attack_level,
            "fade_level": effect.envelope.fade_level,
        }
    return d


def main():
    cfg = config.default_config()
    doc = {
        "version": cfg.version,
        "gain": cfg.gain,
        "telemetry_dir": cfg.telemetry_dir,
        "effects": {eid: effect_to_dict(e) for eid, e in sorted(cfg.effects.items())},
    }
    with open(OUT, "w", encoding="utf-8") as fh:
        json.dump(doc, fh, indent=2, sort_keys=True)
        fh.write("\n")
    print(f"wrote {os.path.relpath(OUT)} with {len(cfg.effects)} effects")


if __name__ == "__main__":
    main()