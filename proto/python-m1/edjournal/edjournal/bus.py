"""Low-latency event bus.

A minimal pub/sub used to hand parsed events from the reader to any number
of consumers (FFB engine, CLI printer, etc.).  Subscribers are plain
callables; the bus passes exactly one :class:`JournalEvent` per call.
Delivery is synchronous and ordered: the reader emits in journal order.
Implementations may override :meth:`deliver` to move work to another thread.
"""

from __future__ import annotations

import logging
from typing import Callable, List, Protocol

from .models import JournalEvent

log = logging.getLogger(__name__)


class JournalSubscriber(Protocol):
    """A consumer of parsed journal events."""

    def on_journal_event(self, event: JournalEvent) -> None: ...  # pragma: no cover


_Subscriber = Callable[[JournalEvent], None]


class JournalBus:
    """Thread-safe-ish ordered pub/sub for journal events."""

    def __init__(self) -> None:
        self._subscribers: List[_Subscriber] = []

    def subscribe(self, callback: _Subscriber) -> None:
        """Register a callable to receive every parsed event."""
        if not callable(callback):
            raise TypeError("subscriber must be callable")
        if callback not in self._subscribers:
            self._subscribers.append(callback)

    def unsubscribe(self, callback: _Subscriber) -> bool:
        """Remove a subscriber; returns True if it was registered."""
        try:
            self._subscribers.remove(callback)
            return True
        except ValueError:
            return False

    def emit(self, event: JournalEvent) -> None:
        """Deliver an event to every subscriber, in registration order.

        A subscriber that raises is caught and logged so one bad consumer
        cannot halt the telemetry reader (NFR-3).
        """
        for cb in list(self._subscribers):
            try:
                cb(event)
            except Exception:  # noqa: BLE001 - a consumer bug must not kill the reader
                log.exception("journal subscriber %r failed on %s",
                              getattr(cb, "__name__", cb), event.event)

    def clear(self) -> None:
        self._subscribers.clear()

    def __len__(self) -> int:
        return len(self._subscribers)