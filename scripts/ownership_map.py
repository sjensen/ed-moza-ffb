#!/usr/bin/env python3
"""Re-derive ``docs/FILE-OWNERSHIP.md`` from real git history and diff it.

The map is only trustworthy if it is machine-derived, so this script is the
single definition of "which files were touched by more than one card". It reads
history, attributes every non-merge commit to a card id, and compares the
result with the table in ``docs/FILE-OWNERSHIP.md``.

    python3 scripts/ownership_map.py --check docs/FILE-OWNERSHIP.md
        exit 0 = table matches history, exit 1 = drift (prints the delta)
    python3 scripts/ownership_map.py --emit
        print the table rows to paste into the doc
    python3 scripts/ownership_map.py --check --since "60 days ago"

Attribution order (same rules as the document header):

1. a ``t_<8 hex>`` card id in the commit subject;
2. a commit reachable only from a ``wt/<card-id>`` branch;
3. a commit a ``wt/<card-id>`` branch tip brought in through a merge
   (the branch rule cannot see these: once merged, the branch is an ancestor
   of the base, so ``rev-list <branch> --not <base>`` is empty).

Anything else is an unattributed maintenance commit and never creates a row.
Merge commits are excluded — they contribute no file touches and no rows; a
merge is only read to learn *which* card's branch it folded in.
"""
from __future__ import annotations

import argparse
import re
import subprocess
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import Iterable, Sequence

CARD_RE = re.compile(r"\bt_([0-9a-f]{8})\b")
BRANCH_CARD_RE = re.compile(r"(?:^|/)wt/(t_[0-9a-f]{8})$")
DEFAULT_BASE = "origin/feature/weapon-haptics"
TABLE_HEADER_MARKERS = ("| File | Card ids that touched it |",)


@dataclass
class Derivation:
    files: dict[str, set[str]] = field(default_factory=dict)
    commits: int = 0
    unattributed_commits: int = 0
    merge_attributed_commits: int = 0

    def multi_card(self) -> dict[str, list[str]]:
        return {f: sorted(cards) for f, cards in self.files.items() if len(cards) > 1}


@dataclass
class Drift:
    missing_files: list[str] = field(default_factory=list)
    missing_cards: dict[str, list[str]] = field(default_factory=dict)
    doc_only_cards: dict[str, list[str]] = field(default_factory=dict)

    @property
    def ok(self) -> bool:
        return not self.missing_files and not self.missing_cards


def _git(repo: Path, *args: str) -> str:
    proc = subprocess.run(
        ["git", "-C", str(repo), *args],
        capture_output=True,
        text=True,
        timeout=300,
    )
    if proc.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed: {proc.stderr.strip()}")
    return proc.stdout


def branch_unique_commits(repo: Path, base: str) -> dict[str, set[str]]:
    """commit sha -> card ids owning a wt/<card-id> branch it is unique to."""
    try:
        _git(repo, "rev-parse", "--verify", base)
    except RuntimeError:
        return {}
    out = _git(repo, "for-each-ref", "--format=%(refname) %(objectname)", "refs/heads", "refs/remotes")
    mapping: dict[str, set[str]] = {}
    for line in out.splitlines():
        parts = line.split()
        if not parts:
            continue
        ref = parts[0]
        match = BRANCH_CARD_RE.search(ref)
        if not match:
            continue
        card = match.group(1)
        try:
            shas = _git(repo, "rev-list", ref, "--not", base)
        except RuntimeError:
            continue
        for sha in shas.split():
            mapping.setdefault(sha, set()).add(card)
    return mapping


def wt_branch_tips(repo: Path) -> dict[str, set[str]]:
    """commit sha -> card ids of ``wt/<card-id>`` branch tips at that commit.

    Local and remote refs of the same card collapse to one id; a sha that is
    the tip of two *different* cards is kept as a set so the caller can refuse
    to guess.
    """
    out = _git(repo, "for-each-ref", "--format=%(refname) %(objectname)", "refs/heads", "refs/remotes")
    tips: dict[str, set[str]] = {}
    for line in out.splitlines():
        parts = line.split()
        if len(parts) != 2:
            continue
        ref, sha = parts
        match = BRANCH_CARD_RE.search(ref)
        if match:
            tips.setdefault(sha, set()).add(match.group(1))
    return tips


def merged_branch_commits(repo: Path, since: str = "30 days ago") -> dict[str, set[str]]:
    """commit sha -> card of the ``wt/<card-id>`` branch a merge folded in.

    ``branch_unique_commits`` can only see branches that are *not* merged: once
    a branch is an ancestor of the base, ``rev-list <branch> --not <base>`` is
    empty and every id-less commit on it becomes invisible.  The merge commit
    still records the fold, and its second (or later) parent is the tip of the
    branch that was merged.  When that parent is exactly a ``wt/<card-id>``
    tip, the commits reachable from it but not from the first parent were
    authored on that card's branch.

    The merge *subject* is deliberately not used to pick the card: merge
    subjects name review/QA cards too (``— PASS review t_xxxxxxxx``), and those
    author no commits.  Inheriting them would mark every merged file multi-card
    and manufacture drift.
    """
    tips = wt_branch_tips(repo)
    if not tips:
        return {}
    try:
        out = _git(
            repo,
            "log",
            "--all",
            f"--since={since}",
            "--merges",
            "--pretty=format:%H%x09%P",
        )
    except RuntimeError:
        return {}
    mapping: dict[str, set[str]] = {}
    for line in out.splitlines():
        if not line.strip():
            continue
        sha, _, parent_list = line.partition("\t")
        parents = parent_list.split()
        if len(parents) < 2:
            continue
        first, sides = parents[0], parents[1:]
        for side in sides:
            cards = tips.get(side, set())
            if len(cards) != 1:
                # Tip of no card branch, or ambiguous (two cards at one sha):
                # attribute nothing rather than over-attribute.
                continue
            try:
                shas = _git(repo, "rev-list", side, "--not", first)
            except RuntimeError:
                continue
            for commit in shas.split():
                mapping.setdefault(commit, set()).update(cards)
    return mapping


def derive(repo: Path, since: str = "30 days ago", base: str = DEFAULT_BASE) -> Derivation:
    log = _git(
        repo,
        "log",
        "--all",
        f"--since={since}",
        "--no-merges",
        "--name-only",
        "--pretty=format:@@%H|%ad|%s",
        "--date=short",
    )
    unique_to = branch_unique_commits(repo, base)
    merged = merged_branch_commits(repo, since)
    result = Derivation()
    current_cards: set[str] = set()
    seen_commits = 0
    for line in log.splitlines():
        if line.startswith("@@"):
            header = line[2:]
            sha, _, subject = header.split("|", 2)
            seen_commits += 1
            cards = {f"t_{m.group(1)}" for m in CARD_RE.finditer(subject)}
            cards |= unique_to.get(sha[:40], set())
            if not cards:
                inherited = merged.get(sha[:40], set())
                if inherited:
                    cards = set(inherited)
                    result.merge_attributed_commits += 1
            if not cards:
                result.unattributed_commits += 1
            current_cards = cards
            continue
        path = line.strip()
        if not path or not current_cards:
            continue
        result.files.setdefault(path, set()).update(current_cards)
    result.commits = seen_commits
    return result


def _table_rows(markdown: str) -> list[str]:
    """Rows of the first '| File | Card ids that touched it |' table."""
    rows: list[str] = []
    in_table = False
    for line in markdown.splitlines():
        stripped = line.strip()
        if not in_table:
            if any(stripped.startswith(marker) for marker in TABLE_HEADER_MARKERS):
                in_table = True
            continue
        if not stripped.startswith("|"):
            if rows:
                break
            continue
        rows.append(stripped)
    return rows


def parse_doc(markdown: str) -> dict[str, list[str]]:
    documented: dict[str, list[str]] = {}
    for row in _table_rows(markdown):
        cells = [c.strip() for c in row.strip("|").split("|")]
        if len(cells) < 2:
            continue
        if set(cells[0]) <= set("-: "):  # separator row
            continue
        if cells[0].strip("`").lower() == "file":  # header row
            continue
        path = cells[0].strip("`").strip()
        ids = sorted({f"t_{m.group(1)}" for m in CARD_RE.finditer(cells[1])})
        if path:
            documented[path] = ids
    return documented


def diff(derived: dict[str, list[str]], documented: dict[str, list[str]]) -> Drift:
    drift = Drift()
    for path, cards in sorted(derived.items()):
        if path not in documented:
            drift.missing_files.append(path)
            continue
        missing = sorted(set(cards) - set(documented[path]))
        if missing:
            drift.missing_cards[path] = missing
    for path, cards in sorted(documented.items()):
        extra = sorted(set(cards) - set(derived.get(path, [])))
        if extra:
            drift.doc_only_cards[path] = extra
    return drift


HEADER_COUNTS_RE = re.compile(
    r"(\d+)\s+non-merge commits,\s*(\d+)\s+files touched by more than one card"
)


def header_count_drift(markdown: str, commits: int, files: int) -> list[str]:
    """Header numbers, when present, must match the derivation exactly.

    The doc header no longer hard-codes counts (the checker reports them on
    every run) because a hard-coded commit count drifts on the very next
    commit.  If a number is ever added back, ``--check`` refuses to let it
    contradict the checker.
    """
    match = HEADER_COUNTS_RE.search(markdown)
    if not match:
        return []
    problems: list[str] = []
    if int(match.group(1)) != commits:
        problems.append(
            f"header says {match.group(1)} non-merge commits; history has {commits}"
        )
    if int(match.group(2)) != files:
        problems.append(
            f"header says {match.group(2)} multi-card files; history yields {files}"
        )
    return problems


def emit_rows(derived: dict[str, list[str]]) -> str:
    lines = []
    for path, cards in sorted(derived.items()):
        ids = ", ".join(f"`{c}`" for c in cards)
        lines.append(f"| `{path}` | {ids} | TODO: ownership note |")
    return "\n".join(lines)


def main(argv: Iterable[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--repo", default=".", help="repository root (default: cwd)")
    parser.add_argument("--since", default="30 days ago", help='git --since window (default: "30 days ago")')
    parser.add_argument(
        "--base",
        default=DEFAULT_BASE,
        help=f"branch that wt/<card> commits are compared against (default: {DEFAULT_BASE})",
    )
    parser.add_argument("--check", metavar="MAP_MD", help="verify the doc table against history")
    parser.add_argument("--emit", action="store_true", help="print derived table rows")
    parser.add_argument("--quiet", action="store_true", help="print nothing on success")
    args = parser.parse_args(list(argv) if argv is not None else None)

    repo = Path(args.repo).expanduser().resolve()
    derivation = derive(repo, since=args.since, base=args.base)
    derived = derivation.multi_card()

    if args.emit:
        print(emit_rows(derived))
        if not args.check:
            return 0

    if args.check:
        doc_path = Path(args.check)
        markdown = doc_path.read_text(encoding="utf-8")
        documented = parse_doc(markdown)
        drift = diff(derived, documented)
        header_problems = header_count_drift(markdown, derivation.commits, len(derived))
        if not args.quiet:
            print(
                f"derived {len(derived)} multi-card files from {derivation.commits} commits "
                f"({derivation.unattributed_commits} unattributed, "
                f"{derivation.merge_attributed_commits} recovered from merged wt/<card> branches); "
                f"{len(documented)} rows in {doc_path}"
            )
        if drift.doc_only_cards:
            print(
                "note: rows whose card ids the two attribution rules cannot reproduce "
                "(W-tag / board-metadata sources); not treated as drift:",
                file=sys.stderr,
            )
            for path, cards in drift.doc_only_cards.items():
                print(f"  {path}: {', '.join(cards)}", file=sys.stderr)
        if drift.missing_files:
            print("MISSING FILES (touched by >1 card, absent from the table):")
            for path in drift.missing_files:
                print(f"  {path}\t{', '.join(derived[path])}")
        if drift.missing_cards:
            print("MISSING CARD IDS (file is listed, but a card that touched it is not):")
            for path, cards in drift.missing_cards.items():
                print(f"  {path}\tmissing: {', '.join(cards)}")
        if header_problems:
            print("HEADER COUNT DRIFT (numbers in the doc disagree with the checker):")
            for problem in header_problems:
                print(f"  {problem}")
        if drift.ok and not header_problems:
            if not args.quiet:
                print("OK: ownership table matches git history")
            return 0
        print(f"DRIFT: {len(drift.missing_files)} missing file(s), "
              f"{len(drift.missing_cards)} row(s) with missing card ids, "
              f"{len(header_problems)} header mismatch(es)")
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
