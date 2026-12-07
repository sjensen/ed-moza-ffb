"""CLI tests (``python -m edjournal``)."""

import json

from edjournal.__main__ import main


def _run(capsys, *args):
    rc = main([str(a) for a in args])
    cap = capsys.readouterr()
    return rc, cap.out, cap.err


def _out_lines(out):
    return [l for l in out.strip().splitlines()
            if l and not l.startswith("#")]


def test_cli_replay_fixture(capsys):
    rc, out, _ = _run(capsys, "--replay-fixture",
                      "fixtures/valid/Journal.2026-09-22T100000.01.log")
    assert rc == 0
    lines = _out_lines(out)
    assert len(lines) == 8
    first = json.loads(lines[0])
    assert first["event"] == "Fileheader"
    assert first["timestamp"] == "2026-09-22T10:00:00Z"


def test_cli_replay_malformed_skips(capsys):
    rc, out, err = _run(capsys, "--replay-fixture",
                        "fixtures/malformed/Journal.2026-09-22T070000.01.log")
    assert rc == 0
    lines = _out_lines(out)
    assert len(lines) == 5                      # only valid events printed
    assert "replayed 5 valid events" in err     # a summary was emitted


def test_cli_requires_dir(capsys, monkeypatch):
    for var in ("USERPROFILE", "HOME", "EDMOZA_TELEMETRY_DIR"):
        monkeypatch.delenv(var, raising=False)
    rc, out, err = _run(capsys, "--once")
    assert rc == 2
    assert "no telemetry directory" in err


def test_cli_once_dir(capsys):
    rc, out, _ = _run(capsys, "--dir", "fixtures/valid", "--once",
                      "--poll-seconds", "1.0")
    assert rc == 0
    assert len(_out_lines(out)) >= 1