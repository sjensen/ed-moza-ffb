#!/usr/bin/env bash
# edmoza-dispatch.sh — the board's dispatch pass, gated by story lint.
#
#   bash scripts/edmoza-dispatch.sh                  # gate the ready lane, then dispatch
#   bash scripts/edmoza-dispatch.sh --dry-run        # report the plan, change nothing
#   bash scripts/edmoza-dispatch.sh --since 2026-12-21T00:00:00Z
#
# What it does, in order:
#   1. lints every `ready` card created on/after --since against docs/STORY-TEMPLATE.md
#      (python3 scripts/story_lint.py — read-only, mode=ro on the board DB);
#   2. logs `SKIP <card-id>: story lint (<missing sections>)` for each gate failure and
#      parks that card (block, kind=needs_input) so the dispatcher cannot spend model credit
#      on a story that is not actionable. Fix the body, then `hermes kanban unblock <id>`;
#   3. runs ONE dispatch pass with --max = the number of eligible cards, so the remaining
#      eligible cards in the same pass still spawn.
#
# Why park instead of "just skip": `hermes kanban dispatch` has no per-card filter — it
# claims every eligible ready card and spawns it (hermes_cli/kanban_db_dispatch.py
# `_dispatch_lane_task`; the plugin hooks are observers, they cannot veto). Moving the card
# out of the ready lane is the only way to keep the dispatcher from spending credit on it.
# story_lint.py itself never writes to the board: the park is this wrapper's explicit
# `block` call, and `--dry-run` / `--no-park` perform no board writes at all.
#
# Cards created before --since are pre-existing debt: story_lint reports them, this wrapper
# does not gate or park them (no retroactive enforcement).
#
# Exit codes: 0 = pass, nothing skipped · 1 = at least one card skipped or refusal to
# dispatch safely · other = the lint or the dispatcher failed.
set -uo pipefail

REPO_ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
PYTHON=${PYTHON:-python3}
BOARD=${HERMES_KANBAN_BOARD:-ed-moza-ffb}
# Everything created before this instant is debt, not gated (see the S1 card).
SINCE=${EDMOZA_STORY_GATE_SINCE:-2026-12-21T00:00:00Z}
DB=""
MAX=""
DRY_RUN=0
PARK=1

usage() {
    sed -n '2,28p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

while [ $# -gt 0 ]; do
    case "$1" in
        --board) BOARD=${2:?--board needs a slug}; shift 2 ;;
        --since) SINCE=${2:?--since needs an ISO date}; shift 2 ;;
        --db) DB=${2:?--db needs a path}; shift 2 ;;
        --max) MAX=${2:?--max needs a number}; shift 2 ;;
        --dry-run) DRY_RUN=1; shift ;;
        --no-park) PARK=0; shift ;;
        --kanban-cmd) KANBAN_CMD_OVERRIDE=${2:?--kanban-cmd needs a command}; shift 2 ;;
        --dispatch-cmd) DISPATCH_CMD_OVERRIDE=${2:?--dispatch-cmd needs a command}; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) echo "edmoza-dispatch: unknown argument '$1'" >&2; usage >&2; exit 2 ;;
    esac
done

read -r -a KANBAN <<< "${KANBAN_CMD_OVERRIDE:-hermes kanban}"

# The kanban CLI resolves an explicit --board over HERMES_KANBAN_DB, so a rehearsal against
# a copy (`--db`) never passes --board: the pin is the only thing it may resolve through.
if [ -n "$DB" ]; then
    export HERMES_KANBAN_DB=$DB
    unset HERMES_KANBAN_BOARD
    KANBAN_ARGS=()
else
    KANBAN_ARGS=(--board "$BOARD")
fi

if [ -n "${DISPATCH_CMD_OVERRIDE:-}" ]; then
    read -r -a DISPATCH <<< "$DISPATCH_CMD_OVERRIDE"
else
    DISPATCH=("${KANBAN[@]}" "${KANBAN_ARGS[@]}" dispatch)
fi

echo "story gate: board=$BOARD since=$SINCE dry_run=$DRY_RUN park=$PARK"

LINT=("$PYTHON" "$REPO_ROOT/scripts/story_lint.py")
if [ -n "$DB" ]; then LINT+=(--db "$DB"); else LINT+=(--board "$BOARD"); fi
LINT+=(--status ready --since "$SINCE" --lines)

LINT_OUT=$(mktemp "${TMPDIR:-/tmp}/story-lint.XXXXXX") || exit 2
trap 'rm -f "$LINT_OUT"' EXIT
"${LINT[@]}" > "$LINT_OUT" 2>&1
lint_rc=$?
if [ "$lint_rc" -gt 1 ]; then
    echo "edmoza-dispatch: story lint failed (exit $lint_rc):" >&2
    cat "$LINT_OUT" >&2
    exit "$lint_rc"
fi

declare -a SKIPPED=()
declare -a ELIGIBLE=()
declare -a PARK_FAILED=()

# Readable section list for the log line: "Test gate, Evidence required".
pretty_missing() { printf '%s' "$1" | sed 's/,/, /g'; }

while IFS=$'\t' read -r verdict card_id assignee missing gate_scope title; do
    [ -z "${verdict:-}" ] && continue
    if [ "$verdict" = "FAIL" ] && [ "$gate_scope" = "gated" ]; then
        echo "SKIP $card_id: story lint ($(pretty_missing "$missing"))"
        SKIPPED+=("$card_id"$'\t'"$missing"$'\t'"$assignee"$'\t'"$title")
    elif [ "$verdict" = "FAIL" ]; then
        # Pre-existing debt: reported for the operator, never gated, still dispatchable.
        echo "DEBT $card_id: story lint ($(pretty_missing "$missing")) — pre-existing, not gated"
        ELIGIBLE+=("$card_id"$'\t'"$assignee"$'\t'"$title")
    else
        ELIGIBLE+=("$card_id"$'\t'"$assignee"$'\t'"$title")
    fi
done < "$LINT_OUT"

for entry in "${ELIGIBLE[@]:-}"; do
    [ -z "${entry:-}" ] && continue
    IFS=$'\t' read -r card_id assignee title <<< "$entry"
    echo "READY $card_id -> $assignee  $title"
done

if [ "$DRY_RUN" -eq 1 ]; then
    for entry in "${SKIPPED[@]:-}"; do
        [ -z "${entry:-}" ] && continue
        IFS=$'\t' read -r card_id missing assignee title <<< "$entry"
        echo "WOULD PARK $card_id (block needs_input): story lint ($(pretty_missing "$missing"))"
    done
    echo "dry run: ${#ELIGIBLE[@]} eligible would spawn, ${#SKIPPED[@]} would be parked — no board writes, no spawn"
    [ "${#SKIPPED[@]}" -eq 0 ] && exit 0
    exit 1
fi

# Park the gate failures so the dispatcher cannot pick them up in this or any later pass.
for entry in "${SKIPPED[@]:-}"; do
    [ -z "${entry:-}" ] && continue
    IFS=$'\t' read -r card_id missing assignee title <<< "$entry"
    if [ "$PARK" -eq 1 ]; then
        block_out=$("${KANBAN[@]}" "${KANBAN_ARGS[@]}" block "$card_id" \
                "story lint: missing $missing" --kind needs_input 2>&1)
        block_rc=$?
        if [ "$block_rc" -eq 0 ]; then
            echo "PARKED $card_id: story lint ($(pretty_missing "$missing")) — fix the body, then 'hermes kanban unblock $card_id'"
        else
            echo "ERROR cannot park $card_id (kanban block rc=$block_rc): $block_out" >&2
            PARK_FAILED+=("$card_id")
        fi
    else
        echo "NOT PARKED $card_id (--no-park)"
    fi
done

if [ "${#PARK_FAILED[@]}" -gt 0 ] || { [ "${#SKIPPED[@]}" -gt 0 ] && [ "$PARK" -eq 0 ]; }; then
    echo "edmoza-dispatch: refusing the dispatch pass — a gate-failing card is still eligible" >&2
    exit 1
fi

eligible_count=${#ELIGIBLE[@]}
if [ -n "$MAX" ] && [ "$MAX" -lt "$eligible_count" ]; then
    eligible_count=$MAX
fi

if [ "$eligible_count" -eq 0 ]; then
    echo "dispatch: no eligible card to spawn (all ${#SKIPPED[@]} gate-failing card(s) parked)"
    [ "${#SKIPPED[@]}" -eq 0 ] && exit 0
    exit 1
fi

echo "dispatch: ${DISPATCH[*]} --max $eligible_count"
"${DISPATCH[@]}" --max "$eligible_count"
dispatch_rc=$?

if [ "${#SKIPPED[@]}" -gt 0 ]; then
    echo "story gate: ${#SKIPPED[@]} card(s) skipped, $dispatch_rc dispatch rc"
    exit 1
fi
exit "$dispatch_rc"
