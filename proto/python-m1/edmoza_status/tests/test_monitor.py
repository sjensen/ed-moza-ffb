"""Behavioral tests for the Status.json monitor / Flags diffing (FR-11..FR-14)."""

from __future__ import annotations

import copy
import time
from pathlib import Path

import pytest

from edmoza_status.monitor import FlagTransition, StatusMonitor

from conftest import make_status, write_status


def _all_on_flags() -> dict:
    return {name: True for name in _names()}


def _names():
    from edmoza_status.flags import FLAG_NAMES

    return FLAG_NAMES


# ------------------------------------------------------------------ baseline --
def test_first_read_establishes_baseline_silently(status_path):
    m = StatusMonitor(status_path)
    transitions = m.poll_once()
    assert transitions == []
    assert m.snapshot is not None
    assert m.snapshot.flags["Docked"] is True
    assert m.snapshot.flags["Overheating"] is True


def test_baseline_transitions_emitted_when_requested(status_path):
    m = StatusMonitor(status_path, establish_baseline_silently=False)
    transitions = m.poll_once()
    names = {t.name for t in transitions}
    assert "Docked:ON" in names
    assert "Supercruise:ON" in names
    assert "Overheating:ON" in names
    assert "Gear:ON" not in names


def test_poll_returns_empty_on_no_change(status_path):
    m = StatusMonitor(status_path)
    m.poll_once()
    assert m.poll_once() == []


# ------------------------------------------------------------- transitions ----
def test_flag_turn_on_emits_on_transition(status_path, tmp_path):
    write_status(status_path, {"Flags": 1})  # Docked only
    m = StatusMonitor(status_path)
    m.poll_once()

    write_status(status_path, {"Flags": (1 << 20) | 1})  # + Overheating
    transitions = m.poll_once()
    assert len(transitions) == 1
    tr = transitions[0]
    assert isinstance(tr, FlagTransition)
    assert tr.name == "Overheating:ON"
    assert tr.flag == "Overheating"
    assert tr.on is True
    assert tr.previous is False


def test_flag_turn_off_emits_off_transition(status_path):
    # status_full has Docked, Supercruise, Overheating
    m = StatusMonitor(status_path)
    m.poll_once()
    write_status(status_path, {"Flags": 1})  # drop Supercruise + Overheating
    transitions = m.poll_once()
    names = {t.name for t in transitions}
    assert names == {"Supercruise:OFF", "Overheating:OFF"}
    assert all(not t.on for t in transitions)


def test_multi_flag_change_emits_separate_transitions(status_path):
    m = StatusMonitor(status_path)  # baseline: Docked, Supercruise, Overheating
    m.poll_once()
    # now: Gear + Shields + Supercruise (keep supercruise, drop docked/overheat)
    write_status(status_path, {"Flags": (1 << 2) | (1 << 3) | (1 << 4)})
    transitions = m.poll_once()
    assert {t.name for t in transitions} == {
        "Gear:ON",
        "Shields:ON",
        "Docked:OFF",
        "Overheating:OFF",
    }


def test_all_flags_on_then_off_produces_21_transitions_each_way(tmp_path):
    path = make_status(tmp_path, {"Flags": 0})
    m = StatusMonitor(path)
    m.poll_once()  # baseline: all OFF

    write_status(path, {"Flags": (1 << 21) - 1})  # all 21 tracked bits set
    transitions = m.poll_once()
    assert len(transitions) == 21
    assert {t.name for t in transitions} == {f"{n}:ON" for n in _names()}

    write_status(path, {"Flags": 0})
    transitions = m.poll_once()
    assert len(transitions) == 21
    assert {t.name for t in transitions} == {f"{n}:OFF" for n in _names()}


def test_transition_name_format():
    tr = FlagTransition(
        flag="MassLocked",
        on=True,
        previous=False,
        read_at=0.0,
        snapshot=None,  # type: ignore[arg-type]
    )
    assert tr.name == "MassLocked:ON"
    off = FlagTransition("MassLocked", False, True, 0.0, None)  # type: ignore
    assert off.name == "MassLocked:OFF"


# ------------------------------------------------------- trace-write tolerance
def test_torn_write_is_skipped_and_recovers(status_path):
    m = StatusMonitor(status_path)  # baseline Docked, Supercruise, Overheating
    m.poll_once()
    before = copy.deepcopy(m.snapshot.flags)

    # torn write: truncated JSON, must be ignored (FR-14)
    status_path.write_text(
        '{ "event": "Status", "Flags": 104', encoding="utf-8"
    )
    assert m.poll_once() == []
    assert m.snapshot.flags == before  # snapshot untouched

    # valid write with a real change must be picked up
    write_status(status_path, {"Flags": (1 << 20) | (1 << 16)})  # + MassLocked
    transitions = m.poll_once()
    assert {t.name for t in transitions} == {
        "MassLocked:ON",
        "Docked:OFF",
        "Supercruise:OFF",
    }


def test_empty_file_is_tolerated(status_path):
    m = StatusMonitor(status_path)
    m.poll_once()
    before = copy.deepcopy(m.snapshot.flags)
    status_path.write_text("", encoding="utf-8")
    assert m.poll_once() == []
    assert m.snapshot.flags == before


def test_file_absent_then_present_recovers(tmp_path):
    p = tmp_path / "Status.json"
    m = StatusMonitor(p)
    # absent now
    assert m.poll_once() == []
    assert m.snapshot is None

    write_status(p, {"Flags": (1 << 20)})
    transitions = m.poll_once()
    # baseline establishment: silent
    assert transitions == []
    assert m.snapshot is not None
    assert m.snapshot.flags["Overheating"] is True


def test_file_deleted_mid_observation_preserves_snapshot(status_path):
    m = StatusMonitor(status_path)
    m.poll_once()
    before = copy.deepcopy(m.snapshot.flags)
    status_path.unlink()
    assert m.poll_once() == []
    assert m.snapshot.flags == before


# ------------------------------------------------------------ write detection
def test_on_write_callback_fires_on_detected_write(status_path):
    events = []
    m = StatusMonitor(status_path, on_write=lambda p, s: events.append(s))
    m.poll_once()
    events.clear()
    write_status(status_path, {"Flags": 0})
    m.poll_once()
    assert len(events) == 1


def test_on_write_callback_not_fired_without_change(status_path):
    events = []
    m = StatusMonitor(status_path, on_write=lambda p, s: events.append(s))
    m.poll_once()
    events.clear()  # baseline read also counts as a detected write
    m.poll_once()
    assert events == []


def test_explicit_path_override_and_write_callback_registration(status_path, tmp_path):
    """FR-8: telemetry directory overridable via explicit path, and API allows
    registering additional callbacks after construction."""
    events = []
    m = StatusMonitor(status_path)
    m.on_write(lambda p, s: events.append(p))
    m.poll_once()
    events.clear()  # ignore the baseline write
    write_status(status_path, {"Flags": (1 << 16)})
    m.poll_once()
    assert events == [status_path]
    assert m.snapshot.flags["MassLocked"] is True


# --------------------------------------------------------------- thread loop --
def test_threaded_loop_emits_transitions(status_path):
    received = []
    m = StatusMonitor(status_path, poll_interval=0.05, on_transition=received.append)
    m.poll_once()  # baseline synchronously
    m.start()
    try:
        write_status(status_path, {"Flags": (1 << 20) | (1 << 2)})  # Gear + Overheat
        deadline = time.time() + 2.0
        while not received and time.time() < deadline:
            time.sleep(0.02)
    finally:
        m.stop()
    names = {t.name for t in received}
    assert names == {"Gear:ON", "Docked:OFF", "Supercruise:OFF"}


def test_thread_start_is_idempotent(status_path):
    m = StatusMonitor(status_path, poll_interval=60)
    m.start()
    m.start()  # second call is a no-op
    assert m._thread is not None and m._thread.is_alive()
    m.stop()
    assert m._thread is None


def test_invalid_poll_interval_rejected():
    with pytest.raises(ValueError):
        StatusMonitor("x.json", poll_interval=0)
    with pytest.raises(ValueError):
        StatusMonitor("x.json", poll_interval=-1.0)