#!/usr/bin/env python3
"""Release gate (W11, card t_ea1c11b8): the packaged output must carry the
repo-CURRENT bundled offset table.

WHY: Offsets/Data/*.xml is a CONTENT asset copied at publish time and read from
AppContext.BaseDirectory. A DLL-only deploy replaces EdMoza.Memory.dll while the
old XML stays on disk beside the exe, so the "fixed" build silently keeps reading
the stale (dead) table — exactly what happened in the 2026-12-20 4.5.0.2 incident.
A hash compare against the repo source catches it before the package ships.

Checks, per packaged copy found:
  1. Offsets/Data/EliteDangerous64_Offsets.xml exists
  2. whole-file SHA-256 matches the repo source (byte-identical copy contract)
  3. the Offset_0 root-pointer values hash-match the repo source (the card's
     named check — a stale table has different roots)

BOTH shipped copies are REQUIRED (t_1613ac09). A `gui/`-only or `cli/`-only
package previously PASSED, which is the 4.5.0.2 class of miss one directory
over: one output updated, the other absent/stale. The gate now checks
`gui/Offsets/Data/<xml>` AND `cli/Offsets/Data/<xml>` individually and names
whichever is missing. A flat copy directly under the package root is optional,
but if present it must ALSO be current — a stale copy anywhere fails the gate.

Exit codes: 0 = pass · 1 = stale/missing copy (reported) · 2 = usage/repo table.

Usage:
    python3 scripts/verify-release-package.py [--repo <repo-root>] <package-dir>
    python3 scripts/verify-release-package.py --self-check [--repo <repo-root>]
"""

from __future__ import annotations

import argparse
import hashlib
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path

XML_NAME = "EliteDangerous64_Offsets.xml"
# Both published outputs carry the table beside their exe; a release missing
# either one is not shippable (t_1613ac09: one-dir-only packages used to PASS).
REQUIRED_COPIES = ("gui", "cli")
_HERE = Path(__file__).resolve().parent
_DEFAULT_REPO = _HERE.parent


def sha256_hex(path: Path) -> str:
    """Whole-file SHA-256 (hex)."""
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def offset0_values(xml_text: str) -> list[str]:
    """Every Offset_0 root-pointer value, in document order. Raises ValueError on
    malformed XML so an unparseable copy is reported as stale, never skipped."""
    try:
        root = ET.fromstring(xml_text)
    except ET.ParseError as exc:
        raise ValueError(f"malformed XML: {exc}") from exc
    values: list[str] = []
    for field in root.iter():
        v = field.get("Offset_0")
        if v is not None:
            values.append(v.strip())
    return values


def offset0_hash(values: list[str]) -> str:
    """SHA-256 over the ordered Offset_0 set (pipe-joined, ambiguity-free)."""
    return hashlib.sha256("|".join(values).encode("utf-8")).hexdigest()


def repo_source_xml(repo_root: Path) -> Path:
    """The authoritative table source the packaged copy must equal."""
    return repo_root / "src" / "EdMoza.Memory" / "Offsets" / "Data" / XML_NAME


def check_file(packaged: Path, repo: Path) -> tuple[bool, list[str]]:
    """Verify ONE packaged copy against the repo source. Returns (ok, messages)."""
    msgs: list[str] = []
    ok = True
    label = str(packaged)
    if not packaged.is_file():
        return False, [f"MISSING  {label}"]
    repo_bytes = repo.read_bytes()
    pkg_bytes = packaged.read_bytes()
    whole = sha256_hex(packaged)
    expected_whole = hashlib.sha256(repo_bytes).hexdigest()
    try:
        pkg_roots = offset0_values(pkg_bytes.decode("utf-8", errors="replace"))
        repo_roots = offset0_values(repo_bytes.decode("utf-8", errors="replace"))
    except ValueError as exc:
        return False, [f"STALE    {label} — {exc}"]
    pkg_root_hash = offset0_hash(pkg_roots)
    repo_root_hash = offset0_hash(repo_roots)

    if whole != expected_whole:
        ok = False
        msgs.append(f"STALE    {label}")
        msgs.append(f"         sha256 {whole[:12]}… != repo {expected_whole[:12]}… (byte-identical copy required)")
    if not pkg_roots:
        ok = False
        msgs.append(f"         no Offset_0 values parsed — empty/malformed table")
    elif pkg_root_hash != repo_root_hash:
        ok = False
        msgs.append(f"         Offset_0 values differ from repo ({pkg_root_hash[:12]}… != {repo_root_hash[:12]}…)")
    if ok:
        msgs.append(f"OK       {label} (sha256 {whole[:12]}…, Offset_0 hash {pkg_root_hash[:12]}…)")
    return ok, msgs


def check_package(package_dir: Path, repo_root: Path) -> tuple[bool, list[str]]:
    """Verify the packaged copies under the package dir. Returns (ok, messages).

    BOTH `gui/` and `cli/` copies are REQUIRED (t_1613ac09). A package that
    carries only one of them is exactly the 4.5.0.2 miss one directory over —
    one output refreshed, the other left absent/stale — so each is checked on
    its own and a missing one is named in the failure.
    """
    repo = repo_source_xml(repo_root)
    if not repo.is_file():
        return False, [f"MISSING  repo source table {repo} — cannot gate"]

    msgs: list[str] = []
    ok = True
    # --- the two REQUIRED shipped copies, each named individually -----------
    for sub in REQUIRED_COPIES:
        cand = package_dir / sub / "Offsets" / "Data" / XML_NAME
        if not cand.is_file():
            ok = False
            msgs.append(f"MISSING  {sub}/Offsets/Data/{XML_NAME}")
            msgs.append(f"         the package must carry BOTH gui/ and cli/ copies — "
                        f"the '{sub}' copy is absent ({cand})")
            continue
        c_ok, c_msgs = check_file(cand, repo)
        ok = ok and c_ok
        msgs.extend(c_msgs)

    # --- optional flat copy directly under the package root -----------------
    # Not required, but if it exists it must ALSO be current: a stale copy
    # anywhere in the package defeats the point of the gate.
    direct = package_dir / "Offsets" / "Data" / XML_NAME
    if direct.is_file():
        c_ok, c_msgs = check_file(direct, repo)
        ok = ok and c_ok
        msgs.extend(c_msgs)
    return ok, msgs


def _self_check(repo_root: Path) -> int:
    """Prove the gate actually detects every failure it claims: a mutated table,
    a gui-only package, a cli-only package, and a package with neither copy.
    Also prove a fresh package (both copies) still PASSES.

    This is the "mutation check reported" half of the acceptance bar, and the
    both-copies cases are the t_1613ac09 regression (they used to PASS).
    """
    repo = repo_source_xml(repo_root)
    if not repo.is_file():
        print(f"self-check FAILED: repo source table missing {repo}")
        return 2
    text = repo.read_text(encoding="utf-8")
    mutated = text.replace('Offset_0="04206C48"', 'Offset_0="0BADF00D"', 1)

    failures: list[str] = []

    def build(pkg: Path, *, gui: bool, cli: bool, body: str) -> None:
        for sub, present in (("gui", gui), ("cli", cli)):
            if not present:
                continue
            d = pkg / sub / "Offsets" / "Data"
            d.mkdir(parents=True, exist_ok=True)
            (d / XML_NAME).write_text(body, encoding="utf-8")
        pkg.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory(prefix="edmoza-gate-selfcheck-") as td:
        root = Path(td)

        # 1. fresh package, both copies -> PASS
        pkg = root / "fresh"
        build(pkg, gui=True, cli=True, body=text)
        ok, msgs = check_package(pkg, repo_root)
        if not ok:
            failures.append("a fresh package with both copies FAILED:\n" + "\n".join(msgs))

        # 2. mutated Offset_0 in both copies -> FAIL naming Offset_0
        pkg = root / "mutated"
        build(pkg, gui=True, cli=True, body=mutated)
        ok, msgs = check_package(pkg, repo_root)
        if ok:
            failures.append("a mutated Offset_0 PASSED the gate")
        elif not any("Offset_0" in m for m in msgs):
            failures.append("mutation not reported by name:\n" + "\n".join(msgs))

        # 3. gui-only package -> FAIL naming cli
        pkg = root / "nocli"
        build(pkg, gui=True, cli=False, body=text)
        ok, msgs = check_package(pkg, repo_root)
        if ok:
            failures.append("a gui-only package PASSED (the cli/ copy is required)")
        elif not any("cli/Offsets" in m for m in msgs):
            failures.append("gui-only package rejected without naming cli/:\n" + "\n".join(msgs))

        # 4. cli-only package -> FAIL naming gui
        pkg = root / "nogui"
        build(pkg, gui=False, cli=True, body=text)
        ok, msgs = check_package(pkg, repo_root)
        if ok:
            failures.append("a cli-only package PASSED (the gui/ copy is required)")
        elif not any("gui/Offsets" in m for m in msgs):
            failures.append("cli-only package rejected without naming gui/:\n" + "\n".join(msgs))

        # 5. package with neither copy -> FAIL
        pkg = root / "none"
        build(pkg, gui=False, cli=False, body=text)
        ok, msgs = check_package(pkg, repo_root)
        if ok:
            failures.append("a package with neither copy PASSED the gate")

    if failures:
        print("self-check FAILED:")
        for f in failures:
            print(f"  - {f}")
        return 1
    print("self-check OK: fresh package PASSES; mutated Offset_0, gui-only, "
          "cli-only and neither-copy packages all FAIL with a named reason")
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Release gate: packaged output must carry the repo-current offset table.")
    parser.add_argument("--repo", default=str(_DEFAULT_REPO), help="repo root holding src/EdMoza.Memory")
    parser.add_argument("--self-check", action="store_true",
                        help="mutate a copy and require the gate to fail (proves mutation detection)")
    parser.add_argument("package_dir", nargs="?", help="packaged output dir to verify")
    args = parser.parse_args(argv)

    repo_root = Path(args.repo).resolve()
    if args.self_check:
        return _self_check(repo_root)

    if not args.package_dir:
        parser.error("package_dir is required unless --self-check is given")
    ok, msgs = check_package(Path(args.package_dir).resolve(), repo_root)
    for m in msgs:
        print(m)
    if ok:
        print("RELEASE PACKAGE GATE: PASS")
        return 0
    print("RELEASE PACKAGE GATE: FAIL — bundled offset table missing or stale "
          f"(both {'/ and '.join(REQUIRED_COPIES)}/ copies are required)")
    return 1


if __name__ == "__main__":
    sys.exit(main())
