# Implementation and Operations Guide
## Elite Dangerous → MOZA FFB Bridge (v1.0)

**Version:** 1.0
**Date:** 2026-10-11
**Status:** Production release
**Companion docs:** `README.md`, `PRD-ED-MOZA-FFB-Bridge.md`, `SDD-ED-MOZA-FFB-Bridge.md`

This guide describes how to build, run, test, and operate the ED-MOZA Bridge v1.0.

---

## Table of Contents

1. [Prerequisites](#1-prerequisites)
2. [Building](#2-building)
3. [Running](#3-running)
4. [Configuration](#4-configuration)
5. [Testing](#5-testing)
6. [Debugging](#6-debugging)
7. [Release Process](#7-release-process)
8. [Troubleshooting](#8-troubleshooting)

---

## 1. Prerequisites

### 1.1 Required Software

- **Windows 10/11 x64** (primary target; x86 optional)
- **.NET 8.0.425** SDK (minimum version)
- **MOZA Flight SDK** (version 1.0.0.4)
- **Elite Dangerous** installation with telemetry access

### 1.2 SDK Setup

1. Download `MOZA_Flight_SDK_1.0.0.4 - enUS.zip` from the official MOZA SDK page.
2. Extract to `~/sdks/moza/sdk1124/MOZA_SDK/`.
3. Verify SDK structure matches Appendix A of the SDD.

### 1.3 .NET SDK Installation

```bash
# Install .NET 8.0.425
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash
export PATH="$HOME/.dotnet:$PATH"

# Verify
dotnet --list-sdks
# Expected output: 8.0.425 [x64/x86]
```

### 1.4 Project Access

Clone the repository:

```bash
git clone https://github.com/<your-org>/ed-moza-ffb.git
cd ed-moza-ffb
```

---

## 2. Building

### 2.1 Clean Build

```bash
# Restore dependencies
dotnet restore

# Build Release (no warnings, no errors)
dotnet build --configuration Release
```

### 2.2 Release Verification

```bash
# Run Release build with warnings-as-errors
dotnet build --configuration Release -warnaserror

# Expected output: 0W/0E
```

### 2.3 Self-Contained Build (Optional)

```bash
# Build as a portable executable
dotnet publish --configuration Release --self-contained true --runtime win-x64 --output ./dist/edmoza-bridge-v1.0/
```

---

## 3. Running

### 3.1 Direct Execution

```bash
# Run from the Release output folder
dotnet EdMoza.AvaloniaUI.dll
```

### 3.2 Command-Line Options

| Option | Short | Description |
|--------|-------|-------------|
| `--config` | -c | Path to config JSON |
| `--telemetry-dir` | -t | Override ED telemetry directory |
| `--log-level` | -l | Logging level (debug/info/warn/error) |
| `--dry-run` | -d | Preview only, no FFB output |

### 3.3 Expected Startup Output

```
[INFO] Initializing ED-MOZA Bridge v1.0
[INFO] Detected device: MOZA AB6 (VendorID: 0x1234, ProductID: 0x5678)
[INFO] FFB-enable: Enabled (Main_CtrlFfbEnable = 1)
[INFO] Telemetry directory: C:\Users\<User>\Saved Games\Frontier Developments\Elite Dangerous
[INFO] Active mappings: 24 (8 continuous, 16 one-shot)
[INFO] Bridge ready — start monitoring...
```

---

## 4. Configuration

### 4.1 Default Configuration Location

```
%LOCALAPPDATA%\EDMozaBridge\config.json
```

### 4.2 Configuration Schema

```jsonc
{
  "telemetryDir": "%USERPROFILE%\\Saved Games\\Frontier Developments\\Elite Dangerous",
  "masterGain": 1.0,
  "engine": {
    "continuousUpdateIntervalMs": 20,
    "burstCoalesceMs": 50,
    "maxContinuousMs": 0,
    "indexStart": 1,
    "indexEnd": 80
  },
  "device": {
    "preferredName": "",
    "autoReconnectMs": [1000, 5000],
    "ffbEnableParam": "Main_CtrlFfbEnable"
  },
  "logging": {
    "file": "%LOCALAPPDATA%\\EDMozaBridge\\bridge.log",
    "level": "info",
    "maxBytes": 1048576,
    "backupCount": 3
  },
  "effects": [
    {
      "id": "Overheating",
      "enabled": true,
      "type": "periodic",
      "mag": 0.45,
      "durationMs": 0,
      "axis": "both",
      "direction": [0, 0]
    }
  ]
}
```

### 4.3 Example Config Override

```jsonc
{
  "telemetryDir": "C:\\dev\\fixtures\\EliteDangerous\\Saved Games",
  "masterGain": 0.8,
  "engine": {
    "continuousUpdateIntervalMs": 10
  },
  "effects": [
    {
      "id": "HullDamage",
      "mag": 0.75
    }
  ]
}
```

---

## 5. Testing

### 5.1 Unit Tests (No Hardware)

```bash
cd src/EdMoza.AvaloniaUI.Tests
dotnet test
```

### 5.2 Integration Tests (Hardware-Enabled)

```bash
cd src/EdMoza.AvaloniaUI.Tests

# Run specific test category
dotnet test --filter "FullyQualifiedName~Headless"
dotnet test --filter "FullyQualifiedName~ConfigureMasterGain"
dotnet test --filter "FullyQualifiedName~DiagnosticsView"
```

### 5.3 Manual Hardware Test Procedure

1. **Connect MOZA AB6/AB9**.
2. **Start Elite Dangerous** and enter flight mode.
3. **Launch Bridge** (ensure FFB-enable is 1).
4. **Verify events**:
   - `StartJump` → FSD charge ramp
   - `FSDJump` → arrival pulse
   - `HullDamage` → judder
   - `Overheating` → sustained vibration
   - `MassLocked` → raised damper
5. **Exit and verify neutral stick** (no residual FFB).

### 5.4 Full Test Suite

```bash
# Run all integration tests
dotnet test --configuration Release
# Expected: 0W/0E, all tests passing
```

---

## 6. Debugging

### 6.1 Logs

Logs are written to:
```
%LOCALAPPDATA%\EDMozaBridge\bridge.log
```

**Log levels:**
- `DEBUG` — Verbose event traces
- `INFO` — Normal operation (default)
- `WARN` — Recoverable issues
- `ERROR` — Failure points

### 6.2 Common Issues

| Symptom | Likely Cause | Fix |
|---------|--------------|-----|
| No FFB output | FFB-enable = 0 or device not connected | Check device enumeration, verify `Main_CtrlFfbEnable` |
| Stale/jitter FFB | High continuousUpdateInterval | Lower `continuousUpdateIntervalMs` in config |
| Duplicate effects | Journal + Status flag both firing | Enable suppression (defaulted) |
| Crash on exit | Unhandled exception in FFB lifecycle | Check logs for event sequence order |

### 6.3 Debugging Tools

- **Headless Harness** (`--headless` mode) for signal validation without hardware
- **Diagnostics View** GUI for real-time log + cause→effect monitoring
- **SdkDebugTool.exe** (MOZA SDK) for raw device command inspection

---

## 7. Release Process

### 7.1 Pre-Release Checklist

- [ ] All PRs merged to `develop`
- [ ] Documentation updated (README, PRD, SDD, KANBAN, IMPLEMENT-AND-RUN)
- [ ] Release notes drafted (`RELEASE-NOTES.md`)
- [ ] Changelog verified (`docs/CHANGELOG.md`)
- [ ] No uncommitted changes on shared `develop`

### 7.2 Tagging and Publishing

```bash
# Create release tag
git tag -a v1.0 -m "Release v1.0: Full feature set and test coverage"

# Push tag to origin
git push origin v1.0

# Publish release notes on GitHub
# (via GitHub web UI or GitHub CLI: gh release create v1.0 --notes-file RELEASE-NOTES.md)
```

### 7.3 Branching Strategy

Follow `docs/BRANCHING_AND_PR.md`:
- `feature/<card>` → PR → `judge` review → merge to `develop`
- Hotfixes go to `hotfix/<issue>` → PR → `judge` → merge to `develop` AND `main`

---

## 8. Troubleshooting

### 8.1 SDK Not Found

```bash
# Verify MOZA_SDK.dll location
ls ~/sdks/moza/sdk1124/MOZA_SDK/x64-release/bin/MOZA_SDK.dll

# If missing, extract SDK again and verify folder structure
```

### 8.2 .NET Version Mismatch

```bash
# Check installed .NET versions
dotnet --list-sdks

# Reinstall 8.0.425 if missing or incorrect
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --install-dir $HOME/.dotnet --version 8.0.425
export PATH="$HOME/.dotnet:$PATH"
```

### 8.3 Device Not Enumerated

1. Reconnect MOZA AB6/AB9.
2. Verify USB drivers loaded:
   ```
   lsusb | grep MOZA
   ```
3. Check SDK event logs (`MOZA_SetEventCallback` events).

### 8.4 Malformed Journal Entries

The parser tolerates malformed lines (FR-14):
- Lines skipped with warning logged.
- Subsequent lines continue parsing.
- Journal rotation detected automatically.

---

## Appendix A: File and Folder Reference

```
ed-moza-ffb/
├── README.md                      # Project overview and quick start
├── KANBAN.md                      # Task board milestones
├── docs/
│   ├── BRANCHING_AND_PR.md       # PR and review process
│   ├── PRD-ED-MOZA-FFB-Bridge.md  # Product requirements (v1.0 final)
│   ├── SDD-ED-MOZA-FFB-Bridge.md  # Software design document (v1.0 final)
│   └── IMPLEMENT-AND-RUN.md       # This guide
├── src/
│   └── EdMoza.AvaloniaUI/
│       ├── App.axaml.cs           # Main application lifecycle
│       ├── ConfigureView.axaml    # Configuration UI
│       ├── ConfigureView.cs       # Config editing logic
│       ├── DiagnosticsView.axaml  # Diagnostics/monitoring UI
│       ├── DiagnosticsView.cs     # Signal logger + cause→effect
│       ├── MainViewModel.cs       # App state + FFB controller
│       └── ...
└── tests/
    └── EdMoza.AvaloniaUI.Tests/  # Unit and integration tests
```

## Appendix B: Glossary

| Term | Definition |
|------|------------|
| **Journal** | ED log file (`Journal*.log`) with JSON event lines |
| **Status.json** | Continuous telemetry with Flags bitfield and numeric fields |
| **FFB** | Force feedback (MOZA AB6/AB9 stick base output) |
| **Effect block** | Registered effect slot (1–80) on MOZA base |
| **Coalesce** | Latest-wins policy for burst events |
| **Headless** | Test mode with no hardware, using harness replay |

---

**Last Updated:** 2026-10-11
**Maintainer:** Scott Jensen
**Version:** 1.0