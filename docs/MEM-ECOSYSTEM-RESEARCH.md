# M3-MEM-RESEARCH-1: OS Memory-Telemetry Ecosystem Deep-Dive

**Card:** t_0040932a — M3-MEM-RESEARCH-1 (scope portion only: research, no code)
**Status:** Deliverable (2026-09-24)
**Author:** Research Agent
**PRD:** docs/PRD-ED-MOZA-MEMORY-TELEMETRY.md (PR #15)

---

## 1. Executive Summary

The ED memory-telemetry ecosystem is small, single-source, and held together by one
maintainer publishing pointer files after every Elite Dangerous update. The lessons for
the M3-MEM prototype, grounded in the actual code/issues/readmes:

1. **Offset staleness is the #1 killer — and it kills projects, not just effects.**
   Wagnard re-publishes `<version>.0` pointer updates roughly every 1–6 months (4.1.0.0
   through 4.4.1.0, 2025-02 → 2026-09) plus same-month hotfixes ("Fixed ship yaw",
   2026-07-01). DerTomDerTwitch/EliteMotionTelemetry shipped offsets in March 2022 and
   never updated them; a user asked for new offsets in an open issue (2023-05-31) that is
   still unanswered with a "please" +1 in 2024-12. The project is effectively dead from
   offset rot. **Any reader we build MUST treat the offset table as swappable data with a
   version tag — never as code, never as a one-time import.**

2. **The read mechanism is a fixed pattern (module-relative base + pointer derefs), and
   the failure modes are quiet, not loud.** Every implementation dereferences a chain:
   read an 8-byte pointer at (module base + Slot_0), then repeatedly add the next offset
   to the dereferenced pointer, and finally read a 4-byte float at the last address. When
   an offset is wrong, reads **succeed** but return zeros or wrong-but-plausible floats —
   there is no error signal. Memory.dll's `ReadFloat` even returns `0` on any failure and
   rounds to 2 decimals by default, so zero-vs-garbage-vs-legit is ambiguous by design.

3. **Attach is the second-fragile step.** Process-name matching, the launcher-vs-game
   process-start race, and ship/SRV/foot mode switching all bite. ashupp's README
   documents that starting SimFeedback before the ED launcher can crash the *launcher*
   with an Unhandled Exception. Two of the three projects handle mode switching
   differently: ashupp uses a **zero-sum heuristic** (all six axes == 0 ⇒ assume driving),
   EliteMotionTelemetry uses the **journal** (LibElite) to know ship/SRV/foot and
   Horizons/Odyssey. The journal approach is strictly better and we already have a
   journal parser.

4. **License-safe adoption map is clean:** Wagnard (MIT) = the offset XML format and the
   live pointer set; EliteMotionTelemetry + LibElite (both BSD-3) = the JSON format,
   journal-driven mode selection, and UDP cadence patterns; ashupp (GPL-3) and
   rewolf-wow64ext (LGPL-3) = reference only (do NOT copy code/offsets). DR Sim Manager
   (commercial) documents the **drop-in plugin pattern** — reading an updated XML file
   from a folder, no rebuild — which is exactly the fix-import mechanism the card asks
   about, and it already exists in the wild for the *same Wagnard file*.

5. **Watch-list is short and active:** Wagnard's XML repo is the single upstream to track
   (watch releases/commits to know when pointers change). Watch candidates: FlyPT Mover
   (proprietary, native consumer of the same XML), DR Sim Manager (commercial, same XML,
   documents "SRV telemetry temporarily disabled" — a live signal of SRV pointer
   fragility), SimFeedback/SimTools forums (xsimulator thread; the relay point where
   breakage gets reported), EliteMotionTelemetry (revival risk/reference), EDHaptics MIT
   (journal/status haptics, not memory — different path), EDMC-Telemetry (GPL-3, MQTT,
   journal-only — not memory).

**Bottom line for M3-MEM:** Build the reader to consume Wagnard's exact XML (or its
JSON equivalent) as an external, version-tagged, hot-swappable file; resolve pointer
chains at runtime against the process module base; drive ship/SRV/foot mode from the
journal (we already parse it); treat every read as possibly-stale and gate on value
sanity, not on zeros; and watch Wagnard's repo for the next game patch.

---

## 2. Ecosystem Map

| Project | Role in ecosystem | License | State (verified 2026-09-24) | Adopt? |
|---|---|---|---|---|
| **Wagnard/EliteDangerous-Motion-Pointer** | The shared offset source. Single XML file of pointer chains, game 4.4.1.0 (repo commit c4eb413, 2026-09-02). Data-only repo (XML + README, no reader code). | **MIT** | Active — updated every patch since 2024-11; git history shows 25+ versioned pointer commits | **ADOPT** (data + format) |
| **FlyPT Mover** (github.com/FlyPTMover) | The primary consumer the XML is "designed for" (Wagnard README). Pointer XML is its native telemetry mechanism. | Proprietary/freeware ("free for personal home use", donations) | Active; org has 3 repos (Mover releases, Patches, Dashes); main app closed | Watch (format is the de-facto standard) |
| **DR Sim Manager** (Departed Reality) | Commercial motion sim manager. **Consumes Wagnard's XML by drop-in file** into `AppData/Local/DRSimManager/Plugins/EliteDangerous` — no rebuild after each ED patch. | Commercial (paid) | Active; docs updated 2026-04-19; documents "Memory addresses change with updates" and "SRV telemetry temporarily disabled" | Watch (consumption model = our fix-import model); XML is identical to what we adopt |
| **DerTomDerTwitch/EliteMotionTelemetry** (aka JefferiesTube) | Standalone Windows app: reads memory via Memory.dll, serves 7 floats × ~50 ms over UDP :4444. Offsets in an external JSON; mode switching via journal (LibElite submodule). | **BSD-3** | **Dead** (last commit 2022-03-02; open issue #1 "Updated memory offsets" 2023-05-31 unanswered) | **ADOPT** (JSON format, journal-driven mode selection, UDP cadence/service shape) |
| **JefferiesTube/LibElite** (submodule of EliteMotionTelemetry) | .NET library: journal parsing + EDSM/EDDN/EVADB helpers. Used by EliteMotionTelemetry to detect LoadGame (Odyssey vs Horizons), InSRV, OnFoot events. | **BSD-3** (repo badge + LICENSE) | Dormant (3 commits) | **ADOPT** concept (journal events for mode); we already have a journal parser |
| **ashupp/EliteDangerousTelemetryProvider** | SimFeedback/SFX-100 provider. Hardcoded offsets in C#; uses rewolf-wow64ext to read 64-bit game from 32-bit SimFeedback; SRV switching via zero-sum heuristic. Bundles "memory offset values identified by Wagnard". | **GPL-3** (+ bundles rewolf-wow64ext **LGPL-3**) | Last pointer update 2022-06-26 — stale for current game | **REFERENCE ONLY** (never copy) |
| **EDHaptics** (in community dir) | Haptics/XInput/bHaptics mod for ED — journal/status driven, NOT memory. | MIT (2026) | Active-ish (alpha) | Watch (effect patterns for boost/hardpoint; different source path) |
| **EDMC-Telemetry** (fasteddy516) | EDMC plugin: pushes journal/status to MQTT for dashboards. | **GPL-3.0** | Active (20 stars) | Watch (MQTT distribution pattern for our telemetry bus; journal-only — proves journal can't do motion) |
| **SimTools / xsimulator.net** | Commercial motion suite; Wagnard's thread "Elite Dangerous Horizons/Odyssey Plugin (XML edition)" (46 pages, 820+ posts) lives under SimTools Support Forum — the community relay hub. | Commercial | Active | Watch (breakage reports surface here first) |

Also scanned (low relevance): phil/companion-app category repos (phoenix, directive-47,
EliteTelemetryBridge, PicoDeck-EDDiscovery, SurfaceSurvey), EliteX52Pro (MIT, X52 LED
bridge over MQTT), fdudp-server, sovereignty-elite-telemetry — all journal/
status/network based, none read process memory. None are memory-telemetry candidates;
they only confirm the ecosystem's non-memory surface.

---

## 3. How the read actually works (grounded in code)

All implementations use the same chain-walk. Ground truth from the two readers:

**EliteMotionTelemetry** (`EliteMotionTelemetry/Telemetry/MotionDataReader.cs`) builds a
code string for Memory.dll:

```csharp
_reader.ReadFloat("EliteDangerous64.exe+041D0448,0x8,0x368,0x4B8,0x150"); // Horizons Ship Speed (2022 set)
```

**Memory.dll** (`EliteMotionTelemetry/Memory/Memory.cs` — `Get64BitCode`, lines 503–584):
parses `ModuleName+O0,O1,O2,O3,O4`, resolves `ModuleName` to the **module base address**
of `EliteDangerous64.exe` at runtime (ASLR-safe), then:

1. `ReadProcessMemory(moduleBase + O0)` — read 8 bytes (the root pointer slot)
2. loop `i = 1..n-1`: `addr_i = last_pointer_value + O_i`; `ReadProcessMemory(addr_i)` — read 8 bytes (deref)
3. return the last computed address as the float's home; `ReadFloat` reads 4 bytes there
   (IEEE-754 LE).

ashupp's provider (`TelemetryProvider.cs`, `GetAddressHelper`/`GetLong`/`GetSingle`)
does the identical walk by hand: `base + baseElemPoint → GetLong → +0x8 → GetLong →
+0x368 → GetLong → +0x4B8 → GetLong → +elemOffset → read 4-byte float`. Base address
obtained via `rewolf-wow64ext.GetBaseAddress64(procId)` (because SimFeedback is 32-bit
and the game is 64-bit; LGPL-3 helper — a portability trap we should note).

**The data:**

| Chain (Ship Speed) | O0 (root slot) | O1 | O2 | O3 | O4 (float offset) |
|---|---|---|---|---|---|
| Wagnard XML 4.4.1.0 (2026-09-02) Horizons | 04206C48 | 8 | 368 | 4B8 | 150 |
| Wagnard XML 4.1.0.0 (2025-02-26) Horizons | 041DB498 | 8 | 368 | 4B8 | 150 |
| Wagnard XML 19.03-era (2024-12-12) Horizons | 041DB498 | 8 | 368 | 4B8 | 150 |
| EliteMotionTelemetry JSON (2022-03-02) Horizons | 041D0448 | 8 | 368 | 4B8 | 150 |
| ashupp hardcoded (2022-06-26) Horizons | 0x041D1410 | 8 | 368 | 4B8 | 0x150 |
| Wagnard XML 4.4.1.0 (2026-09-02) Odyssey Ship | 05FAA950 | 8 | 2A0 | 420 | 650 |
| Wagnard XML 4.4.0.0 (2026-07-01) Odyssey Ship | 05F2FFF8 | 8 | 2A0 | 420 | 650 |
| Wagnard XML 4.3.0.0 (2025-12-03) Odyssey Ship | 05DF8510 | 8 | 2A0 | 420 | 650 |

Interpretation (verified across files): the **root slot** O0 lives in the same low
0x041Dxxxx region for Horizons-era across 2022–2025 (all four projects agree to within a
few KB), then jumped to 0x04206C48 at 4.2.0.2 (2025-09-02, commit 34a8aad) and stayed
there through 4.4.1.0. The **struct-layout offsets** O1–O4 (8 / 368 / 4B8 / 150) are
stable across all observed versions and even across projects — a strong hint the
underlying game structs are stable; the **root pointer** moves per patch (Odyssey ship
root alone went 05DF8510 → 05F2FFF8 → 05F31FF8 → 05FAA950 across 4.3.0.0 → 4.4.0.0 →
4.4.0.2 → 4.4.1.0). SRV chains are deeper (7 slots, e.g. `041FB8A8,30,268,4C0,5B0,70,400`).

Heavy implication: a reader that loads offsets from Wagnard's XML beats hardcoding on
two axes — (a) it can hot-adopt the moved root slot after a patch, and (b) the XML
project already stores per-version history, so version-to-version diffs are observable.

**Mode selection (ship/SRV/foot, Horizons/Odyssey): two strategies in the wild**

- EliteMotionTelemetry: journal events (`LoadGame` → `Odyssey` flag; `InSRVChanged`,
  `OnFootChanged`) pick which 4-set of chains to use; on foot it returns no data. Clean,
  deterministic, uses the journal we already parse.
- ashupp: `if (Surge+Sway+Heave+Pitch+Roll+Yaw == 0.0)` treat as SRV. Fragile: any
  all-zero read (stale offsets, menu, foot, pause) flips mode silently.

**(t_96bd1749, implemented)** In production the whole-struct **game-mode (Horizons/Odyssey)
augmentation is chosen by Wagnard section name, not by pinning `tables[0]`.** The XML carries
both `<Horizons>` and `<Odyssey>` sections (Ship + SRV each); the live `memscan` path and
`OffsetDataCatalog.LoadWagnard()` select the section with a `--mode odyssey|horizons` override and
**auto-prefer the Odyssey section when present** (the current live build is Odyssey), falling back
to the first available table. This replaces the old `tables[0]` pin, which always picked the
Horizons root and read every Odyssey 4.4.1.x chain dead. The axis/vehicle sub-mode (Ship vs SRV)
remains journal-driven (`LoadGame`, `InSRV`/`OnFoot`) as above — the reader still never infers it
from the values (zero-sum heuristic absent). See `src/EdMoza.Memory/README.md` and
`docs/OFFSET-DETERMINATION-PROCESS.md`.

---

## 4. Pitfall Catalog

### 4.1 Offset staleness — how it breaks, and the failure modes

Evidence from git/repo history (all verified 2026-09-24):

- **Frequency:** Wagnard committed pointer updates for 4.1.0.0 (2025-02), 4.1.0.1/2/3
  (2025-03/04), 4.1.2.0 (2025-04), 4.1.3.0 (2025-07), 4.2.0.0/0.1/0.2 (2025-08/09),
  4.2.1.0/1.1/1.2 (2025-09/10), 4.2.2.0 (2025-11), 4.3.0.0 (2025-12), 4.3.1.0
  (2026-02), 4.3.3.0 (2026-04), 4.4.0.0/0.2/0.3 (2026-07), 4.4.1.0 (2026-09). Roughly
  1–6 per year-month bucket; **every** game patch can move pointers.
- **Failure mode catalog (all instruments return 0/garbage, none throw):**
  1. **Root slot moved** (O0 changes; e.g. 041DB498 → 04206C48) → first deref reads
     unrelated memory → downstream garbage/zeros. Ashupp/EMT hardcoded sets went dead
     exactly this way (both stalled at 2022 versions while the game moved on).
  2. **Struct layout drift** (O1–O4 change) → individual fields wrong while others look
     fine. "Fixed ship yaw" (Wagnard 2026-07-01) is a live example of a single-field
     correction landing a day after the 4.4.0.0 set.
  3. **Partial wrongness is silent and plausible** — a wrong-but-real float (e.g. yaw
     reads pitch's value) passes through the entire pipeline to the haptic engine with
     no error. Zero-sum heuristics (ashupp) actively convert this into a *wrong mode
     switch*.
  4. **Project death via staleness** — EliteMotionTelemetry issue #1 (2023-05-31, still
     open): "Any possibility we'll get updated memory offsets for the latest release of
     the game? :D I don't know of to figure them out myself." One +1 in 2024-12, no
     fix. A great reference for why **maintenance cost is the real risk**, and why
     consuming Wagnard's maintained set (not maintaining our own) is the only sane
     strategy — which the PRD §7.1 already mandates.

### 4.2 Attach/read pitfalls

- **Base pointer resolution:** chains are interpreted *relative to the process module
  base* (`EliteDangerous64.exe`), resolved per attach — never as absolute addresses.
  Copy-pasting a chain without resolving the module base (or reading from a raw PID
  dump) yields zeros on a modern ASLR Windows.
- **Process-start race / launcher crash:** ashupp's README (verbatim): "Start Elite
  Dangerous Launcher before starting SimFeedback. If SimFeedback is started and Elite
  Dangerous Launcher afterwards - in some configurations the Elite Dangerous Launcher
  will stop with Unhandled Exception." — attach timing/order can crash the game
  launcher. Our reader must (a) find the **game** process, not the launcher, by name
  (`EliteDangerous64` vs `EliteDangerous64.exe` — EMT uses both strings; name matching
  is the weak link), (b) retry attach with backoff instead of racing, and (c) never
  assume the process is present at startup (menu/loading states have no valid pointers).
- **Mode switching is a correctness hazard:** ship vs SRV vs foot have *different*
  chains (separate `<Horizons>/<Odyssey>` × `Ship/SRV` sections in Wagnard, 4 sets in
  EMT). Reading the wrong set silently = garbage. Journal-driven selection (EMT) is
  deterministic and we already have the journal; zero-heuristic (ashupp) is fragile.
- **32/64-bit mismatch:** game is 64-bit; SimFeedback is 32-bit, so ashupp needed
  rewolf-wow64ext (LGPL-3) to bridge. Our .NET reader should be 64-bit to read
  `EliteDangerous64.exe` natively via `ReadProcessMemory` — no bridge needed, and no
  GPL/LGPL code is required.
- **Rounding/zero-substitution in the reader library:** Memory.dll
  `ReadFloat(..., round=true)` rounds to 2 decimals **by default** and returns `0` for
  any failure (guard `theCode < 0x10000`, `ReadProcessMemory` false, or exception). EMT
  shipped with this default — the telemetry stream is quantized and failure-ambiguous.
  Our reader must return (value, validity) and never round silently.

### 4.3 Crash / anti-cheat / false-read risk observed

- **Crash:** the documented launcher crash above; otherwise the ecosystem reads
  read-only and no game crash reports were found in these repos' issues (both main
  repos have empty/one-issue trackers). The real crash risk is in the *consumer*
  (unchecked movement — ashupp README warning: "Unpredicted movement of you SFX-100
  could happen at any time when this plugin is enabled" — relevant to our haptic
  conditioning mandate in PRD §4b.3).
- **Anti-cheat / ToS:** no bans observed; EliteMotionTelemetry README: "Can I get
  banned? Probably not, since a lot of motion system plugins use a similar approach.
  But since Frontier has no official statement regarding memory reading (reading
  only!), I will surely not guarantee that it's safe." That matches PRD §7.5 (ToS
  approved by Scott 2026-09-24); note ED ships with EAC which generally tolerates
  ReadProcessMemory from user processes, but we should stay read-only + bounded.
- **False-read risk is REAL and quiet:** every code path reviewed degrades to `0` or
  last-good, never raises. A stale offset can make a stick "jump around all the time"
  (the exact failure Scott's kill-switch + conditioning (§4b) exists to contain).

### 4.4 What each project does DIFFERENTLY to survive updates

| Project | Survival mechanism | Result |
|---|---|---|
| **Wagnard** | Single canonical XML; re-published for every patch; version-tagged commits; data-only repo | **Alive for 4+ years**, de-facto standard consumed by FlyPT Mover, DR Sim Manager, ashupp |
| **EliteMotionTelemetry** | External JSON for offsets; journal for mode; but no release cadence, no version tag in file | Dead by offset rot (issue #1 unanswered since 2023) |
| **ashupp** | Hardcoded offsets in source; periodic zip releases | Stagnated 2022; offsets unusable today; technique still referenceable |
| **DR Sim Manager** | **Drop-in XML plugin file** — user downloads updated Wagnard XML, no tool update | Documents the exact fix-import pattern we want; even disables SRV when unreliable |

---

## 5. What we ADOPT from each (license-safe)

| Source | License | Adopt | Notes |
|---|---|---|---|
| Wagnard XML format + pointer set | MIT | **Yes — data + format** | Consume `EliteDangerous64_Offsets.xml` as the offset source and hot-swap after patches. XML has no version tag inside the file — carry the repo commit/version in our own config or bundle as `offsets/wagnard-4.4.1.0.xml`. License caveat (verified 2026-09-24): MIT is declared in the README, but the repo ships **no LICENSE file** (GitHub API `license: null`) — acceptable for data-only adoption; snapshot the README declaration alongside the bundled XML |
| EliteMotionTelemetry JSON scheme | BSD-3 | **Yes — format pattern** | A JSON equivalent is fine, but the canonical source is Wagnard's XML; prefer parsing the XML directly to avoid a translation layer that itself can rot |
| EMT journal-driven mode selection | BSD-3 | **Yes — pattern** | We already parse journal + Status.json; reuse `LoadGame`/events to switch Ship/SRV/foot and Odyssey/Horizons sets |
| EMT service shape (UDP :4444, 50 ms cadence) | BSD-3 | **Yes — pattern** | Maps to our MBUS/effect tick; 50 ms ≈ our ≤50 ms NFR-1 target |
| LibElite journal semantics | BSD-3 | **Pattern only** | We have our own journal parser; no new dependency needed |
| ashupp technique | GPL-3 | **Reference only** | Chain-walk confirmation, process attach retry, zero-sum *anti*-pattern to avoid |
| rewolf-wow64ext | LGPL-3 | **Reference only / avoid** | Only needed for 32-bit readers; our 64-bit reader reads directly |

Explicit non-adoptions: any code or offsets copied from ashupp (GPL-3), any offset from
cheat-offset sites (the search surface surfaced cheatoffsets.com-style projects — out of
scope and against PRD §7 discipline).

---

## 6. Watch-Candidates (track list; license + status as of 2026-09-24)

Format per chief rescope (2026-09-24): brief bullet list, ≤10 entries, name + license + status.

- **Wagnard/EliteDangerous-Motion-Pointer** — *MIT*, **Active** (4.4.1.0, 2026-09-02).
  **Primary upstream.** Watch commits after each ED patch; the moment pointers 4.5.x
  drop is the moment our offsets are stale.
- **FlyPTMover** (org + Patches repo) — *Proprietary (freeware)*, **Active**. If FlyPT
  changes the XML schema, the whole ecosystem moves; Patches repo shows how Mover
  consumes game data.
- **DR Sim Manager** (ED docs) — *Commercial*, **Active** (docs 2026-04). Documents
  consumption pattern, pointer staleness, and **"SRV telemetry temporarily
  disabled"** — live signal that SRV chains are fragile even for the same XML we'd adopt.
- **xsimulator.net "Elite Dangerous Horizons/Odyssey Plugin (XML edition)" thread** —
  *—*, **Active**. 46 pages / 820+ posts: earliest reports of post-patch breakage; also
  the historical archive of every pointer update.
- **DerTomDerTwitch/EliteMotionTelemetry** — *BSD-3*, **Dead** (2022); issue #1 open.
  Reference for JSON + journal mode switching; closest design ancestor; watch if it revives.
- **JefferiesTube/LibElite** — *BSD-3*, **Dormant**. Journal event semantics for
  Odyssey/InSRV/OnFoot.
- **ashupp/EliteDangerousTelemetryProvider** — *GPL-3*, **Dormant** (2022). Technique
  reference only (never copy).
- **EDHaptics** — *MIT*, **Alpha** (2026). Journal/status haptics (boost, hardpoint,
  bHaptics) — different source path; useful effect-domain reference.
- **EDMC-Telemetry + EliteX52Pro** — *GPL-3 / MIT*, **Active**. Journal/status → MQTT
  distribution; the community's non-memory telemetry plumbing we might interop with.

No other ED-specific memory readers were found in GitHub repo search (multiple query
sets, 2026-09-24) beyond the three PRD-listed projects + the consumers above.

---

## 7. Fix-import mechanism — already exists in the wild

The card asks: any project that already imports a community offset file? **Yes — two:**

1. **DR Sim Manager:** documented as drop-in XML (`Plugins/EliteDangerous/
   EliteDangerous64_Offsets.xml`), reloaded when starting motion; per-game-update the
   user just replaces the file. No code change, no tool update. This is the operational
   model to replicate: our offset loader reads the Wagnard XML at startup
   (or hot-reload) and version-tags the active table.
2. **FlyPT Mover:** natively consumes the same pointer XML (the reason the format
   exists). Proprietary, but its schema compatibility is the compatibility contract.

ashupp and EMT instead **embedded** offsets (hardcoded / bundled JSON) and both
stagnated — the strongest empirical argument for the import model.

---

## 8. Implications for the M3-MEM prototype (concrete)

- Loader: parse Wagnard's XML **as-is** (data-only MIT), expose per-set chains
  (Horizons/Odyssey × Ship/SRV × 7 fields); carry the XML's upstream version in config;
  hot-reload allowed behind the kill-switch. (Aligns with M3-MEM-PROTO-1 config doc —
  note its example XML is illustrative; the real schema is `<pointers><Horizons>
  <Speed Offsets="5" Offset_0=".."/>`.)
- Reader (Windows): find `EliteDangerous64(.exe)` by name with retry/backoff; resolve
  module base; walk chains per 4.3; **return (float, valid)** — never substitute 0;
  bounded reads, safe detach, no writes.
- Mode: journal-driven ship/SRV/foot + Odyssey/Horizons (we already parse journal).
- Conditioning: gate/threshold, envelope, low-pass, scaling mandate from PRD §4b.3 is
  the correct response to the ecosystem's quiet-garbage problem: sanity bounds on every
  value (e.g. |G| ≤ 30, |m/s| ≤ 3000) convert stale-pointer garbage into "no signal".
- Testability: the clincher — pointer sets are **data**, so the sample-replay harness
  (M3-MEM experiment config) can replay Wagnard XML chains against captured samples
  deterministically, zero hardware.
- Watch loop: a cron/manual check on Wagnard's repo for commits after each ED patch is
  the operational heartbeat (PRD §7.1 already says we consume, not reverse).

---

## 9. Sources & Methodology

Local clones (all under `~/sdks/moza/community/`, verified 2026-09-24):

- `EliteDangerous-Motion-Pointer/` — Wagnard XML @ c4eb413 (4.4.1.0, 2026-09-02);
  `git log --format="%ad %s"` for update cadence; `git show <rev>:…xml` for per-version
  chain diffs.
- `EliteMotionTelemetry/` — MotionDataReader.cs, TelemetryProvider.cs, MemoryMappings.cs,
  Memory/Memory.cs (GetCode/Get64BitCode), Memory/Methods/Read.cs, AoB.cs,
  MotionOffsets.json; LICENSE (BSD-3); `git log` (last 2022-03-02).
- `EliteDangerousTelemetryProvider/` — TelemetryProvider.cs (hardcoded chains, wow64ext
  usage, zero-sum SRV heuristic), README (launcher crash, warning), LICENSE (GPL-3).
- `EDHaptics/`, `tux-ffb/`, `EDForceFeedback/` — context/reference.

Web (2026-09-24, via browser extraction):
- github.com/Wagnard/EliteDangerous-Motion-Pointer (README; Issues: **empty**)
- github.com/FlyPTMover (org + Patches repo listing)
- github.com/DerTomDerTwitch/EliteMotionTelemetry — issue #1 "Updated memory offsets"
  (open, 2023-05-31; +1 2024-12-06)
- github.com/JefferiesTube/LibElite — README/LICENSE (BSD-3)
- docs.departedreality.com/dr-sim-manager/general/sources/elite-dangerous — connection
  method, drop-in XML plugin, quirks, SRV-disabled note (updated 2026-04)
- xsimulator.net thread "Elite Dangerous Horizons/Odyssey Plugin (XML edition)"
  (46 pages shown through page 41; 820+ posts — update relay + support hub)
- GitHub repository search (multiple query sets) for other ED memory readers —
  none beyond the above.

## 10. Limitations & Gaps

- **No live attach test** (Windows/ED pairing unavailable here): chain semantics are
  inferred from the two reader implementations + Wagnard diffs, cross-checked against
  each other — high confidence, but not empirically executed.
- **Value plausibility ranges** (Section 8 sanity bounds) are placeholder numbers to be
  calibrated against captured in-game data in M3-MEM-PROTO-2.
- **Horizons (legacy) support:** Wagnard still publishes Horizons chains; whether we
  support the legacy build or ship Odyssey-only is a product call (recommend: parse
  both, enable Odyssey by default — the current live game).
- **EAC interaction** not verified beyond community reports; ToS already green-lit by
  Scott (PRD §10.1).
- **Offsets currently valid for game 4.4.1.0 only** — everything in §3 will drift; the
  maintenance loop in §8 is the mitigation, not a one-time fix.

## 11. Follow-ups

1. Calibrate sanity bounds with a captured-sample session (or DR Sim Manager users'
   reported value ranges).
2. ~~Decide Horizons-legacy support (parse vs strip)~~ **RESOLVED (t_96bd1749):** both sections
   are parsed; the runtime selects by name with `--mode odyssey|horizons` and **auto-prefers
   Odyssey** (the current live build), falling back to the first available table.
3. Watch Wagnard repo for a 4.4.x hotfix or 4.5.0 set — that determines when the
   bundled XML in the prototype must be refreshed.
4. ~~Confirm .NET `ReadProcessMemory` attach path (module base via
   `ProcessInfo/Modules`)~~ **RESOLVED (t_96bd1749):** `ProcessMemory.ProcessModules.Find(pid, "EliteDangerous64")`
   resolves the live module base and size; `OffsetTable.WithBase(base)` anchors every bundled chain
   (the Odyssey `addr=0x0 raw=NaN` fix). See `src/EdMoza.Memory/README.md`.
5. Whole-struct liveness re-gate intent is **live-steady is live** (t_1165ba10, t_96bd1749):
   the gate never rejects a constant-but-live read (diagnostic-only frozen counter); the sanity
   gate is the sole reject path. See `docs/OFFSET-DETERMINATION-PROCESS.md` Phase 4.