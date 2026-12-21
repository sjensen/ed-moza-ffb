#!/usr/bin/env python3
"""Regression tests for the release-package gate (scripts/verify_release_package.py).

The gate (W11, card t_ea1c11b8) exists because Offsets/Data/*.xml is a CONTENT
file: a DLL-only deploy replaces EdMoza.Memory.dll while the old XML stays beside
the exe, so the "fixed" build silently keeps reading the stale (dead) table. The
gate proves the packaged output carries the repo-current table.

t_1613ac09 adds TWO required copies: `gui/Offsets/Data/<xml>` AND
`cli/Offsets/Data/<xml>`. A package carrying only one of them used to PASS — the
same class of miss as the 4.5.0.2 incident, one directory over. These tests pin
both single-copy cases (gui-only names cli/; cli-only names gui/) and check that
the release pipeline actually CALLS the gate (a gate nobody runs is not a gate).

Uses only the Python 3 stdlib and builds tiny on-disk fixtures in a temp dir, so
it runs anywhere python3 is available -- no pytest, no CI wiring required:

    python3 scripts/test_verify_release_package.py
"""

from __future__ import annotations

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


def _fresh_text() -> str:
    return vrp.repo_source_xml(_REPO).read_text(encoding="utf-8")


def _mutate(text: str, which: str = "offset0") -> str:
    if which == "offset0":
        return text.replace('Offset_0="04206C48"', 'Offset_0="0BADF00D"', 1)
    # A mutation NOT touching any Offset_0 root pointer must still fail the
    # whole-file hash (a stale leaf is still a stale table).
    return text.replace('Offset_1="8"', 'Offset_1="9"', 1)


def _write_copy(pkg: Path, sub: str | None, text: str) -> Path:
    """Write the table under `sub`/Offsets/Data (sub=None => package root)."""
    d = (pkg / sub / "Offsets" / "Data") if sub else (pkg / "Offsets" / "Data")
    d.mkdir(parents=True, exist_ok=True)
    dst = d / vrp.XML_NAME
    dst.write_text(text, encoding="utf-8")
    return dst


def _make_package(base: Path, mutate_offset0: bool = False, mutate_other: bool = False) -> Path:
    """Copy the repo's bundled XML into a fake package layout (gui + cli)."""
    text = _fresh_text()
    if mutate_offset0:
        text = _mutate(text, "offset0")
    elif mutate_other:
        text = _mutate(text, "other")
    pkg = base / "pkg"
    for sub in ("gui", "cli"):
        _write_copy(pkg, sub, text)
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
            _write_copy(pkg, "cli", _mutate(_fresh_text(), "offset0"))
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertFalse(ok, "a stale cli copy must fail the gate even if gui is fresh")
            self.assertTrue(any("cli" in m.lower() for m in msgs), msgs)


class BothCopiesRequiredTests(unittest.TestCase):
    """t_1613ac09: the gui/ AND cli/ copies are both REQUIRED."""

    def test_gui_only_package_fails_and_names_the_missing_cli_copy(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = Path(td) / "pkg"
            _write_copy(pkg, "gui", _fresh_text())
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertFalse(ok, "a gui-only package must FAIL (cli/ copy is required)")
            joined = "\n".join(msgs)
            self.assertIn("cli/Offsets", joined, f"failure must name the missing cli copy: {joined}")
            self.assertNotIn("MISSING  gui/Offsets", joined, joined)

    def test_cli_only_package_fails_and_names_the_missing_gui_copy(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = Path(td) / "pkg"
            _write_copy(pkg, "cli", _fresh_text())
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertFalse(ok, "a cli-only package must FAIL (gui/ copy is required)")
            joined = "\n".join(msgs)
            self.assertIn("gui/Offsets", joined, f"failure must name the missing gui copy: {joined}")
            self.assertNotIn("MISSING  cli/Offsets", joined, joined)

    def test_package_with_neither_copy_fails_naming_both(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = Path(td) / "pkg"
            pkg.mkdir()
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertFalse(ok)
            joined = "\n".join(msgs)
            self.assertIn("gui/Offsets", joined, joined)
            self.assertIn("cli/Offsets", joined, joined)

    def test_extra_flat_copy_must_also_be_current(self):
        # A flat copy under the package root is optional, but a stale one anywhere
        # still defeats the gate.
        with tempfile.TemporaryDirectory() as td:
            pkg = _make_package(Path(td))
            _write_copy(pkg, None, _mutate(_fresh_text(), "other"))
            ok, msgs = vrp.check_package(pkg, _REPO)
            self.assertFalse(ok, "a stale flat copy must fail the gate")
            self.assertTrue(any("sha256" in m.lower() for m in msgs), msgs)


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
            self.assertIn("RELEASE PACKAGE GATE: PASS", r.stdout, r.stdout)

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

    def test_cli_exits_nonzero_on_gui_only_package(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = Path(td) / "pkg"
            _write_copy(pkg, "gui", _fresh_text())
            r = self._run("--repo", str(_REPO), str(pkg))
            self.assertNotEqual(0, r.returncode, "gui-only package must fail the gate")
            self.assertIn("cli/Offsets", r.stdout, r.stdout)

    def test_cli_exits_nonzero_on_cli_only_package(self):
        with tempfile.TemporaryDirectory() as td:
            pkg = Path(td) / "pkg"
            _write_copy(pkg, "cli", _fresh_text())
            r = self._run("--repo", str(_REPO), str(pkg))
            self.assertNotEqual(0, r.returncode, "cli-only package must fail the gate")
            self.assertIn("gui/Offsets", r.stdout, r.stdout)

    def test_self_check_passes(self):
        r = self._run("--repo", str(_REPO), "--self-check")
        self.assertEqual(0, r.returncode, r.stdout + r.stderr)
        self.assertIn("self-check OK", r.stdout, r.stdout)


class PipelineWiringTests(unittest.TestCase):
    """t_1613ac09 M3: a gate nobody calls is not a gate. The release pipeline and
    the packaging verifier must both invoke verify-release-package.py."""

    def test_package_release_invokes_the_offsets_gate_on_the_output(self):
        sh = (_HERE / "package-release.sh").read_text(encoding="utf-8")
        self.assertIn("verify-release-package.py", sh,
                      "package-release.sh must run the offsets gate")
        self.assertIn('"$OUT"', sh, "the gate must run against the packaged output dir")

    def test_verify_package_invokes_the_offsets_gate(self):
        sh = (_HERE / "verify-package.sh").read_text(encoding="utf-8")
        self.assertIn("verify-release-package.py", sh,
                      "verify-package.sh must run the offsets gate")

    def test_gate_runs_after_the_layout_checks_in_package_release(self):
        sh = (_HERE / "package-release.sh").read_text(encoding="utf-8")
        layout = sh.index("verify-package.sh")
        gate = sh.index("verify-release-package.py")
        self.assertLess(layout, gate,
                        "the offsets gate must run AFTER verify-package.sh on the same $OUT")


if __name__ == "__main__":
    unittest.main()
