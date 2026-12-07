"""Status.json monitor.

Watches Elite Dangerous' ``Status.json`` file (default location per FR-7, but
overridable via ``path``/config per FR-8), polls it ~1 Hz (FR-11), parses the
``Flags`` bitfield plus numeric fields (FR-12) and emits ON/OFF state
transitions for the tracked flags (FR-13).

Design notes
------------
* **Polling, not inotify.** The production target is Windows and the PRD calls
  for ~1 Hz polling (section 8.2). We therefore detect writes by comparing a
  ``(mtime_ns, size)`` fingerprint on each poll tick, which keeps the module
  dependency-free and cross-platform.
* **Trace-write tolerance (FR-14).** ED rewrites ``Status.json`` in place and the
  file can be observed transiently empty, truncated or malformed. An invalid
  read is *never* applied: we skip it, log a warning and keep the previous
  snapshot, forcing a re-read on the next tick so we recover as soon as the file
  is valid again. This guarantees we only ever diff two internally-consistent
  snapshots, so we can never emit a spurious transition from a torn write.
* **Baseline establishment.** The first *valid* read just records the baseline
  state and emits nothing (there is no prior state to diff against). Only
  subsequent reads produce transitions.
* No hardware, no network, stdlib only (NFR-7, FR-15).
"""

from __future__ import annotations

import json
import logging
import threading
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable, Dict, Iterable, List, Optional, Tuple

from .flags import FLAG_NAMES, flag_bits

log = logging.getLogger(__name__)

#: Callback signatures.
TransitionCallback = Callable[["FlagTransition"], None]
WriteCallback = Callable[[Path, "StatusSnapshot"], None]

#: Keys ignored when classifying a field as a "numeric" scalar. Flags/Flags2 are
#: bitfields handled separately; the rest are metadata strings.
_IGNORED_SCALAR_KEYS = {
    "timestamp",
    "event",
    "Flags",
    "Flags2",
}


class StatusParseError(ValueError):
    """Raised when Status.json content cannot be parsed into a usable snapshot."""


@dataclass
class StatusSnapshot:
    """A fully-parsed, internally-consistent view of Status.json at one moment."""

    flags: Dict[str, bool] = field(default_factory=dict)
    raw: Dict[str, object] = field(default_factory=dict)
    read_at: float = field(default_factory=time.time)
    file_mtime_ns: int = 0
    file_size: int = 0

    # --- Numeric / scalar convenience accessors (OQ-2 forward-compat) ---------
    @property
    def fuel_main(self) -> Optional[float]:
        return self._nested("Fuel", "FuelMain")

    @property
    def fuel_reservoir(self) -> Optional[float]:
        return self._nested("Fuel", "FuelReservoir")

    @property
    def cargo(self) -> int:
        return int(self.raw.get("Cargo", 0) or 0)

    @property
    def altitude(self) -> Optional[float]:
        return self._scalar_float("Altitude")

    @property
    def latitude(self) -> Optional[float]:
        return self._scalar_float("Latitude")

    @property
    def longitude(self) -> Optional[float]:
        return self._scalar_float("Longitude")

    @property
    def heading(self) -> Optional[int]:
        v = self.raw.get("Heading")
        return int(v) if isinstance(v, (int, float)) else None

    @property
    def pips(self) -> List[int]:
        v = self.raw.get("Pips")
        if isinstance(v, list):
            return [int(x) for x in v if isinstance(x, (int, float))]
        return []

    @property
    def legal_state(self) -> str:
        return str(self.raw.get("LegalState", ""))

    @property
    def body_name(self) -> Optional[str]:
        v = self.raw.get("BodyName")
        return str(v) if v else None

    # --- Helpers -------------------------------------------------------------
    def _nested(self, *keys: str) -> Optional[float]:
        cur: object = self.raw
        for key in keys:
            if not isinstance(cur, dict) or key not in cur:
                return None
            cur = cur[key]
        return float(cur) if isinstance(cur, (int, float)) else None

    def _scalar_float(self, key: str) -> Optional[float]:
        v = self.raw.get(key)
        return float(v) if isinstance(v, (int, float)) else None

    def numeric_fields(self) -> Dict[str, object]:
        """Return the top-level numeric scalar fields other than Flags."""
        return {
            key: value
            for key, value in self.raw.items()
            if key not in _IGNORED_SCALAR_KEYS
            and isinstance(value, (int, float))
            and not isinstance(value, bool)
        }


@dataclass(frozen=True)
class FlagTransition:
    """A single ON/OFF state-transition event for one tracked flag (FR-13)."""

    flag: str
    on: bool
    previous: bool
    read_at: float
    snapshot: "StatusSnapshot"

    @property
    def name(self) -> str:
        """Canonical event name, e.g. ``Overheating:ON`` / ``Overheating:OFF``."""
        return f"{self.flag}:{'ON' if self.on else 'OFF'}"


def parse_status(text: str) -> Tuple[Dict[str, bool], Dict[str, object]]:
    """Parse raw Status.json text into ``(flags_map, raw_fields)``.

    Raises :class:`StatusParseError` if the payload is malformed or missing the
    ``Flags`` integer field. A missing ``Flags`` (or a non-``int`` value) is
    treated as unusable so callers can skip torn/malformed writes.
    """
    assert isinstance(text, str), "status text must be a str"
    try:
        raw = json.loads(text)
    except json.JSONDecodeError as exc:
        raise StatusParseError(f"invalid JSON: {exc}") from exc

    if not isinstance(raw, dict):
        raise StatusParseError("status root is not a JSON object")

    raw_flags = raw.get("Flags")
    if isinstance(raw_flags, bool) or not isinstance(raw_flags, int):
        raise StatusParseError("missing or non-integer 'Flags' field")

    return flag_bits(int(raw_flags)), raw


class StatusMonitor:
    """Polls a Status.json file and emits flag state-transition events.

    Usage::

        monitor = StatusMonitor(path, on_transition=cb)
        monitor.start()   # background thread, ~1 Hz
        ...
        monitor.stop()

    For synchronous/testing use (and to avoid threads), call :meth:`poll_once`
    directly.
    """

    def __init__(
        self,
        path: str,
        poll_interval: float = 1.0,
        on_transition: Optional[TransitionCallback] = None,
        on_write: Optional[WriteCallback] = None,
        establish_baseline_silently: bool = True,
    ) -> None:
        if poll_interval <= 0:
            raise ValueError("poll_interval must be > 0")
        self.path = Path(path)
        self.poll_interval = poll_interval
        self.establish_baseline_silently = establish_baseline_silently

        self._transition_callbacks: List[TransitionCallback] = []
        self._write_callbacks: List[WriteCallback] = []
        if on_transition is not None:
            self._transition_callbacks.append(on_transition)
        if on_write is not None:
            self._write_callbacks.append(on_write)

        # Fingerprint of the last stat we successfully acted on.
        self._last_fingerprint: Optional[Tuple[int, int]] = None
        # True while we have a pending valid read to satisfy (e.g. file was
        # absent or torn on the last attempt); forces a re-read regardless of mtime.
        self._needs_reread = False
        self._snapshot: Optional[StatusSnapshot] = None
        self._baseline_established = False

        self._thread: Optional[threading.Thread] = None
        self._stop_event = threading.Event()

    # ------------------------------------------------------------------ public
    @property
    def snapshot(self) -> Optional[StatusSnapshot]:
        """The most recent valid snapshot, or None before the first valid read."""
        return self._snapshot

    def on_transition(self, callback: TransitionCallback) -> None:
        """Register a callback invoked with each :class:`FlagTransition`."""
        self._transition_callbacks.append(callback)

    def on_write(self, callback: WriteCallback) -> None:
        """Register a callback invoked when the file is observed to change."""
        self._write_callbacks.append(callback)

    def start(self) -> None:
        """Begin polling on a daemon background thread."""
        if self._thread is not None and self._thread.is_alive():
            return
        self._stop_event.clear()
        self._thread = threading.Thread(
            target=self._run_loop, name="edmoza-status-monitor", daemon=True
        )
        self._thread.start()

    def stop(self, timeout: float = 5.0) -> None:
        """Stop the polling thread and wait for it to exit."""
        self._stop_event.set()
        if self._thread is not None and self._thread.is_alive():
            self._thread.join(timeout=timeout)
        self._thread = None

    def poll_once(self) -> List[FlagTransition]:
        """Perform a single poll cycle: detect a write, re-parse, diff flags.

        Returns the list of :class:`FlagTransition` events emitted (possibly
        empty). Side-effect free on the monitor's own state beyond updating the
        last-read snapshot and calling registered callbacks.
        """
        transitions: List[FlagTransition] = []
        stat = self._stat()

        if stat is None:
            # File absent right now. Don't touch the snapshot; ask to re-read
            # whenever it shows back up so recovery is immediate.
            self._needs_reread = True
            self._last_fingerprint = None
            return transitions

        fingerprint = (stat.st_mtime_ns, stat.st_size)
        changed = fingerprint != self._last_fingerprint
        if not changed and not self._needs_reread:
            # No write observed since the last read, and nothing pending.
            return transitions

        # We observed a write (or owe a re-read). Take ownership of the new
        # fingerprint only once we successfully parse from it, so a torn write
        # that we skipped doesn't mask a later identical-sized update.
        try:
            text = self.path.read_text(encoding="utf-8", errors="replace")
        except OSError as exc:
            # File vanished mid-read (another race window) — same treatment.
            log.debug("Status.json unreadable during poll: %s", exc)
            self._needs_reread = True
            self._last_fingerprint = None
            return transitions

        try:
            flags, raw = parse_status(text)
        except StatusParseError as exc:
            # Trace (torn) write: keep the previous snapshot, force a re-read,
            # warn per FR-14.
            log.warning("Skipping invalid Status.json read: %s", exc)
            self._needs_reread = True
            return transitions

        # Valid read — clear the pending flag and record the fingerprint.
        self._needs_reread = False
        self._last_fingerprint = fingerprint

        previous_flags = self._snapshot.flags if self._snapshot is not None else None
        snapshot = StatusSnapshot(
            flags=flags,
            raw=raw,
            read_at=time.time(),
            file_mtime_ns=stat.st_mtime_ns,
            file_size=stat.st_size,
        )
        self._snapshot = snapshot

        # Write-detection notification (FR-11).
        for cb in list(self._write_callbacks):
            try:
                cb(self.path, snapshot)
            except Exception:  # noqa: BLE001 - callback isolation
                log.exception("on_write callback raised")

        # Diff against the previous valid snapshot (FR-13).
        if previous_flags is None:
            if not self.establish_baseline_silently:
                transitions = self._baseline_transitions(snapshot)
        else:
            transitions = self._diff(previous_flags, snapshot)

        for tr in transitions:
            for cb in list(self._transition_callbacks):
                try:
                    cb(tr)
                except Exception:  # noqa: BLE001 - callback isolation
                    log.exception("on_transition callback raised")
        return transitions

    # ---------------------------------------------------------------- internals
    def _stat(self):
        try:
            return self.path.stat()
        except FileNotFoundError:
            return None
        except OSError:
            return None

    def _diff(self, previous: Dict[str, bool], snapshot: StatusSnapshot) -> List[FlagTransition]:
        current = snapshot.flags
        transitions: List[FlagTransition] = []
        for name in FLAG_NAMES:
            new_state = bool(current.get(name, False))
            old_state = bool(previous.get(name, False))
            if new_state != old_state:
                transitions.append(
                    FlagTransition(
                        flag=name,
                        on=new_state,
                        previous=old_state,
                        read_at=snapshot.read_at,
                        snapshot=snapshot,
                    )
                )
        return transitions

    def _baseline_transitions(self, snapshot: StatusSnapshot) -> List[FlagTransition]:
        """Emit ON transitions for every flag already set in the baseline."""
        now = snapshot.read_at
        return [
            FlagTransition(
                flag=name,
                on=True,
                previous=False,
                read_at=now,
                snapshot=snapshot,
            )
            for name in FLAG_NAMES
            if snapshot.flags.get(name, False)
        ]

    def _run_loop(self) -> None:
        while not self._stop_event.is_set():
            try:
                self.poll_once()
            except Exception:  # noqa: BLE001 - keep the loop alive
                log.exception("Unhandled error in status poll loop")
            self._stop_event.wait(self.poll_interval)