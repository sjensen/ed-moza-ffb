# ED-MOZA FFB — User Manual

**Covers v1.1.0** *(first real release)*

ED-MOZA FFB is a force-feedback bridge that turns **Elite Dangerous** telemetry into real
stick forces on a **MOZA flight base**. Elite Dangerous ships with no native force feedback;
this application watches the journal and `Status.json` files the game writes continuously,
translates game events into effect commands, and drives a MOZA base through MOZA's public
Flight SDK.

This is the complete end-user guide. If you are building or contributing to the code, see
`docs/IMPLEMENT-AND-RUN.md` instead.

> **Not affiliated with or endorsed by Frontier Developments plc or MOZA Racing.** Elite
> Dangerous is a trademark of Frontier Developments plc; MOZA is a trademark of Shenzhen Gudsen
> Technology Co., Ltd. This is an independent, community-made tool.

Every control, value and behaviour described here exists in v1.1.0. Where a default is quoted,
it is the value the application ships with (from `ViewModels/Config.cs`); you can change it and
it will persist.

---

## 1. What this is, and what it is not

### 1.1 What it is

A userspace bridge that runs next to Elite Dangerous and MOZA Cockpit. It reads the game's own
telemetry files, turns game events into directional stick forces, and sends those forces to the
base over the MOZA Flight SDK. Because it needs no game integration, the moment the engine is
running and Elite Dangerous is flying, forces arrive with no further setup.

It reads two sources:

- **Journal** (`Journal.<timestamp>.log`) — one-shot *events*: FSD charge, jumps, hull damage,
  overheating, docking, hardpoint/gear deploy, cargo scoop, SRV launch/dock, liftoff/touchdown,
  and more.
- **`Status.json`** — the continuous `Flags` bitfield that drives *status-flag* transitions and
  the *thrust* voice.

### 1.2 What hardware it supports

Supported and actively driven:

- **MOZA AB6** flight base
- **MOZA AB9** flight base

Detected and reported in Diagnostics, but not required to be fully driven:

- **AY90 / AY210** yoke bases *(per the product requirements, the app MAY detect and report but
  is not required to fully drive yoke bases; fly AB6/AB9 for full force feedback)*.

A MOZA base must be connected over USB and powered, with **MOZA Cockpit** installed and running
(see §2). The app talks to the base through MOZA's `MOZA_SDK.dll` (bundled in the package).

### 1.3 What it is NOT

- **Not a MOZA replacement.** It does not configure MOZA Cockpit, does not change your base
  firmware, and does not manage MOZA's own built-in ED effects except through the *take-over*
  toggles described in §6.3. MOZA Cockpit stays installed and running.
- **No Elite Dangerous config needed.** There is no in-game FFB setting, no ED profile to load,
  and no ED "telemetry" option to enable. The app reads the journal and `Status.json` the game
  already writes into `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`.
- **Not a telemetry/virtual-cockpit tool.** It only *reads* game files and *writes* FFB. It
  needs no EDMC, EDDI, or any third-party companion — see §12.
- **Not an FFB-replacement tuner for other games.** It is written for Elite Dangerous' journal
   events. Other games are out of scope (see §12).

---

## 2. Requirements & install

### 2.1 What you need

| Layer | Requirement |
|-------|-------------|
| Hardware | MOZA flight base (AB6/AB9) on USB, powered on |
| Software | **MOZA Cockpit** installed **and running** (runs the background MOZA DeviceService that ED-MOZA talks to) |
| Game | Elite Dangerous (Odyssey), **launched at least once** so it has written a journal |
| OS | Windows |

### 2.2 Get the build (GitHub Releases)

ED-MOZA FFB ships from the project's GitHub **Releases** page:

- **`github.com/sjensen/ed-moza-ffb/releases/latest`**

Download **`EDMoza-<version>.zip`** and its sibling **`EDMoza-<version>.sha256`** from the
release assets.

**Verify the download** (recommended before running anything): on Windows, check the zip against
the published digest—

```
certutil -hashfile EDMoza-<version>.zip SHA256
```

Compare the printed hash to the contents of `EDMoza-<version>.sha256` (or to the `Checksum:` line
in the release notes). If they differ, the archive is corrupt or tampered with — do not run it.

> The in-app installer (see §11) performs the **same SHA-256 verification automatically** and
> **refuses to install a zip whose digest does not match** the published checksum. That is a
> feature, not a bug: no unverified archive is ever unpacked.

**Extract and run:** unzip to a folder of your choice and run the GUI executable inside
(`gui\EdMoza.AvaloniaUI.exe`). The app writes its configuration **relative to itself** (its own
folder), so keep the extracted folder somewhere you can find it again and can write to.

> If the release assets are not published yet when you read this, the asset names above are the
> exact contract the app's installer expects (`EDMoza-<version>.zip` plus a `.sha256` or release-
> body `Checksum:` digest) — nothing else.

### 2.3 Where files land

- **The app itself**: the folder you unzipped (`gui\` holds the GUI exe + bundled `MOZA_SDK.dll`,
  `cli\` holds the optional command-line tools).
- **Your configuration and logs**: written next to the app itself and, for the auto-updater, under
  `%LOCALAPPDATA%\EDMozaBridge\` (see §11). The full list is in §13.
- **Your tuning is preserved across in-app updates.** An update deliberately copies your saved
  config into the new build rather than resetting it.

### 2.4 Uninstall / rollback

- **Uninstall**: delete the folder you unzipped (and any `edmoza-live-*` build folders created by
  the auto-updater, §11) and the desktop shortcut if you made one. Any config you saved next to
  the app goes with it.
- **Rollback**: keep the previous build's folder; launch its `gui\EdMoza.AvaloniaUI.exe` directly.
  The auto-updater (see §11) installs into a **fresh** `edmoza-live-<timestamp>` directory and
  never overwrites an older build, so a previous build stays runnable.
- **Guardrail**: the app refuses to install an update **while the engine is running** — stop the
  bridge first (see §9/§11 for the exact behaviour). This prevents the live FFB writer being
  replaced mid-session.

### 2.5 Launching

- **Recommended**: unpack, then double-click `gui\EdMoza.AvaloniaUI.exe` (or the update flow's
  desktop shortcut / launch path, which resolves the newest `edmoza-live-*` build).
- **Direct**: run `<your folder>\gui\EdMoza.AvaloniaUI.exe`.
- **CLI tools** (optional, power users): `cli\EdMoza.Sdk.exe` for firing/test commands and
  `cli\EdMoza.Harness.exe` for diagnostics (including `memscan` to re-verify the runtime memory
  offset after a game update).
- **Source / developer install** (`dotnet publish`): see `docs/IMPLEMENT-AND-RUN.md`.

First thing: make sure **MOZA Cockpit is running before launching the app**, or it cannot open
the base.

---

## 3. First run — the exact launch order

The order matters. ED-MOZA watches two things coming up in sequence, and the connection status
(bottom of the main window) tells you exactly where the chain is broken.

1. **MOZA Cockpit running**, showing your base connected.
2. **ED-MOZA FFB** — launch it, press **Start** in the toolbar.
3. **Elite Dangerous** — launch the game, get into a ship.

Forces arrive immediately. There is no in-game FFB setting and no MOZA ED profile to load.

### 3.1 Reading the connection status indicator

The main-window toolbar has a colour dot plus a status readout (`ConnectionStatusText`):

- **RED** — not connected. Exactly which reason is in the text:
  - `not connected — waiting for Elite Dangerous` — Cockpit and app are up, but the game isn't
    running yet.
  - `not connected — MOZA Cockpit not running; start it then press Start` — neither the game nor
    Cockpit can feed it; start Cockpit first.
  - `Elite Dangerous running — waiting for journal (telemetry not found)` — ED is up but its
    telemetry folder has no live journal yet; ED hasn't written one on this account (see §12 FAQ
    for the exact fix).
  - `stopped — …` — you pressed Stop, which deliberately latches auto-connect off until you press
    **Start** again.
- **AMBER** — Elite Dangerous detected, connecting:
  - `Elite Dangerous detected — starting engine…` — engine is auto-starting.
  - `engine started — FFB write path pending…` — engine is up but the base write path isn't live
    yet; the write-path recovery supervisor keeps retrying.
- **GREEN** — `connected — engine started` — engine and the FFB write path are both live.

### 3.2 What failure looks like at each step

**Step 1 fails — Cockpit not running / no base found.** The status text reads
`not connected — MOZA Cockpit not running`. In Diagnostics, **Device state** shows
`Disconnected` and **MOZA Cockpit** shows it's not running. Fix: start MOZA Cockpit, confirm it
sees the base, then press **Start**.

**Step 2 fails — app can't start the engine.** Start is blocked if the configuration is invalid.
A red validation banner appears across the bottom of the window (`!` plus the message), and the
status bar reads `Start blocked by invalid configuration`. The banner names the exact field (for
example a Telemetry Directory error or a Log File error). Fix each named field, then press
**Start** again. If starting itself fails, the banner reads `Start failed` and the error is also
written to the log.

**Step 3 fails — no journal yet.** If Elite Dangerous has never run on this Windows account, the
telemetry folder doesn't exist. The status text reads
`Elite Dangerous running — waiting for journal (telemetry not found)`. Fix: launch Elite
Dangerous once, reach the main menu (it writes a journal immediately), then it works.

---

## 4. The main window

The window has a toolbar (top), a tab control (`Configure`, `Voices & FFB`, `Diagnostics`), a
config banner, and a bottom status/error area.

### 4.1 Toolbar buttons

| Button | What it does |
|--------|--------------|
| **Start** | Validates + persists the current config, then starts the in-process FFB engine and attaches the FFB write path. On success Stop becomes available. |
| **Stop** | Stops the engine and releases the FFB write path. Also latches auto-connect off until you press Start again or relaunch. |
| **Save** | Persists the current configuration to disk. **Saving is persistence only** — edits already take effect live (see §4.3). |
| **Load** | Loads a configuration from disk, replacing the current one. |
| **Reset** | Discards current edits and restores the saved/default configuration. |
| **Export** | Opens a native **Save** dialog (`config.export.json`) and writes the current configuration to a file you choose — for backups or sharing. |
| **Import** | Opens a native **Open** dialog and reads a configuration file back in. If it's a legacy "all-MOZA-on" config it migrates to safe defaults (all MOZA take-over toggles **off**) with a note. Imported config is live-applied to a running engine. |

### 4.2 Load / Save / Reset semantics — the key to not losing work

- **Load** replaces everything with disk state.
- **Save** writes the current editing state to disk. It does **not** need to be pressed for your
  edits to be felt — see live-apply below.
- **Reset** throws away unsaved changes and returns to what is saved.

### 4.3 Saved vs unsaved, applied vs persisted

This is the single most important concept in the app. The **config banner** (top of the Configure
tab) reads, e.g.:

```
Config: <name> · ● saved · applied to engine (live)
```

The three states shown are:

- **`● saved` / `● unsaved changes`** — whether your current edits have been written to disk.
  This is a *persistence* label only.
- **`engine stopped — will apply on start`** — the engine isn't running; the current config will
  apply when you press **Start**.
- **`applying live…` / `applied to engine (live)`** — with the engine running, the app watches the
  config (a 500 ms change poll) and pushes edits to the running engine **immediately, without
  pressing Save**. So you can drag a magnitude and feel it in the stick right away.

**In short:** editing is live; **Save** is only for persistence; **Start** validates and applies
the editor's exact config.

### 4.4 Bottom status / error strip

- **Red strip + `!` banner**: only appears when there is an active error message (e.g. a Start
  failure or invalid config field). When the config is clean, neither is shown — no phantom red
  bar.
- **`StatusBarText`** (toolbar): context line such as `Engine stopped`, `Configuration imported!`,
  or `Start failed`.

---

## 5. Configure pane

This tab holds the connection / system settings. It is split into these sections, top to bottom
(exactly as they appear):

### 5.1 Profiles

Save, switch and delete **named configuration presets** (combat, exploration, VR, …).

- **Active profile** — the profile currently in effect; restored on the next launch.
- **Profile dropdown + `Load`** — load a selected saved profile. With the engine running this is
  **live-applied** (no full restart needed).
- **Delete** — remove the selected profile.
- **`New profile name (Save-as)` + `Save as new profile`** — save the current config under a
  name; doing so also makes it the active profile.
- **ProfileStatusText** (amber) — result of the last profile action (e.g. `Loaded profile 'X'.`).

### 5.2 Telemetry Directory

**Directory where telemetry data is saved.** Default:
`%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`. This is where the app reads
`Journal*.log` and `Status.json`. Use **Browse...** to pick a folder (a native folder picker).
Change it only if you redirected ED's data folder (e.g. a custom `Saved Games` location). If the
path is bad, a red `TelemetryDirError` appears and Start is blocked.

### 5.3 Memory Telemetry

Reads continuous motion (pitch/roll/yaw/speed) from the game process. Enabled by default.

- **Enabled** — `Read motion from process memory`. Default **on** in production.
- **Process Name** — the ED executable the reader attaches to. Default `EliteDangerous64`.
- **Sample Rate (Hz — 1..200)** — per-tick read rate. Default **30**.
- **ED Game Version** — the game build the offsets are for (offsets are version-specific). Leave
  empty to use the default offset source.
- **Offset Source** — which community offset table to read. Default `wagnard-xml`.
- **Survivor Bases (optional, hex, comma-separated)** — an operator-only narrowing feed (`memscan
  --bases`). Leave empty to re-scan. Most users never touch this.

### 5.4 Engine Settings

Timing knobs for how the effect engine batches and drives effects.

- **Continuous** — continuous-update interval in ms (1..1000). Default **20**.
- **Burst Coalesce** — how long a burst of signals is coalesced into one write, ms (10..1000).
  Default **50**.
- **Max Continuous** — cap on continuous effect length, ms (0..1000). Default **0** (no cap).
- **Index Start** — first effect-block index used, 1..1000. Default **1**.
- **Index End** — last effect-block index used, 1..1000. Default **80** (the SDK's effect-block
  index space is valid 1–80).

### 5.5 Device Settings

- **Preferred Device Name** — leave empty for auto-detection, or pin a specific base by name.
  Default **empty** (auto-detect).
- **Auto Reconnect Min (ms)** — shortest wait before re-attaching the base after a drop. Default
  **1000 ms**.
- **Auto Reconnect Max (ms)** — longest wait; the reconnect back-off moves between Min and Max.
  Default **5000 ms**.
- **FFB Enable Parameter** — the SDK parameter that gates real-time FFB. Default
  `Main_CtrlFfbEnable`. The engine will **not** enter real-time FFB updates while this parameter
  reads `0`.

### 5.6 Logging Settings

- **Log File Path** — the durable bridge log (default `%LOCALAPPDATA%\EDMozaBridge\bridge.log`).
  **Browse...** opens a save-style picker (choose folder and filename) so mistakes are
  impossible. A red `LogFileError` appears if the path is invalid.
- **Level** — `debug / info / warn / error`. Default **`warn`** (the quiet default).
  - Causes and signals (the `evt:` / `→` content that matters for support) are written at **every**
    level.
  - Raising to `info` or `debug` adds lifecycle/attach detail and the per-sample telemetry — deep
    diagnostics on demand.
- **Max Bytes** — when the active log reaches this size it is rotated (1,024 .. 10,485,760).
  Default **1,048,576** (1 MB).
- **Backup Count** — how many rotated `.1/.2/.3…` siblings to keep (0..10). Default **3**.
- **`Trace every FFB command to adapter-trace.log`** — *(new in this build)* — a checkbox, **off
  by default**, that writes every successful `-> OK` send line to `adapter-trace.log`.
  - **Off by default** — the default keeps `adapter-trace.log` down to only `-> FAIL` lines, so
    write failures are always visible but the file stays small.
  - **`-> FAIL` lines are ALWAYS written**, whether or not this box is ticked.
  - **Use for audit sessions only.** The resulting file is large: turning this on grows it fast,
    and `adapter-trace.log` has **no rotation cap** (unlike `bridge.log`).
  - **File location**: `%LOCALAPPDATA%\EDMozaBridge\adapter-trace.log`.
  - Tip: raise **Level** to `debug` at the same time for a full command+result audit.

### 5.7 Save Configuration

The `Save Configuration` button persists the current config to disk (same effect as the toolbar
**Save**, but scoped to the Configure tab). See §4.3 — this is persistence only; edits are already
applied live when the engine runs.

---

## 6. Voices & FFB pane

This tab holds everything about *what fires and how hard*. It is organised into five sections.

### 6.1 Master Gain

**Overall output gain (0.0 — 10.0)**, default **1.0**, with handy **-0.1 / +0.1** buttons and a
live readout. It scales *everything*. If the whole rig is too strong/weak, change this first; it
is the fastest global control.

### 6.2 MOZA ED Events — the 8 "take over from MOZA" toggles

MOZA Cockpit fires 8 predefined Elite Dangerous events natively. Our engine knows the recipes
that cover the same in-game moments, so by default there is a choice about who fires each one:

- **Each toggle ON = our engine takes that event over from MOZA** and fires its own recipe; you
  must then **disable that event in MOZA Cockpit**.
- **Each toggle OFF (default before your first session is ON)** — on a fresh default config all
  eight are **on** (take-over by default): FSD Startup, Hyperspace Jump, FSD Shutdown, Orbital
  Cruise, Ship Landing Gear Motion, Overheat Warning, System Shutdown, Weapon Hardpoint
  Deployment.

> ⚠️ **DANGER**: do **not** leave MOZA Cockpit enabled **and** this take-over toggle ON for the
> same event — both would fire at once (double/runaway FFB). Take-over = enable here **and**
> disable in Cockpit.

These are enable/strength toggles only — MOZA has no per-event strength sliders, so neither do
we.

### 6.3 Thrust Vectors

The **360° surge+sway thrust voice** — two independent axis forces from the game's acceleration:

- **Y = surge** (forward/back acceleration), **X = sway** (lateral acceleration). The stick leans
  opposite the ship's net acceleration.
- **Enabled** — `Apply thrust force to the stick` (default on).
- **Enable X (sway/lateral)** and **Enable Y (surge/fwd-back)** — silence either axis on the wire
  (default both on).
- **Curve / alpha** — the root curve shape. Default **0.5** (sub-linear: 1 G thrust feels
  lighter, boost relatively harder). `1.0` = linear; higher = punchier (stays light until high G).
- **Max G (force ceiling)** — the G at which the stick maps to full force. Default **4.0** (boost
  reads ~4 G, full 1 G thrust reads ~0.42 of full force).
- **Surge Gain (Y)** — longitudinal lightening, default **1.0**. **Sway Gain (X)** — lateral
  lightening, default **0.6** (keeps sway softer than surge; raise to add lateral feel).
- **SRV Surge Scale** — SRV-only dampening of the Y/surge axis, default **0.6**. **SRV Sway Scale
  (X)** — SRV-only X/sway dampening, default **0.6**. These apply **only while driving an SRV**;
  ship/supercruise are untouched.
- **FSD Thrust Scale** — the FSD/supercruise thrust-vector gain, default **0.6** (reduced from
  full). Applies only in in-system supercruise; hyperspace FSDJump and normal space stay full.
- **Channel / Axis** — the mapping channel and axis (default `Surge` / `both`).
- **Threshold** (default 0.15), **Scale** (0.35), **Max Force** (0.65), **Damping** (0.6),
  **Attack (ms)** (120), **Decay (ms)** (350) — the force-conditioning curve for the thrust
  voice: how sensitive, how strong at ceiling, how fast it ramps in and out.

### 6.4 Configured Actions — the four layers

This large section is grouped into four layers.

**PRIMITIVES (read-only reference)** — the 11 SDK force-path primitives available to build
voices: `constant, ramp, square, sine, triangle, sawtoothUp, sawtoothDown, spring, damper,
inertia, friction`. Reference only; not editable here.

**VOICES** — the named voice library. A **voice** is a named, reusable gesture — e.g. "FSD
charge buzz" — built from primitives and layered/composed (see §6.5). Each voice row shows
**Name / Id / Composition / Test Timing**, with buttons:

- **▶ Test** — fire this whole named voice on the rig now (no ED needed).
- **Edit** — open the voice timeline editor.
- **Delete** — delete the voice everywhere; events and status flags bound to it fall back to
  their flat effect.
- **`+ Add New Voice`** — create a new blank voice (no default steps) and open it in the editor.

**STATUS FLAGS** — per-`Status.json`-flag transitions. Each row: **Enabled** (left checkbox),
**Status Flag**, **Edge** (`Set` / `Cleared` / `Both` — which transition fires it), then the effect
parameters and a **Voice** bind. Enabled flags pre-empt the matching EVENTS row. All flags are
off by default.

**EVENTS** — one row per configured journal event. Each row exposes every parameter as an
aligned editable column:

| Column | Meaning / range |
|--------|-----------------|
| **Enabled** | left checkbox; disabled rows are greyed and sorted below enabled ones |
| **Action** | the logical effect name — the id bound to a diagnostics signal (e.g. `SrvTurret:On`). Edit to match a signal. |
| **Type** | SDK primitive (sine/ramp/…) **or** a whole named voice (`voice: <id>`). Choosing a voice binds that voice to this event (same as the Voice column). |
| **Mag** | magnitude 0..1, step 0.05 |
| **Dur(ms)** | duration 0..65535, step 10 |
| **Axis** | `x` / `y` / `both` |
| **DirX / DirY** | direction −100..100, step 1 |
| **AtkLvl / FadeLvl** | attack/fade start levels 0..1 |
| **AtkMs / FadeMs** | attack/fade times 0..65535 |
| **▶ Test** | fire the row's current voice/effect on the rig now (engine must be stopped) |
| **Remove** | delete this action row |
| **Voice** | bind a named voice to this journal event instead of the flat effect; `(none)` = no binding. Applies live with no rebuild. |

**`Add Effect`** adds a new event row.

### 6.5 The track / step composition model

A **named voice** is one or more parallel **tracks** played as one labelled gesture; within a
track is a **sequence** of timed primitives. Three composition rules:

- **Sequence** — multiple steps in one track, played one after another.
- **Layered** — multiple tracks, each on its own effect block, started together.
- **Pause** — a `mag:0` constant step that holds that block silent for its `dur_ms`.

The **voice editor** (opened by **Edit** on a voice, or by **+ Add New Voice**) shows:

- **Id / Name** (editable), a **`+ Track`** button, and a monospace readable timeline preview.
- Per track: **`+ Step`** (append a step), **Remove Track**.
- Per step (a grid of `*,120,130,130,*,130,130,130,80`):
  - **Step Type** — primitive (same list as PRIMITIVES).
  - **Mag** (0..1), **Dur(ms)** (0..65535), **Period(ms)** (0..65535).
  - **Axis** (`x`/`y`/`both`).
  - **DirX** — lateral ThrustVector corner, SDK units: **0, 9000 (LEFT), 27000 (RIGHT)**.
  - **DirY** — forward/back corner: **0 (FWD), 18000 (BACK)**.
  - **Phase** (0..36000).
  - **Remove** — delete the step.
- The editor header buttons: **Test** (feel the *edited* voice as it currently sits, before
  saving — engine stopped), **Save** (commit the edit into the config and persist to disk; the
  running engine picks it up live with no rebuild), **Cancel** (close discarding unsaved edits),
  **— Back to list**.

### 6.6 What a change does in game (live apply)

Everything here writes straight into the shared config. With the engine running, the config-change
poll applies it **live** (see §4.3) — tune a magnitude, or bind a voice to an event, and the next
time that moment happens in game you feel the new value. No Save, no rebuild, no restart. Save is
only to persist across sessions.

### 6.7 Docking cues — the station's answer

Two named voices answer a docking request, and a fresh config ships with them already bound:

- **`docking_confirmed` — the "good buzz".** One clean pulse (sine, 0.10, 280 ms, ~18 Hz,
  centred on Y) when the station **grants** the request (`DockingGranted`).
- **`docking_rejected` — the "double buzz".** Two identical pulses with a real gap between them
  (square, 0.10, 140 ms / 90 ms pause / 140 ms) when the station **refuses** (`DockingDenied`).

They are deliberately distinguishable by **rhythm**, not loudness: one buzz = you're in, two
buzzes = you're not. Both are ordinary named voices — edit them in Voices & FFB like any other,
or re-bind them from the `DockingGranted` / `DockingDenied` rows (**Voice** column). Tune them
without a rebuild: the engine picks up the change live.

### 6.8 Weapon haptics — ON by default

Weapon haptics ship **enabled** as of v1.2.0 (`weapons.enabled` is `true` in a fresh config, and
a carried-forward config is upgraded to it on load). Weapons fire through the tap — a small
proxy DLL that reads Elite's audio events — so the feel is per-shot rather than per-button.

- **The tap is a separate, optional install.** Without it the app still starts normally and the
  weapon runtime simply waits for `%LOCALAPPDATA%\EDMozaTap\tap.log` to appear; nothing else
  changes, and no errors are raised. Install the tap from the package's `tap\` folder (or the
  tap bundle) and restart Elite to arm it.
- **Turn it off** in Configure → Weapon Haptics (`enabled`), or delete the tap DLL — per the
  PRD the core bridge works byte-identically with the tap absent.
- **Diagnostics** shows the weapon runtime state and its counters; the running process having
  `EdMoza.Weapons.dll` loaded is the proof the feature is live.

---

## 7. Diagnostics pane

This tab answers "is my chain healthy and what did the app just do?" It is organised as a
scrolling status area (top) and a resizable live-log pane (bottom, drag the splitter).

### 7.1 The headline strip — the three numbers you glance at

- **ENGINE** — current engine state (running/stopped).
- **SIGNALS FIRED** — running total of effect signals the engine has fired this session.
- **LATENCY** — the live write/update latency readout.

### 7.2 Build identity

**VERSION**, **BUILD ID**, **BUILT**, and **MOZA_SDK.dll** version. Read from the deployed
package at startup (never a hardcoded constant). When you report a problem, quote the VERSION and
BUILD ID — this is what makes the exact build knowable when several are installed.

### 7.3 System Status, Memory, Mode, Connection, Engine Health

- **System Status** — overall status line plus an italic detail line.
- **Memory Telemetry** — the memory-read path, broken out: **State rung**, **Source**, **Signals
  counted**, and an italic detail line. When the tracker has narrowed to a single candidate, a
  **Locked Struct (live)** panel appears with the per-candidate `Speed/Pitch/Roll/Yaw` table and
  the correlated journal game state — this is how the operator watches which struct's fields
  follow the stick.
- **Mode** — which vehicle the live reader is bound to: **Ship** (the honest default) or **SRV**
  (flips the moment the journal mode is SRV).
- **Connection** — **Device state** (e.g. `Disconnected`), **MOZA Cockpit** presence, and **Last
  update** time.
- **Engine Health** — **Engine feedback state** and **Engine diagnostics** detail.

### 7.4 Live values vs live logs

- **Live Values** (always-on strip, right under build identity) — the *current* raw values the
  engine reads (`Yaw/Pitch/Roll`, `Surge/Sway/Heave/Speed`). A red flag if these read garbage in
  flight. Before any sample arrives it shows a placeholder.
- **Live Logs** (lower pane) — the *event timeline*: every `cause → signal` and lifecycle line
  as formatted text.

### 7.5 The live log

The log pane has:

- **Filter** — `All` / `Events only` / `Fires only`.
- **Follow** — live tailing, **on by default**. Checked = pinned to the newest line; uncheck (or
  scroll up) to read history without being yanked down.
- A **legend**: `evt:` = actionable event, `→` = fired signal, `•` = lifecycle.

### 7.6 Signals fired, and how to read the log line format

A fired signal is the moment the engine turned an event into a command. Lines are written to both
this pane and `bridge.log` in the form
`[HH:mm:ss] evt: <Source> — <Detail>` / `[…] → <Source> — <Detail>` / `[…] • <Detail>`. `→` lines
with no matching release indicate a voice held running.

### 7.7 Update check and install

See §11.

### 7.8 The action buttons

- **Refresh Diagnostics** — force a diagnostics refresh.
- **Clear Logs** — clear the in-memory live-log entries (does not delete `bridge.log`).
- **Save Diagnostics** — writes an indented JSON snapshot (`diagnostics.json` in the current
  working directory) containing `statusText`, `deviceState`, `engineState`, `lastUpdateTime`,
  `engineDiagnostics`, `memoryStatus`, `memoryStateRung`, `memorySource`, `memorySignals`. Send
  this file with a support request.

---

## 8. Tuning feel — symptom → control

Tune cold: engine **stopped**, then use **▶ Test** on a dead stick so it never fights the game.
Tune hot: engine running, edit live and feel it in-game.

| Symptom | Control |
|---------|---------|
| **Everything too strong / too weak** | **Master Gain** (§6.1) — global scale, fastest fix. |
| **One specific moment too strong** | That event's **Mag** (§6.4 EVENTS), or the voice's step **Mag** (§6.5) if it binds a named voice. |
| **FSD/supercruise pull too light or too heavy** | **FSD Thrust Scale** (§6.3) — 0 = no supercruise pull, 1.0 = full; default 0.6. |
| **Sway too strong on the lateral axis** | **Sway Gain (X)** (§6.3) — default 0.6, lower lightens. |
| **Too strong only when driving an SRV** | **SRV Surge Scale** / **SRV Sway Scale (X)** (§6.3) — SRV-only, ship untouched. |
| **Too abrupt / punches too early** | Raise **AttackMs** (attack time) on the voice step or event fill (AtkMs). Deferral seams (e.g. FSD entry/end kicks) are tuned in code, not the GUI. |
| **Buzz/vibration lasts too long** | Shorten the step's **Dur(ms)** / **FadeMs**, or for a recurrence **FadeLvl** to soften the tail. Reduce **Max Continuous** if a continuous effect overruns (§5.4). |
| **No sway in hyperspace / space turbulence missing** | Check **Thrust Vectors Enabled + Enable X & Y** (§6.3); confirm **Memory Telemetry Enabled** and **Live Values** show sane sway in flight (§7.4). If telemetry reads garbage after a game update, run `cli\EdMoza.Harness.exe memscan` (§2.5). |
| **No FSD charge / jump feel** | Check the **FSD Startup / Hyperspace Jump** take-over toggles (§6.2) and that they're **disabled in MOZA Cockpit** when on. |
| **Stick pushes one way during cruise** | **FSD Thrust Scale** down (§6.3); a sustained one-direction sway right after supercruise drops is the FSD-cooldown voice — tune its mag/decay in EVENTS. |
| **Nothing fires at all** | Connection status must be GREEN (§3.1) — Cockpit up, engine running, journal live. See §9. |

---

## 9. Logs & troubleshooting

### 9.1 The log files

| Artifact | Path | What it holds |
|----------|------|---------------|
| **Bridge engine log** | `%LOCALAPPDATA%\EDMozaBridge\bridge.log` | All `evt:`/`→`/`•` lines. Sized rotation at Max Bytes (default 1 MB) keeping Backup Count (default 3) siblings — `bridge.log.1/.2/.3`. Four levels; default **warn** keeps warnings, errors and all causes/signals. Level can be raised in Configure (§5.6). |
| **Adapter write trace** | `%LOCALAPPDATA%\EDMozaBridge\adapter-trace.log` | Per-command write result — every `-> OK` line (only when **Trace every FFB command** is on) and **always** every `-> FAIL` line. **No rotation** — audit sessions only (§5.6). |

There is no separate `devsdk.log` in this build; the network/device trace lives in
`adapter-trace.log`.

### 9.2 What to attach to a support request

- `%LOCALAPPDATA%\EDMozaBridge\bridge.log` **and** its rotated `.1/.2/.3` siblings.
- `%LOCALAPPDATA%\EDMozaBridge\adapter-trace.log`.
- The **Save Diagnostics** file (`diagnostics.json`, §7.8).
- The newest ED journal:
  `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous\Journal.<timestamp>.log`.

### 9.3 The 5 most common failure modes, and the exact fix

1. **RED: `not connected — MOZA Cockpit not running`.** Fix: start MOZA Cockpit, confirm the base
   shows connected, press **Start**.
2. **RED: `waiting for journal (telemetry not found)`.** Elite Dangerous has never written a
   journal on this account. Fix: launch ED to the main menu once (creates
   `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`), then it works.
3. **Start blocked / `Start failed` with a red banner.** An invalid config field. Fix the named
   field (read the banner; check TelemetryDir/LogFile errors in Configure §5.2/§5.6), then press
   **Start** again.
4. **`▶ Test` does nothing.** The engine must be stopped to test — the app deliberately refuses
   while running (two writers would fight for the base). Press **Stop**, test, tune, then
   **Start**.
5. **Connected but no forces / wrong direction after a game update.** Confirm **Live Values**
   read sane non-zero values in flight (§7.4). If they read garbage, the runtime memory offset
   is stale after an ED patch — run `cli\EdMoza.Harness.exe memscan` (§2.5), a data-only fix, then
   restart the GUI. Also confirm you're not double-firing a MOZA event (§6.2).

---

## 10. Reporting a problem

This project tracks bugs and questions in **one place: GitHub Issues.** Do not email them, post
them on Discord, or use any other channel — the tracker is public so every fix, and the history
behind it, stays searchable.

File a report at **`github.com/sjensen/ed-moza-ffb/issues/new`** and choose **Bug report** (the
form fills in what to include). If a problem is known or already reported, the existing thread is
the right place to add your log.

**Include all of these** (the issue form asks for each):

1. **Version** — from Diagnostics → **VERSION** (§7.2).
2. **Build id + BUILT date** — Diagnostics → **BUILD ID / BUILT** (§7.2).
3. **Base model** — AB6 / AB9 / AY90 / AY210 / other.
4. **What you did** ✱ **what happened** ✱ **what you expected** — a plain sequence beats a
   paragraph of prose.
5. **The two attached files that actually answer questions:**
   - the **diagnostics file** from Diagnostics → **Save Diagnostics** (§7.8);
   - **`bridge.log`** at `%LOCALAPPDATA%\EDMozaBridge\bridge.log` — the file is capped at 1 MB
     with 3 rotated backups (`.1`/`.2`/`.3`); the newest, `busiest` content is in `bridge.log`
     itself.
6. **If the problem is force-related (an effect feels wrong, a direction is reversed, a force
   never arrives):** say whether the **adapter-trace checkbox** (§5.6) was **on**. When it is on,
   `adapter-trace.log` also exists at `%LOCALAPPDATA%\EDMozaBridge\adapter-trace.log` with the
   per-command `-> OK`/`-> FAIL` lines — but it has **no rotation**, so **only** attach it for a
   session you deliberately traced, or it will be enormous. The `-> FAIL` lines are always written
   even when the checkbox is off, so a force that fails to write is visible there regardless.

> **Before you post — it's a PUBLIC repo.** The log files above contain your **Windows
> username** in file paths, and may contain your **commander name** and **journal/telemetry
> paths**. Open the files first and **redact anything you do not want public**. Never paste
> licence keys, product tokens, or anything from MOZA Cockpit into an issue.

**What to expect:** this is a one-maintainer project — a fix lands when it lands. There is no
SLA or triage queue. A good report with the two files above gets looked at faster than a page of
prose.

---

## 11. Updating

Updating is **in-app**, from the Diagnostics pane.

1. **Check for Updates** — the app compares the running build's version (from its build identity,
   §7.2) against the latest GitHub release, read from
   `api.github.com/repos/sjensen/ed-moza-ffb/releases/latest`. If the feed is private and no token
   is configured it reports `update feed is private (no token configured)`. If up to date it says
   so.
2. **Install Update** — enabled only when a newer, checksum-backed release is known. The app
   downloads it, verifies its SHA-256, and installs into a **new** `edmoza-live-<timestamp>`
   directory.
3. **Launch from the desktop shortcut** — the shortcut **resolves the newest build**, so it picks
   up the new install. The pane confirms `Installed — launch the new build from the desktop
   shortcut` when ready.

Details and guardrails:

- **Engine must be stopped** — the app refuses to install while the engine is live.
- **Config is preserved** — the install deliberately carries your `config.json` forward (a schema
  migration runs at load), so a stale config should not reset anything. If a *force* feels off
  after an update, check whether your saved config carried an old value (§12 FAQ).
- **Ambiguity never forces an install** — an unknown/unparseable running version keeps the
  Install button disabled rather than guessing.
- **Rollback**: run a previous `edmoza-live-<older-timestamp>\gui\EdMoza.AvaloniaUI.exe` directly
  (§2.4).

---

## 12. Known limits / FAQ

- **VR?** Yes, works — it is entirely file-driven and needs no game window or overlay. The GUI is
  a normal desktop window that can sit on a monitor while you fly in headset.
- **Other MOZA bases (AY90/AY210)?** Detected and reported in Diagnostics, but required to be
  fully driven only for AB6/AB9 (§1.2). Fly an AB6/AB9 for full force feedback.
- **Other games (MSFS, DCS)?** Out of scope for v1.1.0. This app's event set is Elite Dangerous'
  journal; it does not bind to other games' events.
- **Does it need EDMC / EDDI / a companion?** **No.** It reads ED's journal + `Status.json`
  directly and drives the SDK itself. No third-party companion is required (FR-15 — works
  offline, no external service).
- **Is MOZA Cockpit required?** **Yes.** It provides the background MOZA DeviceService the app
  talks to. It must be running (§2, §3).
- **Why did an update "feel the same"?** A stale saved `config.json` is the #1 cause. If a force
  is off after updating, your saved config likely carried an old value — reset or re-tune that
  event (§4.2).
- **I tuned it, then it reverted?** Live edits are applied without saving; they persist only
  when you **Save** (§4.3). Relaunching without saving loses unsaved changes.
- **Will a game update break it?** The journal-driven events survive game patches (they read the
  text journal). The memory-driven motion surface may need a re-verify after a patch
  (`memscan`, §9.3 #5).

---

## 13. Files & support bundle

Your config and logs are written **relative to the app itself** (the folder you run it from,
when that folder is writable — e.g. a manually-extracted zip). The auto-updater (and a
read-only install location) instead write under **`%LOCALAPPDATA%\EDMozaBridge\`**. The app
resolves its config home in that order and will migrate a `config.json` found next to the
binaries there (the read-only Program Files case). The full list:

| File | What it is for | Send for support? |
|------|----------------|-------------------|
| `config.json` | Your full configuration (engine, device, logging, memory telemetry, thrust vectors, MOZA take-over toggles, effects, voices). Schema-versioned + recipe-versioned; upgraded on load. Preserved across in-app updates. | Usually no — but mention if asked (contains your tuning). |
| `profiles\` | Named configuration presets saved in Configure (§5.1), one file per profile. | No. |
| `bridge.log` | The durable engine log (causes/signals/lifecycle). Rotated `.1/.2/.3`. | **Yes — always.** |
| `adapter-trace.log` | Per-command write trace — `-> FAIL` always, `-> OK` when audit mode on. No rotation. | **Yes** for write-path issues. |
| `recorded-defaults.json` | Operator tuning overlay (the "ffb-save" feel). Under `%LOCALAPPDATA%\EDMozaBridge`. | No — internal. |
| `diagnostics.json` | The **Save Diagnostics** snapshot (written to the current working directory). | **Yes** — send with any report. |
| `MOZA_SDK.dll` | The SDK the app drives the base with. Shipped inside the package's `gui\` folder; an install without it has no FFB. | No — it ships with the build. |

The app itself lives in the folder you unzipped (`gui\` holds the GUI exe + `MOZA_SDK.dll`,
`cli\` holds the optional `EdMoza.Sdk.exe` and `EdMoza.Harness.exe`). Auto-update installs land
as new `edmoza-live-<timestamp>\gui\` folders (§11).

---

> **Version:** 1.2.0
> **Product:** ED-MOZA FFB Bridge — MIT (vendor MOZA SDK licensed separately)