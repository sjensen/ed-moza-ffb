"""Config loading.

Loads a configuration from a JSON or YAML file (or from a raw string),
validates it, applies safe defaults for anything unset, and returns a typed
:class:`~edmoza.config.model.Config`.

Also exposes the ED default telemetry directory (PRD SS 8.2 FR-7) and the
resolution logic that honours a config ``telemetry_dir`` override (FR-8) —
the testing hook that lets fixture-based tests run without the game.
"""

from __future__ import annotations

import json
import os

from . import model, schema, validate


class ConfigLoadError(ValueError):
    """Raised when a config file cannot be read, parsed, or validated."""

    def __init__(self, message: str, cause: BaseException | None = None):
        self.cause = cause
        super().__init__(message)


# ---------------------------------------------------------------------------
# ED default telemetry directory (Windows, per FR-7).
# ---------------------------------------------------------------------------
def default_telemetry_dir() -> str:
    """Return the ED default telemetry directory path (Windows layout).

    On non-Windows hosts (e.g. the test/CI environment) this returns an empty
    string; callers should treat empty as "no override was configured".
    """
    if os.name != "nt":
        return ""
    userprofile = os.environ.get("USERPROFILE", "")
    if not userprofile:
        return ""
    return os.path.join(
        userprofile,
        "Saved Games",
        "Frontier Developments",
        "Elite Dangerous",
    )


def resolve_telemetry_dir(cfg: model.Config) -> str:
    """Return the effective telemetry directory (override or ED default, FR-8)."""
    if cfg.telemetry_dir:
        return cfg.telemetry_dir
    return default_telemetry_dir()


# ---------------------------------------------------------------------------
# Parsing (JSON natively; YAML via PyYAML when available).
# ---------------------------------------------------------------------------
def _parse(text: str, source: str) -> dict:
    stripped = text.lstrip()
    if not stripped:
        raise ConfigLoadError(f"{source}: empty file")
    try:
        # JSON first (fast, and unambiguous); also the intended primary format.
        return json.loads(text)
    except json.JSONDecodeError as exc:
        if stripped.startswith("{") or stripped.startswith("["):
            raise ConfigLoadError(
                f"{source}: invalid JSON — {exc.msg} (line {exc.lineno}, col {exc.colno})"
            ) from exc
    # Fall back to YAML.
    try:
        import yaml  # PyYAML
    except ImportError as exc:  # pragma: no cover - environment dependent
        raise ConfigLoadError(
            f"{source}: looks like YAML but PyYAML is not installed; "
            "pip install PyYAML or save the file as JSON"
        ) from exc
    try:
        data = yaml.safe_load(text)
    except Exception as exc:  # YAMLError
        raise ConfigLoadError(f"{source}: invalid YAML — {exc}") from exc
    if isinstance(data, str) and data.strip() == "":
        raise ConfigLoadError(f"{source}: empty file")
    if not isinstance(data, dict):
        raise ConfigLoadError(
            f"{source}: top level must be a mapping (JSON object / YAML block), got {type(data).__name__}"
        )
    return data


def parse(text: str, *, source: str = "config") -> model.Config:
    """Parse and validate a config from a raw string."""
    raw = _parse(text, source)
    try:
        validated = validate.validate(raw)
    except validate.ConfigError as exc:
        raise ConfigLoadError(str(exc), cause=exc) from exc
    return model.from_dict(validated)


def load(path: str) -> model.Config:
    """Load, parse, validate a config file (JSON or YAML)."""
    if not os.path.exists(path):
        raise ConfigLoadError(f"config file not found: {path}")
    try:
        with open(path, "r", encoding="utf-8") as fh:
            text = fh.read()
    except OSError as exc:
        raise ConfigLoadError(f"config file unreadable: {path}: {exc}") from exc
    return parse(text, source=os.path.basename(path))


def load_or_default(path: str | None = None) -> model.Config:
    """Load the config at ``path`` if a readable file exists, else defaults.

    Satisfies the test/acceptance requirement "loads defaults when unset":
    a missing path returns the safe default configuration without error.
    """
    if not path:
        return default_config()
    try:
        return load(path)
    except ConfigLoadError as exc:
        if isinstance(exc.cause, OSError) or "not found" in str(exc):
            return default_config()
        raise


def default_config() -> model.Config:
    """The safe, first-run default configuration (FR-40)."""
    raw: dict = {
        "version": schema.DEFAULT_VERSION,
        "gain": schema.DEFAULT_GAIN,
        "telemetry_dir": "",
        "effects": {eid: dict(cfg) for eid, cfg in schema.DEFAULT_EFFECTS.items()},
    }
    validated = validate.validate(raw)
    return model.from_dict(validated)