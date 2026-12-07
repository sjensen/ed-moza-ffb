# MOZA Flight SDK — Provisioning Notes

Facts and pointers about the proprietary **MOZA Flight SDK** and how the Bridge
obtains, verifies, and binds it. This file is the **only** MOZA-SDK-related file
the repository may hold: MOZA's SDK source, headers, generated code, and docs are
**never vendored into this repo** (they are proprietary; the SDK carries no
redistribution license). They live on-disk on the target machine and are resolved
by path at runtime.

> Keep this file to **facts + pointers**. If you find yourself pasting SDK source,
> headers, generated types, or long doc excerpts here, stop — point at the
> on-disk package instead and reference section/symbol names only.

## Purpose / licensing (pointer)

- The MOZA Flight SDK (`MOZA_SDK.dll`) drives MOZA flight force-feedback bases
  (AB6/AB9 and AS-era flight bases) — see `docs/PRD-ED-MOZA-FFB-Bridge.md` §6.2.
- It is **proprietary**: © MOZA Racing / Shenzhen GUDASEN, not covered by this
  project's MIT license. See `NOTICE`.
- This repo does **not** redistribute `MOZA_SDK.dll` or any SDK source/docs.
  Provisioning is the user's install-time action (performed once on the target
  machine).

## Where to get it (official download)

- MOZA's official SDK page: <https://mozaracing.com/pages/sdk> → **Flight SDK**
  (the English zip is named e.g. `MOZA_Flight_SDK_<version> - enUS.zip`).
- The PRD's provenance note also records the vendor's legacy release mirror
  (`http://image.gudsen.vip/as23repository/`) as an alternate source from the
  original inspection.

## Version facts (pointers into the on-disk package)

- **SDK version this bridge targets:** `1.0.0.6`.
  - `MOZA_SDK_VERSION_STRING` is declared in the on-disk package at
    `<variant>/include/moza/private/version.h`.
- **DeviceService requirement:** the SDK requires **DeviceService ≥ `1.1.0.0`**
  (SDK `README.md`; `CHANGELOG.md` notes SDK 1.0.0.5 added support for
  DeviceService `1.1.0.0` and later).
  - Runtime too-old detection: the adapter maps `MOZA_ERR_SERVICE_VERSION_MISMATCH`
    (`MozaErrno.ServiceVersionMismatch` = 2) in `src/EdMoza.Sdk/Native/MozaSdkBinding.cs`.
- **1.0.0.6 API/ABI rename (heads-up):** 1.0.0.6 renamed the AS-base types to
  `MOZA_DT_AS_FLIGHTBASE` / `moza::as::FlightBase` / `flightBase_type` and removed
  the old `…_WHEELBASE` names (no compatibility aliases). This breaks C++ source
  and C++ ABI compatibility where the renamed types cross binary boundaries; the
  C function ABI and C struct layouts are unchanged. The Bridge binds the **C API**
  (`Moza_*` symbols) and is unaffected by the C++ type rename, but a rebuild is
  required against matching headers/lib/DLL regardless.

## On-disk package layout (facts)

The extracted package is a tree rooted at `MOZA_SDK/` with four variants, one per
architecture/configuration — pick the one matching the app and do not mix:

```
MOZA_SDK/
├── README.md, docs/            # package readme + CHANGELOG, API ref, dev guide, command guide
├── examples/                   # shared C / C++ example sources
├── x64-release/  x64-debug/  x86-release/  x86-debug/
│   ├── bin/MOZA_SDK.dll        # runtime library (what the Bridge loads)
│   ├── include/moza/           # public headers (C moza.h, C++ moza.hpp, AS generated)
│   ├── lib/MOZA_SDK.lib + cmake/   # link-time import lib + CMake package
│   └── tools/SdkDebugTool/ApiDebugTool.exe   # device/parameter/command inspector
```

- CMake consumers set `MOZA_SDK_DIR` to `<variant>/lib/cmake/MOZA_SDK` then
  `find_package(MOZA_SDK CONFIG REQUIRED)`.
- `ApiDebugTool.exe` (SdkDebugTool) validates commands/parameters during
  integration — the SDK's own docs recommend validating with it before wiring a
  command into production code.

## How the Bridge binds it (integration point)

`src/EdMoza.Sdk/Native/MozaSdkBinding.cs` resolves `MOZA_SDK` (→ `MOZA_SDK.dll` on
Windows, `libMOZA_SDK.so` on Unix) **by path at runtime**, never from a repo copy,
in this order:

1. `MOZA_SDK_LIB` environment override — an **absolute path to the library file**
   (`…/x64-release/bin/MOZA_SDK.dll`). This is how an install pins the on-disk DLL.
2. The platform-loadable name on the loader search path.

When nothing resolves, `MozaSdkDll.Loaded` is `false` and calls throw a clear
`IOException` (the zero-hardware harness path never touches it). The adapter's
P/Invoke marshaling is covered by `src/EdMoza.Sdk.Tests/MozaSdkDllInteropTests.cs`
against a Linux stubs shim.

## Provisioning step (the install-time story)

Use the setup script — `scripts/provision_moza_sdk.py`:

```
python3 scripts/provision_moza_sdk.py check          # SDK presence + DeviceService version + action
python3 scripts/provision_moza_sdk.py install        # extract/verify on-disk zip; prints MOZA_SDK_LIB
python3 scripts/provision_moza_sdk.py self-check     # launch ApiDebugTool.exe once (Windows)
```

It:

- **(a)** checks for an on-disk SDK root (e.g. `%USERPROFILE%\Documents\MOZA_SDK_1.0.0.6\`)
  or a MOZA Cockpit-installed DeviceService;
- **(b)** if absent, extracts the on-machine `MOZA_SDK_1.0.0.6_en.zip` when
  present, or points you at the official download above, then verifies
  `<variant>/bin/MOZA_SDK.dll` + the on-disk `version.h`; and
- **(c)** reads the installed DeviceService version (recorded by MOZA Cockpit in
  `installerResources/deviceservice/<version>bin.txt` under the install dir) and
  flags an update if `< 1.1.0.0`;
- **(d)** optionally launches the packaged `ApiDebugTool.exe` self-check.

It is stdlib-only Python, runs on the operator's Windows box or a dev Linux box,
writes **only** to the on-disk SDK root (never inside the git checkout), and is
regression-tested by `scripts/test_provision_moza_sdk.py`.

## Operator machine (2026-09-27) — status

- SDK zip parked and **provisioned** at
  `C:\Users\<user>\Documents\MOZA_SDK_1.0.0.6\` (extracted, verified 1.0.0.6).
- **DeviceService is `1.0.6.11`** (detected via
  `C:\Program Files (x86)\MOZA Cockpit\installerResources\deviceservice\1.0.6.11bin.txt`),
  which is **below** the SDK's `≥ 1.1.0.0` requirement → **update DeviceService /
  MOZA Cockpit** before running the FFB hardware path.

---

# MOZA Flight SDK — Integration Notes (ed-moza-ffb)

**Source:** Composite of the MOZA Flight SDK 1.0.0.6 (device API docs, public headers) and the
official MOZA SDK page (mozaracing.com/pages/sdk). These are **our own notes** (facts + pointers),
NOT vendored MOZA documentation.

## Where the SDK lives

- **On-machine SDK zip (extracted):** `C:\Users\<user>\Documents\MOZA_SDK_1.0.0.6\MOZA_SDK_1.0.0.6_en.zip`
  (104 MB, v1.0.0.6, includes `bin/`, `include/`, `lib/`, `examples/`, `docs/`, `tools/SdkDebugTool/`)
- **Official download (for anyone external to install):** `https://mozaracing.com/pages/sdk`
  → Flight SDK download (and `image.gudsen.vip/as23repository/MOZA_Flight_SDK_1.0.0.4 - enUS.zip`)
- Requires **MOZA Device Service 1.1.0.0+** (installed DeviceService ~1.0.6.11 — may need update)

## SDK version / API-ABI migration (read before integrating)

SDK **1.0.0.6** renamed AS flight-base types: use `MOZA_DT_AS_FLIGHTBASE`, `moza::as::FlightBase`,
`moza::as::flightBase_type`. Old names are gone; C++ type-based interfaces are ABI-incompatible.
The **C function ABI and C structure layouts are unchanged.** Rebuild the app + link against this
package's matching headers/DLL (do not reuse pre-migration `device_as.hpp`). Fix applies to
`config/schema.py` era docs that referenced old names.

## FFB effect types (registered via MainCtrl_FfbNewEffect / 603; index range 1–80)

| Value | Effect type |
|---|---|
| 0 | None |
| 1 | Constant Force |
| 2 | Ramp |
| 3 | Square |
| 4 | Sine |
| 5 | Triangle |
| 6 | Sawtooth Up |
| 7 | Sawtooth Down |
| 8 | Spring |
| 9 | Damper |
| 10 | Inertia |
| 11 | Friction |

These **exactly match** this repo's `config/schema.py` effect vocabulary.

## Command family (MainCtrl_Ffb*)

| Purpose | Command id |
|---|---|
| NewEffect (type, index) | 603 |
| Constant | 604 |
| Ramp | 605 |
| Periodic | 606 |
| Condition | 607 |
| Envelope | 608 |
| EffectOperation (start/stop/free) | 609 |
| FfbControl (global) | 610 |
| `Main_CtrlFfbEnable` (param) | 312 |

**FfbControl values:** 0 = stop calc (keep state), 1 = start calc, 2 = reset+free all effects,
3 = stop all effects.

**Proposed registration flow:** init SDK → enumerate devices → open AS flight base →
check `Main_CtrlFfbEnable` (`0` = don't run real-time FFB) → `FfbControl(2)` (reset) →
`FfbControl(1)` (start) → `NewEffect(type,index)` per effect → periodic parameter updates
(`Constant`/`Periodic`/`Condition`/`Envelope` by logical effect) → `FfbControl(3)` on exit / device
change / `Main_CtrlFfbEnable`→disable.

**Per-command fields (typical):**
- Constant 604: `effectBlockIndex, magnitude(int16), duration(ms,uint16), enableAxis(X/Y/DirEnable bit/struct), directionX, directionY`
- Ramp 605: `effectBlockIndex, startLevel, endLevel, duration, enableAxis, directionX, directionY`
- Periodic 606: `effectBlockIndex, magnitude, offset, phase, period, duration, enableAxis, directionX, directionY`
- Condition 607: `effectBlockIndex, parameterBlockOffset, centerPointOffset, positiveCoefficient, negativeCoefficient, positiveSaturation, negativeSaturation, deadBand, duration, enableAxis, directionX, directionY`
  (spring/damper/inertia/friction update these periodically; some also need `Main_DynamicConditionForceBind_Aileron`/`_Elevator`, params 360/363)
- Envelope 608: `effectBlockIndex, attackLevel, fadeLevel, attackTime, fadeTime`
- EffectOperation 609: `effectBlockIndex, operation` (0=stop, 1=start, 2=free)

## API surfaces available

- **C++ typed:** `moza::as::FlightBase` (header `moza/device_as.hpp`), typed accessors `cmdMainCtrlFfbControl()` etc.
- **Raw C:** `moza/moza.h`, stable ABI — supports P/Invoke from the .NET Harness. Commands findable by
  name (`getCommandInfoByName("MainCtrl_FfbControl")`) and sendable as value lists.
- **This package ships C++ headers only** (the marketing page lists a C# binding, but it is not in
  this zip). Use the C API from the .NET Harness.

## ED→MOZA design posture (from t_c58e1c60)

ED has **no native MOZA telemetry-FFB support** (generic-axis only via Cockpit). Our `ed-moza-ffb`
bridge + this SDK is the required path for ED FFB. The **direct-SDK output binding is TBD until the
stick arrives** (feel test); all translation math / effects vocabulary / replay harness are
headless-verifiable now. See `docs/STATE-EFFECT-DESIGN.md` + `docs/FLIGHT-STATE-HAPTIC-REFERENCE.md`.