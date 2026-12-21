"""Gate tests for the per-card pre-spawn single-writer check.

Run: python3 -m pytest scripts/tests/test_path_conflict_gate.py -q

These cover the ``kanban.pre_spawn_gates`` contract: exit 0 allow, exit 10 deny
with the ``SKIP <id>: ...`` reason as the last stdout line, fail open on any
unreadable input.
"""
from __future__ import annotations

import sqlite3
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))

import path_conflict_gate as gate  # noqa: E402

NOW = 1_800_000_000
SCRIPT = ROOT / "scripts" / "path_conflict_gate.py"

SCHEMA = """
create table tasks (
    id text primary key,
    title text not null default '',
    body text,
    assignee text,
    status text not null,
    priority integer default 0,
    created_at integer not null default 0,
    started_at integer,
    claim_expires integer,
    last_heartbeat_at integer
)
"""


def scope(*paths: str) -> str:
    """A card body that satisfies both the story gate and the path gate."""
    lines = ["## Objective", "test card", "", "## Scope", "IN:"]
    lines += [f"- `{p}`" for p in paths]
    lines += [
        "OUT:",
        "- none",
        "",
        "## Acceptance criteria",
        "- none",
        "",
        "## Test gate",
        "- `true`",
        "",
        "## Constraints",
        "- none",
        "",
        "## Evidence required",
        "- a line of real output",
        "",
        "## Failure modes to watch",
        "- none",
    ]
    return "\n".join(lines)


def make_db(path: Path, cards: list[tuple[str, str, str]]) -> Path:
    """cards: (id, status, body)."""
    conn = sqlite3.connect(path)
    try:
        conn.executescript(SCHEMA)
        for card_id, status, body in cards:
            conn.execute(
                "insert into tasks (id, body, status, created_at, started_at, "
                "claim_expires, last_heartbeat_at) values (?,?,?,?,?,?,?)",
                (
                    card_id,
                    body,
                    status,
                    NOW - 600,
                    NOW - 300 if status == "running" else None,
                    NOW + 900 if status == "running" else None,
                    NOW - 10 if status == "running" else None,
                ),
            )
        conn.commit()
    finally:
        conn.close()
    return path


def run(task: str | None, db: Path | None, *extra: str) -> subprocess.CompletedProcess:
    cmd = [sys.executable, str(SCRIPT), "--now", str(NOW), *extra]
    if db is not None:
        cmd += ["--db", str(db)]
    if task is not None:
        cmd += ["--task", task]
    return subprocess.run(cmd, capture_output=True, text=True, timeout=60)


# --- pure decision logic ----------------------------------------------------


def test_overlap_denies_with_exact_line():
    decision = gate.judge(
        "t_aaa00002",
        ["src/EdMoza.Weapons/WeaponsRuntime.cs"],
        [("t_aaa00001", ["src/EdMoza.Weapons/WeaponsRuntime.cs"])],
    )
    assert decision.allowed is False
    assert decision.line == "SKIP t_aaa00002: path conflict with t_aaa00001"


@pytest.mark.parametrize(
    "declared",
    [
        "./src/EdMoza.Weapons/WeaponsRuntime.cs",
        "src\\EdMoza.Weapons\\WeaponsRuntime.cs",
        "SRC/edmoza.weapons/weaponsruntime.cs",
        "src//EdMoza.Weapons/WeaponsRuntime.cs",
    ],
)
def test_normalisation_conflicts(declared):
    decision = gate.judge(
        "t_aaa00002", [declared], [("t_aaa00001", ["src/EdMoza.Weapons/WeaponsRuntime.cs"])]
    )
    assert decision.allowed is False
    assert decision.reason == "path_conflict"


def test_directory_conflicts_with_file_inside():
    decision = gate.judge(
        "t_aaa00002",
        ["src/EdMoza.Weapons/"],
        [("t_aaa00001", ["src/EdMoza.Weapons/WeaponsRuntime.cs"])],
    )
    assert decision.allowed is False


def test_sibling_prefix_does_not_conflict():
    decision = gate.judge(
        "t_aaa00002",
        ["src/EdMoza.Weapons.Tests/"],
        [("t_aaa00001", ["src/EdMoza.Weapons/WeaponsRuntime.cs"])],
    )
    assert decision.allowed is True
    assert decision.line == "ALLOW t_aaa00002"


def test_unknown_scope_candidate_waits_for_running_writer():
    decision = gate.judge("t_aaa00002", [], [("t_aaa00001", ["src/x.cs"])])
    assert decision.allowed is False
    assert decision.line == "SKIP t_aaa00002: unknown scope while t_aaa00001 is running"


def test_unknown_scope_running_card_blocks_declared_candidate():
    decision = gate.judge("t_aaa00002", ["src/x.cs"], [("t_aaa00001", [])])
    assert decision.allowed is False
    assert decision.reason == "unknown_scope"


def test_no_running_writer_allows():
    assert gate.judge("t_aaa00002", ["src/x.cs"], []).allowed is True


# --- S1 story gate composition ---------------------------------------------


class _FakeStoryLint:
    """Minimal stand-in for scripts/story_lint.py (same surface the gate uses)."""

    class Card:  # noqa: D106 - mirror of the real dataclass
        def __init__(self, id, title, body, status, assignee, created_at):
            self.id = id
            self.title = title
            self.body = body
            self.status = status
            self.assignee = assignee
            self.created_at = created_at

    def __init__(self, missing=()):
        self.missing = tuple(missing)

    def lint_any(self, card):
        return self.missing


def test_story_gate_denies_card_missing_headings_in_window():
    card = {
        "id": "t_aaa00003",
        "title": "thin",
        "body": "no headings",
        "status": "ready",
        "assignee": "coader",
        "created_at": NOW,
    }
    denial = gate.story_denial(card, _FakeStoryLint(("Scope", "Acceptance criteria")), NOW - 60)
    assert denial == "SKIP t_aaa00003: story gate: missing Scope, Acceptance criteria"


def test_story_gate_ignores_pre_window_debt():
    card = {"id": "t_old", "created_at": NOW - 10_000}
    assert gate.story_denial(card, _FakeStoryLint(("Scope",)), NOW - 60) is None


def test_story_gate_noop_without_module():
    assert gate.story_denial({"id": "t_x", "created_at": NOW}, None, 0) is None


def test_evaluate_runs_story_gate_before_path_gate(tmp_path):
    db = make_db(
        tmp_path / "kanban.db",
        [("t_aaa00003", "ready", scope("src/x.cs"))],
    )
    decision, warning = gate.evaluate(
        db, "t_aaa00003", now=NOW, story_lint=_FakeStoryLint(("Acceptance criteria",)), story_since=0
    )
    assert warning is None
    assert decision is not None and decision.allowed is False
    assert decision.reason == "story_gate"


def test_evaluate_skips_cards_that_are_not_about_to_be_claimed(tmp_path):
    db = make_db(
        tmp_path / "kanban.db",
        [
            ("t_aaa00001", "running", scope("src/x.cs")),
            ("t_aaa00002", "done", scope("src/x.cs")),
        ],
    )
    decision, warning = gate.evaluate(db, "t_aaa00002", now=NOW)
    assert warning is None
    assert decision is not None and decision.allowed is True


# --- board-backed evaluation ------------------------------------------------


def test_evaluate_overlap(tmp_path):
    db = make_db(
        tmp_path / "kanban.db",
        [
            ("t_aaa00001", "running", scope("src/EdMoza.Weapons/WeaponsRuntime.cs")),
            ("t_aaa00002", "ready", scope("./src/EdMoza.Weapons/WeaponsRuntime.cs")),
        ],
    )
    decision, warning = gate.evaluate(db, "t_aaa00002", now=NOW)
    assert warning is None
    assert decision is not None and decision.allowed is False
    assert decision.line == "SKIP t_aaa00002: path conflict with t_aaa00001"


def test_evaluate_ignores_disjoint_and_done_cards(tmp_path):
    db = make_db(
        tmp_path / "kanban.db",
        [
            ("t_aaa00001", "running", scope("src/EdMoza.Weapons/WeaponsRuntime.cs")),
            ("t_aaa00003", "done", scope("src/EdMoza.Weapons/WeaponsRuntime.cs")),
            ("t_aaa00002", "ready", scope("docs/readme.md")),
        ],
    )
    decision, warning = gate.evaluate(db, "t_aaa00002", now=NOW)
    assert warning is None
    assert decision is not None and decision.allowed is True


def test_evaluate_excludes_the_candidate_itself(tmp_path):
    db = make_db(
        tmp_path / "kanban.db",
        [("t_aaa00001", "running", scope("src/x.cs"))],
    )
    decision, warning = gate.evaluate(db, "t_aaa00001", now=NOW)
    assert warning is None
    assert decision is not None and decision.allowed is True


def test_stale_running_card_does_not_block(tmp_path):
    db = make_db(
        tmp_path / "kanban.db",
        [
            ("t_aaa00001", "running", scope("src/x.cs")),
            ("t_aaa00002", "ready", scope("src/x.cs")),
        ],
    )
    conn = sqlite3.connect(db)
    conn.execute(
        "update tasks set claim_expires=?, last_heartbeat_at=? where id='t_aaa00001'",
        (NOW - 9000, NOW - 7200),
    )
    conn.commit()
    conn.close()
    decision, warning = gate.evaluate(db, "t_aaa00002", now=NOW)
    assert warning is None
    assert decision is not None and decision.allowed is True


def test_missing_db_fails_open(tmp_path):
    decision, warning = gate.evaluate(tmp_path / "nope.db", "t_aaa00002", now=NOW)
    assert decision is None
    assert warning is not None and "allowing spawn" in warning


def test_corrupt_db_fails_open(tmp_path):
    bad = tmp_path / "kanban.db"
    bad.write_bytes(b"not a sqlite database at all" * 10)
    decision, warning = gate.evaluate(bad, "t_aaa00002", now=NOW)
    assert decision is None
    assert warning is not None and "allowing spawn" in warning


def test_missing_card_fails_open(tmp_path):
    db = make_db(tmp_path / "kanban.db", [("t_aaa00001", "running", scope("src/x.cs"))])
    decision, warning = gate.evaluate(db, "t_zzz99999", now=NOW)
    assert decision is None
    assert warning is not None and "not found" in warning


# --- CLI contract -----------------------------------------------------------


def test_cli_denies_with_exit_10_and_reason_on_stdout(tmp_path):
    db = make_db(
        tmp_path / "kanban.db",
        [
            ("t_aaa00001", "running", scope("src/x.cs")),
            ("t_aaa00002", "ready", scope("src/x.cs")),
        ],
    )
    proc = run("t_aaa00002", db)
    assert proc.returncode == 10
    assert proc.stdout.strip().splitlines()[-1] == "SKIP t_aaa00002: path conflict with t_aaa00001"


def test_cli_allows_with_exit_0_and_no_stdout(tmp_path):
    db = make_db(
        tmp_path / "kanban.db",
        [
            ("t_aaa00001", "running", scope("src/x.cs")),
            ("t_aaa00002", "ready", scope("src/y.cs")),
        ],
    )
    proc = run("t_aaa00002", db)
    assert proc.returncode == 0
    assert proc.stdout.strip() == ""


def test_cli_fails_open_on_missing_db(tmp_path):
    proc = run("t_aaa00002", tmp_path / "missing.db")
    assert proc.returncode == 0
    assert "allowing spawn" in proc.stderr


def test_cli_fails_open_without_task_id(tmp_path):
    db = make_db(tmp_path / "kanban.db", [("t_aaa00001", "running", scope("src/x.cs"))])
    proc = run(None, db)
    assert proc.returncode == 0
    assert "HERMES_KANBAN_TASK_ID" in proc.stderr


def test_cli_reads_task_id_and_db_from_env(tmp_path):
    db = make_db(
        tmp_path / "kanban.db",
        [
            ("t_aaa00001", "running", scope("src/x.cs")),
            ("t_aaa00002", "ready", scope("src/x.cs")),
        ],
    )
    proc = subprocess.run(
        [sys.executable, str(SCRIPT), "--now", str(NOW)],
        capture_output=True,
        text=True,
        timeout=60,
        env={
            "PATH": "/usr/bin:/bin",
            "HERMES_KANBAN_TASK_ID": "t_aaa00002",
            "HERMES_KANBAN_DB": str(db),
            "HERMES_KANBAN_BOARD": "test-board",
        },
    )
    assert proc.returncode == 10
    assert proc.stdout.strip() == "SKIP t_aaa00002: path conflict with t_aaa00001"


def test_resolve_board_db_prefers_the_boards_own_file(tmp_path, monkeypatch):
    """$HERMES_KANBAN_DB can name another board's DB; the board file wins."""
    home = tmp_path / ".hermes"
    board_db = home / "kanban" / "boards" / "demo-board" / "kanban.db"
    board_db.parent.mkdir(parents=True)
    make_db(board_db, [])
    other = make_db(tmp_path / "other.db", [])
    monkeypatch.setenv("HERMES_HOME", str(home))
    monkeypatch.setenv("HERMES_KANBAN_DB", str(other))

    resolved, warning = gate.resolve_board_db("demo-board")

    assert resolved == board_db
    assert warning is not None and "demo-board" in warning


def test_resolve_board_db_falls_back_to_env_when_board_has_no_file(tmp_path, monkeypatch):
    home = tmp_path / ".hermes"
    home.mkdir()
    other = make_db(tmp_path / "other.db", [])
    monkeypatch.setenv("HERMES_HOME", str(home))
    monkeypatch.setenv("HERMES_KANBAN_DB", str(other))

    resolved, warning = gate.resolve_board_db("no-such-board")

    assert resolved == other
    assert warning is None


def test_env_db_from_another_board_still_denies(tmp_path, monkeypatch):
    """End to end: a board file exists, env points elsewhere, the gate still denies."""
    home = tmp_path / ".hermes"
    board_db = home / "kanban" / "boards" / "demo-board" / "kanban.db"
    board_db.parent.mkdir(parents=True)
    make_db(
        board_db,
        [
            ("t_bbb00001", "running", scope("src/y.cs")),
            ("t_bbb00002", "ready", scope("./src/y.cs")),
        ],
    )
    decoy = make_db(tmp_path / "decoy.db", [("t_bbb00001", "ready", scope("src/y.cs"))])
    monkeypatch.setenv("HERMES_HOME", str(home))
    monkeypatch.setenv("HERMES_KANBAN_DB", str(decoy))
    monkeypatch.setenv("HERMES_KANBAN_TASK_ID", "t_bbb00002")
    monkeypatch.setenv("HERMES_KANBAN_BOARD", "demo-board")

    rc = gate.main([])

    assert rc == 10
