"""Tests for the ownership-map derivation + drift check.

Run: python3 -m pytest scripts/tests/test_ownership_map.py -q

These build a throwaway git repository so the derivation rules are exercised
against real ``git log`` output rather than a fixture string.
"""
from __future__ import annotations

import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))

import ownership_map as om  # noqa: E402

SCRIPT = ROOT / "scripts" / "ownership_map.py"


def git(repo: Path, *args: str) -> str:
    proc = subprocess.run(
        ["git", "-C", str(repo), *args], capture_output=True, text=True, timeout=120
    )
    assert proc.returncode == 0, proc.stderr
    return proc.stdout


@pytest.fixture
def repo(tmp_path: Path) -> Path:
    root = tmp_path / "repo"
    root.mkdir()
    git(root, "init", "-q", "-b", "main")
    git(root, "config", "user.email", "test@example.com")
    git(root, "config", "user.name", "Test")
    return root


def commit(repo: Path, filename: str, subject: str, content: str | None = None) -> None:
    target = repo / filename
    target.parent.mkdir(parents=True, exist_ok=True)
    existing = target.read_text(encoding="utf-8") if target.exists() else ""
    target.write_text(existing + (content if content is not None else subject) + "\n", encoding="utf-8")
    git(repo, "add", "-A")
    git(repo, "commit", "-q", "-m", subject)


def test_subject_card_ids_make_multi_card_files(repo: Path):
    commit(repo, "a.txt", "feat: one (t_aaaaaaaa)")
    commit(repo, "a.txt", "feat: two (t_bbbbbbbb)")
    commit(repo, "solo.txt", "feat: solo (t_aaaaaaaa)")
    commit(repo, "nocard.txt", "chore: maintenance")
    derived = om.derive(repo, since="10 years ago").multi_card()
    assert derived == {"a.txt": ["t_aaaaaaaa", "t_bbbbbbbb"]}


def test_branch_unique_commit_is_attributed_to_branch_card(repo: Path):
    commit(repo, "a.txt", "feat: base (t_aaaaaaaa)")
    git(repo, "checkout", "-q", "-b", "wt/t_cccccccc")
    commit(repo, "a.txt", "feat: no id in subject")
    git(repo, "checkout", "-q", "main")
    derived = om.derive(repo, since="10 years ago", base="main").multi_card()
    assert "t_cccccccc" in derived["a.txt"]
    assert "t_aaaaaaaa" in derived["a.txt"]


def test_merge_commits_are_excluded(repo: Path):
    commit(repo, "a.txt", "feat: one (t_aaaaaaaa)")
    git(repo, "checkout", "-q", "-b", "side")
    commit(repo, "b.txt", "feat: side (t_bbbbbbbb)")
    git(repo, "checkout", "-q", "main")
    commit(repo, "a.txt", "feat: main (t_aaaaaaaa)")
    git(repo, "merge", "-q", "--no-ff", "-m", "merge side (t_bbbbbbbb)", "side")
    derived = om.derive(repo, since="10 years ago", base="main").multi_card()
    assert "a.txt" not in derived or derived["a.txt"] == ["t_aaaaaaaa"]
    assert "b.txt" not in derived


def test_parse_doc_reads_table_rows_and_ignores_other_tables():
    doc = """
| File | Card ids that touched it | Ownership note |
|---|---|---|
| `a.txt` | `t_aaaaaaaa`, `t_bbbbbbbb` | note |

| Other | Thing |
|---|---|
| `z.txt` | `t_zzzzzzzz` |
"""
    parsed = om.parse_doc(doc)
    assert parsed == {"a.txt": ["t_aaaaaaaa", "t_bbbbbbbb"]}


def test_diff_reports_missing_file_and_missing_card():
    derived = {"a.txt": ["t_aaaaaaaa", "t_bbbbbbbb"], "b.txt": ["t_aaaaaaaa", "t_cccccccc"]}
    documented = {"a.txt": ["t_aaaaaaaa", "t_bbbbbbbb"], "b.txt": ["t_aaaaaaaa"]}
    drift = om.diff(derived, documented)
    assert drift.missing_files == []
    assert drift.missing_cards == {"b.txt": ["t_cccccccc"]}
    assert drift.ok is False


def test_diff_reports_missing_file():
    drift = om.diff({"new.cs": ["t_aaaaaaaa", "t_bbbbbbbb"]}, {})
    assert drift.missing_files == ["new.cs"]
    assert drift.ok is False


def test_diff_ok_when_doc_is_superset():
    derived = {"a.txt": ["t_aaaaaaaa", "t_bbbbbbbb"]}
    documented = {"a.txt": ["t_aaaaaaaa", "t_bbbbbbbb", "t_cccccccc"]}
    drift = om.diff(derived, documented)
    assert drift.ok is True
    assert drift.doc_only_cards == {"a.txt": ["t_cccccccc"]}


def test_cli_check_exits_1_on_drift_and_0_when_clean(repo: Path, tmp_path: Path):
    commit(repo, "a.txt", "feat: one (t_aaaaaaaa)")
    commit(repo, "a.txt", "feat: two (t_bbbbbbbb)")
    doc = tmp_path / "map.md"

    doc.write_text("| File | Card ids that touched it | Ownership note |\n|---|---|---|\n", "utf-8")
    proc = subprocess.run(
        [sys.executable, str(SCRIPT), "--repo", str(repo), "--since", "10 years ago",
         "--base", "main", "--check", str(doc)],
        capture_output=True, text=True, timeout=120,
    )
    assert proc.returncode == 1
    assert "MISSING FILES" in proc.stdout
    assert "a.txt" in proc.stdout

    doc.write_text(
        "| File | Card ids that touched it | Ownership note |\n|---|---|---|\n"
        "| `a.txt` | `t_aaaaaaaa`, `t_bbbbbbbb` | note |\n",
        "utf-8",
    )
    proc = subprocess.run(
        [sys.executable, str(SCRIPT), "--repo", str(repo), "--since", "10 years ago",
         "--base", "main", "--check", str(doc)],
        capture_output=True, text=True, timeout=120,
    )
    assert proc.returncode == 0
    assert "OK: ownership table matches git history" in proc.stdout


def test_header_count_drift_flags_contradiction():
    doc = "> Window: last 30 days (136 non-merge commits, 53 files touched by more than one card)."
    assert om.header_count_drift(doc, 137, 53) == [
        "header says 136 non-merge commits; history has 137"
    ]
    assert om.header_count_drift(doc, 136, 53) == []
    assert om.header_count_drift("> Window: last 30 days. No numbers here.", 137, 53) == []


def test_cli_emit_prints_rows(repo: Path):
    commit(repo, "a.txt", "feat: one (t_aaaaaaaa)")
    commit(repo, "a.txt", "feat: two (t_bbbbbbbb)")
    proc = subprocess.run(
        [sys.executable, str(SCRIPT), "--repo", str(repo), "--since", "10 years ago",
         "--base", "main", "--emit"],
        capture_output=True, text=True, timeout=120,
    )
    assert proc.returncode == 0
    assert "| `a.txt` | `t_aaaaaaaa`, `t_bbbbbbbb` |" in proc.stdout


def _merged_wt_branch(repo: Path, merge_subject: str) -> None:
    """main: a.txt by t_aaaaaaaa; wt/t_cccccccc adds an id-less a.txt commit; merge."""
    commit(repo, "a.txt", "feat: base (t_aaaaaaaa)")
    git(repo, "checkout", "-q", "-b", "wt/t_cccccccc")
    commit(repo, "a.txt", "feat: no id in subject")
    git(repo, "checkout", "-q", "main")
    commit(repo, "b.txt", "feat: main only (t_aaaaaaaa)")
    git(repo, "merge", "-q", "--no-ff", "-m", merge_subject, "wt/t_cccccccc")


def test_merge_commit_inherits_card_ids_of_the_merged_branch(repo: Path):
    """A merged wt/<card> branch still attributes the commits it brought in.

    Once the branch is an ancestor of the base, ``rev-list <branch> --not base``
    is empty, so the branch rule alone can never attribute a merged branch.  The
    merge commit records the fold, and its second parent is the branch tip.
    """
    _merged_wt_branch(repo, "merge: work (t_cccccccc) — PASS review t_dddddddd")
    derived = om.derive(repo, since="10 years ago", base="main")
    assert derived.multi_card() == {"a.txt": ["t_aaaaaaaa", "t_cccccccc"]}
    assert derived.unattributed_commits == 0
    assert derived.merge_attributed_commits == 1


def test_merge_does_not_inherit_ids_of_cards_named_in_the_merge_subject(repo: Path):
    """Only the merged branch's card is inherited — not every id in the subject.

    Review/QA cards are named in merge subjects (``— PASS review t_xxxxxxxx``)
    but author no commits; inheriting them would mark every merged file
    multi-card and manufacture drift.
    """
    _merged_wt_branch(repo, "merge: work (t_cccccccc) — PASS review t_dddddddd")
    derived = om.derive(repo, since="10 years ago", base="main")
    touched = set().union(*derived.files.values())
    assert "t_dddddddd" not in touched
    assert derived.files["b.txt"] == {"t_aaaaaaaa"}


def test_merge_of_a_non_card_branch_attributes_nothing(repo: Path):
    commit(repo, "a.txt", "feat: base (t_aaaaaaaa)")
    git(repo, "checkout", "-q", "-b", "side")
    commit(repo, "a.txt", "feat: side, no id")
    git(repo, "checkout", "-q", "main")
    git(repo, "merge", "-q", "--no-ff", "-m", "merge: side (t_bbbbbbbb)", "side")
    derived = om.derive(repo, since="10 years ago", base="main")
    assert derived.unattributed_commits == 1
    assert derived.merge_attributed_commits == 0
    assert "a.txt" not in derived.multi_card()


BASELINE = """
| File | Card ids that touched it | Ownership note |
|---|---|---|
| `a.txt` | `t_aaaaaaaa`, `t_bbbbbbbb` | note |
| `old.txt` | `t_aaaaaaaa`, `t_bbbbbbbb` | note |
"""


def test_removal_drift_reports_a_deleted_row_that_is_still_touched():
    documented = {"a.txt": ["t_aaaaaaaa", "t_bbbbbbbb"]}
    gone, cards, aged = om.removal_drift(BASELINE, documented, {}, {"a.txt", "old.txt"})
    assert gone == ["old.txt"]
    assert cards == {}
    assert aged == []


def test_removal_drift_allows_a_row_nothing_touched_any_more():
    documented = {"a.txt": ["t_aaaaaaaa", "t_bbbbbbbb"]}
    gone, _, aged = om.removal_drift(BASELINE, documented, {}, {"a.txt"})
    assert gone == []
    assert aged == ["old.txt"]


def test_removal_drift_reports_a_dropped_card_id():
    documented = {"a.txt": ["t_aaaaaaaa"]}
    gone, cards, _ = om.removal_drift(BASELINE, documented, {}, {"a.txt"})
    assert gone == []
    assert cards == {"a.txt": ["t_bbbbbbbb"]}


def test_removal_drift_allows_a_declared_retirement():
    doc = "| File | Card ids that touched it | Ownership note |\n|---|---|---|\n" \
          "| `a.txt` | `t_aaaaaaaa` | retired: t_bbbbbbbb |\n"
    documented = om.parse_doc(doc)
    retired = om.parse_retired(doc)
    assert retired == {"a.txt": {"t_bbbbbbbb"}}
    gone, cards, _ = om.removal_drift(BASELINE, documented, retired, {"a.txt"})
    assert gone == []
    assert cards == {}


def test_cli_catches_a_deleted_row_history_cannot_attribute(repo: Path, tmp_path: Path):
    """The committed map protects a row the derivation cannot see."""
    commit(repo, "a.txt", "feat: one (t_aaaaaaaa)")
    commit(repo, "a.txt", "feat: two (t_bbbbbbbb)")
    commit(repo, "ghost.txt", "chore: maintenance")
    row = "| `a.txt` | `t_aaaaaaaa`, `t_bbbbbbbb` | note |\n"
    ghost = "| `ghost.txt` | `t_aaaaaaaa`, `t_bbbbbbbb` | note |\n"
    head = "| File | Card ids that touched it | Ownership note |\n|---|---|---|\n"
    commit(repo, "docs/FILE-OWNERSHIP.md", "docs: map", head + row + ghost)

    doc = tmp_path / "map.md"
    doc.write_text(head + row + ghost, "utf-8")
    clean = subprocess.run(
        [sys.executable, str(SCRIPT), "--repo", str(repo), "--since", "10 years ago",
         "--base", "main", "--check", str(doc)],
        capture_output=True, text=True, timeout=120,
    )
    assert clean.returncode == 0, clean.stdout + clean.stderr

    # ghost.txt is touched in the window but no commit attributes it to a card,
    # so only the committed baseline can notice that the row vanished.
    doc.write_text(head + row, "utf-8")
    proc = subprocess.run(
        [sys.executable, str(SCRIPT), "--repo", str(repo), "--since", "10 years ago",
         "--base", "main", "--check", str(doc)],
        capture_output=True, text=True, timeout=120,
    )
    assert proc.returncode == 1, proc.stdout
    assert "MISSING FILES" in proc.stdout
    assert "ghost.txt" in proc.stdout

