#!/usr/bin/env bash
# -----------------------------------------------------------------------------
# run-maneuver-checks.sh — per-maneuver / per-check offset determination.
#
# PURPOSE: each ED-motion-struct check is its OWN capture with its OWN --dir and
# named bridge.log, so we get clean per-axis attribution (no cross-maneuver
# ambiguity). c.f. docs/OFFSET-DETERMINATION-PROCESS.md.
#
# USAGE (run from WSL; ED must be running on Windows, pilot at the stick):
#   ./run-maneuver-checks.sh <harness-exe-or-dll> [--seconds S] [--hz H]
#
# e.g.  ./run-maneuver-checks.sh dist/edmoza-live-20260925l/cli/EdMoza.Harness.exe
#
# Each check writes its own out/ dir with a named bridge.log. Check 1 (restart)
# runs FIRST (strongest discriminator, no piloting) and is prompted because ED
# must be fully quit & relaunched mid-run.
# -----------------------------------------------------------------------------
set -euo pipefail

HARNESS="${1:?usage: run-maneuver-checks.sh <harness> [--seconds S] [--hz H]}"
# NOTE: do NOT name the duration var "SECONDS" - it's a reserved bash
# auto-incrementing variable (seconds since shell start) and bash silently
# overwrites the assignment every tick, so the capture window grows with script age.
DURATION=14
HZ=20
shift || true
while [[ $# -gt 0 ]]; do
  case "$1" in
    --seconds) DURATION="$2"; shift 2;;
    --hz) HZ="$2"; shift 2;;
    *) echo "unknown arg: $1" >&2; exit 2;;
  esac
done

OUT_ROOT="out/maneuver-checks"
mkdir -p "$OUT_ROOT"

run_check() { # <label> <name>
  local label="$1" name="$2"
  local dir="$OUT_ROOT/check$label-$name"
  mkdir -p "$dir"
  echo
  echo "=== CHECK $label: $name  (memscan --dir $dir --seconds $DURATION --hz $HZ) ==="
  echo ">>> At the stick, perform ONLY: $name. Then hold. Timed window ~$DURATION s."
  read -r -p "Press Enter when ready to start $name ... " _
  # Use powershell.exe to launch the Windows exe (WSL interop), capture its output
  # into the check dir's bridge.log.
  if [[ "$HARNESS" == *.exe ]]; then
    powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \
      "& { cd '$(wslpath -w "$dir")'; & '$(wslpath -w "$HARNESS")' memscan --dir . --seconds $SECONDS --hz $HZ | Tee-Object -FilePath bridge.log }"
  else
    # dll — run via dotnet
    powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \
      "& { cd '$(wslpath -w "$dir")'; dotnet '$(wslpath -w "$HARNESS")' memscan --dir . --seconds $SECONDS --hz $HZ | Tee-Object -FilePath bridge.log }"
  fi
  echo "CHECK $label done -> $dir/bridge.log"
}

echo "ED-MOZA per-maneuver offset checks (restart-first order)"
echo "harness: $HARNESS   seconds=$DURATION hz=$HZ   out=$OUT_ROOT"
echo

# ------------------------------------------------------------------ CHECK 1
# RESUME_FROM: "1a" (default, full run) or "1b" (skip 1a + restart prompt —
# resumes after an already-completed pre-restart capture and ED relaunch).
RESUME_FROM="${RESUME_FROM:-1a}"
if [[ "$RESUME_FROM" == "1a" ]]; then
echo "=== CHECK 1: FULL ED RESTART (persistence — needs NO piloting) ==="
echo ">>> This trims the candidate set to chains that survive an ED relaunch."
echo ">>> 1a) capture the CURRENT candidate set now (ED running)..."
read -r -p "Press Enter for check-1a PRE-restart capture ... " _
run_check 1 "restart-pre"
echo
echo ">>> 1b) FULLY QUIT ED, relaunch it, wait for main menu."
read -r -p "Press Enter AFTER ED has been fully restarted ... " _
else
echo "=== CHECK 1: RESUMING at 1b (1a pre-restart + ED relaunch already done) ==="
fi
run_check 1 "restart-post"
echo
echo "Check 1 done. Diff restart-pre vs restart-post for the persistence witness."
echo "Only survivors continue to the maneuver fan."
echo

echo "=== CONFIRMATION FAN (pilot at the stick; each maneuver its own capture) ==="
echo ">>> Gate note: ignore Surge/Sway/Heave deltas — they are live sim noise and"
echo ">>> WILL change; they are data, not signal. Gate on Speed / the one axis only."
echo

run_check 2 "cruise-throttle"
run_check 3 "come-to-stop"
run_check 4 "roll-left-hold"
run_check 5 "pitch-up-hold"
run_check 6 "yaw-right-hold"

echo
echo "ALL CHECKS COMPLETE."
echo "Send Chief the per-check bridge.log files (esp. restart-pre vs restart-post)"
echo "for the §3 judge gate: stable base, bounded Speed, one axis reacting, no splicing."
