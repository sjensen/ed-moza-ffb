#!/usr/bin/env python3
"""Pre-spawn single-writer gate for the ed-moza-ffb Kanban board.

This is the *per-card* form of :mod:`path_conflict`: the Hermes dispatcher runs
it inside its spawn path (``kanban.pre_spawn_gates`` in ``config.yaml``) BEFORE
a ready card is claimed, passing the candidate's id in
``HERMES_KANBAN_TASK_ID``.  Because the check lives in the spawn path, every
spawner — the gateway-embedded dispatcher, ``hermes kanban dispatch`` and any
cron wrapper — enforces the same invariant.

Exit contract (see ``hermes_cli/kanban_db_dispatch.py``):

* ``0``  — allow this spawn.
* ``10`` — deny; the last non-empty stdout line is the reason shown on the
  board (``SKIP <id>: path conflict with <other>``).
* anything else (crash, timeout, missing input) — the dispatcher fails OPEN and
  logs a warning, so a broken gate can never wedge the board.

The board DB is opened read-only (``file:...?mode=ro``); this script never
writes. Standard library only, same as ``path_conflict.py``.
"""
from __future__ import annotations

import argparse
import importlib.util
import os
import sqlite3
import sys
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Iterable, Mapping, Sequence

try:  # imported as a module (tests, dispatcher helper) or executed as a script
    from path_conflict import (  # type: ignore
        Decision,
        card_scope_conflict,
        default_db_path,
        find_overlap,
        is_active_running,
        is_read_only,
        parse_scope_paths,
    )
except ImportError:  # pragma: no cover - script-relative import fallback
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from path_conflict import (  # type: ignore
        Decision,
        card_scope_conflict,
        default_db_path,
        find_overlap,
        is_active_running,
        is_read_only,
        parse_scope_paths,
    )

ALLOW_EXIT = 0
DENY_EXIT = 10
DEFAULT_BOARD = "ed-moza-ffb"

# The S1 story gate applies only to cards created after the story template became
# mandatory; older cards are pre-existing debt, not a spawn blocker.
STORY_GATE_SINCE = os.environ.get("KANBAN_STORY_GATE_SINCE", "2026-12-21T00:00:00Z")

# Cards in these states are writing right now (or were claimed and are about to
# start writing).  Anything else (ready/todo/blocked/done) holds no writer slot.
ACTIVE_STATUSES = ("running",)
# The dispatcher only gates a card it is about to claim.
GATED_STATUSES = ("ready", "review")


def _open_read_only(db_path: Path) -> sqlite3.Connection:
    conn = sqlite3.connect(f"file:{db_path}?mode=ro", uri=True, timeout=2.0)
    conn.row_factory = sqlite3.Row
    return conn


def load_candidate(conn: sqlite3.Connection, task_id: str) -> dict | None:
    row = conn.execute(
        "select id, title, body, status, assignee, created_at from tasks where id = ?",
        (task_id,),
    ).fetchone()
    return dict(row) if row is not None else None


def _parse_since(raw: str) -> float:
    text = raw.strip()
    if text and text[-1] in "Zz":
        text = text[:-1] + "+00:00"
    stamp = datetime.fromisoformat(text)
    if stamp.tzinfo is None:
        stamp = stamp.replace(tzinfo=timezone.utc)
    return stamp.timestamp()


def load_story_lint() -> object | None:
    """Load the sibling S1 gate (``scripts/story_lint.py``) when present.

    The pre-spawn hook composes both board gates so one script closes S1 and S3;
    if the story module is absent (older checkout) only the path gate runs.
    """
    candidate = Path(__file__).resolve().parent / "story_lint.py"
    if not candidate.is_file():
        return None
    spec = importlib.util.spec_from_file_location("_edmoza_story_lint", candidate)
    if spec is None or spec.loader is None:  # pragma: no cover - defensive
        return None
    module = importlib.util.module_from_spec(spec)
    sys.modules.setdefault("_edmoza_story_lint", module)
    spec.loader.exec_module(module)
    return module


def story_denial(card: Mapping[str, Any], story_lint: Any, since_epoch: float) -> str | None:
    """S1 story gate: a card missing the story headings may not be spawned."""
    if story_lint is None:
        return None
    created_at = float(card.get("created_at") or 0.0)
    if created_at < since_epoch:
        return None
    built = story_lint.Card(
        id=str(card["id"]),
        title=str(card.get("title") or ""),
        body=str(card.get("body") or ""),
        status=str(card.get("status") or ""),
        assignee=str(card.get("assignee") or ""),
        created_at=created_at,
    )
    missing = story_lint.lint_any(built)
    if not missing:
        return None
    return f"SKIP {card['id']}: story gate: missing {', '.join(missing)}"


def load_active_cards(
    conn: sqlite3.Connection, task_id: str, now: float
) -> list[tuple[str, list[str]]]:
    """Running cards other than *task_id* that still hold a writer slot."""
    placeholders = ",".join("?" for _ in ACTIVE_STATUSES)
    rows = conn.execute(
        "select id, title, assignee, body, status, claim_expires, last_heartbeat_at, started_at, created_at "
        f"from tasks where status in ({placeholders}) and id != ? "
        "order by coalesce(started_at, created_at, 0) asc, id asc",
        (*ACTIVE_STATUSES, task_id),
    ).fetchall()
    active: list[tuple[str, list[str]]] = []
    for row in rows:
        data = dict(row)
        if is_read_only(data):
            continue
        if is_active_running(data, now):
            active.append((str(data["id"]), parse_scope_paths(data.get("body"))))
    return active


def judge(task_id: str, paths: Sequence[str], active: Sequence[tuple[str, list[str]]], card: Mapping[str, Any] | None = None) -> Decision:
    """Decide one candidate against the active writers (pure, no I/O)."""
    if card is not None and is_read_only(card):
        return Decision(card_id=task_id, allowed=True, reason="ok", line=f"ALLOW {task_id} (read-only review)")
    for other_id, other_paths in active:
        kind = card_scope_conflict(paths, other_paths)
        if kind is None:
            continue
        if kind == "path_conflict":
            pair = find_overlap(paths, other_paths) or ("", "")
            return Decision(
                card_id=task_id,
                allowed=False,
                reason="path_conflict",
                conflict_with=other_id,
                path=pair[0],
                other_path=pair[1],
                line=f"SKIP {task_id}: path conflict with {other_id}",
            )
        return Decision(
            card_id=task_id,
            allowed=False,
            reason="unknown_scope",
            conflict_with=other_id,
            line=f"SKIP {task_id}: unknown scope while {other_id} is running",
        )
    return Decision(card_id=task_id, allowed=True, reason="ok", line=f"ALLOW {task_id}")


def evaluate(
    db_path: os.PathLike[str] | str,
    task_id: str,
    now: float | None = None,
    story_lint: object | None = None,
    story_since: float | None = None,
) -> tuple[Decision | None, str | None]:
    """Run the gate for one candidate.

    Returns ``(decision, warning)``.  ``decision`` is None only when the gate
    could not evaluate the card (missing DB/row/table): the caller must then
    allow the spawn (fail open) and log *warning*.
    """
    if now is None:
        now = time.time()
    path = Path(db_path)
    if not path.exists():
        return None, f"WARNING: path_conflict_gate: board DB not found ({path}); allowing spawn"
    try:
        conn = _open_read_only(path)
    except Exception as exc:  # pragma: no cover - exercised via corrupt fixture
        return None, f"WARNING: path_conflict_gate: board DB unreadable ({exc}); allowing spawn"
    try:
        candidate = load_candidate(conn, task_id)
        if candidate is None:
            return None, (
                f"WARNING: path_conflict_gate: card {task_id} not found in {path}; allowing spawn"
            )
        # Only a card the dispatcher is about to claim is gated; a re-entrant
        # call for a running card must not block the worker it already spawned.
        if str(candidate.get("status") or "") not in GATED_STATUSES:
            return Decision(card_id=task_id, allowed=True, reason="ok",
                            line=f"ALLOW {task_id}"), None
        if story_lint is None:
            story_lint = load_story_lint()
        if story_lint is not None:
            cutoff = story_since if story_since is not None else _parse_since(STORY_GATE_SINCE)
            denial = story_denial(candidate, story_lint, cutoff)
            if denial is not None:
                return Decision(card_id=task_id, allowed=False, reason="story_gate",
                                line=denial), None
        paths = parse_scope_paths(candidate.get("body"))
        active = load_active_cards(conn, task_id, now)
    except Exception as exc:
        return None, f"WARNING: path_conflict_gate: board read failed ({exc}); allowing spawn"
    finally:
        conn.close()
    return judge(task_id, paths, active, candidate), None


def resolve_board_db(board: str, explicit: str | None = None) -> tuple[Path, str | None]:
    """Resolve the DB holding *board*'s cards, preferring the board's own file.

    ``$HERMES_KANBAN_DB`` cannot be trusted on its own: the dispatcher derives it
    with ``kanban_db_path(board=...)``, which resolves any slug that is not the
    *current* board to the current board's file.  Reading another board's cards
    would silently allow every spawn (the candidate id never matches a row), so
    the board directory convention wins whenever that file exists.
    """
    env_db = os.environ.get("HERMES_KANBAN_DB")
    home = Path(os.environ.get("HERMES_HOME") or (Path.home() / ".hermes"))
    candidate = home / "kanban" / "boards" / board / "kanban.db"
    warning = None
    if board and candidate.exists():
        if env_db and Path(env_db).expanduser().resolve() != candidate.resolve():
            warning = (
                f"WARNING: path_conflict_gate: $HERMES_KANBAN_DB={env_db} is not board "
                f"'{board}' ({candidate}); reading the board's own file"
            )
        return candidate, warning
    if explicit:
        return Path(explicit).expanduser(), warning
    if env_db:
        return Path(env_db).expanduser(), warning
    return default_db_path(board), warning


def main(argv: Iterable[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Per-card pre-spawn single-writer gate (exit 0 allow, 10 deny)"
    )
    parser.add_argument("--board", default=os.environ.get("HERMES_KANBAN_BOARD", DEFAULT_BOARD))
    parser.add_argument(
        "--db",
        default=None,
        help="board kanban.db path (default: $HERMES_KANBAN_DB, else ~/.hermes/kanban/boards/<board>/kanban.db)",
    )
    parser.add_argument(
        "--task",
        default=None,
        help="candidate card id (default: $HERMES_KANBAN_TASK_ID)",
    )
    parser.add_argument("--now", type=float, default=None, help="epoch seconds (tests)")
    parser.add_argument(
        "--explain",
        action="store_true",
        help="print the decision line on stdout even when allowing",
    )
    args = parser.parse_args(list(argv) if argv is not None else None)

    task_id = (args.task or os.environ.get("HERMES_KANBAN_TASK_ID") or "").strip()
    if not task_id:
        print(
            "WARNING: path_conflict_gate: HERMES_KANBAN_TASK_ID is unset; allowing spawn",
            file=sys.stderr,
        )
        return ALLOW_EXIT

    db_path, db_warning = resolve_board_db(args.board, args.db)
    if db_warning:
        print(db_warning, file=sys.stderr)

    decision, warning = evaluate(db_path, task_id, now=args.now)
    if warning:
        print(warning, file=sys.stderr)
    if decision is None:
        return ALLOW_EXIT
    if not decision.allowed:
        print(decision.line)
        return DENY_EXIT
    if args.explain:
        print(decision.line)
    return ALLOW_EXIT


if __name__ == "__main__":
    raise SystemExit(main())
