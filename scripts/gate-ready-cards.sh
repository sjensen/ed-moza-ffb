#!/usr/bin/env bash
# Story gate: block ready cards that do not meet the story standard, before a worker
# spends money on them.
#
# Only cards created at or after the gate epoch are enforced — pre-existing thin cards
# are reported as debt, not retroactively blocked (they are already mid-flight).
#
# Called by edmoza-dispatch.sh before each dispatch pass. Prints one line per blocked card.
set -uo pipefail

BOARD="ed-moza-ffb"
DB="$HOME/.hermes/kanban/boards/$BOARD/kanban.db"
REPO="/home/scott/projects/ed-moza-ffb"
EPOCH_FILE="$HOME/.hermes/profiles/chief/state/story-lint-epoch"
LOG="$HOME/.hermes/profiles/chief/logs/edmoza-story-gate.log"
mkdir -p "$(dirname "$EPOCH_FILE")" "$(dirname "$LOG")"

[ -f "$EPOCH_FILE" ] || date -Is > "$EPOCH_FILE"
EPOCH_TS=$(python3 -c "
import datetime,sys
raw=open('$EPOCH_FILE').read().strip()
print(datetime.datetime.fromisoformat(raw).timestamp())
" 2>/dev/null || echo 0)

cd "$REPO" || exit 0

READY=$(python3 - "$DB" "$EPOCH_TS" <<'PY'
import sqlite3, sys
db, epoch = sys.argv[1], float(sys.argv[2])
try:
    c = sqlite3.connect(f"file:{db}?mode=ro", uri=True, timeout=5)
    for (tid,) in c.execute("select id from tasks where status='ready' and created_at >= ? order by created_at", (epoch,)):
        print(tid)
except Exception:
    pass
PY
)

for tid in $READY; do
  OUT=$(python3 scripts/story_lint.py --card "$tid" 2>&1)
  if [ $? -ne 0 ]; then
    DETAIL=$(printf '%s' "$OUT" | grep -E "missing/failing" | sed 's/^ *missing\/failing: //' | cut -c1-160)
    hermes kanban --board "$BOARD" block "$tid" --reason "story lint: ${DETAIL:-does not meet the story standard}" >/dev/null 2>&1
    echo "$(date -Is) BLOCKED $tid — ${DETAIL:-story standard}" >> "$LOG"
    echo "blocked $tid: ${DETAIL:-story standard}"
  fi
done
exit 0
