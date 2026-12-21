# Development process (repo copy)

Authoritative long form: vault note `ED-Moza FFB Bridge/PROCESS-Dev-and-Git.md`.
Git mechanics: `docs/BRANCHING_AND_PR.md`. Story format: `docs/STORY-TEMPLATE.md`.

## Roles

| Role | Profile | Owns |
|---|---|---|
| PM | `chief` | stories, board hygiene, merges after PASS, escalations |
| Implementation | `coader` | code, tests, commits on `wt/<card-id>` |
| Review | `judge` | verdicts with evidence, rework cards |
| IT / admin | `tech` | environment and system config only |

## The non-negotiables

1. **No PASS, no merge.** Every code card has a judge child card created with it, linked `--parent`.
   The merge commit cites the review card id.
2. **Implementers do not close their own cards.** Terminal action is
   `hermes kanban request-review --reviewer judge <task> --summary "<change, sha>"`.
3. **Tests are frozen per card.** The card names the gate files; the judge diffs every test change; a
   loosened assertion is an automatic FAIL.
4. **Criteria name the app's real wiring**, not a test-only construction.
5. **WIP limit 2.** The dispatcher enforces it; throughput is bounded by review, not generation.
6. **Single writer.** No two running cards touch the same paths; overlaps are serialised with a
   parent link.
7. **Every commit leaves the disk** (`post-commit` hook) and **every card transition pushes**
   (board-state cron). `main` is push-protected; only `wip/*` may be force-pushed.
8. **Two rework rounds maximum**, then escalate to the PM.
9. **Workers may create cards** with guardrails: child-linked to the origin card, same story
   standard, duplicate check first, no reviews, no process/spend changes.
10. **Stories need all seven sections** (`docs/STORY-TEMPLATE.md`) or they are not ready. This is
    enforced, not aspirational: `scripts/story_lint.py` checks the headings (read-only on the board
    DB) and `scripts/edmoza-dispatch.sh` is the dispatch pass — it logs
    `SKIP <card-id>: story lint (<missing sections>)`, parks that card `needs_input` so no model
    credit is spent on it, and dispatches the remaining eligible cards in the same pass. Cards
    created before `--since` (default `2026-12-21T00:00:00Z`) are reported as debt, never gated.
    Run `bash scripts/edmoza-dispatch.sh --dry-run` to see the plan without touching the board.

## Enabling the git hooks in a fresh clone

```bash
git config core.hooksPath scripts/git-hooks
```

`post-commit` pushes the branch and tags. `pre-push` blocks direct pushes to `main` and force-pushes
outside `wip/*`.
