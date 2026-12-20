#!/usr/bin/env python3
"""Regression tests for the release-package gate (scripts/verify_release_package.py).

The gate (W11, card t_ea1c11b8) exists because Offsets/Data/*.xml is a CONTENT
file: a DLL-only deploy replaces EdMoza.Memory.dll while the old XML stays beside
the exe, so the "fixed" build silently keeps reading the stale (dead) table. The
gate proves the packaged output carries the repo-current table.

Uses only the Python 3 stdlib and builds tiny on-disk fixtures in a temp dir, so
it runs anywhere python3 is available -- no pytest, no CI wiring required:

    python3 scripts/test_verify_release_package.py
"""

from __future__ import annotations

import shutil
import subprocess
import sys
import tempfile
import unittest
from importlib import util
from pathlib import Path

_HERE = Path(__file__).resolve().parent
_SPEC = util.spec_from_file_location("verify_release_package", _HERE / "verify-release-package.py")
assert _SPEC is not None and _SPEC.loader is not None, "verify-release-package.py not found"
vrp = util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(vrp)

_REPO = _HERE.parent


def _make_package(base: Path, mutate_offset0: bool = False, mutate_other: bool = False) -> Path:
    """Copy the repo's bundled XML into a fake package layout (gui + cli)."""
    src = vrp.repo_source_xml(_REPO)
    pkg = base / "pkg"
    gui = pkg / "gui" / "Offsets" / "Data"
    cli = pkg / "cli" / "Offsets" / "Data"
    gui.mkdir(parents=True)
    cli.mkdir(parents=True)
    for dst in (gui, cli):
        text = src.read_text(encoding="utf-8")
        if mutate_offset0:
            text = text.replace('Offset_0="04206C48"', 'Offset_0="0BADF00D"', 1)
        elif mutate_other:
            # A mutation NOT touching any Offset_0 root pointer must still fail the
            # whole-file hash (a stale leaf is still a stale table).
            text = text.replace('Offset_1="8"', 'Offset_1="9"', 1)
        (dst / vrp.XML_NAME).write_text(text, encoding="utf-8")
    return pkg


class CheckFileTests(unittest.TestCase):
    def test_repo_source_is_present_and_parseable(self):
        src = vrp.repo_source_xml(_REPO)
        self.assertTrue(src.is_file(), f"repo source XML missing: {src}")
        values = vrp.offset0_values(src.read_text(encoding="utf-8"))
        self.assertGreater(len(values), 10, "bundled table should carry many Offset_0 roots")
        self.assertEqual(values[0], "04206C48", "Speed root must match the 4.5.0.2 table")

    def test_identical_copy_passes(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = _make_package(Path(td))
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertTrue(ok, msgs)

    def test_missing_xml_fails(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = Path(td) / "empty"
            pkg.mkdir()
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertFalse(ok)
            self.assertTrue(any("missing" in m.lower() for m in msgs), msgs)

    def test_stale_offset0_mutation_is_reported(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = _make_package(Path(td), mutate_offset0=True)
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertFalse(ok, "a mutated Offset_0 must fail the gate")
            self.assertTrue(any("Offset_0" in m for m in msgs),
                            f"gate must name the Offset_0 mismatch: {msgs}")

    def test_stale_leaf_mutation_still_fails_whole_file_hash(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = _make_package(Path(td), mutate_other=True)
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertFalse(ok, "any divergence from the repo table must fail the gate")
            self.assertTrue(any("sha256" in m.lower() for m in msgs), msgs)

    def test_cli_copy_stale_fails_even_when_gui_matches(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = _make_package(Path(td))
            (pkg / "cli" / "Offsets" / "Data" / vrp.XML_NAME).write_text(
                (vrp.repo_source_xml(_REPO).read_text(encoding="utf-8")
                 .replace('Offset_0="04206C48"', 'Offset_0="0BADF00D"', 1)),
                encoding="utf-8")
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertFalse(ok, "a stale cli copy must fail the gate even if gui is fresh")
            self.assertTrue(any("cli" in m.lower() for m in msgs), msgs)


class CliExitCodeTests(unittest.TestCase):
    def _run(self, *args: str) -> subprocess.CompletedProcess:
        return subprocess.run(
            [sys.executable, str(_HERE / "verify-release-package.py"), *args],
            capture_output=True, text=True, cwd=str(_HERE))

    def test_cli_exits_zero_on_fresh_package(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = _make_package(Path(td))
            r = self._run("--repo", str(_REPO), str(pkg))
            self.assertEqual(0, r.returncode, r.stdout + r.stderr)

    def test_cli_exits_nonzero_on_stale_package(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = _make_package(Path(td), mutate_offset0=True)
            r = self._run("--repo", str(_REPO), str(pkg))
            self.assertNotEqual(0, r.returncode, "stale package must fail the gate")
            self.assertIn("Offset_0", r.stdout, r.stdout)

    def test_cli_exits_nonzero_on_missing_xml(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = Path(td) / "missing"
            pkg.mkdir()
            r = self._run("--repo", str(_REPO), str(pkg))
            self.assertNotEqual(0, r.returncode, "missing XML must fail the gate")


if __name__ == "__main__":
    unittest.main()
