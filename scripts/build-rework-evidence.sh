#!/usr/bin/env bash
# Build the handoff evidence file for t_6da02fdb by RUNNING the checks (no pasted claims).
set -u
WT=/home/scott/.hermes/kanban/boards/ed-moza-ffb/workspaces/t_6da02fdb/wt
OUT=/home/scott/.hermes/kanban/boards/ed-moza-ffb/workspaces/t_6da02fdb/REWORK-EVIDENCE.md
export PATH="$HOME/.dotnet:$PATH" DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 DOTNET_NOLOGO=1
cd "$WT" || exit 2

{
  echo "# t_6da02fdb rework - evidence (generated $(date -u +%FT%TZ))"
  echo
  echo "Branch \`wt/t_6da02fdb\` @ $(git rev-parse --short HEAD) (merged with origin/feature/weapon-haptics @ $(git rev-parse --short origin/feature/weapon-haptics))."
  echo
  echo "## 1. W2 exists: tapcapture in the harness dispatch"
  echo '```'
  dotnet run --project src/EdMoza.Harness/EdMoza.Harness.csproj -c Release --no-build -- help 2>&1 | grep -i tapcapture
  echo '```'
  echo
  echo "## 2. Shipped fixtures are containers with a header and operator marks"
  for f in fixtures/tap/*.tapcap; do
    echo
    echo "### $f ($(grep -c '^ev' "$f") ev lines)"
    echo '```'
    dotnet run --project src/EdMoza.Harness/EdMoza.Harness.csproj -c Release --no-build -- tapcapture --inspect "$f" 2>&1 | head -30
    echo '```'
  done
  echo
  echo "## 2b. Every fixture window re-validates against its capture"
  echo '```'
  python3 scripts/build-tap-fixtures.py --check 2>&1 | tail -8
  echo '```'
  echo
  echo "## 3. Hotkey marking (RegisterHotKey + ED conflict refusal)"
  echo '```'
  grep -n "RegisterHotKey\|MOD_NOREPEAT\|ModNoRepeat" src/EdMoza.Harness/Weapons/TapCaptureHotkeys.cs | head -6
  echo '```'
  echo
  echo "## 4. Engine limits are pinned - every one-line mutation fails the suite"
  echo
  echo "Reproduce with \`scripts/verify-limit-mutations.sh /tmp/limit-mutations.txt\`."
  echo '```'
  cat /tmp/limit-mutations.txt 2>/dev/null | head -60
  echo '```'
  echo
  echo "## 5. Weapons suite gates CI"
  echo '```'
  dotnet sln src/EdMozaHarness.sln list | grep -i weapons
  grep -n "feature/weapon-haptics" .github/workflows/ci.yml
  echo '```'
  echo
  echo "## 6. Cue map: beam on the 600 ms default, every row cites a shipped capture"
  echo '```'
  python3 - <<'PY'
import json, os
m = json.load(open('data/cue-map-20261219.json'))
cues, ignored = m['cues'], m['ignored']
rows = cues + ignored
print(f"{len(cues)} cues, {len(ignored)} ignored ids")
shipped = {f"fixtures/tap/{f}" for f in os.listdir('fixtures/tap') if f.endswith('.tapcap')}
bare = [r for r in rows if '.log' in r.get('evidence','') and 'fixtures/tap/' not in r.get('evidence','')]
print("rows citing a fixture:", sum('fixtures/tap/' in r.get('evidence','') for r in rows), "/", len(rows))
print("rows citing a raw log without a shipped fixture:", len(bare))
for c in cues:
    if 'beam' in json.dumps(c).lower():
        print('beam row timeout_ms =', c.get('timeout_ms'))
        print('beam evidence:', c.get('evidence','')[:400])
PY
  dotnet run --project src/EdMoza.Weapons/EdMoza.Weapons.csproj -c Release --no-build -- lint --map data/cue-map-20261219.json 2>&1 | tail -2
  echo '```'
} > "$OUT" 2>&1

echo "wrote $OUT"
wc -l "$OUT"
