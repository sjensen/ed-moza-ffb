"""CLI entry point (``python -m edjournal``).

Provides:

- ``python -m edjournal --dir <telemetry-or-fixture-dir>``: tail forever,
  printing each parsed event as JSON.
- ``python -m edjournal --dir <dir> --once``: tail the directory for a single
  poll window (reads whatever is already present) then exit.
- ``python -m edjournal --dir <dir> --replay-fixture``: replay a static
  fixture file (a single journal file with mixed valid/malformed lines)
  without waiting for appends, used by the acceptance tests and demos.

``--dir`` maps to FR-8 telemetry-directory override.  When omitted the reader
requires a resolvable default/override (see :mod:`edjournal.locate`).
"""

from __future__ import annotations

import argparse
import json
import logging
import sys
import time
from pathlib import Path

from .models import JournalEvent
from .parser import parse_line_iter
from .reader import JournalReader


def _on_event(event: JournalEvent) -> None:
    out = {"event": event.event, "timestamp": event.timestamp}
    if len(event.entry) > 1:
        out["data"] = {k: v for k, v in event.entry.items() if k != "event"}
    print(json.dumps(out, ensure_ascii=False, sort_keys=True), flush=True)


def _replay_fixture(path: Path) -> int:
    """Replay a single static journal file, printing parsed events."""
    text = path.read_text(encoding="utf-8", errors="replace")
    count = 0
    for event in parse_line_iter(text, source=str(path)):
        _on_event(event)
        count += 1
    print(f"# replayed {count} valid events from {path}", file=sys.stderr)
    return 0


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(prog="edjournal",
                                description="Tail ED journal and emit events")
    p.add_argument("--dir", help="telemetry/fixture directory (FR-8 override)")
    p.add_argument("--once", action="store_true",
                   help="read current journal content once, then exit")
    p.add_argument("--replay-fixture", metavar="FILE",
                   help="replay a static journal file and exit")
    p.add_argument("--poll-interval", type=float, default=0.25,
                   help="tail poll interval in seconds (default 0.25)")
    p.add_argument("--poll-seconds", type=float, default=2.0,
                   help="how many seconds the --once window lasts")
    p.add_argument("-v", "--verbose", action="store_true",
                   help="enable DEBUG logging to stderr")
    return p


def main(argv=None) -> int:
    args = build_parser().parse_args(argv)

    logging.basicConfig(
        level=logging.DEBUG if args.verbose else logging.INFO,
        format="%(asctime)s %(levelname)s %(name)s: %(message)s",
    )

    if args.replay_fixture:
        return _replay_fixture(Path(args.replay_fixture))

    from .locate import resolve_telemetry_dir

    if not args.dir and not resolve_telemetry_dir():
        print("no telemetry directory configured; pass --dir "
              "(or set EDMOZA_TELEMETRY_DIR)", file=sys.stderr)
        return 2

    reader = JournalReader(args.dir, poll_interval=args.poll_interval)
    reader.subscribe(_on_event)

    if args.once:
        deadline = time.monotonic() + args.poll_seconds
        reader.read_while(lambda: time.monotonic() >= deadline)
    else:
        try:
            reader.run(stop_event=None)
        except KeyboardInterrupt:
            print("interrupted", file=sys.stderr)
    return 0


if __name__ == "__main__":  # pragma: no cover
    raise SystemExit(main())