"""ED-MOZA bridge configuration surface.

Public API::

    import edmoza.config as config

    cfg = config.load("config.yaml")              # validate + load a file
    cfg = config.parse(text)                       # validate a raw string
    cfg = config.load_or_default(path)             # missing file -> safe defaults
    cfg = config.default_config()                  # first-run safe defaults
    telemetry = config.resolve_telemetry_dir(cfg)  # override or ED default

Validation errors surface as :class:`ConfigLoadError` (wrapping
:class:`validate.ConfigError`) with one message per offending field.
"""

from __future__ import annotations

from . import model, schema, validate
from .loader import (
    ConfigLoadError,
    default_config,
    default_telemetry_dir,
    load,
    load_or_default,
    parse,
    resolve_telemetry_dir,
)
from .model import Config, Effect, Envelope
from .validate import ConfigError, validate

__all__ = [
    "Config",
    "ConfigError",
    "ConfigLoadError",
    "Effect",
    "Envelope",
    "default_config",
    "default_telemetry_dir",
    "load",
    "load_or_default",
    "model",
    "parse",
    "resolve_telemetry_dir",
    "schema",
    "validate",
]