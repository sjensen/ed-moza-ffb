#!/usr/bin/env python3
"""Gate tests for ``scripts/story_lint.py``.

FROZEN for card t_4b80baf0 — these assertions may not be loosened to make the
implementation pass.

The lint decides whether a story card is ready to be dispatched. A card is ready
only when its body carries all seven required sections of
``docs/STORY-TEMPLATE.md`` **as markdown headings**:

    Objective, Scope, Acceptance criteria, Test gate, Constraints,
    Evidence required, Failure modes to watch

Prose that merely mentions a section name does not count.
"""

from __future__ import annotations

import importlib.util
import json
import os
import shutil
import sqlite3
import stat
import subprocess
import sys
from pathlib import Path

import pytest

REPO_ROOT = Path(__file__).resolve().parents[2]
LINT_PATH = REPO_ROOT / "scripts" / "story_lint.py"

REQUIRED = (
    "Objective",
    "Scope",
    "Acceptance criteria",
    "Test gate",
    "Constraints",
    "Evidence required",
    "Failure modes to watch",
)


# --------------------------------------------------------------------------- #
# module loading
# --------------------------------------------------------------------------- #

def _load_lint():
    """Import scripts/story_lint.py by path (scripts/ is not a package)."""
    assert LINT_PATH.is_file(), f"missing {LINT_PATH}"
    spec = importlib.util.spec_from_file_location("story_lint", LINT_PATH)
    assert spec is not None and spec.loader is not None, f"cannot load {LINT_PATH}"
    module = importlib.util.module_from_spec(spec)
    sys.modules.setdefault("story_lint", module)
    spec.loader.exec_module(module)
    return module


@pytest.fixture(scope="module")
def lint():
    return _load_lint()


# --------------------------------------------------------------------------- #
# fixture bodies
# --------------------------------------------------------------------------- #

def _card_body(missing: str | None = None) -> str:
    """A full seven-section story body, optionally with one section removed."""
    sections = {
        "Objective": "The Diagnostics panel shows the live tap state "
                     "and says 'unknown' when it is unavailable.",
        "Scope": "IN:\n- `src/EdMoza.Harness/Diagnostics.cs`\n\nOUT:\n- packaging",
        "Acceptance criteria": "- `dotnet test` prints `610 passing, 0 failing`\n"
                               "- the app shows `unknown` when no tap is attached",
        "Test gate": "- `src/EdMoza.Harness.Tests/DiagnosticsTests.cs` (FROZEN)\n"
                     "- `dotnet test --filter Diagnostics` -> `12 passing, 0 failing`",
        "Constraints": "- Branch `wt/t_00000000`; no commits to `main`\n"
                       "- stdlib only, no new dependencies",
        "Evidence required": "- the command and its real output in the completion note\n"
                             "- the commit sha, pushed to origin",
        "Failure modes to watch": "- reading tap state from config instead of the live runtime\n"
                                  "- leaving the old counter beside the new readout",
    }
    if missing is not None:
        assert missing in sections, missing
        del sections[missing]
    return "\n\n".join(f"## {name}\n\n{body}" for name, body in sections.items())


FULL_BODY = _card_body()
SHORT_BODY = "\n".join(
    f"## {name}\n\nok" for name in REQUIRED
)


# --------------------------------------------------------------------------- #
# fixture board DB (same column names the real board uses)
# --------------------------------------------------------------------------- #

def _make_db(path: Path, cards) -> Path:
    con = sqlite3.connect(path)
    con.execute(
        """
        CREATE TABLE tasks (
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            body TEXT,
            assignee TEXT,
            status TEXT NOT NULL,
            created_by TEXT,
            created_at REAL NOT NULL,
            started_at REAL,
            completed_at REAL
        )
        """
    )
    for card in cards:
        con.execute(
            "INSERT INTO tasks (id, title, body, assignee, status, created_by, created_at)"
            " VALUES (?, ?, ?, ?, ?, ?, ?)",
            (
                card["id"],
                card.get("title", "Untitled story"),
                card.get("body", ""),
                card.get("assignee", "coader"),
                card.get("status", "ready"),
                "user",
                card.get("created_at", 1797867699.0),
            ),
        )
    con.commit()
    con.close()
    return path


@pytest.fixture()
def board(tmp_path: Path) -> Path:
    """A board with one valid card, one card missing 'Test gate', one empty body."""
    return _make_db(
        tmp_path / "kanban.db",
        [
            {"id": "t_valid0001", "title": "Valid card", "body": FULL_BODY},
            {"id": "t_notest002", "title": "No test gate", "body": _card_body("Test gate")},
            {"id": "t_empty0003", "title": "Empty body", "body": ""},
        ],
    )


# --------------------------------------------------------------------------- #
# section detection: structural, not substring
# --------------------------------------------------------------------------- #

def test_required_sections_are_the_seven_template_sections(lint):
    assert tuple(lint.REQUIRED_SECTIONS) == REQUIRED


def test_valid_card_has_no_missing_sections(lint):
    assert lint.lint_body(FULL_BODY) == ()


@pytest.mark.parametrize("section", REQUIRED)
def test_each_missing_section_is_named_exactly(lint, section):
    missing = lint.lint_body(_card_body(section))
    assert missing == (section,), f"expected exactly [{section!r}], got {missing!r}"


def test_short_but_complete_body_passes(lint):
    assert len(SHORT_BODY) < 200, "fixture is supposed to be short"
    assert lint.lint_body(SHORT_BODY) == ()


def test_empty_body_is_a_normal_fail_not_a_traceback(lint):
    assert lint.lint_body("") == REQUIRED
    assert lint.lint_body(None) == REQUIRED


def test_whitespace_only_body_fails_all_sections(lint):
    assert lint.lint_body("   \n\n\t\n") == REQUIRED


def test_prose_mention_of_a_section_name_is_not_a_section(lint):
    """The word 'acceptance' in a sentence must NOT satisfy 'Acceptance criteria'."""
    prose = FULL_BODY.replace("## Acceptance criteria", "Notes")
    prose = prose.replace("## Objective", "## Objective")  # keep the rest intact
    prose = prose.replace(
        "The Diagnostics panel shows",
        "Acceptance criteria live in the sibling QA card. The Diagnostics panel shows",
    )
    missing = lint.lint_body(prose)
    assert missing == ("Acceptance criteria",), (
        "prose containing 'acceptance criteria' must not count as the section heading;"
        f" got {missing!r}"
    )


def test_section_name_in_a_bullet_or_bold_run_is_not_a_heading(lint):
    body = FULL_BODY.replace("## Test gate", "- **Test gate**: covered by the QA card")
    assert lint.lint_body(body) == ("Test gate",)


def test_heading_inside_a_code_fence_is_not_a_section(lint):
    body = FULL_BODY.replace(
        "## Evidence required",
        "```markdown\n## Evidence required\n```",
    )
    missing = lint.lint_body(body)
    assert missing == ("Evidence required",)


@pytest.mark.parametrize(
    "heading",
    [
        "## Test gate",
        "### Test gate",
        "# Test gate",
        "## **Test gate**",
        "## Test gate:",
        "## Test gate ##",
        "## 2. Test gate",
    ],
)
def test_heading_style_variants_count_as_the_section(lint, heading):
    body = FULL_BODY.replace("## Test gate", heading)
    assert lint.lint_body(body) == ()


def test_heading_text_is_matched_case_insensitively(lint):
    body = FULL_BODY.replace("## Test gate", "## TEST GATE")
    assert lint.lint_body(body) == ()


# --------------------------------------------------------------------------- #
# CLI: report, exit codes, --since, read-only access
# --------------------------------------------------------------------------- #

def test_report_names_id_title_and_exact_missing_sections(lint, board, capsys):
    code = lint.main(["--db", str(board)])
    out = capsys.readouterr().out
    assert code == 1
    assert "PASS" in out and "t_valid0001" in out and "Valid card" in out
    fail_line = next(line for line in out.splitlines() if "t_notest002" in line)
    assert "FAIL" in fail_line
    assert "No test gate" in fail_line
    assert "Test gate" in fail_line
    # exactly the one missing section, and no other section name dragged in
    assert "Acceptance criteria" not in fail_line
    assert "Constraints" not in fail_line


def test_exit_code_is_zero_when_every_examined_card_passes(lint, tmp_path, capsys):
    db = _make_db(tmp_path / "good.db", [{"id": "t_good00001", "title": "Good", "body": FULL_BODY}])
    assert lint.main(["--db", str(db)]) == 0
    assert "PASS t_good00001" in capsys.readouterr().out


def test_exit_code_is_one_when_any_examined_card_fails(lint, tmp_path, capsys):
    db = _make_db(
        tmp_path / "bad.db",
        [{"id": "t_ok0000001", "title": "Ok", "body": FULL_BODY},
         {"id": "t_bad000001", "title": "Bad", "body": _card_body("Scope")}],
    )
    assert lint.main(["--db", str(db)]) == 1
    out = capsys.readouterr().out
    assert "FAIL t_bad000001" in out
    assert "Scope" in next(l for l in out.splitlines() if "t_bad000001" in l)


def test_empty_body_card_is_reported_not_raised(lint, tmp_path, capsys):
    """The M1 gates were 85-character bodies: they fail, they do not traceback."""
    db = _make_db(tmp_path / "empty.db", [{"id": "t_m1gate001", "title": "M1 gate", "body": ""}])
    assert lint.main(["--db", str(db)]) == 1
    out = capsys.readouterr().out
    line = next(l for l in out.splitlines() if "t_m1gate001" in l)
    assert "FAIL" in line
    for section in REQUIRED:
        assert section in line


def test_since_reports_debt_separately_without_gating_it(lint, tmp_path, capsys):
    """Pre-existing debt must be reported, and must not decide the exit code."""
    old = 1797000000.0   # 2026-12-11-ish, before the gate date
    new = 1797900000.0   # after the gate date
    db = _make_db(
        tmp_path / "mixed.db",
        [
            {"id": "t_debt00001", "title": "Old thin card", "body": "", "created_at": old},
            {"id": "t_new000001", "title": "New thin card", "body": "", "created_at": new},
        ],
    )
    code = lint.main(["--db", str(db), "--since", "2026-12-21T00:00:00Z"])
    out = capsys.readouterr().out
    assert code == 1, "the post-since card still fails, so the gate fails"
    assert "t_new000001" in out
    assert "t_debt00001" in out
    debt_block = out.split("DEBT", 1)[1] if "DEBT" in out else ""
    assert "t_debt00001" in debt_block, "pre-existing debt must be reported in its own section"
    assert "t_new000001" not in debt_block


def test_since_only_debt_exits_zero(lint, tmp_path, capsys):
    db = _make_db(
        tmp_path / "debt.db",
        [{"id": "t_debt00002", "title": "Old thin card", "body": "",
          "created_at": 1797000000.0}],
    )
    assert lint.main(["--db", str(db), "--since", "2026-12-21T00:00:00Z"]) == 0
    out = capsys.readouterr().out
    assert "t_debt00002" in out


def test_since_accepts_a_plain_date(lint, tmp_path):
    db = _make_db(
        tmp_path / "date.db",
        [{"id": "t_debt00003", "title": "Old", "body": "", "created_at": 1797000000.0}],
    )
    assert lint.main(["--db", str(db), "--since", "2026-12-21"]) == 0


def test_json_output_is_machine_readable(lint, board, capsys):
    code = lint.main(["--db", str(board), "--json"])
    payload = json.loads(capsys.readouterr().out)
    assert code == 1
    by_id = {c["id"]: c for c in payload["cards"]}
    assert by_id["t_valid0001"]["ok"] is True
    assert by_id["t_valid0001"]["missing"] == []
    assert by_id["t_notest002"]["ok"] is False
    assert by_id["t_notest002"]["missing"] == ["Test gate"]
    assert len(by_id["t_empty0003"]["missing"]) == 7


def test_body_length_is_only_a_secondary_signal(lint, tmp_path, capsys):
    """A long card with no criteria still fails; a short complete card passes."""
    long_junk = "## Notes\n\n" + ("word " * 400)
    db = _make_db(
        tmp_path / "len.db",
        [
            {"id": "t_long00001", "title": "Long but empty", "body": long_junk},
            {"id": "t_short0001", "title": "Short but complete", "body": SHORT_BODY},
        ],
    )
    code = lint.main(["--db", str(db), "--json"])
    payload = json.loads(capsys.readouterr().out)
    by_id = {c["id"]: c for c in payload["cards"]}
    assert code == 1
    assert by_id["t_long00001"]["ok"] is False
    assert by_id["t_long00001"]["missing"] == list(REQUIRED)
    assert by_id["t_short0001"]["ok"] is True


def test_only_the_requested_statuses_are_examined(lint, tmp_path, capsys):
    db = _make_db(
        tmp_path / "status.db",
        [
            {"id": "t_ready0001", "title": "Ready", "body": FULL_BODY, "status": "ready"},
            {"id": "t_done00001", "title": "Done junk", "body": "", "status": "done"},
        ],
    )
    assert lint.main(["--db", str(db), "--status", "ready"]) == 0
    out = capsys.readouterr().out
    assert "t_ready0001" in out
    assert "t_done00001" not in out


def test_board_db_is_opened_read_only(lint, board):
    """--db access must be mode=ro: a write through the lint connection is refused."""
    con = lint.connect_readonly(board)
    try:
        with pytest.raises(sqlite3.OperationalError):
            con.execute("UPDATE tasks SET title = 'mutated' WHERE id = 't_valid0001'")
            con.commit()
    finally:
        con.close()
    check = sqlite3.connect(board)
    try:
        title = check.execute(
            "SELECT title FROM tasks WHERE id = 't_valid0001'"
        ).fetchone()[0]
    finally:
        check.close()
    assert title == "Valid card"


def test_lint_does_not_modify_the_board_file(lint, board, capsys):
    before = board.read_bytes()
    before_meta = board.stat()
    lint.main(["--db", str(board)])
    capsys.readouterr()
    assert board.read_bytes() == before
    assert board.stat().st_mtime == before_meta.st_mtime
    assert not (board.parent / "kanban.db-wal").exists(), "no WAL side files from a read-only run"


def test_read_only_board_on_disk_still_lints(lint, tmp_path, capsys):
    """A board file without write permission must still be readable (mode=ro)."""
    if os.geteuid() == 0:  # pragma: no cover - root ignores the permission bits
        pytest.skip("running as root: permission bits do not restrict access")
    db = _make_db(tmp_path / "locked.db", [{"id": "t_locked001", "title": "Locked", "body": FULL_BODY}])
    os.chmod(db, stat.S_IRUSR | stat.S_IRGRP | stat.S_IROTH)
    try:
        assert lint.main(["--db", str(db)]) == 0
    finally:
        os.chmod(db, stat.S_IRUSR | stat.S_IWUSR)


# --------------------------------------------------------------------------- #
# the real board: must not crash, and must resolve --board <slug>
# --------------------------------------------------------------------------- #

REAL_BOARD_DB = Path(
    os.environ.get("HERMES_KANBAN_BOARDS_DIR", "~/.hermes/kanban/boards")
).expanduser() / "ed-moza-ffb" / "kanban.db"


@pytest.mark.skipif(not REAL_BOARD_DB.is_file(), reason="real board DB not present")
def test_runs_against_a_copy_of_the_real_board(lint, tmp_path, capsys):
    copy = tmp_path / "kanban.db"
    shutil.copyfile(REAL_BOARD_DB, copy)
    code = lint.main(["--db", str(copy), "--json"])
    payload = json.loads(capsys.readouterr().out)
    assert code in (0, 1)
    assert payload["cards"], "the real board has live cards"
    for card in payload["cards"]:
        assert isinstance(card["missing"], list)
        assert card["ok"] is (not card["missing"])


# --------------------------------------------------------------------------- #
# real subprocess invocation (what CI and the dispatcher actually run)
# --------------------------------------------------------------------------- #

def test_cli_subprocess_exit_codes(tmp_path):
    good = _make_db(tmp_path / "sub_good.db", [{"id": "t_sub000001", "title": "G", "body": FULL_BODY}])
    bad = _make_db(tmp_path / "sub_bad.db", [{"id": "t_sub000002", "title": "B", "body": ""}])

    ok_run = subprocess.run(
        [sys.executable, str(LINT_PATH), "--db", str(good)],
        capture_output=True, text=True, cwd=str(REPO_ROOT),
    )
    assert ok_run.returncode == 0, ok_run.stdout + ok_run.stderr
    assert "PASS t_sub000001" in ok_run.stdout

    bad_run = subprocess.run(
        [sys.executable, str(LINT_PATH), "--db", str(bad)],
        capture_output=True, text=True, cwd=str(REPO_ROOT),
    )
    assert bad_run.returncode == 1, bad_run.stdout + bad_run.stderr
    assert "FAIL t_sub000002" in bad_run.stdout
    assert "Traceback" not in bad_run.stderr
