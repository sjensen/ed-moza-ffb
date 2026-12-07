"""Static schema constants for the ED-MOZA bridge configuration surface.

Canonical names, value domains, and the default (safe) configuration. Values
and mappings documented here satisfy PRD SS 9.4 (FR-36..FR-40), 8.2 (FR-8) and
10.4 (NFR-11). Effect-type codes match the MOZA Flight SDK "Effect type"
enumeration in Appendix B of the PRD.
"""

from __future__ import annotations

# ---------------------------------------------------------------------------
# Effect types (name -> MOZA SDK type code, per PRD Appendix B)
# ---------------------------------------------------------------------------
EFFECT_TYPES: dict[str, int] = {
    "constant": 1,      # MainCtrl_FfbConstant
    "ramp": 2,          # MainCtrl_FfbRamp
    "square": 3,        # MainCtrl_FfbPeriodic (square wave)
    "sine": 4,          # MainCtrl_FfbPeriodic (sine wave)
    "triangle": 5,      # MainCtrl_FfbPeriodic
    "sawtooth_up": 6,   # MainCtrl_FfbPeriodic
    "sawtooth_down": 7, # MainCtrl_FfbPeriodic
    "spring": 8,        # MainCtrl_FfbCondition
    "damper": 9,        # MainCtrl_FfbCondition
    "inertia": 10,      # MainCtrl_FfbCondition
    "friction": 11,     # MainCtrl_FfbCondition
}

# Aliases accepted on input for user convenience.
EFFECT_TYPE_ALIASES: dict[str, str] = {
    "saw_up": "sawtooth_up",
    "saw_down": "sawtooth_down",
    "saw": "sawtooth_up",
    "sin": "sine",
}

# ---------------------------------------------------------------------------
# Axes and direction
# ---------------------------------------------------------------------------
# axis selects which output axes the effect drives (SDK enableAxis + dirX/dirY).
AXES: tuple[str, ...] = ("x", "y", "xy")

#--------------------------------------------------------------------------
# Normalized <-> native magnitude mapping (FR-39).
# The configuration surface operates on normalized magnitudes 0.0..1.0.
# The MOZA SDK expresses effect magnitude and envelope levels in the range
# 0..10000 (native). Mapping is a linear scale of the normalized value.
#--------------------------------------------------------------------------
NATIVE_MIN = 0
NATIVE_MAX = 10000


def to_native(value: float) -> int:
    """Map a normalized 0.0..1.0 magnitude/level into the SDK 0..10000 range.

    The base is expected to apply its own FFB-enable / master-gain on top of
    this: callers should apply the configured master ``gain`` to the effect's
    normalized magnitude before converting. Pure integer clamp, no float
    coercion beyond range.
    """
    value = max(0.0, min(1.0, value))
    return int(round(value * NATIVE_MAX))


# ---------------------------------------------------------------------------
# Value ranges (closed, inclusive) used by the validator.
# ---------------------------------------------------------------------------
RANGES: dict[str, tuple[float, float]] = {
    "gain": (0.0, 1.0),
    "magnitude": (0.0, 1.0),
    "attack_level": (0.0, 1.0),
    "fade_level": (0.0, 1.0),
    "period": (1.0, 100_000.0),          # ms between periodic cycles
    "duration_ms": (0.0, 3_600_000.0),   # 0 => continue until stopped
    "attack_ms": (0.0, 60_000.0),
    "fade_ms": (0.0, 60_000.0),
    "direction": (0.0, 359.0),           # degrees
}
MAX_DURATION_MS = int(RANGES["duration_ms"][1])  # 1 hour safety ceiling

# ---------------------------------------------------------------------------
# Default (safe) master settings.
# ---------------------------------------------------------------------------
DEFAULT_GAIN = 0.5
DEFAULT_VERSION = 1

# Per-effect defaults used whenever a field is omitted for a given effect.
# Conservative on first run (FR-40): low magnitudes, short pulses, gentle
# envelopes. Duration 0 means "until the release condition" for continuous/
# state-driven effects (Flags); discrete journal pulses carry a finite ms.
PER_EFFECT_DEFAULTS: dict[str, object] = {
    "enabled": True,
    "type": "sine",
    "magnitude": 0.30,
    "duration_ms": 250,
    "axis": "xy",
    "direction": 0,
    "period": 200,
    "envelope": None,
}

# ---------------------------------------------------------------------------
# Default per-effect map (safe defaults). Keys follow the PRD event names
# (SS 9.1 Flags, SS 9.2 journal events) so the M1 parser/monitor integration
# can look effects up by that same identifier.
# ---------------------------------------------------------------------------
DEFAULT_EFFECTS: dict[str, dict] = {
    # -- Travel / FSD (discrete pulses) --
    "StartJump":        {"type": "ramp",   "magnitude": 0.30, "duration_ms": 400, "axis": "y"},
    "FSDJump":          {"type": "sine",   "magnitude": 0.35, "duration_ms": 500, "axis": "xy",
                         "envelope": {"attack_ms": 30, "fade_ms": 80}},
    "SupercruiseEntry": {"type": "sine",   "magnitude": 0.22, "duration_ms": 300, "axis": "x"},
    "SupercruiseExit":  {"type": "sine",   "magnitude": 0.22, "duration_ms": 300, "axis": "x"},
    # -- Combat --
    "HullDamage":      {"type": "sine",   "magnitude": 0.45, "duration_ms": 350, "axis": "xy",
                        "envelope": {"attack_ms": 10, "fade_ms": 60}},
    "UnderAttack":     {"type": "square", "magnitude": 0.30, "duration_ms": 300, "axis": "xy",
                        "period": 120},
    "Interdicted":     {"type": "sawtooth_up", "magnitude": 0.35, "duration_ms": 500, "axis": "xy"},
    "Interdiction":    {"type": "sawtooth_up", "magnitude": 0.25, "duration_ms": 500, "axis": "xy"},
    "EscapeInterdiction": {"type": "ramp", "magnitude": 0.30, "duration_ms": 400, "axis": "y"},
    "Died":            {"type": "square", "magnitude": 0.60, "duration_ms": 800, "axis": "xy",
                        "period": 100},
    "CockpitBreached": {"type": "square", "magnitude": 0.55, "duration_ms": 700, "axis": "xy"},
    # -- Deployment / docking / SRV / fighter --
    "LaunchSRV":       {"type": "sine",   "magnitude": 0.25, "duration_ms": 250, "axis": "y"},
    "DockSRV":         {"type": "sine",   "magnitude": 0.22, "duration_ms": 250, "axis": "y"},
    "LaunchFighter":   {"type": "sine",   "magnitude": 0.25, "duration_ms": 250, "axis": "y"},
    "DockFighter":     {"type": "sine",   "magnitude": 0.22, "duration_ms": 250, "axis": "y"},
    "DockingRequested":{"type": "sine",   "magnitude": 0.15, "duration_ms": 150, "axis": "y"},
    "DockingGranted":  {"type": "sine",   "magnitude": 0.20, "duration_ms": 200, "axis": "y"},
    "DockingDenied":   {"type": "constant","magnitude":0.15, "duration_ms": 150, "axis": "y"},
    "DockingCancelled":{"type": "constant","magnitude":0.10, "duration_ms": 120, "axis": "y"},
    "DockingTimeout":  {"type": "constant","magnitude":0.15, "duration_ms": 200, "axis": "y"},
    "FuelScoop":       {"type": "sine",   "magnitude": 0.18, "duration_ms": 200, "axis": "x"},
    "ApproachSettlement": {"type": "sine", "magnitude": 0.15, "duration_ms": 220, "axis": "y"},
    "ApproachBody":    {"type": "sine",   "magnitude": 0.15, "duration_ms": 220, "axis": "y"},
    "Touchdown":       {"type": "constant","magnitude":0.35, "duration_ms": 250, "axis": "y"},
    "Liftoff":         {"type": "constant","magnitude":0.20, "duration_ms": 200, "axis": "y"},
    "Docked":          {"type": "constant","magnitude":0.12, "duration_ms": 300, "axis": "y"},
    "Undocked":        {"type": "constant","magnitude":0.10, "duration_ms": 120, "axis": "y"},
    # -- Flags / continuous state (duration 0 => release on OFF transition) --
    "Gear":        {"type": "constant", "magnitude": 0.28, "duration_ms": 150, "axis": "y"},
    "Shields":     {"type": "sine",     "magnitude": 0.25, "duration_ms": 250, "axis": "xy"},
    "Hardpoints":  {"type": "sine",     "magnitude": 0.22, "duration_ms": 180, "axis": "y"},
    "CargoScoop":  {"type": "sine",     "magnitude": 0.18, "duration_ms": 200, "axis": "xy"},
    "Scooping":    {"type": "sine",     "magnitude": 0.18, "duration_ms": 0,    "axis": "xy",
                    "period": 250},
    "MassLocked":  {"type": "damper",   "magnitude": 0.25, "duration_ms": 0,    "axis": "xy"},
    "FsdCharging": {"type": "ramp",     "magnitude": 0.22, "duration_ms": 0,    "axis": "y"},
    "FsdCooldown": {"type": "sine",     "magnitude": 0.20, "duration_ms": 0,    "axis": "xy",
                    "period": 180},
    "LowFuel":     {"type": "square",   "magnitude": 0.28, "duration_ms": 0,    "axis": "xy",
                    "period": 500},
    "Overheating": {"type": "sine",     "magnitude": 0.30, "duration_ms": 0,    "axis": "xy",
                    "period": 150},
}

# Effect IDs used by the Status flag monitor (SS 9.1); kept separate so the
# doc/sample can list them by provenance.
FLAG_BITS = {
    0: "Docked", 1: "Landed", 2: "Gear", 3: "Shields", 4: "Supercruise",
    5: "FlightAssist", 6: "Hardpoints", 7: "Winging", 8: "Lights",
    9: "CargoScoop", 10: "SilentRunning", 11: "Scooping", 12: "SrvHandbrake",
    13: "SrvTurret", 14: "SrvNearShip", 15: "SrvDriveAssist", 16: "MassLocked",
    17: "FsdCharging", 18: "FsdCooldown", 19: "LowFuel", 20: "Overheating",
}