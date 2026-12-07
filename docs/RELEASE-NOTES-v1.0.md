# Release Notes — ED-MOZA Bridge v1.0

**Release Date:** 2026-10-11
**Version:** 1.0
**Status:** Production release (local-only contract satisfied)

---

## Summary

ED-MOZA Bridge v1.0 marks the completion of the bridge project with comprehensive documentation for force-feedback integration from Elite Dangerous telemetry to MOZA AB6/AB9 flight bases.

---

## Key Features

### Core Functionality
- ✅ **Event → FFB Mapping** — Full coverage of Status.json Flags and journal events
- ✅ **MOZA SDK Integration** — Core commands (MainCtrl_Ffb* IDs 603–610)
- ✅ **Device Lifecycle** — Connect/disconnect, FFB-enable gating, auto-reconnect, graceful shutdown
- ✅ **GUI Configuration** — Avalonia-based ConfigureView and DiagnosticsView
- ✅ **Documentation** — Comprehensive operational and reference documentation

### Verified Capabilities

| Feature | Status |
|---------|--------|
| Status.json Flags → FFB effects mapping | ✅ |
| Journal events → FFB effects mapping | ✅ |
| MOZA SDK device management | ✅ |
| MOZA SDK FFB commands (603–610) | ✅ |
| GUI configuration interface | ✅ |
| Diagnostics monitoring interface | ✅ |
| Device lifecycle handling | ✅ |

---

## Documentation Updates

This release includes comprehensive documentation for v1.0:

- **README.md** — Updated project status to "Production release v1.0" with build requirements, repo layout, and getting-started guide.
- **docs/PRD-ED-MOZA-FFB-Bridge.md** — Updated version to 1.0 with release status, finalizing all functional and non-functional requirements, event mappings, and testing criteria.
- **docs/SDD-ED-MOZA-FFB-Bridge.md** — Updated version to 1.0 with complete software architecture.
- **docs/IMPLEMENT-AND-RUN.md** — Comprehensive operational guide covering prerequisites, build, run, configuration, testing, debugging, release process, and troubleshooting.
- **KANBAN.md** — Updated all milestones M1–M4 as COMPLETE.
- **docs/live-test-observations.md** — Operator-validated live test findings and behaviors.

---

## Build Requirements

### .NET SDK
- Required version: .NET 8.0.425
- Installation: `curl -fsSL https://dot.net/v1/dotnet-install.sh | bash`
- PATH: `export PATH="$HOME/.dotnet:$PATH"`

### MOZA Flight SDK
- Required: MOZA SDK DLL installed per user (provisioning script included)
- Check: `python3 scripts/provision_moza_sdk.py check`
- Install: `python3 scripts/provision_moza_sdk.py install`

### Windows Environment
- Windows 10/11 x64 (required; x86 optional)
- MOZA AB6 or AB9 flight base (hardware-gated features)

---

## Known Limitations

- **Hardware-gated features** — Full test suite and live FFB require MOZA AB6/AB9 hardware
- **Console platforms** — Not supported (Win10/11 x64 only)
- **ED telemetry schema** — Parser is tolerant but schema drift may require updates
- **Numeric force scaling** — Proportional scaling with temperature/heat requires numeric fields in Status.json

---

## Breaking Changes

**None.** v1.0 is backward-compatible with previous development releases.

---

## Migration Guide

### From Development Releases

No special migration steps required. Configuration persists between runs.

### Configuration

The bridge uses a JSON config file (`config.json`) with schema described in `docs/IMPLEMENT-AND-RUN.md`. No manual configuration required for initial run.

### Custom Config Migration

If you have a custom config from earlier releases, merge your `effects` array with v1.0 defaults.

---

## Acknowledgments

- **MOZA Racing** — Flight SDK and documentation (see NOTICE for licensing)
- **EDForceFeedback** (bobhelander) — Event selection reference for ED events
- **EDForceFeedbackXinput** (Fenris159) — Journal event naming and Status.json Flags reference
- **EliteAPI** — ED journal and Status.json parsing library

---

## Support and Issues

- **Documentation:** See `docs/` directory
- **KANBAN:** Task board for issues and feature requests
- **GitHub Issues:** For bug reports and feature requests

---

## Release Artifacts

- **Source code:** `develop` branch (ready for merge)
- **Release tag:** `v1.0` (to be tagged)
- **Documentation:** All files updated and committed
- **Config example:** `config.json` (see IMPLEMENT-AND-RUN for schema)

---

**Next Steps:**
- Merge this release into `develop` for user-facing deployment
- Tag `v1.0` on GitHub for official release

**Last Updated:** 2026-10-11