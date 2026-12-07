"""CLI: monitor Status.json and print parsed state + flag transitions.

Run from the repositoy root::

    python -m edmoza_status.cli --path /path/to/Status.json [--interval 1.0]
    python -m edmoza_status.cli --path ... --once

Prints the resolved baseline snapshot (flags + numeric fields) and then one
line per observed transition, e.g.::

    [2026-09-22T21:00:01] Overheating:ON   (bit 20, was OFF)
"""

from __future__ import annotations

import argparse
import datetime as _dt
import sys
import time

from .monitor import StatusMonitor


def _iso(ts: float) -> str:
    return _dt.datetime.fromtimestamp(ts, tz=_dt.timezone.utc).astimezone().strftime(
        "%Y-%m-%dT%H:%M:%S"
    )


def _print_transition(tr) -> None:
    arrow = "ON " if tr.on else "OFF"
    print(f"[{_iso(tr.read_at)}] {tr.flag}:{arrow.strip()}  (bit {_bit(tr.flag)}, was {'ON' if tr.previous else 'OFF'})")


def _bit(name: str) -> int:
    from .flags import FLAG_BY_NAME

    return FLAG_BY_NAME[name]


def _print_snapshot(snapshot) -> None:
    if snapshot is None:
        print("No valid Status.json read yet (awaiting write).")
        return
    on = sorted(name for name, state in snapshot.flags.items() if state)
    print(f"-- snapshot @ {_iso(snapshot.read_at)} --")
    print(f"   flags set: {', '.join(on) if on else '(none)'}")
    numerics = snapshot.numeric_fields()
    if numerics:
        print("   numerics : " + ", ".join(f"{k}={v}" for k, v in sorted(numerics.items())))


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description="Monitor ED Status.json flags.")
    parser.add_argument("--path", required=True, help="Path to Status.json")
    parser.add_argument("--interval", type=float, default=1.0, help="Poll period in seconds")
    parser.add_argument("--once", action="store_true", help="Poll once, then exit")
    parser.add_argument(
        "--establish-on",
        action="store_true",
        help="Emit ON events for flags already set on the first read (default: silent baseline)",
    )
    args = parser.parse_args(argv)

    print(f"Watching {args.path} (interval={args.interval}s)")
    monitor = StatusMonitor(
        args.path,
        poll_interval=args.interval,
        establish_baseline_silently=not args.establish_on,
    )
    monitor.on_transition(_print_transition)

    transitions = monitor.poll_once()
    _print_snapshot(monitor.snapshot)

    if args.once:
        print(f"{len(transitions)} transition(s) in baseline poll.")
        return 0

    monitor.start()
    try:
        while True:
            time.sleep(60)
    except KeyboardInterrupt:
        pass
    finally:
        monitor.stop()
    return 0


if __name__ == "__main__":
    sys.exit(main())