"""Canonical Status.json flag registry.

Defines the 21 discrete flag bits this bridge tracks (PRD §9.1). The bit
ordering and names are the single source of truth shared by the monitor,
the diffing logic and any downstream FFB mapping code.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Dict, Optional, Tuple


@dataclass(frozen=True)
class FlagSpec:
    """A single tracked bit within Status.json's ``Flags`` integer."""

    bit: int
    name: str


# Bit-ordered, matching PRD §9.1 exactly. Index in the tuple == bit number
# only by construction, so we keep ``bit`` explicit and derive lookups from it.
FLAGS: Tuple[FlagSpec, ...] = (
    FlagSpec(0, "Docked"),
    FlagSpec(1, "Landed"),
    FlagSpec(2, "Gear"),
    FlagSpec(3, "Shields"),
    FlagSpec(4, "Supercruise"),
    FlagSpec(5, "FlightAssist"),
    FlagSpec(6, "Hardpoints"),
    FlagSpec(7, "Winging"),
    FlagSpec(8, "Lights"),
    FlagSpec(9, "CargoScoop"),
    FlagSpec(10, "SilentRunning"),
    FlagSpec(11, "Scooping"),
    FlagSpec(12, "SrvHandbrake"),
    FlagSpec(13, "SrvTurret"),
    FlagSpec(14, "SrvNearShip"),
    FlagSpec(15, "SrvDriveAssist"),
    FlagSpec(16, "MassLocked"),
    FlagSpec(17, "FsdCharging"),
    FlagSpec(18, "FsdCooldown"),
    FlagSpec(19, "LowFuel"),
    FlagSpec(20, "Overheating"),
)

FLAG_BY_BIT: Dict[int, str] = {spec.bit: spec.name for spec in FLAGS}
FLAG_BY_NAME: Dict[str, int] = {spec.name: spec.bit for spec in FLAGS}

#: Tuple of flag names in canonical bit order (used for deterministic diffing).
FLAG_NAMES: Tuple[str, ...] = tuple(spec.name for spec in FLAGS)


def flag_bits(flags: int) -> Dict[str, bool]:
    """Expand an integer Flags bitfield into a ``{name: bool}`` map.

    Only the tracked 21 bits are represented. Bits outside the tracked set
    (e.g. ``Flags2`` or reserved bits) are ignored.
    """
    return {name: bool(flags & (1 << bit)) for bit, name in FLAG_BY_BIT.items()}


def flag_name_for_bit(bit: int) -> Optional[str]:
    """Return the canonical name for a bit index, or None if untracked."""
    return FLAG_BY_BIT.get(bit)