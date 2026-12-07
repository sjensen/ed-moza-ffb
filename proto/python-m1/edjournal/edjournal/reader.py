"""High-level journal reader: tail -> parse -> emit (FR-9, FR-10, FR-14).

:class:`JournalReader` wires the tailer and the parser to the event bus.
It runs in either:

- ``run()`` blocking loop (call from a thread, drive with a stop event), or
- ``step()`` per-poll advance + ``read_while()`` convenience loop (used by
  tests and the CLI ``--once``/``--replay`` modes).

Malformed lines are parsed per line; failures are logged at WARNING and the
stream continues (FR-14).  Delivery is synchronous and ordered so downstream
consumers receive events in journal order with no reordering (NFR-3).
"""

from __future__ import annotations

import logging
from pathlib import Path
from typing import Callable, Optional

from .bus import JournalBus
from .models import JournalEvent
from .parser import JournalParseError, parse_line
from .tailer import JournalTailer, TailLine

log = logging.getLogger(__name__)

_Subscriber = Callable[[JournalEvent], None]


class JournalReader:
    """Tail a journal directory, parse lines, and emit events to a bus."""

    def __init__(self, log_dir=None, *, poll_interval: float = 0.25,
                 logger: Optional[logging.Logger] = None) -> None:
        """``log_dir`` may be a :class:`Path`, str, or ``None``.

        A directory must resolve; pass the telemetry directory directly or
        ensure the config/env override feeds it in (FR-8).
        """
        if not log_dir:
            raise ValueError("log_dir is required (pass the telemetry "
                             "directory or rely on the config/env override)")
        self.log_dir = Path(log_dir)
        self.bus = JournalBus()
        self._log = logger or log
        self._poll_interval = poll_interval
        self._tailer = JournalTailer(self.log_dir,
                                     poll_interval=poll_interval,
                                     logger=self._log)
        self._line_counter = 0

    # ------------------------------------------------------------------ #
    # subscription (delegated to the bus)
    # ------------------------------------------------------------------ #
    def subscribe(self, callback: _Subscriber) -> None:
        """Register a consumer that will receive every parsed event."""
        self.bus.subscribe(callback)

    # ------------------------------------------------------------------ #
    # running
    # ------------------------------------------------------------------ #
    def run(self, stop_event=None) -> None:
        """Block, tailing and emitting events until ``stop_event`` is set."""
        for tail in self._tailer.run(stop_event=stop_event):
            self._handle(tail)

    def step(self) -> int:
        """Advance the tail one poll step; returns events emitted this step.

        Unlike :meth:`run`, this never blocks on a full poll interval — it
        performs exactly one advancement and returns immediately.  Useful for
        tests and for embedding the reader in an external event loop.
        """
        emitted = 0
        for tail in self._tailer.step():
            if self._handle(tail):
                emitted += 1
        return emitted

    def read_while(self, should_stop: Callable[[], bool]) -> None:
        """Tail and emit until ``should_stop()`` returns truthy.

        Polls every ``poll_interval`` seconds, checking ``should_stop``
        between steps.  Used by tests and CLI ``--once``/``--replay``.
        """
        import time
        while not should_stop():
            if not self.step():
                # Nothing new this poll; honour the configured cadence rather
                # than busy-spinning.
                time.sleep(self._poll_interval)
        self._tailer.close()

    # ------------------------------------------------------------------ #
    # per-line handling
    # ------------------------------------------------------------------ #
    def _handle(self, tail: TailLine) -> bool:
        """Emit one tailed line; returns True if a valid event was emitted."""
        try:
            event = parse_line(tail.raw)
        except JournalParseError as exc:
            self._log.warning("skipping malformed journal line at %s: %s",
                              tail.source, exc)
            return False

        if tail.is_first_line:
            self._line_counter = 0
        self._line_counter += 1

        event = JournalEvent(
            event=event.event,
            entry=event.entry,
            timestamp=event.timestamp,
            source=str(tail.source),
            line_number=self._line_counter,
        )
        self.bus.emit(event)
        return True