#!/usr/bin/env python3
"""Story lint — does a kanban card carry the seven sections the story template requires?

A card body is the dispatched worker's entire world: it gets the body and nothing else.
A story that does not carry ``Objective / Scope / Acceptance criteria / Test gate /
Constraints / Evidence required / Failure modes to watch`` as markdown headings cannot be
worked, so the dispatcher must not spend model credit on it.

The check is STRUCTURAL. A section counts only when it appears as a markdown heading
(``## Test gate``, ``### **Test gate**``, ``## 2. Test gate``). The word "acceptance" in a
sentence does not count, a bullet ``- **Test gate**: ...`` does not count, and a heading
quoted inside a fenced code block does not count.

Body length is a WEAK, ADVISORY signal only. A 130-character body with all seven headings
passes; a 2,000-word body with no headings fails.

The board DB is opened read-only (``mode=ro``). This tool never writes to the board, never
edits a card body and never changes a card status.

Exit code: 0 when every examined card passes, 1 when any examined (gated) card fails —
pre-existing debt outside ``--since`` is reported separately and never decides the code.

Usage::

    python3 scripts/story_lint.py --board ed-moza-ffb
    python3 scripts/story_lint.py --board ed-moza-ffb --since 2026-12-21T00:00:00Z
    python3 scripts/story_lint.py --status ready --since 2026-12-21 --json
"""

from __future__ import annotations

import argparse
import dataclasses
import datetime as _dt
import json
import os
import re
import sqlite3
import sys
from pathlib import Path

# The seven required sections, in template order. The report always names them in this
# order so two runs are diffable.
REQUIRED_SECTIONS: tuple[str, ...] = (
    "Objective",
    "Scope",
    "Acceptance criteria",
    "Test gate",
    "Constraints",
    "Evidence required",
    "Failure modes to watch",
)

# Statuses that are still live work. ``done``/``archived`` cards are history and are only
# examined with ``--all``.
LIVE_STATUSES: tuple[str, ...] = ("ready", "todo", "review", "running", "blocked")

# Bodies shorter than this are flagged as advisory-only in the report. It never fails a
# card: all seven headings are the criterion, length is not.
THIN_BODY_CHARS = 200

DEFAULT_BOARDS_DIR = Path(
    os.environ.get("HERMES_KANBAN_BOARDS_DIR", "~/.hermes/kanban/boards")
).expanduser()

# A heading is ``#``..``######``, at most three spaces of indent, at least one space after
# the hashes, optionally closed with hashes.
_HEADING_RE = re.compile(r"^ {0,3}(?P<hashes>#{1,6})[ \t]+(?P<text>.+?)[ \t]*#*[ \t]*$")
_FENCE_RE = re.compile(r"^ {0,3}(?:```|~~~)")
_NUMBERING_RE = re.compile(r"^(?:\d+[.)]|[-*+])\s+")


def _normalize_heading(text: str) -> str:
    """Fold a heading's text to its comparison key (bold markers, numbering, case, spacing)."""
    folded = text.strip()
    for marker in ("**", "__", "`"):
        folded = folded.replace(marker, "")
    folded = _NUMBERING_RE.sub("", folded)
    folded = folded.rstrip(":").strip()
    folded = re.sub(r"\s+", " ", folded)
    return folded.casefold()


_SECTION_BY_KEY: dict[str, str] = {_normalize_heading(name): name for name in REQUIRED_SECTIONS}


def parse_sections(body: str | None) -> set[str]:
    """Return the canonical names of the required sections present as headings in *body*.

    Fenced code blocks are skipped, so a template quoted inside ``` does not satisfy the
    section it quotes.
    """
    present: set[str] = set()
    in_fence = False
    for line in (body or "").splitlines():
        if _FENCE_RE.match(line):
            in_fence = not in_fence
            continue
        if in_fence:
            continue
        match = _HEADING_RE.match(line)
        if match is None:
            continue
        section = _SECTION_BY_KEY.get(_normalize_heading(match.group("text")))
        if section is not None:
            present.add(section)
    return present


def lint_body(body: str | None) -> tuple[str, ...]:
    """Return the required sections missing from *body*, in template order.

    An empty/``None`` body is not an error: it simply misses all seven sections.
    """
    present = parse_sections(body)
    return tuple(section for section in REQUIRED_SECTIONS if section not in present)


@dataclasses.dataclass(frozen=True)
class Card:
    """One card as read from the board (read-only)."""

    id: str
    title: str
    body: str
    status: str
    assignee: str
    created_at: float


@dataclasses.dataclass(frozen=True)
class Verdict:
    """A lint result for one card, plus whether it is inside the ``--since`` gate."""

    card: Card
    missing: tuple[str, ...]
    gated: bool = True

    @property
    def ok(self) -> bool:
        return not self.missing

    @property
    def thin(self) -> bool:
        """Short body: advisory only, reported beside a PASS, never a failure."""
        return self.ok and len(self.card.body.strip()) < THIN_BODY_CHARS


def connect_readonly(db_path: str | Path) -> sqlite3.Connection:
    """Open the board DB read-only. The only way this module touches the board."""
    path = Path(db_path).expanduser().resolve()
    if not path.is_file():
        raise FileNotFoundError(f"no board DB at {path}")
    connection = sqlite3.connect(f"{path.as_uri()}?mode=ro", uri=True)
    connection.row_factory = sqlite3.Row
    return connection


def _status_clause(statuses: tuple[str, ...] | None) -> tuple[str, list[str]]:
    if not statuses:
        return "1 = 1", []
    placeholders = ", ".join("?" for _ in statuses)
    return f"status IN ({placeholders})", list(statuses)


def read_cards(
    db_path: str | Path,
    *,
    statuses: tuple[str, ...] | None = LIVE_STATUSES,
) -> list[Card]:
    """Read the examined cards, newest first. Never writes."""
    clause, params = _status_clause(statuses)
    sql = (
        "SELECT id, COALESCE(title, ''), COALESCE(body, ''), COALESCE(status, ''),"
        " COALESCE(assignee, ''), COALESCE(created_at, 0)"
        f" FROM tasks WHERE {clause} ORDER BY created_at DESC, id ASC"
    )
    connection = connect_readonly(db_path)
    try:
        rows = connection.execute(sql, params).fetchall()
    finally:
        connection.close()
    return [
        Card(
            id=row[0],
            title=row[1],
            body=row[2],
            status=row[3],
            assignee=row[4],
            created_at=float(row[5] or 0.0),
        )
        for row in rows
    ]


def parse_since(raw: str) -> _dt.datetime:
    """Parse an ISO-8601 date or datetime. Naive values are UTC (board stamps are UTC)."""
    text = raw.strip()
    if not text:
        raise ValueError("empty --since value")
    if text[-1] in "Zz":
        text = text[:-1] + "+00:00"
    stamp = _dt.datetime.fromisoformat(text)
    if stamp.tzinfo is None:
        stamp = stamp.replace(tzinfo=_dt.timezone.utc)
    return stamp


def _iso(stamp: _dt.datetime) -> str:
    return stamp.astimezone(_dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


# Review cards (assignee judge, or title starting with QA) do not restate a story; they
# have their own shape. Gating them on the seven story sections would block every review.
REVIEW_EVIDENCE_RE = re.compile(r"(file:line|file\s*:|diff|git show|commit)", re.IGNORECASE)
CARD_REF_RE = re.compile(r"\bt_[0-9a-f]{8}\b")
REVIEW_MIN_CHARS = 200


def is_review_card(card: "Card") -> bool:
    return (card.assignee or "") == "judge" or (card.title or "").strip().upper().startswith("QA")


def lint_review(card: "Card") -> tuple[str, ...]:
    """Return what a review card is missing: a target card, a verdict demand, evidence."""
    body = (card.body or "").strip()
    problems: list[str] = []
    if not body:
        problems.append("empty body")
    elif len(body) < REVIEW_MIN_CHARS:
        problems.append(f"review body only {len(body)} chars (<{REVIEW_MIN_CHARS})")
    if not CARD_REF_RE.search(body):
        problems.append("names no card under review (no t_ id)")
    if "verdict" not in body.lower():
        problems.append("demands no verdict")
    if not REVIEW_EVIDENCE_RE.search(body):
        problems.append("asks for no concrete evidence (diff/file:line/commit)")
    return tuple(problems)


def lint_any(card: "Card") -> tuple[str, ...]:
    return lint_review(card) if is_review_card(card) else lint_body(card.body)


def lint_cards(
    cards: list[Card],
    *,
    since: _dt.datetime | None = None,
) -> list[Verdict]:
    """Lint every card; mark those created before *since* as pre-existing debt."""
    cutoff = since.timestamp() if since is not None else None
    verdicts = []
    for card in cards:
        gated = cutoff is None or card.created_at >= cutoff
        verdicts.append(Verdict(card=card, missing=lint_any(card), gated=gated))
    return verdicts


def _verdict_line(verdict: Verdict) -> str:
    status = "PASS" if verdict.ok else "FAIL"
    line = f"{status} {verdict.card.id}  {verdict.card.title}"
    if verdict.missing:
        line += f"  — missing: {', '.join(verdict.missing)}"
    elif verdict.thin:
        line += f"  (short body: {len(verdict.card.body.strip())} chars — advisory only)"
    return line


def render_report(
    verdicts: list[Verdict],
    *,
    db_path: str | Path,
    board: str | None = None,
    statuses: tuple[str, ...] | None = LIVE_STATUSES,
    since: _dt.datetime | None = None,
) -> str:
    """Human-readable per-card report. Every card names its id, title and verdict."""
    gated = [v for v in verdicts if v.gated]
    debt = [v for v in verdicts if not v.gated]
    scope = ",".join(statuses) if statuses else "all statuses"
    lines = [
        f"story lint — board {board or '(from --db)'}",
        f"db: {Path(db_path).expanduser()}",
        f"scope: status={scope} · {len(verdicts)} card(s)"
        + (f" · gate since {_iso(since)}" if since is not None else " · no --since (everything gated)"),
        "",
    ]
    lines.append(
        f"GATED — these decide the exit code"
        + (f" (created on/after {_iso(since)})" if since is not None else "")
    )
    if gated:
        lines.extend(_verdict_line(v) for v in gated)
    else:
        lines.append("(no cards)")
    if debt:
        lines.append("")
        lines.append(
            f"DEBT — created before {_iso(since)}; reported, not gated, not blocking the board"
            if since is not None
            else "DEBT — reported, not gated"
        )
        lines.extend(_verdict_line(v) for v in debt)
    gated_pass = sum(1 for v in gated if v.ok)
    gated_fail = len(gated) - gated_pass
    lines.append("")
    lines.append(
        f"{len(verdicts)} examined: {gated_pass} pass · {gated_fail} fail (gated)"
        + (f" · {len(debt)} pre-existing debt" if debt else "")
    )
    lines.append("RESULT: " + ("PASS" if gated_fail == 0 else "FAIL"))
    return "\n".join(lines)


def build_payload(
    verdicts: list[Verdict],
    *,
    db_path: str | Path,
    board: str | None = None,
    statuses: tuple[str, ...] | None = LIVE_STATUSES,
    since: _dt.datetime | None = None,
) -> dict:
    """Machine-readable report (the dispatcher consumes this)."""
    gated_failures = [v.card.id for v in verdicts if v.gated and not v.ok]
    debt_failures = [v.card.id for v in verdicts if not v.gated and not v.ok]
    return {
        "board": board,
        "db": str(Path(db_path).expanduser()),
        "since": _iso(since) if since is not None else None,
        "statuses": list(statuses) if statuses else None,
        "cards": [
            {
                "id": v.card.id,
                "title": v.card.title,
                "status": v.card.status,
                "assignee": v.card.assignee,
                "created_at": v.card.created_at,
                "gated": v.gated,
                "ok": v.ok,
                "missing": list(v.missing),
                "thin": v.thin,
            }
            for v in verdicts
        ],
        "gated_failures": gated_failures,
        "debt_failures": debt_failures,
        "ok": not gated_failures,
    }


def resolve_db(args: argparse.Namespace) -> Path:
    """Locate the board DB: --db, then --board/board env, then HERMES_KANBAN_DB."""
    if args.db:
        return Path(args.db).expanduser()
    slug = args.board or os.environ.get("HERMES_KANBAN_BOARD") or ""
    pinned = os.environ.get("HERMES_KANBAN_DB", "").strip()
    if slug:
        candidate = DEFAULT_BOARDS_DIR / slug / "kanban.db"
        if candidate.is_file():
            return candidate
    if pinned:
        return Path(pinned).expanduser()
    if slug:
        return DEFAULT_BOARDS_DIR / slug / "kanban.db"
    raise SystemExit("story lint: pass --board <slug> or --db <path>")


def _parse_statuses(raw: str | None, *, include_all: bool) -> tuple[str, ...] | None:
    if include_all:
        return None
    if not raw:
        return LIVE_STATUSES
    statuses = tuple(part.strip() for part in raw.split(",") if part.strip())
    if not statuses:
        raise SystemExit("story lint: --status needs at least one status name")
    return statuses


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        prog="story_lint.py",
        description="Validate kanban card bodies against docs/STORY-TEMPLATE.md (read-only).",
    )
    parser.add_argument("--board", help="board slug, e.g. ed-moza-ffb")
    parser.add_argument("--db", help="explicit path to a board kanban.db (wins over --board)")
    parser.add_argument(
        "--since",
        help="ISO-8601 date/datetime; older cards are reported as pre-existing debt, "
             "not gated (e.g. 2026-12-21 or 2026-12-21T00:00:00Z)",
    )
    parser.add_argument(
        "--status",
        help=f"comma-separated statuses to examine (default: {','.join(LIVE_STATUSES)})",
    )
    parser.add_argument("--all", action="store_true", help="examine every status, including done")
    parser.add_argument("--json", action="store_true", help="machine-readable report")
    parser.add_argument(
        "--lines",
        action="store_true",
        help="tab-separated per-card lines for the dispatcher: "
             "VERDICT<TAB>id<TAB>assignee<TAB>missing-or-'-'<TAB>gated<TAB>title",
    )
    parser.add_argument("--quiet", action="store_true", help="no report, exit code only")
    args = parser.parse_args(argv)

    try:
        since = parse_since(args.since) if args.since else None
    except ValueError as exc:
        print(f"story lint: bad --since: {exc}", file=sys.stderr)
        return 2

    db_path = resolve_db(args)
    if not Path(db_path).is_file():
        print(f"story lint: no board DB at {db_path}", file=sys.stderr)
        return 2

    statuses = _parse_statuses(args.status, include_all=args.all)
    try:
        cards = read_cards(db_path, statuses=statuses)
    except sqlite3.Error as exc:
        print(f"story lint: cannot read {db_path}: {exc}", file=sys.stderr)
        return 2

    verdicts = lint_cards(cards, since=since)
    if args.lines:
        for verdict in verdicts:
            missing = ",".join(verdict.missing) if verdict.missing else "-"
            print(
                "\t".join(
                    (
                        "PASS" if verdict.ok else "FAIL",
                        verdict.card.id,
                        verdict.card.assignee,
                        missing,
                        "gated" if verdict.gated else "debt",
                        verdict.card.title.replace("\t", " "),
                    )
                )
            )
    elif args.json:
        payload = build_payload(
            verdicts, db_path=db_path, board=args.board, statuses=statuses, since=since
        )
        print(json.dumps(payload, indent=2))
    elif not args.quiet:
        print(
            render_report(
                verdicts, db_path=db_path, board=args.board, statuses=statuses, since=since
            )
        )
    return 0 if all(v.ok for v in verdicts if v.gated) else 1


if __name__ == "__main__":
    sys.exit(main())
