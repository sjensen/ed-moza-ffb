#!/usr/bin/env python3
"""Story lint: a card that does not meet the standard cannot be dispatched.

The card body is the worker's entire world. 24 of 50 cards on this board had no
acceptance criteria and 15 had bodies under 400 characters; that is where fake-green
work comes from. This tool makes the standard checkable instead of aspirational.

Usage:
    python3 scripts/story_lint.py                    # whole board
    python3 scripts/story_lint.py --since 2026-12-21 # only cards created after a date
    python3 scripts/story_lint.py --card t_abc12345  # one card
    python3 scripts/story_lint.py --json             # machine-readable

Exit codes: 0 = every examined card passes, 1 = at least one fails, 2 = board unreadable.
Section detection is structural (markdown headings), not substring: a card that merely
mentions the word "acceptance" in a sentence still fails.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sqlite3
import sys
from datetime import datetime

REQUIRED = [
    ("objective", "Objective"),
    ("scope", "Scope"),
    ("acceptance criteria", "Acceptance criteria"),
    ("test gate", "Test gate"),
    ("constraints", "Constraints"),
    ("evidence required", "Evidence required"),
    ("failure modes", "Failure modes"),
]

MIN_BODY_CHARS = 400

HEADING_RE = re.compile(r"^\s{0,3}#{1,6}\s+(.*?)\s*#*\s*$", re.MULTILINE)


def headings(body: str) -> set[str]:
    """Section names present as markdown headings, normalised."""
    found = set()
    for raw in HEADING_RE.findall(body or ""):
        norm = re.sub(r"[^a-z ]+", " ", raw.lower()).strip()
        norm = re.sub(r"\s+", " ", norm)
        found.add(norm)
    return found


def lint_body(body: str, title: str = "", assignee: str = "") -> dict:
    """Implementation cards need all seven sections. Review cards have their own shape:
    they must name the card under review and demand a verdict, not restate a story."""
    body = body or ""
    is_review = assignee == "judge" or (title or "").strip().upper().startswith("QA")

    if is_review:
        present = headings(body)
        problems = []
        if not body.strip():
            problems.append("empty body")
        elif len(body) < 200:
            problems.append(f"review body only {len(body)} chars (<200)")
        if not re.search(r"\bt_[0-9a-f]{8}\b", body):
            problems.append("names no card under review (no t_ id)")
        if "verdict" not in body.lower():
            problems.append("demands no verdict")
        if not re.search(r"(file:line|file\s*:|diff|git show|commit)", body, re.IGNORECASE):
            problems.append("asks for no concrete evidence (no diff/file:line/commit)")
        _ = present
        return {"missing": [], "problems": problems, "chars": len(body), "schema": "review"}

    present = headings(body)
    missing = []
    for key, label in REQUIRED:
        if not any(key in h for h in present):
            missing.append(label)

    problems = []
    if not body.strip():
        problems.append("empty body")
    elif len(body) < MIN_BODY_CHARS:
        problems.append(f"body only {len(body)} chars (<{MIN_BODY_CHARS})")

    if "Test gate" not in missing:
        gate = re.search(r"##+\s*test gate(.*?)(?=\n##+\s|\Z)", body, re.IGNORECASE | re.DOTALL)
        if gate and not re.search(r"(pytest|dotnet test|npm test|bash |python3? |make |ctest)", gate.group(1),
                                  re.IGNORECASE):
            problems.append("Test gate names no runnable command")

    return {"missing": missing, "problems": problems, "chars": len(body), "schema": "story"}


def board_db(board: str) -> str:
    return os.path.expanduser(f"~/.hermes/kanban/boards/{board}/kanban.db")


def fetch(db: str, card: str | None, since: str | None):
    if not os.path.exists(db):
        raise FileNotFoundError(db)
    c = sqlite3.connect(f"file:{db}?mode=ro", uri=True, timeout=5)
    c.row_factory = sqlite3.Row
    sql = "select id, title, body, status, created_at, assignee from tasks"
    where, args = [], []
    if card:
        where.append("id = ?")
        args.append(card)
    if since:
        try:
            ts = datetime.fromisoformat(since).timestamp()
        except ValueError:
            ts = datetime.fromisoformat(since + "T00:00:00").timestamp()
        where.append("created_at >= ?")
        args.append(ts)
    if where:
        sql += " where " + " and ".join(where)
    sql += " order by created_at"
    return list(c.execute(sql, args))


def main(argv=None) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--board", default="ed-moza-ffb")
    ap.add_argument("--card")
    ap.add_argument("--since")
    ap.add_argument("--json", action="store_true")
    args = ap.parse_args(argv)

    try:
        rows = fetch(board_db(args.board), args.card, args.since)
    except (FileNotFoundError, sqlite3.Error) as exc:
        print(f"story_lint: cannot read board: {exc}", file=sys.stderr)
        return 2

    results = []
    for r in rows:
        res = lint_body(r["body"], r["title"] or "", r["assignee"] or "")
        ok = not res["missing"] and not res["problems"]
        results.append({"id": r["id"], "title": r["title"], "status": r["status"], "ok": ok, **res})

    failed = [r for r in results if not r["ok"]]

    if args.json:
        print(json.dumps({"checked": len(results), "failed": len(failed), "results": results}, indent=2))
        return 1 if failed else 0

    for r in results:
        if r["ok"]:
            print(f"PASS {r['id']}  {r['title'][:60]}")
        else:
            detail = ", ".join(r["missing"] + r["problems"])
            print(f"FAIL {r['id']}  {r['title'][:60]}")
            print(f"      missing/failing: {detail}")

    print(f"\nchecked {len(results)}, failed {len(failed)}")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
