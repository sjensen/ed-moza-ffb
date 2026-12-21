# Story template

A card body **is** the worker's entire world — it gets no conversation history. Every story uses all
seven sections. If you cannot fill a section, the story is not ready; do not dispatch it.

Copy this file, fill it in, drop the guidance lines.

---

## Objective

One outcome sentence. What is true after this card that was not true before.

*Bad:* "Improve diagnostics." *Good:* "The Diagnostics panel shows the live tap state and the cue map
version actually loaded by the runtime, and says 'unknown' when either is unavailable."

## Scope

IN:
- exact paths / modules / behaviours touched — **one declared path per line**, repo-relative,
  backticks optional (e.g. `src/EdMoza.Weapons/WeaponsRuntime.cs`, or `src/EdMoza.Weapons/` for a
  whole directory). The dispatcher parses these lines and refuses to run this card while another
  running card declares an overlapping path (`SKIP <id>: path conflict with <id>`); a card with no
  declared paths is *unknown scope* and may only run when nothing else is running. See
  `docs/FILE-OWNERSHIP.md` for the single-writer areas.

OUT:
- files and layers that must not be touched
- unrelated refactors, drive-by cleanups, dependency bumps

## Acceptance criteria

Atomic and individually checkable. Each names the command or observation that proves it — never
"works correctly".

- `<exact command>` passes and prints `<expected value/count>`
- The shipped app shows `<X>` when `<condition>` — verified by running the app, not a unit test

**Criteria must name the path the shipped application uses.** A suite that constructs its own view
model, mock host or fake transport proves the test, not the product. The diagnostics card passed its
tests while the panel rendered blank in the app for exactly this reason.

## Test gate

- Test files that constitute this card's gate: `<paths>`
- **Frozen for this card** — they may not be modified to make them pass
- Command and expected result: `<command>` → `<count> passing, 0 failing`
- Judge re-runs from a clean checkout and pastes the command and output

## Constraints

- Branch `wt/<card-id>`; do not commit to `main` or the feature branch directly
- Max scope as listed above; no opportunistic refactors
- Do not modify shared config, packaging scripts or CI unless they are IN scope
- **Finishing this card is one command — do not re-derive the workflow:**
  `bash scripts/card-review.sh <card-id> "<what changed + how you verified it>"`
- If you cannot finish, stop and comment on the card asking the PM. Do not review sibling cards.

## Evidence required

- The command you ran and its real output, pasted into the completion note
- The commit sha, pushed to origin (a reviewer cannot audit a local-only sha)
- What you did **not** do, if anything in scope was skipped, and why

## Failure modes to watch

The specific ways this card is likely to be faked or half-done. Be concrete about this card, not
generic.

- e.g. "it is easy to read tap state from config rather than the live runtime; that would pass a test
  and be wrong in flight"
- e.g. "the existing counter must be removed, not left beside the new report"

---

## Definition of ready

- [ ] All seven sections present
- [ ] Test gate names its frozen files and a command
- [ ] Dependencies linked as board edges (`--parent`), not written in prose
- [ ] Body is long enough to be unambiguous (~600+ characters)
- [ ] Passes `scripts/story-lint.py` once that exists
