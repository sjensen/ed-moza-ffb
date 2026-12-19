# THIRD-PARTY COMPONENTS

This repository is MIT-licensed (see `LICENSE`) **except** where a file or
directory states otherwise. Every third-party component is listed here with its
license, copyright holder and upstream source. Where a component's own `LICENSE`
file is present in-tree, that file governs.

Nothing in this repository is linked, compiled, or shipped into the
`ED-MOZA FFB Bridge` binaries from any of the reference sources below. They are
vendored as **reference material only**.

## Reference sources (vendored verbatim, unmodified)

| Path | Files | License | Copyright | Upstream |
|---|---|---|---|---|
| `proto/community/EDForceFeedback/` | 80 | MIT | © 2019 bobhelander | github.com/bobhelander/EDForceFeedback |
| `proto/community/EDHaptics/` | 2 (`LICENSE`, `README.md` only — no code vendored) | MIT | © 2026 Lunch | github.com/LunchAndVR/EDHaptics |
| `proto/community/tux-ffb/` | 100 | **GPL-3.0-only** | © Max Roberts | github.com/robertswillmax/tux-ffb |

Each directory keeps its upstream `LICENSE` and `README`. They are unmodified
copies, pulled for architecture and protocol research.

### ⚠️ GPL-3.0 scope statement — `proto/community/tux-ffb/`

`tux-ffb` is licensed **GPL-3.0-only** and that license applies **to that
directory only**. It is not covered by this project's MIT license and it is not
part of the `ED-MOZA FFB Bridge` work.

- **No code from it is copied, adapted, linked, or compiled into this project.**
  The production implementation is C#/.NET and shares no source with it.
- It is included as an unmodified, separately-licensed reference tree (mere
  aggregation). Its files remain under GPL-3.0 with their own `LICENSE` intact.
- **If you fork or redistribute this repository, you must keep that directory's
  GPL-3.0 terms intact or remove the directory.** Do not merge its code into a
  differently-licensed product.

## Prototypes (first-party, MIT)

| Path | License | Notes |
|---|---|---|
| `proto/python-m1/` (`edjournal`, `config`, `edmoza_status`) | MIT | Written for this project (M1 cards). Copyright held by the project. |

## Vendor SDK (proprietary — NOT redistributed)

| Component | License | Notes |
|---|---|---|
| MOZA Flight SDK (`MOZA_SDK.dll`, v1.0.0.6) | Proprietary — MOZA Racing / Shenzhen GUDASEN | Not in this repo, not fetched by the build. Provisioned on-disk by the end user via `scripts/provision_moza_sdk.py` from MOZA's official SDK page. |

See `NOTICE` for the vendor SDK obligations and `docs/moza-sdk-notes.md` for
provisioning facts.

## Explicitly excluded (not present in this repo)

- **FFB-Bridge (Rohsam)** — proprietary, deliberately not pulled.
- **MOZA Flight SDK documentation** — proprietary; not vendored, not quoted.

## Reporting a license problem

If you believe a file in this repository is mis-attributed or included without
permission, open an issue or use the private reporting channel in `SECURITY.md`.
It will be removed or corrected promptly.

## MinHook (BSD-2-Clause)
third_party/minhook — https://github.com/TsudaKageyu/minhook, Copyright (C) 2009-2017 Tsuda Kageyu.
Used by EdMoza.Tap to install the single PostEvent detour. BSD-2 text in third_party/minhook/LICENSE.txt.
