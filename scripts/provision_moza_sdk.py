#!/usr/bin/env python3
"""Provision the proprietary MOZA Flight SDK on a target machine at install time.

This step is the *install-time* story for obtaining, verifying, and pointing the
Bridge at the MOZA Flight SDK. It deliberately does NOT vendor MOZA's SDK: the
zip, extracted tree, DLL, and docs all live on-disk (outside this repo), and the
Bridge resolves them by path at runtime. See docs/moza-sdk-notes.md.

The MOZA Flight SDK is proprietary (c) MOZA Racing; it has no redistribution
license, so this script never downloads it from this repo. It either uses the
zip/root already on the machine or points you at MOZA's official page.

Commands
--------
  check        Report SDK presence + MOZA DeviceService version + the action needed.
  install      Provision the SDK on-disk: locate the on-machine zip (or print the
               official download pointer), extract + verify, then print the
               MOZA_SDK_LIB value to export. Idempotent: already-extracted roots
               are left alone.
  self-check   (Windows) launch the packaged ApiDebugTool.exe self-check once.

Every command is read-only apart from `install`, which extracts the on-disk zip
into the on-disk SDK root. Nothing here writes inside the git checkout.

Python 3 stdlib only (runs on the operator's Windows box and on a dev Linux box).
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path


# --------------------------------------------------------------------------- #
# Public facts (pointers only -- authoritative source is the SDK package itself)
# --------------------------------------------------------------------------- #
DEFAULT_EXPECTED        = "1.0.0.6"   # the SDK release this bridge is built against
DEFAULT_MIN_DEVICE_SVC  = "1.1.0.0"   # DeviceService requirement (SDK README / CHANGELOG 1.0.0.5)
DEFAULT_VARIANT         = "x64-release"
OFFICIAL_DOWNLOAD_URL   = "https://mozaracing.com/pages/sdk"  # -> Flight SDK (enUS zip)
VENDOR_DOC_POINTER      = "docs/moza-sdk-notes.md"

# MozaSdkBinding resolves the library via the MOZA_SDK_LIB env override (an
# absolute path to a library file) or the platform loader name. `install`
# prints the MOZA_SDK_LIB value that points the app at the on-disk DLL.
SDK_VERSION_STRING_RE    = re.compile(r'MOZA_SDK_VERSION_STRING\s+"([0-9.]+)"', re.IGNORECASE)


def _parse_version(text: str) -> tuple[int, ...]:
    """'1.0.0.6' -> (1, 0, 0, 6). Tolerant of missing fields."""
    parts = re.split(r"[^\d]+", text.strip())
    nums = [int(p) for p in parts if p.isdigit()]
    return tuple(nums[:4]) or (0,)


def version_compare(a: tuple[int, ...], b: tuple[int, ...]) -> int:
    """Returns <0 / 0 / >0 comparing (zero-padded) 4-field versions."""
    pa, pb = a + (0,) * (4 - len(a)), b + (0,) * (4 - len(b))
    return (pa > pb) - (pa < pb)


def meets_minimum(installed: str | None, minimum: str) -> tuple[bool, str]:
    """Whether an installed version satisfies the minimum. Never raises on junk."""
    if not installed:
        return False, f"DeviceService version not detected (need >= {minimum})"
    try:
        cmp = version_compare(_parse_version(installed), _parse_version(minimum))
    except Exception:
        return False, f"could not parse installed version {installed!r}"
    return cmp >= 0, f"installed {installed} >= {minimum}" if cmp >= 0 else (
        f"installed {installed} < {minimum} -- update required")


# --------------------------------------------------------------------------- #
# Discovery
# --------------------------------------------------------------------------- #
def user_documents() -> Path:
    if os.name == "nt":  # pragma: no cover (operator runs this natively on Windows)
        home = Path(os.environ.get("USERPROFILE", str(Path.home())))
        return home / "Documents"
    return Path.home() / "Documents"


def candidate_roots(expected: str) -> list[Path]:
    """Bounded list of candidate SDK roots for *default* (no-explicit-root) use.

    Deliberately excludes `/mnt/c/Users` and `Path.home()` as roots: walking
    those recursively (rglob) hangs on a real operator box. Instead we probe
    the expected `%USERPROFILE%\\Documents\\MOZA_SDK_<ver>` (native Windows),
    an optional `MOZA_SDK_DIR` override, a dev scratch dir, and -- for WSL
    mounts of a Windows box -- a *shallow* per-user `Documents/MOZA_SDK_<ver>`
    probe (one-level glob, not a recursive walk)."""
    docs = user_documents()
    out = [docs / f"MOZA_SDK_{expected}"]
    env = os.environ.get("MOZA_SDK_DIR")
    if env:
        out.insert(0, Path(env))
    out.append(Path("~/sdks/moza").expanduser())
    # WSL: bounded one-level probe of each Windows user's Documents dir.
    mnt_users = Path("/mnt/c/Users")
    try:
        if mnt_users.is_dir():
            for user in sorted(mnt_users.glob("*")):
                if user.is_dir():
                    out.append(user / "Documents" / f"MOZA_SDK_{expected}")
    except OSError:
        pass
    # de-dup while keeping order
    seen, unique = set(), []
    for p in out:
        key = str(p.resolve() if p.exists() else p)
        if key not in seen:
            seen.add(key)
            unique.append(p)
    return unique


def _probe_dir_candidates(root: Path, expected: str) -> list[Path]:
    """Bounded (non-recursive) list of dirs beneath `root` that may hold a
    `<variant>/bin/MOZA_SDK.dll`, deepest (most specific) first.

    Only fixed layout subpaths and a single-level `MOZA_SDK_*` glob are
    probed -- never a rglob over the whole tree, so D:/Users-style roots are
    safe to search by default. The expected-version zip layout
    (`<root>/MOZA_SDK_<ver>/MOZA_SDK/<variant>/bin`) is probed before any
    glob-discovered sibling versions so the canonical SDK root wins."""
    cands: list[Path] = []
    seen: set[str] = set()

    def _add(p: Path) -> None:
        key = str(p)
        if key not in seen:
            seen.add(key)
            cands.append(p)

    ver_dir = root / f"MOZA_SDK_{expected}"
    # 1) explicit expected-version zip layout, deepest canonical dir first
    _add(ver_dir / "MOZA_SDK")
    _add(ver_dir)
    # 2) flattened layout: `MOZA_SDK` dir directly under root
    _add(root / "MOZA_SDK")
    if root.is_dir():
        try:
            # 3) any sibling version dirs (e.g. an older SDK), deepest first
            for child in sorted(root.glob("MOZA_SDK_*")):
                if not child.is_dir():
                    continue
                _add(child / "MOZA_SDK")
                _add(child)
        except OSError:
            pass
    _add(root)
    return cands


def _has_sdk_dll(cand_root: Path, variant: str) -> bool:
    dll = cand_root / "MOZA_SDK" / variant / "bin" / "MOZA_SDK.dll"
    if not dll.is_file():
        dll = cand_root / variant / "bin" / "MOZA_SDK.dll"
    return dll.is_file()


def find_sdk_root(expected: str, variant: str, roots: list[Path] | None = None,
                  _walk_hints: tuple[str, ...] = ()) -> Path | None:
    """Return the canonical root that already holds `<variant>/bin/MOZA_SDK.dll`,
    preferring a root whose on-disk version equals `expected`.

    Bounded + short-circuiting: probes a fixed set of layout subpaths per root
    (no full-tree rglob) and returns immediately on the first candidate whose
    on-disk version equals `expected`. Fallback to the first present-but-other
    version root only if no expected match is found anywhere.
    `_walk_hints` is for tests to inject extra dirs for a bounded search."""
    search = list(roots) if roots is not None else candidate_roots(expected)
    search += list(_walk_hints)
    fallback: Path | None = None   # first present-but-other-version root
    for hint in search:
        p = Path(hint)
        if not p.exists():
            continue
        for cand in _probe_dir_candidates(p, expected):
            if not _has_sdk_dll(cand, variant):
                continue
            version = read_sdk_version(cand, variant)
            if version == expected:
                return cand
            if fallback is None:
                fallback = cand
    return fallback


def find_sdk_zip(expected: str, roots: list[Path] | None = None,
                 _walk_hints: tuple[str, ...] = ()) -> Path | None:
    """Locate an on-machine zip of the expected SDK (e.g. MOZA_SDK_1.0.0.6_en.zip).

    Bounded: iterates each candidate directory one level deep (`.iterdir()`,
    never recursive). Returns the first matching zip found."""
    docs = user_documents()
    candidates = list(roots) if roots is not None else candidate_roots(expected)
    candidates += list(_walk_hints)
    candidates.append(docs)
    for cand in candidates:
        base = Path(cand)
        if not base.is_dir():
            continue
        try:
            for z in base.iterdir():
                if not z.is_file() or z.suffix.lower() != ".zip":
                    continue
                if expected in z.name or ("MOZA_SDK" in z.name and "_en" in z.name):
                    return z
        except OSError:
            continue
    return None


def read_sdk_version(root: Path, variant: str) -> str | None:
    """Parse MOZA_SDK_VERSION_STRING out of the on-disk version.h (pointer, not vendored copy)."""
    vh = root / "MOZA_SDK" / variant / "include" / "moza" / "private" / "version.h"
    if not vh.exists():
        vh = root / variant / "include" / "moza" / "private" / "version.h"
    if not vh.exists():
        return None
    try:
        m = SDK_VERSION_STRING_RE.search(vh.read_text(encoding="utf-8", errors="ignore"))
    except OSError:
        return None
    return m.group(1) if m else None


def verify_sdk_root(root: Path, expected: str, variant: str) -> tuple[bool, str]:
    dll = root / "MOZA_SDK" / variant / "bin" / "MOZA_SDK.dll"
    if not dll.is_file():
        dll = root / variant / "bin" / "MOZA_SDK.dll"
    if not dll.is_file():
        return False, f"no {variant}/bin/MOZA_SDK.dll under {root}"
    found = read_sdk_version(root, variant)
    if found and found != expected:
        return False, f"version mismatch: on-disk {found}, expected {expected}"
    status = f"{variant}/bin/MOZA_SDK.dll present"
    if found:
        status += f" (SDK {found})"
    return True, status


# --------------------------------------------------------------------------- #
# DeviceService version (installed via MOZA Cockpit)
# --------------------------------------------------------------------------- #
def find_cockpit_dir(explicit: str | None = None) -> Path | None:
    if explicit:
        p = Path(explicit)
        return p if p.exists() else None
    candidates = []
    if os.name == "nt":  # pragma: no cover
        pf = os.environ.get("ProgramFiles(x86)") or r"C:\Program Files (x86)"
        candidates.append(Path(pf) / "MOZA Cockpit")
    candidates += [
        Path("/mnt/c/Program Files (x86)/MOZA Cockpit"),
        Path.home() / "MOZA Cockpit",
    ]
    for c in candidates:
        if c.exists():
            return c
    return None


def detect_device_service_version(cockpit: Path | None) -> str | None:
    """MOZA Cockpit records the bundled DeviceService version in the filename of
    `installerResources/deviceservice/*.bin.txt`, e.g. `1.0.6.11bin.txt`.
    Covers both the native Windows layout and the WSL /mnt/c mount."""
    if cockpit is None or not cockpit.exists():
        return None
    ds = cockpit / "installerResources" / "deviceservice"
    if ds.exists():
        for f in sorted(ds.iterdir()):
            m = re.match(r"(\d+\.\d+\.\d+(?:\.\d+)?)", f.name)
            if m:
                return m.group(1)
    return None


# --------------------------------------------------------------------------- #
# Install (extract + verify)
# --------------------------------------------------------------------------- #
def install_sdk(zip_path: Path, dest: Path, expected: str, variant: str) -> tuple[bool, str]:
    """Extract the on-disk zip into `dest`, guard against partial extraction.

    The archive entries already carry a top-level `MOZA_SDK_<version>/` folder, so
    extracting into `dest` yields `dest/MOZA_SDK_<version>/MOZA_SDK/<variant>/...`.
    Idempotent via a done-marker; safe to re-run (skips when already verified).
    """
    dest.mkdir(parents=True, exist_ok=True)

    prepared = dest / "MozaSdkReady" / f"sdk-{expected.replace('.', '_')}.ok"
    verified_root = dest / f"MOZA_SDK_{expected}" / "MOZA_SDK"
    ok, reason = verify_sdk_root(verified_root, expected, variant)
    if ok and prepared.exists():
        return True, f"already provisioned: {verified_root} ({reason})"

    if not zip_path.is_file():
        return False, f"SDK zip not found at {zip_path}"

    try:
        with zipfile.ZipFile(zip_path) as zf:
            zf.extractall(dest)
    except (zipfile.BadZipFile, OSError) as exc:
        return False, f"extract failed: {exc}"

    # Post-extract marker dir (idempotency). Version verification is the real
    # gate; the marker just avoids re-scanning 400MB on every run.
    marker = verified_root if verify_sdk_root(verified_root, expected, variant)[0] else verified_root
    try:
        prepared.parent.mkdir(parents=True, exist_ok=True)
        prepared.write_text(reason, encoding="utf-8")
    except OSError:
        pass

    ok, reason = verify_sdk_root(verified_root, expected, variant)
    return ok, reason


def export_hint(root: Path, variant: str) -> str:
    """The MOZA_SDK_LIB value that points the app at the on-disk DLL."""
    dll = root / "MOZA_SDK" / variant / "bin" / "MOZA_SDK.dll"
    if not dll.is_file():
        dll = root / variant / "bin" / "MOZA_SDK.dll"
    return str(dll)


def api_debug_tool(root: Path, variant: str) -> Path:
    tool = root / "MOZA_SDK" / variant / "tools" / "SdkDebugTool" / "ApiDebugTool.exe"
    if not tool.is_file():
        tool = root / variant / "tools" / "SdkDebugTool" / "ApiDebugTool.exe"
    return tool


# --------------------------------------------------------------------------- #
# Reporting
# --------------------------------------------------------------------------- #
def render_check(expected: str, variant: str, min_dsvc: str,
                 sdk_root: str | None = None, cockpit_dir: str | None = None) -> str:
    roots: list[Path] | None = [Path(sdk_root)] if sdk_root else None
    root = find_sdk_root(expected, variant, roots)
    cockpit = find_cockpit_dir(cockpit_dir)
    dswc = detect_device_service_version(cockpit)
    ok_dsvc, dsvc_msg = meets_minimum(dswc, min_dsvc)

    lines = [f"MOZA SDK provisioning check (targets SDK {expected}, {variant})", ""]
    if root is not None:
        ok, reason = verify_sdk_root(root, expected, variant)
        lines.append(f"[{'PASS' if ok else 'WARN'}] SDK on-disk: {reason}")
        lines.append(f"      root: {root}")
        lines.append(f"      MOZA_SDK_LIB={export_hint(root, variant)}")
    else:
        zip_ = find_sdk_zip(expected, roots or None)
        lines.append("[MISS] SDK root not found on-disk (no <variant>/bin/MOZA_SDK.dll detected).")
        if zip_ is not None:
            lines.append(f"      zip present at {zip_} -- run: provision_moza_sdk.py install [--zip {zip_}]")
        else:
            lines.append(f"      none -- download the Flight SDK from {OFFICIAL_DOWNLOAD_URL}")
    lines.append("")
    if cockpit is not None:
        lines.append(f"[{'OK' if ok_dsvc else 'UPDATE NEEDED'}] DeviceService: {dsvc_msg}")
        lines.append(f"      detected via {cockpit}")
        if not ok_dsvc:
            lines.append("      -> update MOZA Cockpit / DeviceService to get >= " + min_dsvc)
    else:
        lines.append(f"[INFO] MOZA Cockpit not found -- automated DeviceService version check skipped")
        lines.append(f"      (runtime will surface MOZA_ERR_SERVICE_VERSION_MISMATCH if too old)")
    return "\n".join(lines)


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def _build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(prog="provision_moza_sdk.py", description=__doc__,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest="command", required=True)

    common = argparse.ArgumentParser(add_help=False)
    common.add_argument("--sdk-root", help="candidate on-disk SDK root (default: auto-detect)")
    common.add_argument("--expected", default=DEFAULT_EXPECTED, help="SDK version to verify against")
    common.add_argument("--variant", default=DEFAULT_VARIANT,
                        help="x64-release / x64-debug / x86-release / x86-debug")
    common.add_argument("--cockpit-dir", help="MOZA Cockpit install dir (DeviceService version)")

    c = sub.add_parser("check", parents=[common], help="report SDK + DeviceService status")
    c.set_defaults(func=cmd_check)

    i = sub.add_parser("install", parents=[common], help="extract + verify the on-disk SDK zip")
    i.add_argument("--zip", help="path to the on-disk SDK zip (default: auto-detect near the target)")
    i.add_argument("--dest", help="destination root for extraction (default: <documents>/MOZA_SDK_<version>)")
    i.set_defaults(func=cmd_install)

    s = sub.add_parser("self-check", parents=[common], help="launch ApiDebugTool.exe once (Windows)")
    s.add_argument("--no-launch", action="store_true", help="print the tool path but do not launch")
    s.set_defaults(func=cmd_self_check)

    return p


def cmd_check(args: argparse.Namespace) -> int:
    sys.stdout.write(render_check(args.expected, args.variant, DEFAULT_MIN_DEVICE_SVC,
                                  args.sdk_root, args.cockpit_dir) + "\n")
    return 0


def cmd_install(args: argparse.Namespace) -> int:
    roots = [Path(args.sdk_root)] if getattr(args, "sdk_root", None) else None
    root = find_sdk_root(args.expected, args.variant, roots)
    if root is not None and verify_sdk_root(root, args.expected, args.variant)[0]:
        print(f"SDK already provisioned on-disk: {root}")
        print(f"export MOZA_SDK_LIB={export_hint(root, args.variant)}")
        return 0

    dest = Path(args.dest) if args.dest else (user_documents() / f"MOZA_SDK_{args.expected}")
    zip_path = Path(args.zip) if args.zip else find_sdk_zip(args.expected, roots)
    if zip_path is None:
        print(f"no on-disk SDK zip found; obtain the Flight SDK from {OFFICIAL_DOWNLOAD_URL}")
        print(f"(an on-machine MOZA_SDK_{args.expected}_en.zip may be supplied with --zip)")
        return 2

    ok, reason = install_sdk(zip_path, dest, args.expected, args.variant)
    if not ok:
        print(f"provisioning failed: {reason}")
        return 1

    # Re-resolve the root post-extract (the zip may have extracted elsewhere).
    resolved_roots = [dest] + (roots or [])
    final_root = find_sdk_root(args.expected, args.variant, resolved_roots)
    print(f"provisioned: {dest} ({reason})")
    if final_root is not None:
        print(f"export MOZA_SDK_LIB={export_hint(final_root, args.variant)}")
    else:
        print("export MOZA_SDK_LIB=<path to bin/MOZA_SDK.dll>")
    return 0


def cmd_self_check(args: argparse.Namespace) -> int:
    roots = [Path(args.sdk_root)] if getattr(args, "sdk_root", None) else None
    root = find_sdk_root(args.expected, args.variant, roots)
    if root is None:
        print("SDK not found on-disk -- provision it first (run `install`).")
        return 2
    tool = api_debug_tool(root, args.variant)
    if not tool.is_file():
        print(f"SdkDebugTool not present: {tool}")
        return 1
    print(f"ApiDebugTool.exe: {tool}")
    if args.no_launch:
        return 0
    if os.name == "nt":  # pragma: no cover
        subprocess.Popen([str(tool)])
    else:
        print("not launching: SdkDebugTool is a Windows GUI; run it on the target manually.")
    return 0


# --------------------------------------------------------------------------- #
# main
# --------------------------------------------------------------------------- #
def main(argv: list[str] | None = None) -> int:
    parser = _build_parser()
    args = parser.parse_args(argv)
    return int(args.func(args))


if __name__ == "__main__":
    raise SystemExit(main())