"""Regression: review cards are read-only and must not serialise the review queue.

On 2026-12-21 five review cards were skipped in one dispatch pass with
"unknown scope while t_... is running" because every judge/QA card declares no Scope
paths. A review reads the repo; it does not write files, so it cannot collide.
"""
import importlib.util
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
spec = importlib.util.spec_from_file_location("path_conflict_ro", os.path.join(ROOT, "path_conflict.py"))
pc = importlib.util.module_from_spec(spec)
sys.modules["path_conflict_ro"] = pc
spec.loader.exec_module(pc)


def test_judge_card_is_read_only():
    assert pc.is_read_only({"assignee": "judge", "title": "QA: anything"})


def test_qa_and_rereview_titles_are_read_only_even_if_reassigned():
    assert pc.is_read_only({"assignee": "coader", "title": "QA audit: W12"})
    assert pc.is_read_only({"assignee": "coader", "title": "RE-REVIEW: W14"})
    assert pc.is_read_only({"assignee": "chief", "title": "qa: lower case"})


def test_development_card_is_not_read_only():
    assert not pc.is_read_only({"assignee": "coader", "title": "S3: single-writer path ownership"})


def test_missing_fields_do_not_crash():
    assert pc.is_read_only({}) is False
    assert pc.is_read_only({"assignee": None, "title": None}) is False
