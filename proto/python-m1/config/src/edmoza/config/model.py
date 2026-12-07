"""Typed config model.

Post-validation representation. Fields mirror the validated config document
so the FFB engine (M2/M3) can consume them directly. Also carries two small
helpers required by FR-36..FR-39:

* ``resolved_magnitude()`` applies the master gain to an effect magnitude.
* ``native_magnitude()`` converts the normalized magnitude into the SDK
  integer range (0..10000) documented in :mod:`schema`.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Optional

from . import schema


@dataclass(frozen=True)
class Envelope:
    attack_ms: int = 0
    fade_ms: int = 0
    attack_level: float = 0.0
    fade_level: float = 0.0

    def to_native(self) -> dict:
        """Return SDK-shaped envelope params (MainCtrl_FfbEnvelope)."""
        return {
            "attackTime": self.attack_ms,
            "fadeTime": self.fade_ms,
            "attackLevel": schema.to_native(self.attack_level),
            "fadeLevel": schema.to_native(self.fade_level),
        }


@dataclass(frozen=True)
class Effect:
    enabled: bool = True
    type: str = "sine"
    magnitude: float = 0.30
    duration_ms: int = 250
    axis: str = "xy"
    direction: int = 0
    period: int = 200
    envelope: Optional[Envelope] = None

    @property
    def sdk_type_code(self) -> int:
        return schema.EFFECT_TYPES[self.type]

    @property
    def is_continuous(self) -> bool:
        """True when the effect runs until a release condition (duration 0)."""
        return self.duration_ms == 0

    def resolved_magnitude(self, gain: float) -> float:
        """Apply the master gain to this effect's magnitude (FR-36)."""
        g = max(0.0, min(1.0, gain))
        return max(0.0, min(1.0, self.magnitude * g))

    def native_magnitude(self, gain: float) -> int:
        """SDK-native magnitude for this effect at the given master gain (FR-39)."""
        return schema.to_native(self.resolved_magnitude(gain))


@dataclass(frozen=True)
class Config:
    version: int = schema.DEFAULT_VERSION
    gain: float = schema.DEFAULT_GAIN
    telemetry_dir: str = ""
    effects: dict[str, Effect] = field(default_factory=dict)

    def effect(self, eid: str) -> Effect | None:
        return self.effects.get(eid)

    def playable_effects(self) -> dict[str, Effect]:
        """Effects that are enabled and map to a journal/flag event (FR-37)."""
        return {k: v for k, v in self.effects.items() if v is not None and v.enabled}


def from_dict(d: dict) -> Config:
    """Build a :class:`Config` from a validated dict (see validate.validate)."""
    effects: dict[str, Effect] = {}
    for eid, raw in d.get("effects", {}).items():
        env = raw.get("envelope")
        envelope = (
            Envelope(
                attack_ms=env.get("attack_ms", 0),
                fade_ms=env.get("fade_ms", 0),
                attack_level=env.get("attack_level", 0.0),
                fade_level=env.get("fade_level", 0.0),
            )
            if env
            else None
        )
        effects[eid] = Effect(
            enabled=bool(raw.get("enabled", True)),
            type=raw.get("type", "sine"),
            magnitude=float(raw.get("magnitude", 0.30)),
            duration_ms=int(raw.get("duration_ms", 250)),
            axis=raw.get("axis", "xy"),
            direction=int(raw.get("direction", 0)),
            period=int(raw.get("period", 200)),
            envelope=envelope,
        )
    return Config(
        version=int(d.get("version", schema.DEFAULT_VERSION)),
        gain=float(d.get("gain", schema.DEFAULT_GAIN)),
        telemetry_dir=d.get("telemetry_dir", ""),
        effects=effects,
    )