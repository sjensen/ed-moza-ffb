"""Parser for individual journal lines.

A journal line is a single JSON object with an ``event`` field.  Lines that
are blank, not valid JSON, not objects, or missing a valid ``event`` field
are considered malformed and raise :class:`JournalParseError`.  Callers
(tailer/reader) are expected to catch this, log a warning, and continue;
parsing one bad line never aborts the stream.  This implements FR-14.
"""

from __future__ import annotations

import json
from typing import Dict, Iterator, Optional

from .models import JournalEvent


class JournalParseError(ValueError):
    """Raised when a single journal line cannot be parsed into an event."""


def parse_line(raw: str) -> JournalEvent:
    """Parse a single non-empty journal line into a :class:`JournalEvent`.

    Raises:
        JournalParseError: if the line is malformed (blank, non-JSON,
            non-object, or missing/invalid ``event`` field).
    """
    line = raw.rstrip("\r\n")
    if not line or not line.strip():
        raise JournalParseError("empty line")

    try:
        obj = json.loads(line)
    except json.JSONDecodeError as exc:
        raise JournalParseError(f"invalid JSON: {exc.msg}") from exc

    if not isinstance(obj, dict):
        raise JournalParseError(
            f"journal line is a {type(obj).__name__}, expected object"
        )

    event = obj.get("event")
    if not isinstance(event, str) or not event:
        raise JournalParseError("missing or invalid 'event' field")

    timestamp = obj.get("timestamp")
    return JournalEvent(
        event=event,
        entry=obj,
        timestamp=timestamp if isinstance(timestamp, str) else None,
    )


def parse_line_iter(
    raw: str,
    source: Optional[str] = None,
    start_line: int = 1,
) -> Iterator[JournalEvent]:
    """Parse a multi-line string (or text block) into a stream of events.

    Malformed lines are skipped silently by this helper; pass ``raw`` from
    a file chunk when you want per-line tolerance with line numbers.  Useful
    for fixture replay in tests and for the CLI ``--replay`` mode.
    """
    for i, line in enumerate(raw.splitlines(), start=start_line):
        try:
            event = parse_line(line)
        except JournalParseError:
            continue
        event = JournalEvent(
            event=event.event,
            entry=event.entry,
            timestamp=event.timestamp,
            source=source,
            line_number=i,
        )
        yield event


def dict_to_event(obj: Dict, *, source: Optional[str] = None,
                  line_number: Optional[int] = None) -> JournalEvent:
    """Wrap an already-parsed dict as a :class:`JournalEvent`.

    This is a convenience for callers (e.g. tests, the reader) that already
    have a JSON object and simply need the model wrapper.  It does not
    validate the object; use :func:`parse_line` for validation.
    """
    event = obj.get("event")
    return JournalEvent(
        event=event if isinstance(event, str) else "?",
        entry=obj,
        timestamp=obj.get("timestamp"),
        source=source,
        line_number=line_number,
    )