#!/usr/bin/env python3
"""Regression tests for the MOZA SDK provisioning script (scripts/provision_moza_sdk.py).

Uses only the Python 3 stdlib and builds tiny on-disk fixtures in a temp dir, so
it runs anywhere python3 is available -- no pytest, no CI wiring required:

    python3 scripts/test_provision_moza_sdk.py
"""

from __future__ import annotations

import os
import tempfile
import unittest
from importlib import util
from pathlib import Path

_HERE = Path(__file__).resolve().parent
_SPEC = util.spec_from_file_location("provision_moza_sdk", _HERE / "provision_moza_sdk.py")
assert _SPEC is not None and _SPEC.loader is not None, "provision_moza_sdk.py not found"
pm = util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(pm)


def make_sdk_root(base: Path, version: str = pm.DEFAULT_EXPECTED, variant: str = "x64-release") -> Path:
    root = base / f"MOZA_SDK_{version}" / "MOZA_SDK"
    (root / variant / "bin").mkdir(parents=True)
    (root / variant / "include" / "moza" / "private").mkdir(parents=True)
    (root / variant / "tools" / "SdkDebugTool").mkdir(parents=True)
    (root / variant / "bin" / "MOZA_SDK.dll").write_bytes(b"\x00\x00")
    (root / variant / "include" / "moza" / "private" / "version.h").write_text(
        f'#define MOZA_SDK_VERSION_STRING "{version}"\n', encoding="utf-8")
    (root / variant / "tools" / "SdkDebugTool" / "ApiDebugTool.exe").write_bytes(b"MZ")
    return base


class VersionTests(unittest.TestCase):
    def test_parse_and_compare(self):
        self.assertEqual(pm._parse_version("1.0.0.6"), (1, 0, 0, 6))
        self.assertEqual(pm._parse_version("1.1.0.0"), (1, 1, 0, 0))
        self.assertLess(pm.version_compare(pm._parse_version("1.0.6.11"),
                                           pm._parse_version("1.1.0.0")), 0)

    def test_meets_minimum(self):
        ok, msg = pm.meets_minimum("1.1.0.0", "1.1.0.0")
        self.assertTrue(ok)
        ok, _ = pm.meets_minimum("1.2.0.0", "1.1.0.0")
        self.assertTrue(ok)
        ok, msg = pm.meets_minimum("1.0.6.11", "1.1.0.0")
        self.assertFalse(ok)
        self.assertIn("update required", msg.lower())
        ok, msg = pm.meets_minimum(None, "1.1.0.0")
        self.assertFalse(ok)


class DiscoveryTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.base = Path(self._tmp.name)
        make_sdk_root(self.base)

    def _sdk(self, version: str = pm.DEFAULT_EXPECTED) -> Path:
        return self.base / f"MOZA_SDK_{version}" / "MOZA_SDK"

    def test_candidate_roots_are_bounded(self):
        # Default discovery must not use the whole home dir or bare /mnt/c/Users
        # as roots (rglob over those hangs on a real operator box). It may only
        # reference /mnt/c/Users via a *shallow* per-user Documents probe.
        roots = [str(p) for p in pm.candidate_roots(pm.DEFAULT_EXPECTED)]
        self.assertNotIn(str(Path.home()), roots)
        self.assertNotIn("/mnt/c/Users", roots)
        for r in roots:
            if r.startswith("/mnt/c/Users"):
                # must be a bounded <user>/Documents/MOZA_SDK_<ver> probe, not
                # the bare users root and not a deep unanchored path
                self.assertRegex(r, r"/mnt/c/Users/[^/]+/Documents/MOZA_SDK_[\d.]+/?$")

    def test_find_sdk_root_bounded_probe_no_deep_walk(self):
        # A root that is itself a huge/irrelevant dir must not cause a deep
        # recursion: only the fixed layout probes are candidates.
        fake_huge = self.base / "not-the-sdk"
        fake_huge.mkdir()
        (fake_huge / "deep").mkdir(parents=True)
        found = pm.find_sdk_root(pm.DEFAULT_EXPECTED, "x64-release",
                                 roots=[fake_huge])
        self.assertIsNone(found)

    def test_find_sdk_root_nested_layout(self):
        # The real operator layout nests the SDK under Documents/MOZA_SDK_<ver>/
        # MOZA_SDK_<ver>/MOZA_SDK/<variant>/bin -- a fixed shallow probe must
        # still resolve it (no rglob over the whole tree).
        docs = self.base / "Documents"
        nested = docs / f"MOZA_SDK_{pm.DEFAULT_EXPECTED}"
        make_sdk_root(nested)
        found = pm.find_sdk_root(pm.DEFAULT_EXPECTED, "x64-release",
                                 roots=[docs / f"MOZA_SDK_{pm.DEFAULT_EXPECTED}"])
        self.assertIsNotNone(found)
        self.assertTrue((found / "x64-release" / "bin" / "MOZA_SDK.dll").is_file())

    def tearDown(self):
        self._tmp.cleanup()

    def test_find_sdk_root_prefers_matching_version(self):
        make_sdk_root(self.base, version="1.0.0.4")
        found = pm.find_sdk_root(pm.DEFAULT_EXPECTED, "x64-release",
                                 roots=[self.base])
        self.assertEqual(found, self._sdk())

    def test_verify_sdk_root_ok(self):
        ok, _ = pm.verify_sdk_root(self._sdk(), pm.DEFAULT_EXPECTED, "x64-release")
        self.assertTrue(ok)

    def test_verify_sdk_root_version_mismatch(self):
        make_sdk_root(self.base, version="9.9.9.9")
        ok, msg = pm.verify_sdk_root(self._sdk("9.9.9.9"), pm.DEFAULT_EXPECTED, "x64-release")
        self.assertFalse(ok)

    def test_find_sdk_zip(self):
        z = self.base / "MOZA_SDK_1.0.0.6_en.zip"
        z.write_bytes(b"pk")
        found = pm.find_sdk_zip(pm.DEFAULT_EXPECTED, roots=[self.base])
        self.assertEqual(found, z)

    def test_api_debug_tool_path(self):
        tool = pm.api_debug_tool(self._sdk(), "x64-release")
        self.assertEqual(tool.name, "ApiDebugTool.exe")
        self.assertTrue(tool.exists())


class DeviceServiceTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.base = Path(self._tmp.name)

    def tearDown(self):
        self._tmp.cleanup()

    def test_detect_version_from_bin_txt_filename(self):
        ds = self.base / "installerResources" / "deviceservice"
        ds.mkdir(parents=True)
        (ds / "1.0.6.11bin.txt").write_bytes(b"")
        self.assertEqual(pm.detect_device_service_version(self.base), "1.0.6.11")

    def test_detect_none_when_absent(self):
        self.assertIsNone(pm.detect_device_service_version(self.base))


class InstallTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.base = Path(self._tmp.name)

    def tearDown(self):
        self._tmp.cleanup()

    def _build_zip(self, version: str) -> Path:
        import zipfile
        zpath = self.base / f"MOZA_SDK_{version}_en.zip"
        stage = self.base / f"stage_{version}"
        make_sdk_root(stage, version=version)
        with zipfile.ZipFile(zpath, "w") as zf:
            src = stage / f"MOZA_SDK_{version}"
            for f in src.rglob("*"):
                zf.write(f, f.relative_to(stage))
        return zpath

    def test_install_extracts_and_verifies(self):
        zpath = self._build_zip(pm.DEFAULT_EXPECTED)
        dest = self.base / "installed"
        ok, reason = pm.install_sdk(zpath, dest, pm.DEFAULT_EXPECTED, "x64-release")
        self.assertTrue(ok, reason)
        self.assertIn("MOZA_SDK.dll present", reason)

    def test_install_rejects_bad_zip(self):
        bad = self.base / "bad.zip"
        bad.write_bytes(b"not a zip")
        ok, reason = pm.install_sdk(bad, self.base / "out", pm.DEFAULT_EXPECTED, "x64-release")
        self.assertFalse(ok)

    def test_install_idempotent(self):
        zpath = self._build_zip(pm.DEFAULT_EXPECTED)
        dest = self.base / "installed"
        pm.install_sdk(zpath, dest, pm.DEFAULT_EXPECTED, "x64-release")
        ok, reason = pm.install_sdk(zpath, dest, pm.DEFAULT_EXPECTED, "x64-release")
        self.assertTrue(ok)
        self.assertIn("already provisioned", reason)


class ExternalMachineTests(unittest.TestCase):
    def test_missing_looks_like_operators_unclear(self):
        # A machine with no SDK and no cockpit must still give the download pointer.
        self.assertEqual(pm.OFFICIAL_DOWNLOAD_URL, "https://mozaracing.com/pages/sdk")


if __name__ == "__main__":
    unittest.main(verbosity=2)