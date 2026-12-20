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

The packaged layout mirrors the deploy: the XML may sit directly under the given
dir (e.g. a gui publish output) and/or under gui/ and cli/ subdirs — every copy
that exists must match; a stale copy ANYWHERE fails the gate.

Exit codes: 0 = pass · 1 = stale (hash mismatch, reported) · 2 = missing / usage.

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
    """Verify every bundled copy under the package dir. Returns (ok, messages)."""
    repo = repo_source_xml(repo_root)
    if not repo.is_file():
        return False, [f"MISSING  repo source table {repo} — cannot gate"]

    candidates: list[Path] = []
    direct = package_dir / "Offsets" / "Data" / XML_NAME
    candidates.append(direct)
    for sub in ("gui", "cli"):
        subdir = package_dir / sub
        if subdir.is_dir():
            candidates.append(subdir / "Offsets" / "Data" / XML_NAME)

    msgs: list[str] = []
    found = [c for c in candidates if c.is_file()]
    if not found:
        return False, [
            f"MISSING  Offsets/Data/{XML_NAME} anywhere under {package_dir}",
            f"         (looked at: {', '.join(str(c) for c in candidates)})",
        ]

    ok = True
    for cand in candidates:
        if cand.is_file():
            c_ok, c_msgs = check_file(cand, repo)
            ok = ok and c_ok
            msgs.extend(c_msgs)
    return ok, msgs


def _self_check(repo_root: Path) -> int:
    """Prove the gate actually detects a stale table: mutate a copy and require a
    failure. This is the "mutation check reported" half of the acceptance bar."""
    repo = repo_source_xml(repo_root)
    with tempfile.TemporaryDirectory(prefix="edmoza-gate-selfcheck-") as td:
        tmp = Path(td)
        pkg = tmp / "pkg" / "gui" / "Offsets" / "Data"
        pkg.mkdir(parents=True)
        text = repo.read_text(encoding="utf-8")
        (pkg / XML_NAME).write_text(
            text.replace('Offset_0="04206C48"', 'Offset_0="0BADF00D"', 1), encoding="utf-8")
        ok, msgs = check_package(tmp / "pkg", repo_root)
        if ok:
            print("self-check FAILED: a mutated Offset_0 passed the gate")
            return 1
        if not any("Offset_0" in m for m in msgs):
            print("self-check FAILED: mutation not reported by name:\n" + "\n".join(msgs))
            return 1
        print("self-check OK: gate detected and reported the mutated Offset_0")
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
    print("RELEASE PACKAGE GATE: FAIL — bundled offset table missing or stale")
    return 1


if __name__ == "__main__":
    sys.exit(main())
