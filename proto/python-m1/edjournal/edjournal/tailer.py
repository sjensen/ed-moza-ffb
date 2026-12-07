"""Tail the active Elite Dangerous journal file and follow rotation.

Elite Dangerous writes a fresh ``Journal.<timestamp>.log`` per game session
and rotates to a new file when a new session starts.  This tailer:

- finds the active (newest) ``Journal*.log`` in a directory,
- streams appended lines as they are written (low latency),
- follows rotation to a newly-created session file, reading it from offset 0,
- recovers if the active file is truncated/recreated (offset reset),
- never treats a missing/leftover directory as fatal (ED may not be running).

It is a generator: consume :meth:`JournalTailer.run` and receive
:class:`TailLine` items.  Rotation boundaries are exposed on the first line
of the new file so the reader can log/reset appropriately.
"""

from __future__ import annotations

import io
import logging
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Iterator, Optional

log = logging.getLogger(__name__)


@dataclass
class TailLine:
    """One raw journal line streamed by the tailer.

    Attributes:
        source: Path of the journal file the line came from.
        raw: The raw line text (trailing newline stripped).
        is_first_line: True for the first line of a newly-followed file.
        rotated: True if this file superseded a previously-followed one (a
            rotation to a new session).
    """

    source: Path
    raw: str
    is_first_line: bool = False
    rotated: bool = False


class JournalTailer:
    """Monitor a directory for ED journal appends and rotation."""

    _GLOB = "Journal*.log"
    _READ_CHUNK = 65536

    def __init__(self, log_dir, *, poll_interval: float = 0.25,
                 logger: Optional[logging.Logger] = None) -> None:
        self.log_dir = Path(log_dir)
        if poll_interval <= 0:
            raise ValueError(f"poll_interval must be > 0, got {poll_interval}")
        self.poll_interval = poll_interval
        self._log = logger or log

        self._fh: Optional[io.TextIOWrapper] = None
        self._fh_path: Optional[Path] = None
        self._offset = 0
        self._buffer = ""
        self._first_pending = False
        self._last_mtime: Optional[float] = None

    # ------------------------------------------------------------------ #
    # lifecycle / introspection
    # ------------------------------------------------------------------ #
    def step(self) -> list:
        """Perform a single poll step and return any complete lines.

        This is the non-blocking, test-friendly entry point: it advances the
        tail once (or sleeps-like nothing) and returns the buffered-ahead
        :class:`TailLine` objects for exactly that step.  Useful for driving
        the reader from an external loop and for tests.
        """
        if self._advance():
            return list(self._drain())
        return []

    @property
    def current_source(self) -> Optional[Path]:
        """The journal file currently being followed, if any."""
        return self._fh_path

    def close(self) -> None:
        if self._fh is not None:
            try:
                self._fh.close()
            except OSError:
                pass
            self._fh = None
        self._fh_path = None
        self._offset = 0
        self._buffer = ""
        self._last_mtime = None

    def _active_file(self) -> Optional[Path]:
        """Return the newest matching journal file, or ``None``."""
        try:
            matches = [p for p in self.log_dir.glob(self._GLOB) if p.is_file()]
        except OSError as exc:  # directory disappeared
            self._log.debug("cannot glob %s: %s", self.log_dir, exc)
            return None
        if not matches:
            return None
        # Newest session wins: compare by modification time, then name so
        # same-second session files still resolve deterministically.
        matches.sort(key=lambda p: (self._mtime(p), p.name), reverse=True)
        return matches[0]

    @staticmethod
    def _mtime(p: Path) -> float:
        try:
            return p.stat().st_mtime
        except OSError:
            return 0.0

    # ------------------------------------------------------------------ #
    # the tail loop
    # ------------------------------------------------------------------ #
    def run(self, stop_event=None) -> Iterator[TailLine]:
        """Yield journal lines indefinitely until ``stop_event`` is set.

        ``stop_event`` is any object exposing ``is_set()`` (e.g.
        :class:`threading.Event`).  If ``None``, the loop runs forever.
        Closing the generator (GeneratorExit) is handled cleanly.
        """
        try:
            while stop_event is None or not stop_event.is_set():
                if self._advance():
                    for tail in self._drain():
                        yield tail
                else:
                    time.sleep(self.poll_interval)
        finally:
            self.close()

    def _advance(self) -> bool:
        """Advance the tail by one poll step.

        Returns True if buffered lines should be drained afterwards.
        """
        active = self._active_file()

        if active is None:
            # ED not running / no journal yet.
            if self._fh is not None:
                self._log.info("journal file gone; waiting for a new session")
                self.close()
            return False

        if self._fh is None:
            self._open(active, is_rotation=False, start_from=0)
            return True

        if self._fh_path != active:
            self._log.info("journal rotated: %s -> %s", self._fh_path, active)
            self._open(active, is_rotation=True, start_from=0)
            return True

        # Same file: read appended bytes.
        try:
            st = active.stat()
        except OSError:
            return False
        size, mtime = st.st_size, st.st_mtime

        if size < self._offset or (size == self._offset and self._rewritten(mtime)):
            # File was truncated/recreated in place (either shrunk below our
            # read position, or rewritten to the same length with a newer
            # mtime).  Restart from offset 0.
            self._log.warning("journal reset detected (%d bytes, mtime %s); "
                              "restarting: %s", size, mtime, active)
            self._open(active, is_rotation=False, start_from=0)
            return True

        if size > self._offset:
            self._last_mtime = mtime
            return True

        # Caught up: remember the current mtime so an unused re-touch or a
        # same-size rewrite can be distinguished from idle.
        self._last_mtime = mtime
        return False

    def _rewritten(self, mtime: float) -> bool:
        """True if the file's mtime differs from when we last read it."""
        return self._last_mtime is not None and mtime != self._last_mtime

    def _open(self, path: Path, *, is_rotation: bool, start_from: int) -> None:
        self.close()
        try:
            fh = io.open(path, "r", encoding="utf-8", errors="replace",
                         newline="")
            if start_from:
                fh.seek(start_from)
        except OSError as exc:
            self._log.warning("cannot open journal %s: %s", path, exc)
            return
        self._fh = fh
        self._fh_path = path
        self._offset = start_from
        self._buffer = ""
        self._first_pending = True
        self._rotation = is_rotation
        try:
            self._last_mtime = path.stat().st_mtime
        except OSError:
            self._last_mtime = None

    def _drain(self) -> Iterator[TailLine]:
        """Yield buffered-ahead complete lines from the current file."""
        rotated = bool(getattr(self, "_rotation", False))
        self._rotation = False

        while self._fh is not None:
            try:
                chunk = self._fh.read(self._READ_CHUNK)
            except OSError as exc:
                self._log.warning("read error on %s: %s; retrying", self._fh_path, exc)
                break
            if not chunk:
                break
            self._offset += len(chunk)
            self._buffer += chunk

            while self._buffer:
                consumed = self._take_line(self._buffer)
                if consumed is None:
                    break  # incomplete trailing line; wait for more data
                line, rest = consumed
                self._buffer = rest
                first = self._first_pending
                self._first_pending = False
                yield TailLine(
                    source=self._fh_path,
                    raw=line,
                    is_first_line=first,
                    rotated=rotated,
                )
                rotated = False

    @staticmethod
    def _take_line(buf: str):
        """Split one complete line (LF or CRLF) from ``buf``, or None."""
        for i, ch in enumerate(buf):
            if ch == "\n":
                return buf[:i], buf[i + 1:]
            if ch == "\r":
                if buf[i + 1:i + 2] == "\n":
                    return buf[:i], buf[i + 2:]
                return buf[:i], buf[i + 1:]
        return None