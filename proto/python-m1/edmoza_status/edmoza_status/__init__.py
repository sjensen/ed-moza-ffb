"""ED-MOZA Bridge — Status.json monitor (M1-T2).

Exposes the canonical flag registry, the Status.json monitor, and the
state-transition event types. Stdlib only; no hardware required (FR-15).
"""

from .flags import FLAGS, FLAG_BY_BIT, FLAG_BY_NAME, FLAG_NAMES, flag_bits
from .monitor import (
    FlagTransition,
    StatusMonitor,
    StatusParseError,
    StatusSnapshot,
    parse_status,
)

__all__ = [
    "FLAGS",
    "FLAG_BY_BIT",
    "FLAG_BY_NAME",
    "FLAG_NAMES",
    "flag_bits",
    "parse_status",
    "StatusMonitor",
    "StatusSnapshot",
    "FlagTransition",
    "StatusParseError",
]

__version__ = "0.1.0"