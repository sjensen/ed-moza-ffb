"""Review-card schema tests for story_lint.

Separate file on purpose: scripts/tests/test_story_lint.py belongs to the S1 card and is
frozen for it. These tests cover the review-card shape added on top (QA cards must not be
gated on the seven story sections, but they must still demand a verdict and evidence).
"""
import importlib.util
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
spec = importlib.util.spec_from_file_location("story_lint_review", os.path.join(ROOT, "story_lint.py"))
story_lint = importlib.util.module_from_spec(spec)
sys.modules["story_lint_review"] = story_lint
spec.loader.exec_module(story_lint)

GOOD_REVIEW = """Review t_4b80baf0 — story lint gating.

Gate (verify by reading the diff and running it):
- The frozen test file was not modified; diff it and say so.
- Paste the command and its output.

Verdict: PASS or FAIL with file:line evidence per item."""


def card(title, body, assignee="judge"):
    return story_lint.Card(id="t_aaaaaaaa", title=title, body=body, status="ready",
                           assignee=assignee, created_at=0.0)


def test_judge_card_uses_review_schema():
    c = card("QA: something", GOOD_REVIEW)
    assert story_lint.is_review_card(c)
    assert story_lint.lint_review(c) == ()


def test_qa_title_without_judge_assignee_is_review():
    c = card("QA audit: x", GOOD_REVIEW, assignee="coader")
    assert story_lint.is_review_card(c)


def test_review_missing_target_card():
    body = GOOD_REVIEW.replace("t_4b80baf0", "the lint card")
    assert any("t_ id" in p for p in story_lint.lint_review(card("QA: x", body)))


def test_review_missing_verdict():
    body = GOOD_REVIEW.replace("Verdict: PASS or FAIL", "Report back")
    assert any("verdict" in p for p in story_lint.lint_review(card("QA: x", body)))


def test_review_missing_evidence_request():
    body = ("Review t_4b80baf0 — story lint gating.\n"
            "Gate: check that it works and report back.\n"
            "Verdict: PASS or FAIL per item.")
    assert any("evidence" in p for p in story_lint.lint_review(card("QA: x", body)))


def test_empty_review_body():
    probs = story_lint.lint_review(card("QA: x", ""))
    assert "empty body" in probs


def test_review_card_does_not_need_story_sections():
    c = card("QA: x", GOOD_REVIEW)
    assert story_lint.lint_any(c) == ()


def test_dev_card_still_needs_story_sections():
    c = card("S9: real work", GOOD_REVIEW, assignee="coader")
    missing = story_lint.lint_any(c)
    assert "Objective" in missing
