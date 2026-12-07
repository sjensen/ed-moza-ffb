"""edjournal - Elite Dangerous journal reader (M1-T1).

Tails the active ``Journal*.log`` file under the ED telemetry directory,
follows rotation to new sessions, parses each JSON line and emits parsed
events to subscribers.  Malformed lines are skipped and logged, never fatal.
"""

from .models import JournalEvent
from .bus import JournalBus, JournalSubscriber
from .parser import (
    JournalParseError,
    parse_line,
    parse_line_iter,
)
from .locate import default_telemetry_dir, resolve_telemetry_dir
from .tailer import JournalTailer, TailLine
from .reader import JournalReader

__all__ = [
    "JournalEvent",
    "JournalBus",
    "JournalSubscriber",
    "JournalParseError",
    "parse_line",
    "parse_line_iter",
    "default_telemetry_dir",
    "resolve_telemetry_dir",
    "JournalTailer",
    "TailLine",
    "JournalReader",
    "__version__",
]

__version__ = "0.1.0"