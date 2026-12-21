#!/usr/bin/env bash
# Submit a finished card for review. One command. No decisions.
#
#   bash scripts/card-review.sh <card-id> "<what changed and how you verified it>"
#
# It pushes the current branch, records the commit sha in the summary, and moves the
# card to review with judge assigned. There is no other correct way to finish a card,
# and no reason to read the workflow docs to work out which one to pick.
set -uo pipefail

CARD="${1:?usage: card-review.sh <card-id> \"<summary>\"}"
SUMMARY="${2:?usage: card-review.sh <card-id> \"<summary>\"}"

cd /home/scott/projects/ed-moza-ffb || { echo "cannot find repo" >&2; exit 1; }

SHA=$(git rev-parse --short HEAD 2>/dev/null || echo "no-commit")
git push --quiet origin HEAD >/dev/null 2>&1 || true

hermes kanban --board ed-moza-ffb request-review "$CARD" \
  --reviewer judge \
  --summary "${SUMMARY} (commit ${SHA})"
