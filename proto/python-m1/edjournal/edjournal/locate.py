"""Locate the ED journal telemetry directory (FR-7, FR-8).

The canonical ED location on Windows is::

    %USERPROFILE%\\Saved Games\\Frontier Developments\\Elite Dangerous

On non-Windows platforms there is no canonical saved-games path, so
resolution returns ``None`` unless an override is supplied (FR-8) or the
well-known path happens to exist.  The override is what fixture tests and
headless/CI usage rely on.
"""

from __future__ import annotations

import os
from pathlib import Path
from typing import Optional

_OVERRIDE_ENV = "EDMOZA_TELEMETRY_DIR"

_SUBPATH = Path("Saved Games") / "Frontier Developments" / "Elite Dangerous"


def default_telemetry_dir() -> Optional[Path]:
    """Return the default ED telemetry directory, or ``None`` if unknown.

    Priority:
      1. ``EDMOZA_TELEMETRY_DIR`` environment override (FR-8, testing).
      2. ``%USERPROFILE%\\Saved Games\\Frontier Developments\\Elite Dangerous``
         on Windows.
      3. ``$HOME``-relative equivalent if it exists (best-effort).
    """
    env = os.environ.get(_OVERRIDE_ENV)
    if env:
        return Path(env)

    home = os.environ.get("USERPROFILE") or os.environ.get("HOME")
    if not home:
        return None

    candidate = Path(home) / _SUBPATH
    if os.name == "nt" or candidate.exists():
        return candidate
    return None


def resolve_telemetry_dir(override: Optional[str] = None) -> Optional[Path]:
    """Resolve the telemetry directory from an override or the default.

    ``override`` wins over the environment and platform default.  Returns
    ``None`` when nothing resolves and no override is authoritative, which
    the caller should treat as "ED directory not configured".
    """
    if override:
        return Path(override)
    return default_telemetry_dir()