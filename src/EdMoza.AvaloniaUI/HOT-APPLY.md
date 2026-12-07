# ED-MOZA FFB Bridge - Avalonia UI Hot-Apply Guide

## Overview
This Avalonia UI provides real-time configuration editing for the ED-MOZA FFB Bridge. The UI is designed for live hot-apply of configuration changes where supported by the backend service.

## Edits Apply LIVE — Save is Persistence Only
Config edits are LIVE by default: every toggle/field change flows straight into the
in-memory config and, when the engine is running, is pushed to it by a debounced
reconciliation (`PollConfigChanges`, driven by the UI refresh tick) — **no Save is
required for a change to be in effect**. Save is a separate, deliberate act that
persists to `config.json`.

The Configure tab shows an **always-visible loaded-config banner** that states what
is active at a glance and distinguishes **applied (live)** from **persisted (saved)**:
- `Config: <name>` — what config is loaded/active (`config.json` when one was loaded,
  or `Defaults`). Last-saved settings auto-load on UI start.
- `● saved` (green) vs `● unsaved changes` (amber) — whether the live in-memory config
  differs from the last persisted baseline (the dirty indicator).
- `applied to engine (live)` / `applying live…` / `engine stopped — will apply on start` —
  whether the running engine is on the current in-memory config.

There is no modal/save-gate after every edit.

## Hot-Apply Capabilities

### What Can Be Applied Live
✅ **Master Gain** - Can be adjusted while the bridge is running (no service restart required); pushed into the running engine immediately on edit (no save needed)
✅ **Effects (parameters)** - Since M3-UI-WIRING, effect type/mag/duration/axis edits reach the RUNNING engine live on edit (enabled entries only) — no restart needed

### What Requires Restart/Relaunch
⚠️ **Engine Settings** - `continuousUpdateIntervalMs`, `burstCoalesceMs`, `maxContinuousMs`, `indexStart`, `indexEnd`
  - Changes to engine update interval and indices MUST be applied to the running bridge process
  - The UI save operation writes to disk, but these values only apply when the bridge is relaunched

⚠️ **Device Settings** - `preferredName`, `autoReconnectMs`, `ffbEnableParam`
  - Auto-reconnect delay changes require bridge restart to take effect
  - Preferred name changes are typically picked up on next connection

⚠️ **Logging Settings** - `file`, `level`, `maxBytes`, `backupCount`
  - Log file path changes require restart (file cannot be reopened by running process)
  - Log level can be adjusted live (no restart needed)

⚠️ **Telemetry Directory** - Changes must be applied immediately and directory must exist
  - The bridge monitors this directory, so any path change should be verified before save
  - If the directory does not exist, the UI will warn on save

⚠️ **Effects Configuration** - Behavior depends on the change
  - **Effect parameter edits (enabled entries)** - Applied live since M3-UI-WIRING: type, mag, durationMs, axis, direction, envelope reach the running engine on Save
  - **Effect additions and deletions** - require bridge restart
  - **Enable/disable toggles** - disabled entries are skipped; only enabled entries are pushed live (re-enabling still requires restart to register a new effect)

### Current Limitations
⚠️ **No Live Effect (add/remove) Loading** - The bridge does not support hot-loading new or removed effects from disk; only parameter edits to existing enabled effects apply live
⚠️ **No Live Device/Engine State Changes** - Changes to `preferredName`, `autoReconnectMs`, `ffbEnableParam`, or engine indices MUST be restarted

## Save Behavior
The UI implements full SDD T3 validation before saving:
1. All telemetry and master gain fields are validated
2. All effects are validated individually (type enum, mag range [0,1], duration [0,65535], axis enum)
3. At least one effect must be enabled
4. Invalid values display a red banner and refuse to write to disk
5. Valid values are serialized to JSON and written to `config.json`

## Configuration File Location
- **Location**: `config.json` in the same directory as the running executable
- **Format**: JSON matching the SDD schema exactly
- **Auto-reload**: The UI reloads from disk after a successful save to reflect current state

## Restart Requirements Summary

| Setting Category | Restart Required |
|------------------|------------------|
| Master Gain | ❌ No |
| Telemetry Dir | ⚠️ Only if directory doesn't exist at start |
| Engine Config (all fields) | ✅ Yes |
| Device Config (all fields) | ✅ Yes |
| Logging Config | ⚠️ file path ✅ No, level ✅ No |
| Effects (add/remove) | ✅ Yes |
| Effects (parameter edits, enabled) | ❌ No |

**Note**: Always save your configuration and restart the bridge after making changes to engine, device, or effect parameters for those changes to take effect in the running service.