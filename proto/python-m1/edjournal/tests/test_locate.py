from pathlib import Path
import os

from edjournal.locate import default_telemetry_dir, resolve_telemetry_dir


def test_override_wins(monkeypatch):
    for var in ("USERPROFILE", "HOME", "EDMOZA_TELEMETRY_DIR"):
        monkeypatch.delenv(var, raising=False)
    monkeypatch.setenv("EDMOZA_TELEMETRY_DIR", "/custom/path")
    assert resolve_telemetry_dir() == Path("/custom/path")


def test_resolve_override_arg_beats_env(monkeypatch):
    monkeypatch.setenv("EDMOZA_TELEMETRY_DIR", "/env/path")
    assert resolve_telemetry_dir("/arg/path") == Path("/arg/path")


def test_default_uses_userprofile(monkeypatch):
    monkeypatch.delenv("EDMOZA_TELEMETRY_DIR", raising=False)
    monkeypatch.delenv("HOME", raising=False)
    monkeypatch.setenv("USERPROFILE", "C:\\Users\\Scott")
    result = default_telemetry_dir()
    # On Windows the saved-games path always resolves; on other platforms it
    # only resolves if the directory actually exists (fixture/test context).
    if os.name == "nt":
        assert result is not None
        assert "Saved Games" in str(result)
        assert "Elite Dangerous" in str(result)
    else:
        assert result is None


def test_none_when_no_home(monkeypatch):
    for var in ("USERPROFILE", "HOME", "EDMOZA_TELEMETRY_DIR"):
        monkeypatch.delenv(var, raising=False)
    assert default_telemetry_dir() is None
    assert resolve_telemetry_dir() is None