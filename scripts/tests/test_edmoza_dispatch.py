#!/usr/bin/env python3
"""Behaviour tests for ``scripts/edmoza-dispatch.sh`` — the story-lint dispatch gate.

The wrapper is exercised for real (bash, a fixture board DB, a stub ``kanban`` command that
only records its argv), so what is asserted is the dispatch decision: which cards are
skipped, which are parked, and whether the remaining eligible cards still spawn.
"""

from __future__ import annotations

import os
import sqlite3
import subprocess
import sys
from pathlib import Path

import pytest

REPO_ROOT = Path(__file__).resolve().parents[2]
DISPATCH = REPO_ROOT / "scripts" / "edmoza-dispatch.sh"

SECTIONS = (
    "Objective",
    "Scope",
    "Acceptance criteria",
    "Test gate",
    "Constraints",
    "Evidence required",
    "Failure modes to watch",
)

VALID_BODY = "\n\n".join(f"## {name}\n\nsomething checkable for {name.lower()}" for name in SECTIONS)
INVALID_BODY = "\n\n".join(
    f"## {name}\n\nsomething checkable" for name in SECTIONS if name != "Test gate"
)

OLD_TS = 1797000000.0   # before the 2026-12-21 gate epoch
NEW_TS = 1797900000.0   # after it


def _make_db(path: Path, cards) -> Path:
    con = sqlite3.connect(path)
    con.execute(
        """
        CREATE TABLE tasks (
            id TEXT PRIMARY KEY, title TEXT NOT NULL, body TEXT, assignee TEXT,
            status TEXT NOT NULL, created_by TEXT, created_at REAL NOT NULL,
            started_at REAL, completed_at REAL
        )
        """
    )
    for card in cards:
        con.execute(
            "INSERT INTO tasks (id, title, body, assignee, status, created_by, created_at)"
            " VALUES (?, ?, ?, ?, ?, 'user', ?)",
            (
                card["id"],
                card.get("title", "story"),
                card.get("body", ""),
                card.get("assignee", "coader"),
                card.get("status", "ready"),
                card.get("created_at", NEW_TS),
            ),
        )
    con.commit()
    con.close()
    return path


@pytest.fixture()
def stub_kanban(tmp_path: Path) -> tuple[Path, Path]:
    """A fake `kanban` command: records argv, never touches a board."""
    log = tmp_path / "kanban-calls.log"
    script = tmp_path / "kanban-stub.sh"
    script.write_text(
        "#!/usr/bin/env bash\n"
        f'printf "%s\\n" "$*" >> "{log}"\n'
        "exit 0\n",
        encoding="utf-8",
    )
    script.chmod(0o755)
    return script, log


def _run(db: Path, stub: Path, *args: str, env_extra: dict | None = None):
    env = dict(os.environ)
    env["PYTHON"] = sys.executable
    env.pop("HERMES_KANBAN_DB", None)
    env.pop("HERMES_KANBAN_BOARD", None)
    env.update(env_extra or {})
    return subprocess.run(
        ["bash", str(DISPATCH), "--db", str(db), "--kanban-cmd", str(stub), *args],
        capture_output=True,
        text=True,
        cwd=str(REPO_ROOT),
        env=env,
    )


def _board(tmp_path: Path, *, with_debt: bool = False) -> Path:
    cards = [
        {"id": "t_good00001", "title": "Valid story", "body": VALID_BODY},
        {"id": "t_bad000001", "title": "Missing test gate", "body": INVALID_BODY},
    ]
    if with_debt:
        cards.append(
            {"id": "t_debt00001", "title": "Old thin story", "body": "", "created_at": OLD_TS}
        )
    return _make_db(tmp_path / "kanban.db", cards)


def test_dry_run_reports_skip_and_spawn_plan_without_any_write(tmp_path, stub_kanban):
    stub, log = stub_kanban
    db = _board(tmp_path)
    before = db.read_bytes()

    result = _run(db, stub, "--dry-run")

    assert result.returncode == 1, result.stdout + result.stderr
    assert "SKIP t_bad000001: story lint (Test gate)" in result.stdout
    assert "READY t_good00001 -> coader" in result.stdout
    assert not log.exists(), "dry run must not call the kanban CLI at all"
    assert db.read_bytes() == before, "dry run must not write to the board"


def test_apply_parks_the_failing_card_and_spawns_the_rest(tmp_path, stub_kanban):
    stub, log = stub_kanban
    db = _board(tmp_path)

    result = _run(db, stub)

    assert result.returncode == 1, result.stdout + result.stderr
    assert "SKIP t_bad000001: story lint (Test gate)" in result.stdout
    assert "PARKED t_bad000001" in result.stdout
    calls = log.read_text(encoding="utf-8").splitlines()
    park = [c for c in calls if "block" in c]
    dispatch = [c for c in calls if "dispatch" in c]
    assert len(park) == 1, calls
    assert "t_bad000001" in park[0]
    assert "--kind needs_input" in park[0]
    assert "story lint: missing Test gate" in park[0]
    assert len(dispatch) == 1, calls
    assert dispatch[0].endswith("--max 1"), "only the one eligible card may spawn"


def test_all_valid_cards_dispatch_with_full_max(tmp_path, stub_kanban):
    stub, log = stub_kanban
    db = _make_db(
        tmp_path / "good.db",
        [{"id": "t_good00002", "title": "Valid", "body": VALID_BODY},
         {"id": "t_good00003", "title": "Also valid", "body": VALID_BODY}],
    )

    result = _run(db, stub)

    assert result.returncode == 0, result.stdout + result.stderr
    assert "SKIP" not in result.stdout
    calls = log.read_text(encoding="utf-8").splitlines()
    assert [c for c in calls if "block" in c] == []
    dispatch = [c for c in calls if "dispatch" in c]
    assert len(dispatch) == 1 and dispatch[0].endswith("--max 2"), calls


def test_no_park_refuses_the_pass_and_writes_nothing(tmp_path, stub_kanban):
    stub, log = stub_kanban
    db = _board(tmp_path)
    before = db.read_bytes()

    result = _run(db, stub, "--no-park")

    assert result.returncode == 1, result.stdout + result.stderr
    assert "SKIP t_bad000001" in result.stdout
    assert "refusing the dispatch pass" in result.stderr
    assert not log.exists(), "a refused pass must not dispatch anything"
    assert db.read_bytes() == before


def test_pre_existing_debt_is_reported_but_not_gated(tmp_path, stub_kanban):
    stub, log = stub_kanban
    db = _board(tmp_path, with_debt=True)

    result = _run(db, stub)

    assert result.returncode == 1, result.stdout + result.stderr
    assert "SKIP t_bad000001" in result.stdout
    assert "SKIP t_debt00001" not in result.stdout, "old debt must not be gated"
    assert "PARKED t_debt00001" not in result.stdout
    calls = log.read_text(encoding="utf-8").splitlines()
    park = [c for c in calls if "block" in c]
    assert len(park) == 1 and "t_bad000001" in park[0], calls
    dispatch = [c for c in calls if "dispatch" in c]
    assert dispatch[0].endswith("--max 2"), "the debt card is still eligible to spawn"


def test_only_ready_cards_are_gated(tmp_path, stub_kanban):
    stub, log = stub_kanban
    db = _make_db(
        tmp_path / "statuses.db",
        [
            {"id": "t_good00004", "title": "Valid", "body": VALID_BODY},
            {"id": "t_bad000002", "title": "Todo junk", "body": "", "status": "todo"},
        ],
    )

    result = _run(db, stub)

    assert result.returncode == 0, result.stdout + result.stderr
    assert "SKIP" not in result.stdout
    calls = log.read_text(encoding="utf-8").splitlines()
    assert dispatch_calls(calls)[0].endswith("--max 1")


def dispatch_calls(calls: list[str]) -> list[str]:
    dispatch = [c for c in calls if "dispatch" in c]
    assert len(dispatch) == 1, calls
    return dispatch


def test_help_is_usage_text(tmp_path):
    result = subprocess.run(
        ["bash", str(DISPATCH), "--help"], capture_output=True, text=True, cwd=str(REPO_ROOT)
    )
    assert result.returncode == 0
    assert "edmoza-dispatch.sh" in result.stdout
    assert "--since" in result.stdout


def test_lint_failure_aborts_the_pass(tmp_path, stub_kanban):
    stub, log = stub_kanban
    empty = tmp_path / "not-a-board.db"
    empty.write_text("not sqlite", encoding="utf-8")

    result = _run(empty, stub)

    assert result.returncode != 0
    assert "story lint failed" in result.stderr
    assert not log.exists()
