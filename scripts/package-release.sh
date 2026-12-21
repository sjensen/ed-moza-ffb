#!/usr/bin/env bash
# -----------------------------------------------------------------------------
# package-release.sh — ONE command that produces a WEAPONS-COMPLETE release
# package into dist/ and verifies it with the packaging gate.
#
# WHY THIS EXISTS (W11-DEV, t_91b7005a): a plain `dotnet publish` of the GUI and
# CLI is NOT a weapons-capable build — EdMoza.Weapons.dll (probed beside the
# bridge, a project ref would be a cycle) and data/cue-map-<date>.json were both
# silently missing from a real 2026-12-20 deploy, so weapons ran off. This script
# publishes GUI + CLI + EdMoza.Weapons, stages the cue map into gui/data/ and
# cli/data/, ships MOZA_SDK.dll into gui/ (byte-identical to the on-disk SDK
# source), writes a minimal weapons-enabled gui/config.json + a manifest, then
# runs scripts/verify-package.sh against the PACKAGED output, then runs the
# bundled-offsets release gate (scripts/verify-release-package.py) on that same
# output, so a missing/stale gui/ or cli/ Offsets/Data table aborts the release
# (t_1613ac09 — the gate existed but nothing called it). It does not change
# runtime behaviour, the cue map, or EffectEngine.cs.
#
# USAGE (from the repo root):
#   scripts/package-release.sh [--cue-map data/cue-map-20261219.json] \
#                              [--moza-sdk <path-to-MOZA_SDK.dll>] \
#                              [--out dist/edmoza-live-YYYYMMDD-HHMM] \
#                              [--runtime <rid>] [--self-contained <bool>]
#
# MOZA_SDK.dll resolution (a proprietary SDK, never vendored): --moza-sdk, else
# $MOZA_SDK_LIB, else the on-disk SDK root auto-discovered by
# scripts/provision_moza_sdk.py. The release FAILS if no source DLL is found —
# a weapons build must ship the real SDK, not a guess.
#
# Default publish is framework-dependent net8.0 (portable), so verify-package
# can smoke-run the PACKAGED cli on the dev box via the dotnet host. To produce
# the Windows self-contained package with EdMoza.Harness.exe, add:
#   --runtime win-x64 --self-contained true
# The gate auto-detects and uses the .exe when present.
# -----------------------------------------------------------------------------
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$REPO_ROOT"

DOTNET="${DOTNET:-}"
if [[ -z "$DOTNET" ]]; then
  if command -v dotnet >/dev/null 2>&1; then DOTNET="$(command -v dotnet)";
  elif [[ -x "$HOME/.dotnet/dotnet" ]]; then DOTNET="$HOME/.dotnet/dotnet";
  else echo "error: no dotnet host found (set DOTNET or add dotnet to PATH)" >&2; exit 2; fi
fi
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1   # tolerate a host without libicu
export DOTNET_CLI_TELEMETRY_OPTOUT=1

# --- arguments -------------------------------------------------------------
CUE_MAP_ARG="" MOZA_ARG="" OUT_ARG="" RID="" SELF_CONTAINED=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --cue-map)      CUE_MAP_ARG="$2"; shift 2;;
    --moza-sdk)     MOZA_ARG="$2"; shift 2;;
    --out)          OUT_ARG="$2"; shift 2;;
    --runtime)      RID="$2"; shift 2;;
    --self-contained) SELF_CONTAINED="$2"; shift 2;;
    *) echo "unknown arg: $1" >&2; exit 2;;
  esac
done

# --- 1. resolve the cue map (default: newest data/cue-map-*.json) ----------
if [[ -n "$CUE_MAP_ARG" ]]; then
  CUE_MAP="$CUE_MAP_ARG"
else
  CUE_MAP="$(ls -1 data/cue-map-*.json 2>/dev/null | sort | tail -1 || true)"
fi
[[ -n "$CUE_MAP" && -f "$CUE_MAP" ]] || { echo "error: no cue map (pass --cue-map data/cue-map-<date>.json)" >&2; exit 2; }
CUE_NAME="$(basename "$CUE_MAP")"

# --- 2. resolve the MOZA_SDK.dll source ------------------------------------
if [[ -z "$MOZA_ARG" && -n "${MOZA_SDK_LIB:-}" && -f "${MOZA_SDK_LIB:-}" ]]; then MOZA_ARG="$MOZA_SDK_LIB"; fi
if [[ -z "$MOZA_ARG" ]]; then
  # Auto-discover the on-disk SDK root (probes Documents/MOZA_SDK_<ver>, WSL
  # /mnt/c mounts, ~/sdks/moza ...). Reuses provision_moza_sdk.py's discoverer.
  MOZA_ARG="$(python3 - scripts/provision_moza_sdk.py <<'PY' 2>/dev/null || true
import sys
from pathlib import Path
sys.path.insert(0, str(Path(sys.argv[1]).parent))
import provision_moza_sdk as p
r = p.find_sdk_root(p.DEFAULT_EXPECTED, p.DEFAULT_VARIANT)
if r: print(p.export_hint(r, p.DEFAULT_VARIANT))
PY
)"
  MOZA_ARG="${MOZA_ARG:-}"
fi
[[ -n "$MOZA_ARG" && -f "$MOZA_ARG" ]] || { echo "error: no MOZA_SDK.dll source — pass --moza-sdk <path> (or export MOZA_SDK_LIB, or provision via scripts/provision_moza_sdk.py)" >&2; exit 2; }
MOZA_SRC="$(cd "$(dirname "$MOZA_ARG")" && pwd)/$(basename "$MOZA_ARG")"

# --- 3. destination package dir --------------------------------------------
if [[ -n "$OUT_ARG" ]]; then
  OUT="$OUT_ARG"
else
  OUT="dist/edmoza-live-$(date +%Y%m%d-%H%M)"
fi
mkdir -p "$OUT" "$OUT/gui" "$OUT/cli"
echo "== Packaging weapons-complete release -> $OUT"

# --- 4. publish GUI + CLI + Weapons (framework-dependent by default) -------
publish_args=(--configuration Release)
if [[ -n "$RID" ]]; then publish_args+=(--runtime "$RID"); fi
if [[ -n "$SELF_CONTAINED" ]]; then publish_args+=(--self-contained "$SELF_CONTAINED"); fi

echo "  publish EdMoza.Harness (cli) ..."
"$DOTNET" publish src/EdMoza.Harness "${publish_args[@]}" --output "$OUT/cli" >/dev/null
echo "  publish EdMoza.AvaloniaUI (gui) ..."
"$DOTNET" publish src/EdMoza.AvaloniaUI "${publish_args[@]}" --output "$OUT/gui" >/dev/null
echo "  publish EdMoza.Weapons ..."
WEAPONS_TMP="$(mktemp -d "${TMPDIR:-/tmp}/edmoza-weapons-XXXXXX")"
"$DOTNET" publish src/EdMoza.Weapons "${publish_args[@]}" --output "$WEAPONS_TMP" >/dev/null

# --- 5. EdMoza.Weapons.dll must sit BESIDE the bridge in BOTH dirs ---------
# gui already gains it via the AvaloniaUI project ref; cli does not (a ref would
# be a cycle). Stage the canonical build into both so parity is guaranteed.
cp "$WEAPONS_TMP/EdMoza.Weapons.dll" "$OUT/gui/EdMoza.Weapons.dll"
cp "$WEAPONS_TMP/EdMoza.Weapons.dll" "$OUT/cli/EdMoza.Weapons.dll"

# --- 6. stage the cue map into gui/data and cli/data ------------------------
mkdir -p "$OUT/gui/data" "$OUT/cli/data"
cp "$CUE_MAP" "$OUT/gui/data/$CUE_NAME"
cp "$CUE_MAP" "$OUT/cli/data/$CUE_NAME"

# --- 6b. stage the W16 voice profile table beside the map -------------------
# Without it the runtime logs "voices table ... not found - running compiled
# defaults" and the operator cannot tune gains by editing a file (W16 hot
# reload). Optional in the repo, so only stage it when it exists.
if [[ -f data/weapons-voices.json ]]; then
  cp data/weapons-voices.json "$OUT/gui/data/weapons-voices.json"
  cp data/weapons-voices.json "$OUT/cli/data/weapons-voices.json"
  echo "  staged data/weapons-voices.json (gui+cli)"
else
  echo "  WARNING: data/weapons-voices.json missing — build will run compiled voice defaults"
fi

# --- 7. ship MOZA_SDK.dll into gui (byte-identical to source) ---------------
cp "$MOZA_SRC" "$OUT/gui/MOZA_SDK.dll"

# --- 8. a weapons-enabled gui/config.json the gate can launch against --------
# Command defaults: cueMap resolves against the working dir (cli/ on deploy),
# tap log/journal blank => repo resolution conventions; ship is only ever set
# by a journal fit. Keep every other section absent: Config deserializes with
# defaults, so this never disturbs GUI runtime behaviour.
CONFIG="$OUT/gui/config.json"
if [[ -f "$CONFIG" ]]; then
  echo "  'gui/config.json' already present at --out; leaving it (ensure it has weapons.enabled:true)"
else
  printf '{\n  "weapons": {\n    "enabled": true,\n    "tapLog": "",\n    "journalDir": "",\n    "cueMap": "data/%s"\n  }\n}\n' "$CUE_NAME" > "$CONFIG"
  echo "  wrote $CONFIG"
fi

# --- 9. write the manifest (the gate's source of truth) ----------------------
MANIFEST="$OUT/manifest.json"
python3 - "$MANIFEST" "$(basename "$OUT")" "$CUE_NAME" "$MOZA_SRC" "$OUT/gui/MOZA_SDK.dll" "$OUT/gui/EdMoza.Weapons.dll" <<'PY'
import hashlib,json,sys
def sha(p): return hashlib.sha256(open(p,'rb').read()).hexdigest()
man, pkg, cue, src, dep_dll, wep = sys.argv[1:]
m={
  "package": pkg,
  "cue_map": cue,
  "moza_sdk_source": src,
  "moza_sdk_sha256": sha(dep_dll),
  "weapons_dll_sha256": sha(wep),
}
json.dump(m, open(man,'w'), indent=2)
print(f"  wrote {man} (moza sdk sha256 {m['moza_sdk_sha256']})")
PY

# --- 10. run the verification gates on the packaged output -------------------
echo ""
echo "== Running the packaging verification gate =="
"$REPO_ROOT/scripts/verify-package.sh" "$OUT"

# --- 11. offsets release gate on the SAME packaged output (W12, t_1613ac09) --
# Offsets/Data/*.xml is a CONTENT asset: a DLL-only deploy leaves the OLD table
# beside the exe and the "fixed" build keeps reading a dead table (the
# 2026-12-20 4.5.0.2 incident). The gate proves BOTH the gui/ and cli/ copies
# are byte-identical to the repo source; `set -e` means a stale/absent table
# aborts the release instead of producing a package. verify-package.sh runs it
# too (Check 5) so the gate cannot be bypassed by calling that script directly.
echo ""
echo "== Running the bundled-offsets release gate (gui/ + cli/) =="
python3 "$REPO_ROOT/scripts/verify-release-package.py" --repo "$REPO_ROOT" "$OUT"
echo ""
echo "RELEASE READY (weapons-complete): $OUT"