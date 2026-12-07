"""Tests for the canonical flag registry and Status.json parsing."""

from __future__ import annotations

from pathlib import Path

import pytest

from edmoza_status.flags import FLAG_BY_BIT, FLAG_BY_NAME, FLAG_NAMES, FLAGS, flag_bits
from edmoza_status.monitor import StatusParseError, parse_status

EXPECTED_FLAGS = (
    (0, "Docked"),
    (1, "Landed"),
    (2, "Gear"),
    (3, "Shields"),
    (4, "Supercruise"),
    (5, "FlightAssist"),
    (6, "Hardpoints"),
    (7, "Winging"),
    (8, "Lights"),
    (9, "CargoScoop"),
    (10, "SilentRunning"),
    (11, "Scooping"),
    (12, "SrvHandbrake"),
    (13, "SrvTurret"),
    (14, "SrvNearShip"),
    (15, "SrvDriveAssist"),
    (16, "MassLocked"),
    (17, "FsdCharging"),
    (18, "FsdCooldown"),
    (19, "LowFuel"),
    (20, "Overheating"),
)


def test_flag_registry_covers_all_21_prd_flags():
    """PRD §9.1 lists exactly 21 flags; the registry must match name & bit."""
    assert len(FLAGS) == 21
    assert [(s.bit, s.name) for s in FLAGS] == list(EXPECTED_FLAGS)


def test_flag_lookup_maps_are_consistent():
    for bit, name in EXPECTED_FLAGS:
        assert FLAG_BY_BIT[bit] == name
        assert FLAG_BY_NAME[name] == bit
    assert FLAG_NAMES == tuple(name for _, name in EXPECTED_FLAGS)


def test_flag_bits_expands_tracked_bits_only():
    # bits 0 (Docked) and 20 (Overheating) set; untracked bit 24 must be ignored.
    result = flag_bits((1 << 0) | (1 << 20) | (1 << 24))
    assert result["Docked"] is True
    assert result["Overheating"] is True
    assert result["Landed"] is False
    assert len(result) == 21
    # no ghost entries from untracked bits
    assert set(result) == set(FLAG_NAMES)


def test_parse_status_full_fixture(fixture_dir):
    text = (fixture_dir / "status_full.json").read_text(encoding="utf-8")
    flags, raw = parse_status(text)
    # 1048593 = Docked(1) | Supercruise(16) | Overheating(1048576)
    assert flags["Docked"] is True
    assert flags["Supercruise"] is True
    assert flags["Overheating"] is True
    assert flags["Gear"] is False
    assert raw["Flags"] == 1048593


def test_numeric_fields_parsed(fixture_dir):
    from edmoza_status.monitor import StatusSnapshot

    text = (fixture_dir / "status_full.json").read_text(encoding="utf-8")
    _, raw = parse_status(text)
    snap = StatusSnapshot(flags={}, raw=raw)
    assert snap.numeric_fields() == {
        "Cargo": 0,
        "FireGroup": 1,
        "GuiFocus": 0,
        "Altitude": 250.5,
        "Latitude": 12.345,
        "Longitude": -45.678,
        "Heading": 90,
    }
    assert snap.fuel_main == 18.4
    assert snap.fuel_reservoir == 0.42
    assert snap.altitude == 250.5
    assert snap.heading == 90
    assert snap.pips == [2, 2, 2]
    assert snap.legal_state == "Clean"
    assert snap.body_name == "Sol"


def test_parse_status_rejects_torn_fixture(fixture_dir):
    text = (fixture_dir / "status_torn.json").read_text(encoding="utf-8")
    with pytest.raises(StatusParseError):
        parse_status(text)


def test_parse_status_rejects_missing_flags():
    with pytest.raises(StatusParseError):
        parse_status('{"timestamp":"t","event":"Status"}')


def test_parse_status_rejects_non_integer_flags():
    with pytest.raises(StatusParseError):
        parse_status('{"Flags": "NaN"}')


def test_parse_status_rejects_empty_text():
    with pytest.raises(StatusParseError):
        parse_status("")


def test_parse_status_rejects_non_object_root():
    with pytest.raises(StatusParseError):
        parse_status("[1, 2, 3]")