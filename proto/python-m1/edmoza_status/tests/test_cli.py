"""Tests for the CLI (cli.py / __main__.py) — snapshot + transition printing."""

from __future__ import annotations

import shutil
from pathlib import Path

import pytest

from edmoza_status import cli
from edmoza_status.monitor import StatusMonitor

from conftest import write_status


@pytest.fixture
def cli_status_path(tmp_path, fixture_dir) -> Path:
    p = tmp_path / "Status.json"
    shutil.copy(fixture_dir / "status_full.json", p)
    return p


def test_cli_once_prints_snapshot_and_zero_transitions(cli_status_path, capsys):
    rc = cli.main(["--path", str(cli_status_path), "--once"])
    out = capsys.readouterr().out
    assert rc == 0
    assert "flags set: Docked, Overheating, Supercruise" in out
    assert "Altitude=250.5" in out
    assert "0 transition(s)" in out


def test_cli_baseline_emits_on_transitions_when_requested(cli_status_path, capsys):
    # status_full has Docked + Supercruise + Overheating already ON; a fresh
    # monitor with a non-silent baseline should emit ON transitions for them.
    rc = cli.main(
        ["--path", str(cli_status_path), "--once", "--establish-on"],
    )
    assert rc == 0
    out = capsys.readouterr().out
    # With --establish-on we expect each set flag to print an ON transition.
    for flag in ("Docked", "Supercruise", "Overheating"):
        assert f"{flag}:ON" in out


def test_cli_flags_unknown_argument_rejected(cli_status_path):
    with pytest.raises(SystemExit) as exc:
        cli.main(["--path", str(cli_status_path), "--bogus"])
    assert exc.value.code == 2


def test_cli_requires_path():
    with pytest.raises(SystemExit) as exc:
        cli.main([])
    assert exc.value.code == 2


def test_python_m_module_entrypoint(cli_status_path):
    """`python -m edmoza_status` must launch the CLI (covers __main__)."""
    import subprocess
    import sys
    from pathlib import Path

    root = Path(__file__).resolve().parents[1]
    proc = subprocess.run(
        [sys.executable, "-m", "edmoza_status", "--path", str(cli_status_path), "--once"],
        capture_output=True,
        text=True,
        cwd=str(root),
    )
    assert proc.returncode == 0, proc.stderr
    assert "flags set: Docked, Overheating, Supercruise" in proc.stdout


def test_monitor_callback_exceptions_are_isolated(cli_status_path):
    """A raising on_transition callback must not stop later transition delivery
    to other subscribers (NFR-6 / robustness)."""
    good = []
    m = StatusMonitor(cli_status_path)

    def boom(_tr):
        raise RuntimeError("boom")

    m.on_transition(boom)
    m.on_transition(good.append)
    m.poll_once()  # baseline (silent)

    write_status(cli_status_path, {"Flags": (1 << 20) | (1 << 2)})  # Gear+Overheat
    m.poll_once()
    # baseline was Docked, Supercruise, Overheating; now Gear on + Docked/Supercruise off
    assert {t.flag for t in good} == {"Gear", "Docked", "Supercruise"}