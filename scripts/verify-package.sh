#!/usr/bin/env bash
# -----------------------------------------------------------------------------
# verify-package.sh — weapons-completeness verification GATE for a RELEASED
# package. Runs on the PACKAGED output (dist/edmoza-live-*), never the build
# tree, so it proves the artifact an operator will actually deploy is
# weapons-capable.
#
# USAGE:
#   scripts/verify-package.sh <package-dir> [--seconds N]
#
# What it asserts (every check fails the gate with a clear line, exit != 0):
#   1. EdMoza.Weapons.dll is present in BOTH gui/ and cli/ (the harness probes
#      for it beside the bridge; absent => "weapon haptics off").
#   2. The evidence cue map (data/cue-map-<date>.json, from manifest.json) is
#      staged in gui/data/ and cli/data/.
#   3. gui/MOZA_SDK.dll is present and BYTE-IDENTICAL to the SDK source recorded
#      in manifest.json (SHA-256, read back from the DEPLOYED copy).
#   4. LIVE smoke: launch the packaged CLI harness (cli/EdMoza.Harness.exe on
#      Windows, else `dotnet cli/EdMoza.Harness.dll`) with
#      `live --config ../gui/config.json --dir <temp>` for a few seconds and
#      assert the captured output contains `weapons: ACTIVE ship=` AND does NOT
#      contain the degradation marker `weapon haptics off` (which covers both
#      the "enabled but no EdMoza.Weapons.dll found" and "cue map unreadable"
#      degradation lines named in W11-DEV).
#   5. OFFSETS RELEASE GATE (t_1613ac09): scripts/verify-release-package.py —
#      BOTH gui/Offsets/Data/ and cli/Offsets/Data/ must carry the repo-current
#      offset table (byte-identical + matching Offset_0 roots). The table is a
#      CONTENT asset, so a DLL-only refresh leaves the dead one beside the exe
#      (the 2026-12-20 4.5.0.2 incident). This check is why calling
#      verify-package.sh directly can no longer ship a stale table.
#
# The script needs no arguments beyond the package dir; --seconds overrides the
# default ~6 s smoke run. DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 is exported
# only so the `dotnet` host can start on dev boxes without libicu installed;
# the packaged binary's own globalization behaviour is unchanged.
# -----------------------------------------------------------------------------
set -euo pipefail

PKG="${1:?usage: verify-package.sh <package-dir> [--seconds N]}"
SECONDS=6
shift || true
while [[ $# -gt 0 ]]; do
  case "$1" in
    --seconds) SECONDS="$2"; shift 2;;
    *) echo "unknown arg: $1" >&2; exit 2;;
  esac
done

PKG="$(cd "$PKG" && pwd)"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$HERE/.." && pwd)"
GUI="$PKG/gui"
CLI="$PKG/cli"
MANIFEST="$PKG/manifest.json"

fail() { echo "  [FAIL] $*"; exit 1; }
pass() { echo "  [PASS] $*"; }

echo "verify-package: $PKG  (seconds=$SECONDS)"
[[ -d "$GUI" ]] || fail "package has no gui/ dir (expected $GUI)"
[[ -d "$CLI" ]] || fail "package has no cli/ dir (expected $CLI)"
[[ -f "$MANIFEST" ]] || fail "package has no manifest.json (the release script must write one)"

# --- read manifest fields (safe: python3 is a hard dependency of the repo) ---
read_manifest() { # <key> -> stdout
  python3 - "$MANIFEST" "$1" <<'PY'
import json,sys
try:
    m=json.load(open(sys.argv[1]))
except Exception as e:
    sys.exit(f"manifest.json unreadable: {e}")
v=m.get(sys.argv[2])
if v is None: sys.exit(f"manifest.json missing key '{sys.argv[2]}'")
print(v if isinstance(v,str) else json.dumps(v))
PY
}
CUE_MAP="$(read_manifest cue_map)"
MOZA_SRC="$(read_manifest moza_sdk_source)"
MANIFEST_MOZA_SHA="$(read_manifest moza_sdk_sha256)"

echo ""
echo "== Check 1: EdMoza.Weapons.dll in both output dirs =="
[[ -f "$GUI/EdMoza.Weapons.dll" ]] || fail "EdMoza.Weapons.dll MISSING in gui/ — package is not weapons-complete (harness would log 'weapon haptics off')"
pass "gui/EdMoza.Weapons.dll present"
[[ -f "$CLI/EdMoza.Weapons.dll" ]] || fail "EdMoza.Weapons.dll MISSING in cli/ — package is not weapons-complete (harness would log 'weapon haptics off')"
pass "cli/EdMoza.Weapons.dll present"

echo ""
echo "== Check 2: cue map staged in gui/data and cli/data =="
[[ -n "$CUE_MAP" ]] || fail "manifest has no cue_map"
[[ -f "$GUI/data/$CUE_MAP" ]] || fail "cue map MISSING in gui/data: $GUI/data/$CUE_MAP (harness would log 'cue map unreadable ... weapon haptics off')"
pass "gui/data/$CUE_MAP present"
[[ -f "$CLI/data/$CUE_MAP" ]] || fail "cue map MISSING in cli/data: $CLI/data/$CUE_MAP (harness would log 'cue map unreadable ... weapon haptics off')"
pass "cli/data/$CUE_MAP present"

echo ""
echo "== Check 3: gui/MOZA_SDK.dll present + byte-identical to source =="
[[ -f "$GUI/MOZA_SDK.dll" ]] || fail "gui/MOZA_SDK.dll MISSING — the GUI bridge cannot drive the Moza haptics"
pass "gui/MOZA_SDK.dll present"
[[ -f "$MOZA_SRC" ]] || fail "manifest moza_sdk_source not readable at '$MOZA_SRC' (the SDK source must exist to hash-compare against)"
dep_sha="$(sha256sum "$GUI/MOZA_SDK.dll" | cut -d' ' -f1)"
src_sha="$(sha256sum "$MOZA_SRC" | cut -d' ' -f1)"
[[ "$dep_sha" == "$src_sha" ]] || fail "gui/MOZA_SDK.dll is NOT byte-identical to source (deployed=$dep_sha source=$src_sha)"
[[ "$dep_sha" == "$MANIFEST_MOZA_SHA" ]] || fail "gui/MOZA_SDK.dll sha256 does not match the manifest's recorded source sha256 ($MANIFEST_MOZA_SHA)"
pass "gui/MOZA_SDK.dll byte-identical to '$MOZA_SRC' (sha256 $dep_sha)"

echo ""
echo "== Check 4: live weapons smoke on the PACKAGED output =="
# Resolve the packaged harness entrypoint: the Windows .exe when present,
# otherwise the portable managed dll run through the dotnet host.
DOTNET="${DOTNET:-}"
if [[ -z "$DOTNET" ]]; then
  if command -v dotnet >/dev/null 2>&1; then DOTNET="$(command -v dotnet)";
  elif [[ -x "$HOME/.dotnet/dotnet" ]]; then DOTNET="$HOME/.dotnet/dotnet";
  else fail "no dotnet host found (set DOTNET or add dotnet to PATH)"; fi
fi
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1   # tolerate a host without libicu
RUN_ARGS=()
SMOKE_SKIPPED=""
case "$(uname -s)" in
  Linux|Darwin)
    if [[ -f "$CLI/EdMoza.Harness.exe" ]]; then
      # A Windows apphost cannot be exercised from a Linux/WSL host. Say SKIP
      # plainly — reporting this as a pass would claim a smoke that never ran.
      SMOKE_SKIPPED="1"
    else
      RUN_ARGS=( "$DOTNET" "$CLI/EdMoza.Harness.dll" )
    fi
    ;;
  *)
    if [[ -f "$CLI/EdMoza.Harness.exe" ]]; then
      RUN_ARGS=( "$CLI/EdMoza.Harness.exe" )
    else
      RUN_ARGS=( "$DOTNET" "$CLI/EdMoza.Harness.dll" )
    fi
    ;;
esac

if [[ -n "$SMOKE_SKIPPED" ]]; then
  echo "  [SKIP] Windows package on a $(uname -s) host — run this gate on Windows (or call the packaged cli/EdMoza.Harness.exe there) to smoke the apphost"
else
telemetry="$(mktemp -d "${TMPDIR:-/tmp}/edmoza-gate-XXXXXX")"
outfile="$(mktemp "${TMPDIR:-/tmp}/edmoza-gate-out-XXXXXX")"
# CWD must be cli/ so the relative cueMap (data/cue-map-<date>.json) resolves
# and ../gui/config.json points at the packaged config.
( cd "$CLI" && timeout -k 2 "$SECONDS" "${RUN_ARGS[@]}" live --config ../gui/config.json --dir "$telemetry" ) >"$outfile" 2>&1 || true

if ! grep -q "weapons: ACTIVE ship=" "$outfile"; then
  echo "  .... harness output (head):"; sed -n '1,12p' "$outfile" | sed 's/^/       /'
  fail "packaged harness NEVER reported 'weapons: ACTIVE ship=' — weapons are not live in the deployed output"
fi
pass "packaged harness reported 'weapons: ACTIVE ship='"
if grep -q "weapon haptics off" "$outfile"; then
  echo "  .... matching line:"; grep "weapon haptics off" "$outfile" | head -1 | sed 's/^/       /'
  fail "packaged harness reported a degradation line ('weapon haptics off') — weapons are not ACTIVE"
fi
pass "no 'weapon haptics off' degradation line in the packaged output"
fi

echo ""
echo "== Check 5: bundled offset table is repo-current in BOTH gui/ and cli/ =="
GATE="$HERE/verify-release-package.py"
[[ -f "$GATE" ]] || fail "offsets release gate missing: $GATE (cannot prove the shipped table is current)"
# The gate prints its own per-copy OK/MISSING/STALE lines. It fails the package
# (exit 1) when either copy is absent/stale, and `set -e` + this guard keep the
# release from being reported ready off a dead offset table.
if ! python3 "$GATE" --repo "$REPO_ROOT" "$PKG"; then
  fail "bundled offset table missing or stale — this package would read a dead/absent offsets table beside the exe"
fi
pass "gui/ AND cli/ offset tables are byte-identical to the repo source"

echo ""
if [[ -n "$SMOKE_SKIPPED" ]]; then
  echo "verify-package: CHECKS 1-3 + 5 PASSED, LIVE SMOKE SKIPPED (Windows-only artifact on $(uname -s)) — $PKG file layout is weapons-complete, the apphost smoke must be run on Windows"
else
  echo "verify-package: ALL CHECKS PASSED — $PKG is weapons-complete"
fi