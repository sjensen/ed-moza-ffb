# edjournal — Elite Dangerous journal tail + parser

Component **M1-T1** of the ED-MOZA FFB Bridge (see `PRD-ED-MOZA-FFB-Bridge.md`
sections 8.2, 10, 11, Appendix A/B).

`edjournal` tails the active Elite Dangerous journal file
(`Journal*.log`), follows rotation to new game sessions, parses each JSON
line, and emits parsed events to an event bus for downstream consumers (the
FFB engine, a CLI printer, etc.).  Malformed lines are skipped and logged —
never fatal (FR-14).  No hardware and no game install required to run or
test it.

## Features

- **Tail the active journal** (FR-9): finds the newest `Journal*.log` and
  streams appended lines with low latency.
- **Follow rotation** (FR-9): when a new session file appears, the reader
  switches to it automatically and reads it from offset 0.
- **Parse JSON events** (FR-10): emits a `JournalEvent` per line with the
  `event` name, the full entry dict, timestamp, source path and line number.
- **Tolerate malformed input** (FR-14): blank/invalid/non-object/missing-`event`
  lines are logged at WARNING and skipped; the stream continues.
- **No network** (FR-15): pure local file monitoring.
- **Telemetry-dir override** (FR-8): pass a directory explicitly, or set the
  `EDMOZA_TELEMETRY_DIR` environment variable (used by tests/fixtures).

## Layout

```
edjournal/
  __init__.py   exports
  models.py     JournalEvent dataclass
  parser.py     per-line JSON parsing, JournalParseError
  bus.py        ordered pub/sub event bus
  locate.py     resolve ED telemetry directory (FR-7/FR-8)
  tailer.py     tail + rotation (low-level line stream)
  reader.py     JournalReader: tail -> parse -> emit (high-level)
  __main__.py   CLI (python -m edjournal)
fixtures/
  valid/        clean multi-event session
  rotated/      two session files (.01, .02)
  malformed/    mixed valid + garbage lines
tests/          unit + fixture acceptance tests
```

## Usage

```bash
# Tail a fixture directory for ~2s, printing each parsed event as JSON
python -m edjournal --dir fixtures/valid --once

# Replay a static journal file and exit
python -m edjournal --replay-fixture fixtures/malformed/Journal.2026-09-22T070000.01.log

# Tail forever (Ctrl-C to stop) against a real telemetry dir
python -m edjournal --dir "$USERPROFILE/Saved Games/Frontier Developments/Elite Dangerous"
```

## Library use

```python
from edjournal import JournalReader

reader = JournalReader("path/to/telemetry", poll_interval=0.25)
reader.subscribe(lambda ev: print(ev.event, ev.timestamp))

# blocking, until stop_event is set
reader.run(stop_event=stop_event)
```

## Tests

```bash
python -m pytest -q
```

The suite covers the parser, the tailer (including rotation & truncation),
the reader, the bus, directory resolution, and the committed fixtures
(acceptance test T1 — valid/rotated/malformed).

## License

MIT.  Part of the open-source ED-MOZA FFB Bridge project.