# EdMoza.Sdk — M2 write path

Bridges the M1 harness effect engine to MOZA's FFB-capable flight base.
Consumes the harness `Signal` stream and turns each signal into the exact
`MainCtrl_Ffb*` SDK command (ids 603–610) the base accepts, then sends it
through the vendor `MOZA_SDK` C ABI (DLL on Windows, `.so` on Unix).

## Layout

- `Models/FfbCommands.cs`       — byte-exact 603–610 payload records (Command Guide §5)
- `Native/MozaSdkBinding.cs`    — `NativeMoza` seam + the real P/Invoke bridge; the only code that knows the ABI
- `Mapping/AxisAndScale.cs`     — normalized [0,1] → SDK FULL int16 magnitude 32767 (SDD §4.8, FR-39; hardware-validated 2026-10-13)
- `Write/SignalToCommand.cs`    — pure `Signal` → `FfbCommand` translator
- `Write/SignalCommand.cs`      — normalized → payload builders
- `Write/CommandSink.cs`        — sink seam + zero-hardware recorder + `SignalRouter`
- `MozaSdkAdapter.cs`           — device-open / FFB-enable gate / retry-backoff / `AdapterSink`
- `ZeroHardwareReplay.cs`       — replay a scenario through the whole write path
- `Recipes.cs`                  — the M2 ED effect recipes, documented + validated
- `Program.cs`                  — CLI (ffb-replay / recipes / send / ffb-test)

## CLI

    dotnet run --project src/EdMoza.Sdk -- ffb-replay fixtures/scenarios/combat.json
    dotnet run --project src/EdMoza.Sdk -- recipes
    dotnet run --project src/EdMoza.Sdk -- send  <scenario.json>     # Windows + base
    dotnet run --project src/EdMoza.Sdk -- ffb-test                  # Windows + base

`ffb-replay` needs no stick and no MOZA service — the whole engine→command
stream is deterministic and reproducible; `send` / `ffb-test` touch hardware
and are gated on `Main_CtrlFfbEnable` (FR-21).

## Testing

    dotnet test src/EdMozaSdk.sln

Runs the harness (M1) and SDK (M2) suites headless. The adapter is tested
against an injected fake `NativeMoza` — no DLL, no base required — and the
P/Invoke marshaler (`MozaSdkDll`) is verified end-to-end against a *built
stubs shim*, `EdMoza.Sdk.Tests/fixtures/native/libMOZA_SDK.so`, which
reproduces the moza.h ABI and captures the exact MOZA_VT_LIST the binding
hands over (`MozaSdkDllInteropTests`).

## Native binding

`MozaSdkDll` is a real `[DllImport("MOZA_SDK")]` bridge. Library resolution is
genuine (via `NativeLibrary`), in this order:

1. the `MOZA_SDK_LIB` override — an absolute path to a library file. This is
   how the interop tests inject the stubs shim, and lets an install pin a
   specific DLL.
2. the platform-loadable name: `MOZA_SDK.dll` (Windows) or `libMOZA_SDK.so`
   (Unix) on the loader search path.

When nothing resolves, `MozaSdkDll.Loaded` is `false` and every call throws a
clear `IOException` — the zero-hardware path (`ffb-replay`) never touches it.
The `send` / `ffb-test` commands require the real SDK DLL/service and an
attached base, plus **DeviceService ≥ 1.1.0.0** (the SDK's requirement).

### Provisioning the SDK (install-time, per machine)

The proprietary SDK is **not vendored**. Provision it on-disk once per machine
with `scripts/provision_moza_sdk.py` (check / install / self-check), which
verifies `MOZA_SDK.dll`, checks the DeviceService version, and prints the
`MOZA_SDK_LIB` value to export. Facts + pointers:
`docs/moza-sdk-notes.md`.

Argument payloads are marshaled into packed MOZA_VALUE records matching
`#pragma pack(1)` in moza.h. For `MainCtrl_FfbConstant` (604) the SDK reflects
`constant.enableAxis` as `{ int field0; int field1; int field2; }` (X, Y,
DirectionEnable respectively), so `FfbConstant.ToArguments()` decomposes the
packed `AxisBits` value into three separate scalars — the other FFB commands
(`FfbRamp`/`FfbPeriodic`/`FfbCondition`) keep their single `uint8_t enableAxis`
per the generated header.