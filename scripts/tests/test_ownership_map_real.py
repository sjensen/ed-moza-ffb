"""Drift guard for the REAL ``docs/FILE-OWNERSHIP.md`` at HEAD.

Run: python3 -m pytest scripts/tests/test_ownership_map_real.py -q

``test_ownership_map.py`` only exercises synthetic temp repos, so the real
document could drift silently while every unit test stayed green. This file
runs ``scripts/ownership_map.py --check docs/FILE-OWNERSHIP.md`` against the
checkout's actual git history (all refs, last 30 days), which is also the step
``.github/workflows/ci.yml`` runs as a blocking job (``ownership-map``) and the
``pre-push`` hook invokes.
"""
from __future__ import annotations

import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "ownership_map.py"
DOC = ROOT / "docs" / "FILE-OWNERSHIP.md"


def run_check(doc: Path) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(SCRIPT), "--repo", str(ROOT), "--check", str(doc)],
        capture_output=True,
        text=True,
        timeout=300,
    )


def _first_data_row_index(lines: list[str]) -> int:
    header = lines.index("| File | Card ids that touched it | Ownership note |")
    # header, separator, first data row
    return header + 2


def test_real_doc_matches_git_history():
    assert DOC.is_file(), f"missing {DOC}"
    proc = run_check(DOC)
    assert proc.returncode == 0, (
        "docs/FILE-OWNERSHIP.md is out of sync with git history "
        "(run `python3 scripts/ownership_map.py --check docs/FILE-OWNERSHIP.md`):\n"
        + proc.stdout
        + proc.stderr
    )
    assert "OK: ownership table matches git history" in proc.stdout


def test_removed_doc_row_is_reported_as_drift(tmp_path: Path):
    lines = DOC.read_text(encoding="utf-8").splitlines()
    idx = _first_data_row_index(lines)
    removed = lines[idx]
    altered = tmp_path / "FILE-OWNERSHIP.md"
    altered.write_text("\n".join(lines[:idx] + lines[idx + 1 :]) + "\n", encoding="utf-8")

    proc = run_check(altered)
    assert proc.returncode == 1, proc.stdout
    assert "MISSING FILES" in proc.stdout
    # the path that was dropped is named in the drift report
    dropped_path = removed.split("|")[1].strip().strip("`")
    assert dropped_path in proc.stdout


def test_removed_card_id_is_reported_as_drift(tmp_path: Path):
    lines = DOC.read_text(encoding="utf-8").splitlines()
    idx = _first_data_row_index(lines)
    cells = lines[idx].split("|")
    cards = [c for c in cells[2].split(",") if c.strip()]
    assert len(cards) >= 2, "the real doc must contain multi-card rows"
    cells[2] = " " + cards[0].strip() + " "
    lines[idx] = "|".join(cells)
    altered = tmp_path / "FILE-OWNERSHIP.md"
    altered.write_text("\n".join(lines) + "\n", encoding="utf-8")

    proc = run_check(altered)
    assert proc.returncode == 1, proc.stdout
    assert "MISSING CARD IDS" in proc.stdout


def _data_row_indexes(lines: list[str]) -> list[int]:
    start = _first_data_row_index(lines)
    indexes = []
    for i in range(start, len(lines)):
        if not lines[i].strip().startswith("|"):
            break
        indexes.append(i)
    assert indexes, "the real doc must contain data rows"
    return indexes


@pytest.mark.parametrize("where", ["first", "middle", "last"])
def test_removed_row_at_any_position_is_reported_as_drift(tmp_path: Path, where: str):
    """Deletion detection must not be limited to the first data row."""
    lines = DOC.read_text(encoding="utf-8").splitlines()
    indexes = _data_row_indexes(lines)
    idx = {"first": indexes[0], "middle": indexes[len(indexes) // 2], "last": indexes[-1]}[where]
    dropped_path = lines[idx].split("|")[1].strip().strip("`")
    altered = tmp_path / "FILE-OWNERSHIP.md"
    altered.write_text("\n".join(lines[:idx] + lines[idx + 1 :]) + "\n", encoding="utf-8")

    proc = run_check(altered)
    assert proc.returncode == 1, proc.stdout
    assert "MISSING FILES" in proc.stdout
    assert dropped_path in proc.stdout


def test_every_documented_row_is_reproducible_from_history():
    """No row may be kept alive only by an attribution gap.

    A row the derivation cannot reproduce is a row whose deletion the plain
    history comparison could never see, so the guard must not report one.
    Where an environment genuinely cannot reproduce a row (merged branches whose
    refs the remote has since pruned) the guard must say so instead of passing
    silently, and the removal check must still catch the deletion.
    """
    proc = run_check(DOC)
    assert proc.returncode == 0, proc.stdout + proc.stderr
    if "cannot reproduce" in proc.stderr:
        reported = {line.split(":")[0].strip() for line in proc.stderr.splitlines() if line.startswith("  ")}
        documented = {line.split("|")[1].strip().strip("`") for line in DOC.read_text(encoding="utf-8").splitlines()
                      if line.startswith("| `")}
        assert reported <= documented, "the unreproducible report must only name real rows"
    else:
        assert "OK: ownership table matches git history" in proc.stdout


def test_row_history_cannot_attribute_is_still_protected(tmp_path: Path):
    """The removal check must not depend on the derivation seeing the row.

    Pick a row whose card history cannot reproduce in this environment - that is
    exactly the row a history-only guard would let vanish - and delete it.
    """
    proc = run_check(DOC)
    unreproducible = [line.split(":")[0].strip() for line in proc.stderr.splitlines()
                      if line.startswith("  ")]
    lines = DOC.read_text(encoding="utf-8").splitlines()
    candidates = [i for i in _data_row_indexes(lines)
                  if lines[i].split("|")[1].strip().strip("`") in unreproducible]
    if not candidates:
        pytest.skip("every row is reproducible from history in this checkout")

    idx = candidates[0]
    dropped_path = lines[idx].split("|")[1].strip().strip("`")
    altered = tmp_path / "FILE-OWNERSHIP.md"
    altered.write_text("\n".join(lines[:idx] + lines[idx + 1 :]) + "\n", encoding="utf-8")

    proc = run_check(altered)
    assert proc.returncode == 1, proc.stdout
    assert "MISSING FILES" in proc.stdout
    assert dropped_path in proc.stdout


def test_hardcoded_header_counts_must_match_the_checker(tmp_path: Path):
    text = DOC.read_text(encoding="utf-8")
    injected = text.replace(
        "# File ownership (single-writer map)\n",
        "# File ownership (single-writer map)\n\n"
        "> Window: last 30 days (1 non-merge commits, 1 files touched by more than one card).\n",
        1,
    )
    assert injected != text
    altered = tmp_path / "FILE-OWNERSHIP.md"
    altered.write_text(injected, encoding="utf-8")

    proc = run_check(altered)
    assert proc.returncode == 1, proc.stdout
    assert "HEADER COUNT DRIFT" in proc.stdout
