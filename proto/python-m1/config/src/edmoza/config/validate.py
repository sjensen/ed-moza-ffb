"""Config validation.

Validates a raw config dict (parsed from JSON or YAML) against the ED-MOZA
config schema and returns a cleaned, default-filled structure with type
coercion. Raises :class:`ConfigError` collecting every problem found (with
dotted paths) so a user can fix all errors at once instead of iterating.

Satisfies FR-36..FR-40 and NFR-11: human-editable, schema-validated, with
helpful error messages.
"""

from __future__ import annotations

import copy
from typing import Any

from . import schema


class ConfigError(ValueError):
    """Raised when a config document fails schema validation.

    ``errors`` is a list of human-readable messages, each with the offending
    dotted path and a short fix hint.
    """

    def __init__(self, errors: list[str], message: str | None = None):
        self.errors = list(errors)
        super().__init__(message or self.message())

    def message(self) -> str:
        if not self.errors:
            return "Invalid configuration."
        head = "Configuration is invalid:"
        return head + "\n" + "\n".join(f"  - {e}" for e in self.errors)


def _path(prefix: str, key: str) -> str:
    return f"{prefix}.{key}" if prefix else key


def _coerce_number(raw: Any) -> int | float:
    """Return a numeric value or raise ValueError with a friendly cause."""
    if isinstance(raw, bool):
        raise ValueError("expected a number, got a boolean")
    if isinstance(raw, (int, float)):
        return raw
    raise ValueError(f"expected a number, got {type(raw).__name__}")


def _norm_type(raw: Any) -> tuple[str, str | None]:
    """Normalize an effect-type name; returns (name, error_message)."""
    if not isinstance(raw, str):
        return "", f"expected a string effect type, got {type(raw).__name__}"
    name = raw.strip().lower()
    if name in schema.EFFECT_TYPES:
        return name, None
    name = schema.EFFECT_TYPE_ALIASES.get(name, name)
    if name in schema.EFFECT_TYPES:
        return name, None
    known = ", ".join(sorted(schema.EFFECT_TYPES))
    return "", f"unknown effect type {raw!r}; known types: {known}"


def _norm_axis(raw: Any) -> tuple[str, str | None]:
    if not isinstance(raw, str):
        return "", f"expected a string axis, got {type(raw).__name__}"
    axis = raw.strip().lower()
    if axis in ("x", "y", "xy"):
        return axis, None
    return "", f"axis must be one of 'x', 'y', 'xy'; got {raw!r}"


def _validate_field(field: str, raw: Any, default: Any, out: dict, prefix: str) -> list[str]:
    """Validate one known effect field, writing a normalized value into ``out``."""
    errors: list[str] = []
    p = _path(prefix, field)
    if field in ("type", "axis"):
        n, err = (_norm_type(raw) if field == "type" else _norm_axis(raw))
        if err:
            errors.append(f"{p}: {err}")
        else:
            out[field] = n
        return errors

    # Numeric fields.
    if isinstance(raw, bool):
        errors.append(f"{p}: expected a number, got a boolean")
        return errors
    try:
        num: int | float = _coerce_number(raw)
        nf = float(num) if isinstance(num, bool) or not isinstance(num, int) else num
    except ValueError as exc:
        errors.append(f"{p}: {exc}")
        return errors

    lo, hi = schema.RANGES.get(field, (float("-inf"), float("inf")))
    if not (lo <= nf <= hi):
        if field == "direction":
            errors.append(f"{p}: direction must be 0..359 degrees, got {nf}")
        elif field in ("duration_ms", "attack_ms", "fade_ms"):
            errors.append(f"{p}: must be in range {lo:.0f}..{hi:.0f}, got {nf}")
        else:
            errors.append(f"{p}: must be in range {lo}..{hi}, got {nf}")
        return errors

    # Coerce integral time/direction fields to int; keep magnitude as float.
    if field in ("duration_ms", "period", "attack_ms", "fade_ms", "direction"):
        out[field] = int(round(float(num)))
    else:
        out[field] = float(num)
    return errors


def _validate_envelope(raw: Any, prefix: str) -> tuple[dict | None, list[str]]:
    errors: list[str] = []
    if raw is None:
        return None, errors
    if not isinstance(raw, dict):
        errors.append(f"{prefix}: envelope must be an object/JSON, got {type(raw).__name__}")
        return None, errors
    p = f"{prefix}.envelope"
    allowed = {"attack_ms", "fade_ms", "attack_level", "fade_level"}
    for key in raw:
        if key not in allowed:
            errors.append(f"{p}: unknown envelope field {key!r}; expected one of {sorted(allowed)}")
    out: dict = {"attack_level": 0.0, "fade_level": 0.0}
    # Timing fields are required when an envelope is present (SDK needs them);
    # optional normalized levels default to 0.0.
    for req in ("attack_ms", "fade_ms"):
        if req not in raw:
            errors.append(f"{p}: missing required envelope field {req!r}")
            continue
        if isinstance(raw[req], bool):
            errors.append(f"{p}.{req}: expected a number, got a boolean")
            continue
        try:
            num = _coerce_number(raw[req])
        except ValueError as exc:
            errors.append(f"{p}.{req}: {exc}")
            continue
        los, his = schema.RANGES[req]
        if los <= float(num) <= his:
            out[req] = int(round(float(num)))
        else:
            errors.append(f"{p}.{req}: must be in range {los:.0f}..{his:.0f}, got {num}")
    for opt in ("attack_level", "fade_level"):
        if opt not in raw:
            continue
        sub_errors = _validate_field(opt, raw[opt], 0.0, {}, p)
        if sub_errors:
            errors.extend(sub_errors)
        else:
            out[opt] = float(_coerce_number(raw[opt]))
    if errors:
        return None, errors
    return out, errors


def _validate_effect(eid: str, raw: Any) -> tuple[dict | None, list[str]]:
    prefix = f"effects.{eid}"
    errors: list[str] = []
    if not isinstance(raw, dict):
        return None, [f"{prefix}: each effect must be an object, got {type(raw).__name__}"]
    allowed = set(schema.PER_EFFECT_DEFAULTS) | {"envelope"}
    for key in raw:
        if key not in allowed:
            errors.append(
                f"{prefix}: unknown field {key!r}; expected one of {sorted(allowed)}"
            )
    out: dict = copy.deepcopy(schema.PER_EFFECT_DEFAULTS)
    # enable/disable flag (FR-37) handled first so it is not coerced as numeric.
    if "enabled" in raw:
        if not isinstance(raw["enabled"], bool):
            errors.append(f"{prefix}.enabled: expected true or false, got {type(raw['enabled']).__name__}")
        else:
            out["enabled"] = raw["enabled"]
    for key, dfl in schema.PER_EFFECT_DEFAULTS.items():
        if key in ("enabled", "envelope"):
            continue
        if key in raw and key != "type":
            errors.extend(_validate_field(key, raw[key], dfl, out, prefix))
        elif key == "type" and "type" in raw:
            errors.extend(_validate_field("type", raw["type"], dfl, out, prefix))
    # envelope handled separately to allow None / omission.
    if "envelope" in raw:
        env, errs = _validate_envelope(raw["envelope"], prefix)
        if errs:
            errors.extend(errs)
        else:
            out["envelope"] = env
    if errors:
        return None, errors
    return out, errors


def validate(raw: Any) -> dict:
    """Validate a raw config structure and return a normalized, default-filled dict.

    Raises :class:`ConfigError` if the top-level shape is wrong or any field
    is out of range / unknown. Missing fields fall back to safe defaults.
    """
    errors: list[str] = []
    if not isinstance(raw, dict):
        raise ConfigError(
            [f"config root must be a JSON/YAML object, got {type(raw).__name__}"]
        )

    allowed_top = {"version", "gain", "telemetry_dir", "effects"}
    for key in raw:
        if key not in allowed_top:
            errors.append(
                f"{key}: unknown top-level key; expected one of {sorted(allowed_top)}"
            )

    # version
    if "version" in raw:
        if isinstance(raw["version"], bool) or not isinstance(raw["version"], int):
            errors.append("version: expected an integer")
        elif raw["version"] < 1:
            errors.append(f"version: must be >= 1, got {raw['version']}")
    out: dict = {
        "version": schema.DEFAULT_VERSION,
        # Seed with the full safe-default effect set; user entries overlay it,
        # so any event not mentioned falls back to a safe first-run default.
        "effects": copy.deepcopy(schema.DEFAULT_EFFECTS),
    }

    # gain (master)
    if "gain" in raw:
        g_errors = _validate_field("gain", raw["gain"], schema.DEFAULT_GAIN, {}, "gain")
        if g_errors:
            errors.extend(g_errors)
        else:
            out["gain"] = float(_coerce_number(raw["gain"]))
    else:
        out["gain"] = schema.DEFAULT_GAIN

    # telemetry_dir (free string; empty => ED default at resolve time)
    if "telemetry_dir" in raw:
        if not isinstance(raw["telemetry_dir"], str):
            errors.append(f"telemetry_dir: expected a string path, got {type(raw['telemetry_dir']).__name__}")
        else:
            out["telemetry_dir"] = raw["telemetry_dir"].strip()
    else:
        out["telemetry_dir"] = ""

    # effects
    effects_raw = raw.get("effects", {})
    if effects_raw is None:
        effects_raw = {}
    if not isinstance(effects_raw, dict):
        errors.append(
            f"effects: expected an object keyed by effect id, got {type(effects_raw).__name__}"
        )
    else:
        for eid, eraw in effects_raw.items():
            if not isinstance(eid, str) or not eid:
                errors.append("effects: effect ids must be non-empty strings")
                continue
            effect, errs = _validate_effect(eid, eraw)
            if errs:
                errors.extend(errs)
            else:
                out["effects"][eid] = effect

    if errors:
        raise ConfigError(errors)
    return out