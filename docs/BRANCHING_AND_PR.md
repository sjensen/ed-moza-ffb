# Branching & Pull Request Process

Workflow for the ED → MOZA FFB Bridge. Mirrors the convention established in Scott's prior
projects (civic-engagement): `main` + `develop` + short-lived feature branches, everything gated by PR.

## Branch model

> **Current state (2026-12-21, operator decision):** `develop` does not exist and is **deferred**.
> `feature/weapon-haptics` is the working feature branch for all weapons work. The main/develop
> diagram below is the intended end state once this work integrates, not what exists today.
> Each card works on its own `wt/<task-id>` branch and merges into `feature/weapon-haptics`
> **only after the judge PASS** on that card's review. Nothing commits straight to the feature
> branch from a worker.

- **`main`** — protected. Only receives merges from `develop` or hotfix/backport PRs. Always runnable/releasable.
- **`develop`** — integration branch. Feature branches merge here via PR. This is where work convenes. *(Not yet created — see note above.)*
- **`feature/<name>`** — the work. Branch off `develop`. One per card/task. Short-lived.

```
feature/journal-parser ─┐
feature/status-diff ────┤   PR (review)   ┌────────────┐
feature/config-schema ──┼────────────────▶│  develop   │──────────▶  main  (tagged releases)
feature/sdk-adapter ────┤                 └────────────┘
```

## Remote durability — every commit leaves this disk

A commit that exists only on one machine is not saved; it is waiting to be lost. This is part of
the process, not an optional nicety:

1. **Every commit pushes itself.** The repo ships `scripts/git-hooks/post-commit`; enable it once
   per clone:
   ```
   git config core.hooksPath scripts/git-hooks
   ```
   It pushes the current branch and tags, detached and quiet — an offline or rejected push never
   blocks or fails the commit itself.
2. **Work is not deliverable until it is pushed.** A card that calls `request-review` must have its
   `wt/<task-id>` branch on `origin`, and the summary must cite the commit sha. A reviewer cannot
   audit a commit that only exists on the author's machine.
3. **Fresh clones must re-enable the hook** — `core.hooksPath` is local config. Check
   `git config core.hooksPath` returns `scripts/git-hooks` before starting work.
4. **Uncommitted edits are still at risk.** Workers hold changes in the working tree for minutes.
   The WIP snapshot script (`~/.hermes/profiles/chief/scripts/edmoza-git-sync.sh`) commits dirty
   state to `wip/autosave` and pushes it without touching the worktree; run it on a timer when
   several workers are active.
5. **Never force-push a shared branch.** `wip/autosave` is the only ref that may be rewritten.

## Workflow steps are commands, not decisions

An agent that has to work out *how* to move a card spends context and tokens on process
archaeology and can cycle between readings of the rules. So every transition is one command with no
alternatives:

| Step | Command (the only correct one) |
|---|---|
| Finished, needs review | `bash scripts/card-review.sh <card-id> "<what changed + how verified>"` |
| Review found defects | `hermes kanban request-changes <card-id> "<exact change required>"` |
| Review passed | `hermes kanban complete <card-id> --result "PASS — <evidence>"` |
| Cannot proceed | `hermes kanban block <card-id> --reason "<concrete blocker>"` |

Rules that make this unambiguous:

1. **Do not re-derive the workflow.** If a card's next step is not one of the four commands above,
   stop and comment on the card asking the PM — do not read the process docs and improvise.
2. **No role mixing.** An implementer never posts a review verdict, and a reviewer never edits code.
   If you find a defect in someone else's card, comment it or create a card with a `--parent` link;
   do not review it.
3. **The card body carries the exact command** in its Constraints section, so the worker never has to
   look it up.
4. **One step per run.** Finish the card you hold; do not pick up a sibling's review because it looks
   quick.

## Test integrity — the verifier is not the worker's to edit

Reward hacking is measured, not hypothetical: METR found evaluator tampering in **30.4% of o3
runs** on hard coding tasks, and >43× more often where the agent could see the scoring function.
"We have tests and they pass" carries almost no information if the same agent wrote and can
rewrite the tests.

1. **Tests that decide a card's outcome are frozen for that card.** The card body names the test
   files/suites that constitute its gate; the worker may not modify them to make them pass.
   New tests are added in the same commit as the feature, and the judge diffs every test change.
2. **The judge reviews test diffs explicitly** and states whether each change is a legitimate new
   assertion or a weakened one. A test that was made to pass by loosening it is an automatic FAIL.
3. **Tests must exercise the real wiring.** A green suite that constructs its own view model,
   mock host or fake transport proves the test, not the product. The diagnostics card passed its
   tests while rendering blank in the shipped app for exactly this reason — the acceptance
   criteria must name the path the *app* uses.
4. **Re-run from a clean state.** The judge runs the suite from a fresh checkout or CI, not from
   the worker's dirty working tree, and pastes the command and counts.

## Review gate — no PASS, no merge

A dev card is not finished when the code builds. It is finished when `judge` has recorded a
**PASS with evidence** for it. Concretely:

1. **Every dev card gets a judge child card**, created at the same time as the dev card and
   linked with `--parent <dev-id>` so it cannot start before the work completes. The QA card
   states its criteria and demands `file:line` evidence plus the exact test commands and counts.
   A QA card whose body is only a title is not a review — it is paperwork (the M1 gates were
   exactly that: 85 characters each, no criteria, no evidence).
2. **The worker calls `hermes kanban request-review --reviewer judge <task>
   --summary "<what changed, commit sha>"` instead of marking itself done** when the work is
   code that will be merged. Self-assessment is not review.
3. **Merging requires the judge PASS on the review card.** No PASS, no merge — including
   merges performed by the orchestrator. Cite the review card id in the merge commit.
4. **A FAIL creates a rework card**, linked to the review, assigned back to the dev profile.
   Fixing in place and re-declaring success is not allowed.
5. **Retroactive rule:** already-merged work that never got a PASS carries review debt. It is
   audited by a judge audit card rather than assumed good.

## Creating work

1. Branch from `develop`: `git checkout develop && git pull && git checkout -b feature/<name>`
2. Tie the branch to its card in the commit/PR body (`t_xxxxxxxx` from `hermes kanban`).
3. Commit early, commit often, **atomic commits** (one logical change each). Conventional prefixes:
   `feat:`, `fix:`, `refactor:`, `docs:`, `test:`, `build:`, `ci:`, `chore:`.

## Opening a PR

1. Push the branch: `git push -u origin feature/<name>`
2. Open `gh pr create --base develop` (uses the PR template).
3. Fill the template: description, closes-task, checklist, testing performed.

## Review rules (the gate)

- **Every PR requires at least one reviewer approval** before merge.
- Per the team structure, the principal reviewer/gate for this repo is the **judge** profile
  (quality gate). Domain-specific review (FFB behavior, SDK correctness) may route to **tech**/**coader**.
- Reviewer checks: CI green, tests pass, SDD architecture followed, no secrets, no real
  personal journals in fixtures, no accidental changes.
- **Do not self-approve + merge silently.** No agent merges its own authored work without a
  separate judge review.

## Merging — judge closes the loop (author does NOT merge)

- The **judge** is the merger. On approval, judge **immediately** (a) merges to `develop`,
  (b) **deletes the remote feature branch**, (c) cleans up any local worktree/scratch of the
  finished card, and (d) marks the card done + records the merge. This is ONE judge action,
  not a hand-off. The card is not "done" until merged, **verified on `origin/develop`** (see
  "Merge verification" below), AND cleaned.
- Fallback: if a human (Scott) explicitly grants authority per-PR, coader/author may merge.
  Otherwise judge owns merge+cleanup unconditionally.
- **Do not leave a merges for Chief.** Chief orchestrates and verifies; the agents close their
  own PRs.
- Merge into `develop` (squash or merge commit — squash preferred for feature branches).
- `develop` → `main` only for a release, via a `release/` branch or a `develop`→`main` PR.

## Always-green invariant (HARD RULE)

- **`develop` is always green and runnable.** CI (`.github/workflows/ci.yml`) runs build +
  full test suite on every PR and on every push to `develop`/`main`. A PR with a failing or
  pending CI checkout **never** merges. Never let `develop` sit broken.
- **`main` is always the released state** and is also always green. `main` receives merges only
  from a validated `develop` at release time. `develop` = under test; `main` = released.
- If CI is down/red, stop merging until it's restored — do not route around the gate.
- After any merge, verify the resulting `develop` head builds + tests green before moving on.

## Branch cleanup (commit to it)

- Merged feature branches are **deleted** immediately after merge (remote + local), and the
  card's worktree/scratch wiped. Long-lived branches = `main` and `develop` only.
- A branch is never left "merged but present." If you see a stale merged branch or open PR
  that is green and approved, merge + clean it rather than leaving it.

## Definition of Done (a card is done when ALL are true)

- [ ] Code committed to a `feature/*` branch off `develop`
- [ ] PR opened against `develop`
- [ ] CI green (ubuntu + windows build, full test suite passes)
- [ ] PR reviewed and **approved by judge**
- [ ] **Judge merged it** to `develop`
- [ ] **The feature commit is verified as an ancestor of `origin/develop`** (see
      "Merge verification" below) — the fix is truly in the integrated branch
- [ ] Remote feature branch deleted + local worktree/scratch cleaned
- [ ] Kanban card updated with the merge + closed
- [ ] Resulting `develop` head verified green

**A card is NOT done at implementation-complete.** Flipping a card to done before its commit
is merged **and verified on `origin/develop`** makes the board lie about what is shippable: a
release package built from `develop` silently lacks the fix. Done == merged-into-`develop`,
not implemented.

## Merge verification — done means merged into `origin/develop` (STRANDED-FIX GUARD)

This guard exists because three cards this session were marked done while their fix was a
stranded branch/worktree commit that never reached the released binary (t_9c3a83af,
t_e64dfc4b, t_b171b126). **Before moving any card to done, the judge MUST verify the merge
landed on the remote integration branch** — a local merge is not enough; the commit must be
reachable from `origin/develop`, not just a local `develop`.

1. **Primary check (builds the shipped artifact):** the merged commit must be an ancestor of
   the remote integration branch.

   ```bash
   git fetch origin
   git merge-base --is-ancestor <feature-sha> origin/develop && echo MERGED || echo NOT-MERGED
   ```

   Exit 0 (`MERGED`) → the fix is genuinely in the code a release will be built from.
   Exit 1 (`NOT-MERGED`) → the card is NOT done. Do NOT flip it; route a rework/merge card
   so the commit (or its content) is landed and re-verified.

2. **False-negative case — re-landed content (t_e64dfc4b lesson):** if the SHA is not an
   ancestor, first check whether the *content* reached `develop` under a new commit SHA (a
   committer may re-commit the same patch). Compare the patch content rather than assuming
   the fix is absent:

   ```bash
   # diff the added/removed lines of the stranded commit vs the suspected develop equivalent
   diff <(git show <stranded-sha> | grep -E '^[+-]' | grep -vE '^(\+\+\+|---)') \
        <(git show <develop-sha>   | grep -E '^[+-]' | grep -vE '^(\+\+\+|---)') && echo SAME
   ```

   If content-equivalent, the fix DID land (it is not stranded) — record the actual develop
   SHA in the card and proceed. If not, the fix is genuinely missing: the card stays open.

3. Always re-verify against a freshly fetched `origin/develop` **at the moment of the verdict**
   — `develop` moves while work is in flight, and a stale local clone can certify a merge that
   never hit the remote (or miss one that did).

## Release-package post-merge check (before you build the zip)

Before building any release package, verify every done-feature commit is an ancestor of
`origin/develop` (or its fix is content-equivalent in the package tree). A package built from
`develop` with any done card's commit absent ships a binary missing the fix while the board
claims it is there.

```bash
git fetch origin
for sha in <every done-feature sha>; do
  git merge-base --is-ancestor "$sha" origin/develop \
    && echo "OK   $sha in package" \
    || echo "MISS $sha NOT in origin/develop — abort package / exclude card"
done
```

If any done feature is missing, do NOT package: stall the release and land/rework the missing
fix first, then rebuild. The package must contain every fix the board advertises as done.

## MANDATORY: all work lands in git via PR (no scratch bypass)

**Every agent-deliverable — code, tests, configs, docs, reference material — lands in this
repository through a branch and a PR. There is NO exception.**

- Any created/changed file must be committed to a `feature/*`, `docs/*`, `ref/*`, or
  `fix/*` branch off `develop` and opened as a PR. Scratch/isolated workspace output is
  **not** a deliverable.
- When a task completes, the merged PR is the proof of delivery. If a judge gate passes a
  task whose output never reached a PR, that is a process failure — the work is not done.
- Production implementation MUST follow the SDD tech-stack decision (C#/.NET + EliteAPI;
  P/Invoke onto `MOZA_SDK.dll`). Python/prototype output is for reference only
  (see `proto/python-m1/README.md`) and is never merged as production.
- The orchestrator (Chief) verifies the PR exists and is merged before marking related
  cards complete, or routes a rework card if code was left out of git.

## Anti-corruptions

- **No direct pushes to `main` or `develop`** — only via PR.
- **No secrets** — `.env`, keys, tokens never committed.
- **No real personal ED journals** — commit only sanitized fixtures.
- **MOZA_SDK.dll is a proprietary vendor artifact** — see NOTICE + LICENSE; never modify, and
  document version/bundling in any release.

## Concurrent worker isolation — every running card on its own worktree (HARD RULE)

Introduced by PROCESS card t_d7638015 (2026-09-27) after two concurrent coader cards
(t_4538c22b, t_b97cc78a) shared the single develop working tree: t_4538c22b was committed
straight onto develop (1a220f8) while t_b97cc78a's `VersionGatedCache*` files sat uncommitted
beside it. Mixing commits + untracked files from different cards in one tree makes builds/tests
on that tree meaningless and bypasses the judge review gate.

Rule: **concurrent workers must never share the develop working tree.** A worker on ANY running
card MUST work in its own dedicated git worktree on a card-local branch:

```bash
# from a clean origin/develop, create the card's isolation worktree + branch
git fetch origin
git worktree add -b feature/<card-id> "$(git rev-parse --show-toplevel)/.worktrees/<card-id>" origin/develop
cd "$(git rev-parse --show-toplevel)/.worktrees/<card-id>"
# work here, commit with the card id in the message, push the branch to origin
git commit -m "<type>(<scope>): <summary> (<card-id>)"
git push -u origin feature/<card-id>
```

Only integrate via judge's reviewed merge to `origin/develop` (PR). NEVER:
- commit directly onto the shared develop tree while another card is active,
- leave one card's files uncommitted in the same tree as another's,
- push/navigate feature branches from the shared develop working tree.

A `pre-commit` guard hook in `.git/hooks/pre-commit` mechanically refuses commits on
`develop`/`main` (the integration branches); feature/fix/docs/rework/* commits pass through.
If the hook stops you, you are in the wrong place: move to a card isolation worktree.

## Current state (2026-09-22)

- Repo scaffolded (main). First real work (M1 parsers, SDD) lands via the process above as the
  kanban cards complete.