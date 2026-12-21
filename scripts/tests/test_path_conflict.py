"""Frozen gate tests for S3 single-writer path ownership.

Run: python3 -m pytest scripts/tests/test_path_conflict.py -q
"""
from __future__ import annotations

import json
import sqlite3
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))

import path_conflict as pc  # noqa: E402

NOW = 1_800_000_000


def card(body: str) -> str:
    return body


def scope(*paths: str, out: str = "none") -> str:
    lines = ["## Objective", "test card", "", "## Scope", "IN:"]
    lines += [f"- `{p}`" for p in paths]
    lines += ["OUT:", f"- {out}", "", "## Acceptance criteria", "none"]
    return "\n".join(lines)


def make_db(tmp_path: Path, ready: list[dict], running: list[dict]) -> Path:
    db = tmp_path / "board.db"
    conn = sqlite3.connect(db)
    conn.execute(
        """create table tasks (
            id text primary key, title text, body text, assignee text,
            status text, priority integer default 0, created_at integer,
            claim_lock text, claim_expires integer, last_heartbeat_at integer,
            worker_pid integer, started_at integer
        )"""
    )
    for row in ready:
        conn.execute(
            "insert into tasks (id,title,body,assignee,status,priority,created_at) values (?,?,?,?,?,?,?)",
            (
                row["id"],
                row.get("title", row["id"]),
                row["body"],
                row.get("assignee", "coader"),
                "ready",
                row.get("priority", 0),
                row.get("created_at", 1),
            ),
        )
    for row in running:
        conn.execute(
            "insert into tasks (id,title,body,assignee,status,priority,created_at,"
            "claim_expires,last_heartbeat_at,worker_pid,started_at) values (?,?,?,?,?,?,?,?,?,?,?)",
            (
                row["id"],
                row.get("title", row["id"]),
                row["body"],
                row.get("assignee", "coader"),
                "running",
                row.get("priority", 0),
                row.get("created_at", 1),
                row.get("claim_expires", NOW + 600),
                row.get("last_heartbeat_at", NOW - 10),
                row.get("worker_pid", 1234),
                row.get("started_at", NOW - 60),
            ),
        )
    conn.commit()
    conn.close()
    return db


# --------------------------------------------------------------------------
# Parsing: Scope IN lists declared paths, one per line
# --------------------------------------------------------------------------

def test_parse_scope_in_one_path_per_line():
    body = (
        "## Objective\nsomething\n\n## Scope\nIN:\n"
        "- `src/EdMoza.Weapons/WeaponEngine.cs`\n"
        "- `src/EdMoza.Weapons/WeaponsRuntime.cs`\n"
        "- src/EdMoza.Weapons/\n"
        "OUT:\n- `docs/OTHER.md`\n"
    )
    assert pc.parse_scope_paths(body) == [
        "src/EdMoza.Weapons/WeaponEngine.cs",
        "src/EdMoza.Weapons/WeaponsRuntime.cs",
        "src/EdMoza.Weapons/",
    ]


def test_parse_ignores_prose_lines_and_sections_outside_in():
    body = (
        "## Objective\nTouch `src/Nope.cs`\n\n"
        "## Scope\nIN:\n"
        "- normalising separators and case\n"
        "- some descriptive sentence about behaviour\n"
        "- `scripts/path_conflict.py`\n"
        "OUT:\n- `scripts/other.py`\n"
    )
    assert pc.parse_scope_paths(body) == ["scripts/path_conflict.py"]


def test_parse_empty_or_missing_scope_is_unknown():
    assert pc.parse_scope_paths("") == []
    assert pc.parse_scope_paths("## Objective\nno scope here\n") == []
    assert pc.parse_scope_paths("## Scope\nIN:\nOUT:\n") == []


def test_parse_windows_paths_and_no_backticks():
    body = "## Scope\nIN:\n- src\\EdMoza.Weapons\\Models.cs\n* .\\src\\EdMoza.Weapons\\\nOUT:\n"
    assert pc.parse_scope_paths(body) == [
        "src\\EdMoza.Weapons\\Models.cs",
        ".\\src\\EdMoza.Weapons\\",
    ]


def test_parse_stops_at_next_heading_when_no_out_marker():
    body = "## Scope\nIN:\n- `src/A.cs`\n\n## Acceptance criteria\n- `src/B.cs`\n"
    assert pc.parse_scope_paths(body) == ["src/A.cs"]


# --------------------------------------------------------------------------
# Normalisation: ./ prefix, separators, case
# --------------------------------------------------------------------------

def test_dot_slash_variants_conflict():
    assert pc.paths_conflict("./src/x.cs", "src/x.cs")
    assert pc.paths_conflict("src/x.cs", "././src/x.cs")


def test_backslash_and_slash_conflict():
    assert pc.paths_conflict(
        "src\\EdMoza.Weapons\\WeaponsRuntime.cs",
        "src/EdMoza.Weapons/WeaponsRuntime.cs",
    )


def test_case_differences_conflict():
    assert pc.paths_conflict(
        "src/EdMoza.Weapons/WeaponsRuntime.cs",
        "SRC/edmoza.weapons/weaponsruntime.cs",
    )
    assert pc.paths_conflict("C:\\Repo\\Src\\X.cs", "c:/repo/src/x.cs")


# --------------------------------------------------------------------------
# Fixtures required by the card
# --------------------------------------------------------------------------

def test_overlap_file_vs_file():
    a = pc.parse_scope_paths(scope("./src/EdMoza.Weapons/WeaponsRuntime.cs"))
    b = pc.parse_scope_paths(scope("src/EdMoza.Weapons/WeaponsRuntime.cs"))
    assert pc.find_overlap(a, b) == (
        "./src/EdMoza.Weapons/WeaponsRuntime.cs",
        "src/EdMoza.Weapons/WeaponsRuntime.cs",
    )


def test_overlap_dir_vs_file():
    a = pc.parse_scope_paths(scope("src/EdMoza.Weapons/"))
    b = pc.parse_scope_paths(scope("src/EdMoza.Weapons/WeaponsRuntime.cs"))
    assert pc.find_overlap(a, b) is not None
    assert pc.find_overlap(b, a) is not None
    # a sibling directory with the same textual prefix must NOT conflict
    c = pc.parse_scope_paths(scope("src/EdMoza.Weapons.Tests/WeaponsRuntimeTests.cs"))
    assert pc.find_overlap(a, c) is None


def test_overlap_dir_vs_nested_dir():
    assert pc.paths_conflict("src/", "src/EdMoza.Weapons/")
    assert not pc.paths_conflict("src/EdMoza.Weapons/", "src/EdMoza.Weapons.Tests/")


def test_disjoint_pair_does_not_conflict():
    a = pc.parse_scope_paths(scope("src/EdMoza.Weapons/WeaponsRuntime.cs"))
    b = pc.parse_scope_paths(scope("docs/FILE-OWNERSHIP.md", "scripts/path_conflict.py"))
    assert pc.find_overlap(a, b) is None
    assert not pc.paths_conflict(
        "src/EdMoza.Weapons/WeaponsRuntime.cs", "src/EdMoza.Weapons/Models.cs"
    )


def test_unknown_scope_pairs():
    known = pc.parse_scope_paths(scope("src/EdMoza.Weapons/WeaponEngine.cs"))
    assert pc.parse_scope_paths("## Objective\nno paths\n") == []
    # Unknown scope conflicts with everything: a no-path card may only run alone.
    assert pc.card_scope_conflict([], known) == "unknown_scope"
    assert pc.card_scope_conflict(known, []) == "unknown_scope"
    assert pc.card_scope_conflict([], []) == "unknown_scope"
    # Two known disjoint cards do not conflict.
    assert pc.card_scope_conflict(known, known) == "path_conflict"
    assert pc.card_scope_conflict(known, ["docs/OTHER.md"]) is None


# --------------------------------------------------------------------------
# Dispatcher decisions over the board DB
# --------------------------------------------------------------------------

def test_dispatcher_skips_second_overlapping_card(tmp_path):
    db = make_db(
        tmp_path,
        ready=[
            {"id": "t_aaaa0001", "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs")},
            {"id": "t_aaaa0002", "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs")},
        ],
        running=[
            {"id": "t_run00001", "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs")},
        ],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    by_id = {d.card_id: d for d in decisions}
    # Ready cards whose path overlaps the running card are skipped with the
    # exact dispatcher log line.
    assert not by_id["t_aaaa0001"].allowed
    assert by_id["t_aaaa0001"].line == (
        "SKIP t_aaaa0001: path conflict with t_run00001"
    )
    assert by_id["t_aaaa0001"].conflict_with == "t_run00001"
    # The second card has the same declared path and is also skipped.
    assert by_id["t_aaaa0002"].line == (
        "SKIP t_aaaa0002: path conflict with t_run00001"
    )


def test_dispatcher_skips_ready_card_against_running_card(tmp_path):
    db = make_db(
        tmp_path,
        ready=[
            {"id": "t_ready001", "body": scope("./src/EdMoza.Weapons/WeaponsRuntime.cs")},
        ],
        running=[
            {"id": "t_run00001", "body": scope("SRC\\EdMoza.Weapons\\WeaponsRuntime.cs")},
        ],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    assert [d.line for d in decisions] == [
        "SKIP t_ready001: path conflict with t_run00001"
    ]


def test_dispatcher_allows_disjoint_card_against_running(tmp_path):
    db = make_db(
        tmp_path,
        ready=[{"id": "t_ready001", "body": scope("docs/FILE-OWNERSHIP.md")}],
        running=[
            {"id": "t_run00001", "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs")},
        ],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    assert decisions[0].allowed
    assert decisions[0].line == "ALLOW t_ready001"


def test_dispatcher_unknown_scope_never_dispatches_while_another_runs(tmp_path):
    db = make_db(
        tmp_path,
        ready=[{"id": "t_unknown1", "body": "## Objective\nno paths declared\n"}],
        running=[
            {"id": "t_run00001", "body": scope("docs/FILE-OWNERSHIP.md")},
        ],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    assert not decisions[0].allowed
    assert decisions[0].reason == "unknown_scope"
    assert decisions[0].conflict_with == "t_run00001"
    assert decisions[0].line == (
        "SKIP t_unknown1: unknown scope while t_run00001 is running"
    )


def test_dispatcher_unknown_scope_allowed_alone(tmp_path):
    db = make_db(
        tmp_path,
        ready=[{"id": "t_unknown1", "body": "## Objective\nno paths declared\n"}],
        running=[],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    assert decisions[0].allowed


def test_declared_card_blocked_by_running_unknown_scope(tmp_path):
    db = make_db(
        tmp_path,
        ready=[{"id": "t_ready001", "body": scope("docs/FILE-OWNERSHIP.md")}],
        running=[{"id": "t_run00001", "body": "## Objective\nno paths declared\n"}],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    assert not decisions[0].allowed
    assert decisions[0].line == (
        "SKIP t_ready001: unknown scope while t_run00001 is running"
    )


def test_dispatcher_skips_one_of_two_ready_overlapping_when_none_running(tmp_path):
    """First ready card is allowed; the second conflicts with the first's claim."""
    db = make_db(
        tmp_path,
        ready=[
            {"id": "t_aaaa0001", "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs"),
             "created_at": 1, "priority": 10},
            {"id": "t_aaaa0002", "body": scope("./src/EdMoza.Weapons/WeaponsRuntime.cs"),
             "created_at": 2, "priority": 10},
        ],
        running=[],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    by_id = {d.card_id: d for d in decisions}
    assert by_id["t_aaaa0001"].allowed
    assert not by_id["t_aaaa0002"].allowed
    assert by_id["t_aaaa0002"].line == (
        "SKIP t_aaaa0002: path conflict with t_aaaa0001"
    )


def test_dispatcher_allows_disjoint_pair(tmp_path):
    db = make_db(
        tmp_path,
        ready=[
            {"id": "t_aaaa0001", "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs")},
            {"id": "t_aaaa0002", "body": scope("docs/FILE-OWNERSHIP.md")},
        ],
        running=[],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    assert all(d.allowed for d in decisions)


# --------------------------------------------------------------------------
# Stale running cards expire with the dispatcher's own stale handling
# --------------------------------------------------------------------------

def test_stale_running_card_does_not_block(tmp_path):
    db = make_db(
        tmp_path,
        ready=[{"id": "t_ready001", "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs")}],
        running=[
            {
                "id": "t_stale001",
                "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs"),
                "claim_expires": NOW - 3600,
                "last_heartbeat_at": NOW - 7200,
            }
        ],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    assert decisions[0].allowed


def test_fresh_heartbeat_running_card_still_blocks_even_if_claim_expired(tmp_path):
    db = make_db(
        tmp_path,
        ready=[{"id": "t_ready001", "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs")}],
        running=[
            {
                "id": "t_live0001",
                "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs"),
                "claim_expires": NOW - 60,
                "last_heartbeat_at": NOW - 30,
            }
        ],
    )
    decisions, warning = pc.check_board(db, now=NOW)
    assert warning is None
    assert decisions[0].line == "SKIP t_ready001: path conflict with t_live0001"


# --------------------------------------------------------------------------
# Degradation: unreadable DB allows + warns instead of blocking everything
# --------------------------------------------------------------------------

def test_unreadable_db_degrades_to_allow_with_warning(tmp_path):
    missing = tmp_path / "does-not-exist.db"
    decisions, warning = pc.check_board(missing, now=NOW)
    assert decisions == []
    assert warning is not None
    assert "unreadable" in warning.lower() or "allow" in warning.lower()
    assert pc.allow_all_on_degradation(warning) is True


def test_db_without_tasks_table_degrades(tmp_path):
    bad = tmp_path / "bad.db"
    sqlite3.connect(bad).execute("create table nope (x int)").connection.commit()
    decisions, warning = pc.check_board(bad, now=NOW)
    assert decisions == []
    assert warning


def test_cli_unreadable_db_exit_zero_with_warning(tmp_path):
    proc = subprocess.run(
        [
            sys.executable,
            str(ROOT / "scripts" / "path_conflict.py"),
            "--db",
            str(tmp_path / "missing.db"),
            "--now",
            str(NOW),
        ],
        capture_output=True,
        text=True,
    )
    assert proc.returncode == 0
    assert "WARNING" in proc.stderr


def test_cli_json_output(tmp_path):
    db = make_db(
        tmp_path,
        ready=[{"id": "t_ready001", "body": scope("docs/FILE-OWNERSHIP.md")}],
        running=[
            {"id": "t_run00001", "body": scope("src/EdMoza.Weapons/WeaponsRuntime.cs")}
        ],
    )
    proc = subprocess.run(
        [
            sys.executable,
            str(ROOT / "scripts" / "path_conflict.py"),
            "--db",
            str(db),
            "--now",
            str(NOW),
            "--json",
        ],
        capture_output=True,
        text=True,
    )
    assert proc.returncode == 0
    data = json.loads(proc.stdout)
    assert data["degraded"] is False
    assert data["decisions"][0]["allowed"] is True
