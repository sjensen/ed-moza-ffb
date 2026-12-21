"""Tests for scripts/story_lint.py — the gate that keeps thin stories off the board."""
import importlib.util
import os
import sys

import pytest

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
spec = importlib.util.spec_from_file_location("story_lint", os.path.join(ROOT, "story_lint.py"))
story_lint = importlib.util.module_from_spec(spec)
sys.modules["story_lint"] = story_lint
spec.loader.exec_module(story_lint)

VALID = """
## Objective
Make the panel show live tap state.

## Scope
IN: src/Gui/Diagnostics.cs
OUT: anything else

## Acceptance criteria
- Running the app shows "Running" when the tap is live.

## Test gate
- Frozen: tests/test_diag.py
- Command: python3 -m pytest tests/test_diag.py -q

## Constraints
- Branch wt/t_x; run bash scripts/card-review.sh t_x "summary"

## Evidence required
- pytest output pasted; commit sha pushed to origin

## Failure modes to watch
- Reading state from config instead of the runtime would pass a test and be wrong in flight.
"""


def section(name):
    """A body with every section except one."""
    lines = VALID.split("\n")
    out, skip = [], False
    for ln in lines:
        if ln.strip().lower().startswith("## "):
            skip = ln.strip().lower() == f"## {name}".lower()
        if not skip:
            out.append(ln)
    return "\n".join(out)


def test_valid_card_passes():
    res = story_lint.lint_body(VALID)
    assert res["missing"] == []
    assert res["problems"] == []


@pytest.mark.parametrize("name", [
    "Objective", "Scope", "Acceptance criteria", "Test gate",
    "Constraints", "Evidence required", "Failure modes to watch",
])
def test_each_missing_section_is_named(name):
    res = story_lint.lint_body(section(name))
    assert res["missing"], f"removing {name} was not detected"
    assert name.lower().split(" to ")[0] in " ".join(res["missing"]).lower()


def test_empty_body_is_a_problem_not_a_crash():
    res = story_lint.lint_body("")
    assert "empty body" in res["problems"]
    assert len(res["missing"]) == 7


def test_short_body_with_all_sections_still_flags_length():
    # All seven headings present but nothing under them: sections pass, length fails.
    short = "\n".join(f"## {label}" for _, label in story_lint.REQUIRED)
    assert len(short) < story_lint.MIN_BODY_CHARS
    res = story_lint.lint_body(short)
    assert res["missing"] == []
    assert any("chars" in p for p in res["problems"])


def test_word_in_prose_does_not_count_as_a_section():
    body = VALID + "\nI considered the acceptance criteria and the test gate carefully.\n"
    prose_only = body.replace("## Acceptance criteria", "Acceptance criteria:") \
                     .replace("## Test gate", "Test gate:")
    res = story_lint.lint_body(prose_only)
    assert "Acceptance criteria" in res["missing"]
    assert "Test gate" in res["missing"]


def test_test_gate_without_a_command_is_rejected():
    body = VALID.replace("Command: python3 -m pytest tests/test_diag.py -q", "It passes.")
    res = story_lint.lint_body(body)
    assert any("runnable command" in p for p in res["problems"])
