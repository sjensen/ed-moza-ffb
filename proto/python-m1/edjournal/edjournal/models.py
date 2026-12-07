"""Data model for parsed ED journal events.

Any consumer (the FFB engine, a CLI printer, a logger) receives these
objects.  They are intentionally lightweight and frozen so they can be
shared across threads safely.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Any, Dict, Optional


@dataclass(frozen=True)
class JournalEvent:
    """A single parsed journal entry.

    Attributes:
        event: The ``event`` field (e.g. ``"FSDJump"``).  Always a non-empty
            string for successfully parsed entries.
        timestamp: The optional ``timestamp`` field (ISO-8601 string as the
            game writes it), or ``None`` if absent.
        entry: The complete raw JSON dictionary as parsed from the line.
            Includes all game-supplied fields in addition to ``event``.
        source: Path to the journal file the line came from, or ``None``.
        line_number: 1-based line index within its source file, or ``None``.
    """

    event: str
    entry: Dict[str, Any]
    timestamp: Optional[str] = None
    source: Optional[str] = None
    line_number: Optional[int] = None