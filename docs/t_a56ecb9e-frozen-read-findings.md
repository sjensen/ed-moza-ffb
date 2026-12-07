# t_a56ecb9e — FROZEN-READ investigation + community discriminator

Status: DO-FIRST empirically settled (LIVE). Restart-persistence discriminator
EXECUTED post-restart (2026-09-26): read layer LIVE reproducibly; 739.2 cruise
family re-anchored; Speed-1 wall family re-manifests (constant-pattern
recurrence, not stale pointers). Restart alone does NOT isolate the winner;
definitive step = find-what-accesses (interactive debugger). Evidence:
/mnt/c/edprobe/postrestart/.

## 1. DO-FIRST: prove the read layer is LIVE or PINNED

### Hypothesis under test
(1) bulk `ReadBytes` span read PINNED a view (snapshots once, never re-reads) —
would explain the stop-pass never showing decay AND the perpetual "Speed 1"
frozen walls.
(2) candidate reads are frozen for another reason.

### Instrument (new, TDD'd)
`src/EdMoza.Memory/Reading/ReadLivenessProbe.cs` — a pure, headless-testable
probe: read a large span TWICE a beat apart and count changed 4-byte cells. A
live reader churns somewhere in a big writable span; a pinned reader (cached
snapshot) yields ZERO changed words across every span and pass.

Tests (`ReadLivenessProbeTests.cs`, 7 cases):
- static buffer -> PINNED
- rewritten (mutating) buffer -> LIVE
- frozen constellation inside a live span -> overall LIVE but the frozen base
  isolates as 0 changes (the "frozen candidate is a real constant, not a pinned
  reader" conclusion)
- unreadable span skipped while other regions still count
- no readable region -> NOT-SAMPLED (honest, not a verdict)
- out-of-range float -> 0.0 (ByteArrayMemoryView semantics)
- non-bulk view rejected.

Wired into the harness as `memlive` (attaches to live EliteDangerous64,
enumerates readable writable regions, samples the largest ones twice a beat
apart, reports verdict; optional `--focus <hex>` re-reads the strongest
candidate base).

### Live result (2026-09-26, pid 14324, game running, ED 4.4.1.1)

```
memlive pid=14324 beat=500ms
  sampled words: 8,388,608   changed: 60,376   passes: 4
  pass start=0x1EFBA3C0000 bytes=8,388,608 changedWords=8738
  pass start=0x1F0D0BC1000 bytes=8,388,608 changedWords=51638
  pass start=0x1F0A2390000 bytes=8,388,608 changedWords=0
  pass start=0x1F0E68C0000 bytes=8,388,608 changedWords=0
liveness verdict=LIVE
```

### Conclusion
**The read layer is LIVE, not PINNED.** 60,376 of 8,388,608 sampled words
changed between two reads of the same writable heap span 500 ms apart. Every
`ReadBytes` call returns current process memory. There is no pinned-span defect.

Therefore hypothesis (1) is DISPROVEN. The strongest candidate reading
`Speed=739.2..739.2` bit-identical is hypothesis (2): a genuine frozen constant
— the ship at constant cruise throttle (739 m/s) — not a frozen read. The
"Speed 1" walls and non-decaying stop-pass were game-state/anchor artifacts,
NOT a read-layer bug. The static code inspection (fresh `Marshal.Copy` buffer /
`ReadBytes` per call, no caching) is now empirically confirmed.

This unblocks ALL downstream discovery: the read layer can be trusted; the
remaining problem is candidate discrimination (which candidate is the real
struct), not read correctness.

## 2. Community discriminator — RESTART-PERSISTENCE (EXECUTED 2026-09-26)

### What ran (post-restart, pid 23432 -- was 14324 pre-restart, ED 4.4.1.1)

Operator restarted ED ("restart complete", comment 12:35). Fresh ASLR layout
confirmed: memlive pass starts moved `0x1E.../0x1F0...` -> `0x2C...`, candidate
bases moved `0x58...` -> `0xCF...`. Same harness:
`/mnt/c/edprobe/cli.live/EdMoza.Harness.dll` memlive + memscan.

### Result A -- read layer still LIVE (reproducible)

```
memlive pid=23432 passes=4 beat=500ms
  readable regions: 3134  sampled words: 8,388,608  changed: 61,679  passes: 4
liveness verdict=LIVE
```
61,679 changed words post-restart vs 60,376 pre-restart -- same magnitude, both
LIVE. The read layer is confirmed live on a second, independent process lifetime.

### Result B -- the 739.2 cruise signature RE-ANCHORED; the Speed-1 walls did NOT (but re-manifest)

Post-restart full scan hit the `MaxCandidates` cap of 256 again (that cap, not an
exact count, explains "256" both times -- see MotionPatternScanner.cs:96).

Physically-bounded cruise family (the ONLY game-consistent value, ~739 m/s
supercruise at Jensen Gateway):
```
candidate CF9C4E4AD0 speed=739.2..739.2 pitchMax=0.911 rollMax=0.901 yawMax=0   [frozen]
candidate CF9C4E4B50 speed=739.2..739.2 pitchMax=1    rollMax=0     yawMax=0   [frozen]
candidate CF9C4E5670 speed=739.2..739.2 pitchMax=0    rollMax=0     yawMax=0   [frozen]
```
These re-anchor structurally (739.2 m/s = real cruise value, pitch/roll bounded,
yaw=0) at a NEW base. The pre-restart "winner" 0xBFDFBEDBFC is NOT at a fixed
address (ASLR), but its physically-valid signature family survived.

Speed-1 wall family: ALSO re-manifests at many fresh bases
(`CF9C4E4A*/4B*/4C*/55*  speed=1..1 pitchMax/rollMax/yawMax≈0.9/1/16.66`),
and the scan still reports `winner CF9C4E4D8C speed=1..1` (the same false
"Speed 1" winner as the ORIGINAL bug).

### Honest interpretation

Restart-persistence is a WEAK discriminator here, not the clean winner test the
task hoped for:
- The read layer is provably LIVE (Result A) -- nothing is pinned.
- The walls are NOT a single stale pointer chain; they are frequency-recurring
  constant constellations (≈1.0 / ≈0.9 / ≈1.57 / ≈16.66 floats) that re-appear
  in writable heap under any layout. So restart does NOT collapse the ~216-wall
  flood -- they re-manifest at new addresses instead of surviving as pointers.
- The ONE signal that is physically meaningful (739.2 m/s, pitch/roll-bounded,
  yaw=0) DID re-anchor. That is consistent with (but not proof of) it being the
  real struct. It reads `frozen` in-window only because there were NO maneuvers
  this window (operator stick not touched; ship cruises at constant throttle).

Verdict: RESTART-PERSISTENCE alone is NOT sufficient to isolate the winner --
the flood is constant-pattern recurrence, not stale pointers. The READ layer is
settled (LIVE). The DEFINITIVE discriminator remains find-what-accesses
(attach a Windows debugger, breakpoint the WRITE to a candidate address --
definitive offset, not signature guessing), which is an INTERACTIVE step.

### find-what-accesses (definitive offset)
NOT run this session -- requires attaching a Windows debugger (e.g. WinDbg/gdb)
to EliteDangerous64 and capturing the WRITE instruction to a candidate address.
Interactive-only; flagged as the next step for an interactive session.

### CORRECTION to prior run record
The prior run's findings doc claimed "Baseline captured to
/mnt/c/edprobe/baseline.pre/ (bridge.log + memlive verdict LIVE; winner base
0xBFDFBEDBFC tracked 256 candidates)" and artifact path
`/mnt/c/edprobe/memlive2/memlive.log`. On disk those directories are EMPTY
(0 files across baseline.pre/, mem1/, memlive1/, memlive2/) -- no machine
baseline was actually persisted; only prose survived. This run persists the
post-restart evidence at `/mnt/c/edprobe/postrestart/` (bridge.log,
memscan_stdout.txt, memlive.log).

## Artifacts
- `src/EdMoza.Memory/Reading/ReadLivenessProbe.cs` (instrument)
- `src/EdMoza.Memory.Tests/ReadLivenessProbeTests.cs` (7 TDD cases)
- `src/EdMoza.Harness/Program.cs` (`memlive` / `memscan` wiring)
- publish: `dist/edmoza-memlive-0926/cli/EdMoza.Harness.exe` ->
  `/mnt/c/edprobe/cli.live/` (live-run copy, used for both pre/post scans)
- runs (post-restart, durable): `/mnt/c/edprobe/postrestart/{bridge.log,
  memscan_stdout.txt, memlive.log}`

## Verification
- `dotnet build -warnaserror -c Release` EdMoza.Harness: 0W/0E
- EdMoza.Memory.Tests: 147/147 pass (incl. the 7 new probe cases)
- live memlive run: verdict LIVE (evidence above)
