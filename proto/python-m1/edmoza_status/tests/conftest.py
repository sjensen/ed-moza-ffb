"""Shared pytest fixtures for the Status.json monitor test suite."""

from __future__ import annotations

import copy
from pathlib import Path

import pytest

FIXTURE_DIR = Path(__file__).parent / "fixtures"


@pytest.fixture(scope="session")
def fixture_dir() -> Path:
    return FIXTURE_DIR


@pytest.fixture
def status_full() -> dict:
    """The parsed (dict) form of the valid full fixture."""
    import json

    return json.loads((FIXTURE_DIR / "status_full.json").read_text(encoding="utf-8"))


def make_status(tmp_path: Path, payload: dict) -> Path:
    """Write a Status.json payload to a temp file and return its path."""
    import json

    p = tmp_path / "Status.json"
    p.write_text(json.dumps(payload), encoding="utf-8")
    return p


@pytest.fixture
def status_path(tmp_path, status_full) -> Path:
    """A temp Status.json primed with the valid full fixture."""
    return make_status(tmp_path, status_full)


def write_status(path: Path, payload: dict) -> None:
    """(Over)write a Status.json payload, then touch mtime so poll detects it."""
    import json
    import os
    import time

    path.write_text(json.dumps(payload), encoding="utf-8")
    # Ensure a distinct mtime even if written within the same nanosecond window.
    os.utime(path, ns=(time.time_ns(), time.time_ns()))