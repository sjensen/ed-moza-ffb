#!/usr/bin/env python3
"""Single-writer path ownership checks for the ed-moza-ffb Kanban board.

Reads a card's declared file paths from the ``Scope`` / ``IN:`` section of the
card body (one path per line), then compares every ``ready`` card against the
cards that are currently running.  Conflicting cards are reported as
``SKIP <card-id>: path conflict with <running-card>``.

The board database is opened read-only (``file:...?mode=ro``) and is never
written.  If it cannot be read, the check degrades to "allow" and prints a
warning: the dispatcher must keep working even when the board DB is broken.

No third-party dependencies: standard library only.
"""
from __future__ import annotations

import argparse
import json
import os
import posixpath
import re
import sqlite3
import sys
import time
from dataclasses import asdict, dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Iterable, Mapping, Sequence

DEFAULT_BOARD = "ed-moza-ffb"

# Mirrors the dispatcher's stale-run handling: a running card whose claim has
# expired and whose heartbeat is older than the maximum stale window is no
# longer treated as a writer.  (hermes_cli.kanban_db uses 900s claim TTL and
# 3600s heartbeat max-stale by default.)
CLAIM_HEARTBEAT_MAX_STALE_SECONDS = int(
    os.environ.get("KANBAN_CLAIM_HEARTBEAT_MAX_STALE_SECONDS", "3600")
)

_BULLET_RE = re.compile(r"^\s*(?:[-*+]|\d+[.)])\s+")
_HEADING_RE = re.compile(r"^\s{0,3}#{1,6}\s*(.*?)\s*#*\s*$")
_SCOPE_HEADING_RE = re.compile(r"^scope\b", re.IGNORECASE)
_IN_RE = re.compile(r"^(?:\*\*)?IN(?:\*\*)?\s*:?\s*$", re.IGNORECASE)
_OUT_RE = re.compile(r"^(?:\*\*)?OUT(?:\*\*)?\s*:?\s*$", re.IGNORECASE)
_PATH_EXT_RE = re.compile(r"^[^/\\\s]+\.[A-Za-z0-9_]{1,10}$")
_DRIVE_RE = re.compile(r"^[A-Za-z]:/")


@dataclass
class Decision:
    card_id: str
    allowed: bool
    reason: str  # "ok" | "path_conflict" | "unknown_scope"
    conflict_with: str | None = None
    path: str | None = None
    other_path: str | None = None
    line: str = ""


def _strip_markup(line: str) -> str:
    """Strip list bullet and surrounding backticks/emphasis from one line."""
    text = line.strip()
    text = _BULLET_RE.sub("", text, count=1).strip()
    if text.startswith("`") and text.endswith("`") and len(text) >= 2:
        text = text[1:-1].strip()
    # Tolerate **path** style emphasis in a story body.
    if text.startswith("**") and text.endswith("**") and len(text) >= 4:
        text = text[2:-2].strip()
    return text


def _is_path_token(token: str) -> bool:
    """True when a Scope IN line looks like a declared path, not prose."""
    if not token or any(ch.isspace() for ch in token):
        return False
    if token.startswith("http://") or token.startswith("https://"):
        return False
    if token in {":", "-", ".", ".."}:
        return False
    if "/" in token or "\\" in token:
        return True
    # A bare file name such as WeaponsRuntime.cs is a valid declared file.
    return bool(_PATH_EXT_RE.match(token))


def parse_scope_paths(body: str | None) -> list[str]:
    """Extract declared paths from the card's ``## Scope`` -> ``IN:`` block.

    Convention: one path per line, under ``IN:`` and before ``OUT:`` or the
    next markdown heading.  Prose bullets (lines containing spaces) are not
    treated as paths, so legacy story cards fail closed to "unknown scope"
    instead of declaring garbage paths.
    """
    if not body:
        return []
    lines = body.splitlines()
    in_scope = False
    seen_in = False
    in_in = False
    paths: list[str] = []
    for raw in lines:
        heading = _HEADING_RE.match(raw)
        if heading:
            title = heading.group(1).strip()
            if _SCOPE_HEADING_RE.match(title):
                in_scope = True
                seen_in = False
                in_in = False
                continue
            if in_scope:
                # Next section heading ends Scope.
                break
        if not in_scope:
            continue
        stripped = raw.strip()
        if _IN_RE.match(stripped) or _IN_RE.match(stripped.strip("* ")):
            seen_in = True
            in_in = True
            continue
        if _OUT_RE.match(stripped) or _OUT_RE.match(stripped.strip("* ")):
            in_in = False
            continue
        if not seen_in or not in_in:
            continue
        token = _strip_markup(raw)
        if _is_path_token(token):
            paths.append(token)
    return paths


def is_dir_path(path: str) -> bool:
    """A declared directory ends with a separator (``/`` or ``\\``)."""
    text = path.strip().strip("`")
    return text.replace("\\", "/").endswith("/")


def normalize_path(path: str) -> str:
    """Normalise a declared path for comparison.

    - converts Windows backslashes to forward slashes
    - removes leading ``./`` components
    - collapses repeated separators and resolves ``..``
    - drops any trailing separator
    - folds case (superset of the required case-insensitive Windows behaviour)
    """
    text = path.strip().strip("`").replace("\\", "/")
    text = re.sub(r"/+", "/", text)
    while text.startswith("./"):
        text = text[2:]
    if text.startswith("/"):
        # Preserve a single leading slash (absolute POSIX path) long enough
        # for posixpath.normpath, which preserves it.
        pass
    text = text.rstrip("/")
    if not text:
        return ""
    if not _DRIVE_RE.match(text):
        text = posixpath.normpath(text)
    if text == ".":
        return ""
    return text.casefold()


def paths_conflict(path_a: str, path_b: str) -> bool:
    """Return True when two declared paths overlap.

    Files conflict when they normalise to the same path.  A directory conflicts
    with any declared file or directory beneath it.  Sibling prefixes do not
    conflict because the comparison is anchored at a path separator.
    """
    na = normalize_path(path_a)
    nb = normalize_path(path_b)
    if not na or not nb:
        return False
    if na == nb:
        return True
    if is_dir_path(path_a) and nb.startswith(na + "/"):
        return True
    if is_dir_path(path_b) and na.startswith(nb + "/"):
        return True
    return False


def find_overlap(paths_a: Sequence[str], paths_b: Sequence[str]) -> tuple[str, str] | None:
    """Return the first conflicting (path_a, path_b) pair, or None."""
    for pa in paths_a:
        for pb in paths_b:
            if paths_conflict(pa, pb):
                return (pa, pb)
    return None


def card_scope_conflict(
    paths_a: Sequence[str], paths_b: Sequence[str]
) -> str | None:
    """Classify conflict between two cards' declared path lists.

    Returns ``"path_conflict"``, ``"unknown_scope"`` or ``None``.  An empty
    declaration is unknown scope and conflicts with every other card: an
    unknown-scope card is only allowed to run alone.
    """
    if not paths_a or not paths_b:
        return "unknown_scope"
    if find_overlap(paths_a, paths_b) is not None:
        return "path_conflict"
    return None


def _as_epoch(value: Any) -> float | None:
    if value is None:
        return None
    if isinstance(value, (int, float)):
        return float(value)
    text = str(value).strip()
    if not text:
        return None
    try:
        return float(text)
    except ValueError:
        pass
    try:
        parsed = datetime.fromisoformat(text.replace("Z", "+00:00"))
        if parsed.tzinfo is None:
            parsed = parsed.replace(tzinfo=timezone.utc)
        return parsed.timestamp()
    except ValueError:
        return None


def is_active_running(row: Mapping[str, Any], now: float) -> bool:
    """Apply the dispatcher's stale-run expiry to a ``running`` row."""
    if str(row.get("status") or "running") != "running":
        return False
    expires = _as_epoch(row.get("claim_expires"))
    heartbeat = _as_epoch(row.get("last_heartbeat_at"))
    stale_window = CLAIM_HEARTBEAT_MAX_STALE_SECONDS
    if heartbeat is not None and now - heartbeat > stale_window:
        return False
    if expires is not None and expires < now:
        # Claim expired: only a recent heartbeat shows the worker is still
        # being serviced by the dispatcher; otherwise the claim is stale.
        if heartbeat is None or now - heartbeat > stale_window:
            return False
    return True


def _db_uri(db_path: Path) -> str:
    return f"file:{db_path}?mode=ro"


def _load_board_rows(
    db_path: Path,
) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
    if not db_path.exists():
        raise FileNotFoundError(f"board DB not found: {db_path}")
    conn = sqlite3.connect(_db_uri(db_path), uri=True, timeout=2.0)
    conn.row_factory = sqlite3.Row
    try:
        running = [
            dict(r)
            for r in conn.execute(
                "select id, title, assignee, body, status, priority, created_at, claim_expires, "
                "last_heartbeat_at, worker_pid, started_at from tasks "
                "where status = 'running' "
                "order by coalesce(started_at, created_at, 0) asc, id asc"
            ).fetchall()
        ]
        ready = [
            dict(r)
            for r in conn.execute(
                "select id, title, assignee, body, status, priority, created_at from tasks "
                "where status = 'ready' "
                "order by priority desc, created_at asc, id asc"
            ).fetchall()
        ]
    finally:
        conn.close()
    return running, ready


def is_read_only(row: Mapping[str, Any]) -> bool:
    """Review work reads the repo; it never writes paths, so it neither conflicts nor blocks.

    Without this, every judge card counts as "unknown scope" and the whole review queue
    serialises to one card at a time (observed 2026-12-21: 5 reviews skipped in one pass).
    """
    assignee = str(row.get("assignee") or "").strip().lower()
    title = str(row.get("title") or "").strip().upper()
    return assignee == "judge" or title.startswith("QA") or title.startswith("RE-REVIEW")


def check_board(
    db_path: os.PathLike[str] | str, now: float | None = None
) -> tuple[list[Decision], str | None]:
    """Evaluate every ready card against active running cards.

    Returns ``(decisions, warning)``.  On any board DB read failure this
    degrades to allow-all: ``decisions == []`` and a non-None warning string.
    """
    if now is None:
        now = time.time()
    path = Path(db_path)
    try:
        running_rows, ready_rows = _load_board_rows(path)
    except Exception as exc:  # degrade, never block the dispatcher
        warning = (
            f"WARNING: path_conflict: board DB unreadable ({exc}); allowing dispatch"
        )
        return [], warning

    active: list[tuple[str, list[str]]] = []
    for row in running_rows:
        if is_read_only(row):
            continue
        if is_active_running(row, now):
            active.append((str(row["id"]), parse_scope_paths(row["body"])))

    decisions: list[Decision] = []
    for row in ready_rows:
        if is_read_only(row):
            continue
        card_id = str(row["id"])
        paths = parse_scope_paths(row["body"])
        conflict: Decision | None = None
        for other_id, other_paths in active:
            kind = card_scope_conflict(paths, other_paths)
            if kind is None:
                continue
            if kind == "path_conflict":
                pair = find_overlap(paths, other_paths) or ("", "")
                conflict = Decision(
                    card_id=card_id,
                    allowed=False,
                    reason="path_conflict",
                    conflict_with=other_id,
                    path=pair[0],
                    other_path=pair[1],
                    line=f"SKIP {card_id}: path conflict with {other_id}",
                )
            else:
                conflict = Decision(
                    card_id=card_id,
                    allowed=False,
                    reason="unknown_scope",
                    conflict_with=other_id,
                    line=(
                        f"SKIP {card_id}: unknown scope while {other_id} is running"
                    ),
                )
            break
        if conflict is not None:
            decisions.append(conflict)
        else:
            decisions.append(
                Decision(
                    card_id=card_id,
                    allowed=True,
                    reason="ok",
                    line=f"ALLOW {card_id}",
                )
            )
            # Any later ready card in the same pass must avoid this card's
            # paths too: the dispatcher will spawn it into a writing slot.
            active.append((card_id, paths))
    return decisions, None


def allow_all_on_degradation(warning: str | None) -> bool:
    """Predicate for the dispatcher hook: degrade to allow when warned."""
    return warning is not None


def default_db_path(board: str) -> Path:
    env = os.environ.get("EDMOZA_KANBAN_DB")
    if env:
        return Path(env)
    return Path.home() / ".hermes" / "kanban" / "boards" / board / "kanban.db"


def main(argv: Iterable[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Single-writer path ownership check for Kanban ready cards"
    )
    parser.add_argument("--board", default=DEFAULT_BOARD)
    parser.add_argument("--db", default=None, help="board kanban.db path")
    parser.add_argument("--now", type=float, default=None, help="epoch seconds")
    parser.add_argument("--json", action="store_true", help="emit JSON")
    parser.add_argument(
        "--skips-only",
        action="store_true",
        help="print only SKIP lines (for dispatcher logging)",
    )
    args = parser.parse_args(list(argv) if argv is not None else None)

    db_path = Path(args.db) if args.db else default_db_path(args.board)
    decisions, warning = check_board(db_path, now=args.now)
    degraded = warning is not None
    if warning:
        print(warning, file=sys.stderr)

    if args.json:
        payload = {
            "degraded": degraded,
            "warning": warning,
            "decisions": [asdict(d) for d in decisions],
        }
        print(json.dumps(payload, indent=2))
        return 0

    for d in decisions:
        if args.skips_only and d.allowed:
            continue
        print(d.line)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
