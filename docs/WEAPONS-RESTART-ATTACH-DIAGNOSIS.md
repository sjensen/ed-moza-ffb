# Weapons runtime: why a restart left it detached, and what changed (t_e6bccf5e)

Status: **diagnosis + fix**, 2027-01-01. Repo worktree `.worktrees/t_e6bccf5e` off `917e198`
(`feature/weapon-haptics`).

## 1. The report

The app is restarted far more often than the game while tuning. Twice on 2026-12-22 the app was
restarted with Elite already running:

| restart | result |
|---|---|
| 15:43 | **nothing**: `weapons-fires.log`, `weapons-clock.log`, `engine-trace.log`, `haptic-played.log` all stopped dead for 5+ minutes / 18 shots, while `tap.log` kept growing. Nothing was logged as unmapped either. |
| 17:10 | attached immediately, classified normally. |

Same build. The two observations contradict each other, so the card (rightly) refused a "restart
ordering" fix.

## 2. What the on-disk evidence says

Measured on `%LOCALAPPDATA%\EDMozaTap\` as deployed:

- `weapons-clock.log` has exactly two relevant holes: **11737 → 11738, +5238 s, at 15:43:06** and
  **13708 → 13709, +14858 s, at 17:43:26**. The 15:43:06 boundary is the reported silent restart.
- `tap.log` (28.9 MB) carries 12 `ev seq=1` resets and 7 tap reload blocks with distinct
  `session=`/pid values: the game (and therefore the tap) kept running across both app restarts.
- `bridge.log{,.1,.2,.3}` contain **zero** weapon lines: the deployed logging block is
  `level: "warn"`, and the runtime's log target is the GUI's **in-memory** collection. Nothing the
  weapons runtime ever said survived the app process.

### The discriminator

`weapons-clock.log` is written from the reactor's tick path, **below** the arm gate. On the shipped
code (`917e198`) the gate is:

```csharp
public void Step()
{
    if (_stopped || _map is null || _scheduler is null || _weaponRuntime is null) return;  // gate
    DrainTap();
    ...
    if (!_options.ManualStep) IdleTick();   // ← the only writer of weapons-clock.log
}
```

So the clock file stops **only** if (i) the app is not running, (ii) no runtime object was created,
or (iii) the runtime is inert. The report says `tap.log` kept growing, which excludes (i). That
leaves (ii)/(iii) — and they are the only two shapes that stop **all four** weapons files
simultaneously, which is exactly what was observed. A bad byte offset, a stale ring header or a
write-index mismatch could not produce this signature: each of those leaves the clock ticking while
fires stop.

The cluster of 94,722 unconsumed tap events (30.2 % of 313,963, in 345 runs) is therefore **not**
one offset bug; it is mostly app-downtime plus these inert stretches, which the old code could not
tell apart from each other because neither left a line on disk.

## 3. Candidates, discriminated

| candidate (from the card) | verdict |
|---|---|
| **restart ordering** (app opens the ring before/after the game's first event) | **Not the cause, and not a real mechanism.** The weapons runtime never opens the ring for events: it tails `tap.log` **textually** (`ReadNewEvents`). Ordering can only matter through the byte watermark, which is candidate 5c. |
| **the tap ring's write index at attach time** | **Cannot gate attach** (same reason). It is, however, the only authoritative publication counter available — so it is now used as a *health* signal (candidate 5d), not as an attach input. |
| **a stale ring header from the previous app instance** | **Cannot poison the next attach.** The app never writes `tap.bin`; the tap maps it inside the game process and rewrites magic/version/session/pid/heartbeat on load. Acceptance criterion 3 is met by construction — and the attach verdict now *records* the header (`ring=pid=… (dead)? session= writeIndex= beat=`) so a stale header is visible rather than trusted. |
| **attaching to a dead game PID** (documented bridge cause) | **Different subsystem.** The bridge's PID pinning is about `LiveBridge`; this file-tail path has no PID. The verdict now reports ring-pid liveness, which is what makes the two causes distinguishable in one line. |

## 4. The defects that actually match the report

**(a) An un-armed runtime was a silent, permanent latch.**
`Start()` did `return` on any arm failure (cue map unreadable, voice registration failed) and
`Step()` then no-opped forever. Consequences, all observed:

- no fires (nothing is classified), no clock (gated out), no engine trace, no haptics;
- the reason went to `EmitLogLine` only — an in-memory UI list that dies with the process;
- **no retry**, so only another app restart could re-arm it. Fixing the install did nothing.

**(b) A relative `cueMap` was resolved against the process working directory only.**
`Config.Weapons.CueMap` ships as `"data/cue-map-20261219.json"` and `CueMap.Load` read it with
`File.ReadAllText` semantics. The launcher normally sets the working directory to the exe
directory, so the same install armed from one launch route and refused from another — a plausible
answer to "what differs between 15:43 and 17:10", and one that recurs forever once hit. This is the
most likely *refusal reason* behind the 15:43 shape; it cannot be proven retroactively because (a)
discarded the evidence.

**(c) `StartAtTail` could latch the watermark past a half-written line.**
`_tapOffset = fi.Length` was taken without regard to line boundaries. If the app started while the
tap was mid-write, the first read began inside an incomplete line; the reader advances only over
complete lines, so the tail of that line was never parsed and that event was dropped for good.

**(d) "Attached" and "consuming" were never compared.**
Nothing cross-checked the tap's published-event counter against what the runtime had consumed, so
"attached, consuming nothing" was unobservable — the worst outcome the card names.

## 5. The fix (`src/EdMoza.Weapons/WeaponsRuntime.cs`, `src/EdMoza.AvaloniaUI` start path)

1. **Arming is a retry state, not a latch.** `Start()` → `TryArm()`, and `Step()` retries every
   `ArmRetrySec` (default 1 s). Recovery needs **no app restart and no game restart**.
2. **Refusals are durable and deduplicated.** `weapons: NOT ATTACHED - <reason>` goes to
   `%LOCALAPPDATA%\EDMozaTap\weapons-runtime.log` (each distinct reason at most once per 5 min).
   The heartbeat now runs **before** the gate, so a runtime that is alive but not attached keeps
   ticking — the two states are distinguishable at a glance in the same folder. The tick line goes
   to `weapons-clock.log` only: one line a second in the UI panel buries what the operator is
   actually watching, and a reactor thread must not write into the view model's log collection.
3. **Attach verdict on every arm**, naming every input that decides consumption:
   `weapons: ATTACHED tap '…' exists= len= offset= from=tail cueMap '…' voices= journal '…' fit=… ring=pid=…(dead)? session= writeIndex= beat=` .
   This is the line the 15:43 failure did not have.
4. **CWD-independent resource resolution.** `ResolveResourcePath` tries the path as given (working
   directory), then the app base directory — nothing else, so a deployed app can never pick up a
   stray `data/` tree from somewhere above it (nor can a test host arm a runtime against files that
   are not its own). An **explicit** path that exists nowhere
   is returned as given (never silently swapped for a different map, which would fire wrong voices).
5. **The tail watermark snaps to a line boundary**, so a restart mid-write re-reads the in-flight
   line instead of skipping it. Boot protection is unchanged: everything before that boundary —
   i.e. all pre-bridge history — is still never replayed, and a re-arm starts at the live end.
6. **An unparsable tail is reported once** (`tail has N complete line(s) that parse to no tap event …
   sample '…' - is this tap.log from another build?`) instead of advancing in silence.
7. **"Consuming nothing" is detected**: every 5 s the ring's `write_index` is compared with the
   consumed count; growth with no consumption logs
   `weapons: DETACHED - the tap published N event(s) but this runtime consumed 0 …` once. A 30 s
   `weapons: tail offset= len= consumed= ring=` status line leaves a trail for the next restart.
8. **GUI**: a live config apply re-arms an inert runtime immediately (fixing the path and pressing
   Apply is the operator's obvious recovery), and `weapons.enabled=false` now writes
   `weapons: not attached - disabled in config.json (…)` to the same file, because "off in config"
   and "failed to attach" were previously indistinguishable from outside.

No change to the tap DLL. The tap's invariants (writes no game data, no input state, no network, and
never unhooks) are untouched; every new read of `tap.bin` is `FileShare.ReadWrite|Delete`, read-only,
and never throws.

## 6. Evidence — regression tests

`src/EdMoza.Weapons.Tests/WeaponsRestartAttachTests.cs` (7 tests) and
`src/EdMoza.AvaloniaUI.Tests/WeaponsReattachUiTests.cs` (2 tests).

Failing-then-passing, measured by copying only the test file onto a clean worktree at the base
commit `917e198` (`git worktree add .worktrees/t_e6bccf5e-red 917e198`, drop the resolver unit test
because it needs the new `ResolveResourcePath` API, and drop the three options that did not exist):

```
base 917e198   Failed: 6, Passed: 0
with the fix   Passed!  - Failed: 0, Passed: 7
```

| test | what it proves |
|---|---|
| `RestartWhileGameRunning_FirstArmFails_ReattachesOnTheNextLiveEvent_NoAppRestart` | a restart whose first arm is refused recovers by itself; the new fire is played; the 600 pre-attach events are **not** replayed; both verdicts are on disk |
| `RestartAtTail_DoesNotLatchPastAHalfWrittenLine` | attaching mid-write does not drop the in-flight event (and does not replay history) |
| `UnparsableTail_IsReportedOnce_AndDoesNotStallTheLiveTail` | "consuming nothing" is named once, and the tail keeps flowing |
| `InertRuntime_StillBeatsTheClock_SoDetachedIsNotMistakenForAppClosed` | un-armed ⇒ heartbeat continues (the 15:43 signature becomes visible) |
| `AttachVerdict_RecordsOffsetLengthAndTheLiveRingIdentity` | the verdict names offset/len/from/cueMap/voices/ring, and reports a dead ring pid as dead |
| `AttachedWithNothingConsumed_IsDetected_NotSilent` | the tap publishing while this runtime consumes nothing logs `DETACHED` once (the worst outcome the card names) |
| `ShippedRelativePaths_ResolveFromTheBinaries_NotOnlyFromTheWorkingDirectory` | the shipped map resolves from the app base dir, not only the CWD |
| `ApplyLiveConfig_ReArmsAnInertRuntime_WithoutAnAppRestart` | the operator's recovery path |
| `WeaponsDisabledInConfig_SaysSoOnDisk_BecauseSilenceLooksIdenticalToAFailedAttach` | the disabled case is on disk too |

## 7. Evidence: a real restart of the shipped host binary

No Elite Dangerous client was running on this machine during the change (`tasklist` shows no
`EliteDangerous64.exe` and no `EdMoza.AvaloniaUI.exe`), so the field capture the card asks for
cannot be produced here. What *was* run is the real host — `EdMoza.Harness.dll live`, the same
`LiveBridge` + `WeaponsBridge` path the GUI uses — against a tap log written by a stand-in for the
in-game tap, started twice with the log never reset (the shape of "app restarted, game kept running"):

```
[app] start 1 @ 12:14:01      tap.log = 0 B
weapons: runtime starting (tap '…/tap.log', journal '…/journal')
weapons: fit anaconda "DEMO" DM-01 - 3 hardpoints
weapons: ATTACHED tap '…/tap.log' exists=True len=0 offset=0 from=tail cueMap '…/cue-map.json' voices=39 journal '…/journal' fit=anaconda ring=absent
[tap] shot 1 appended @ 12:14:04  (tap.log = 74 B) — app stopped @ 12:14:10

[app] start 2 @ 12:14:10      tap.log = 74 B   (NO game restart, NO log reset)
weapons: runtime starting (tap '…/tap.log', journal '…/journal')
weapons: fit anaconda "DEMO" DM-01 - 3 hardpoints
weapons: ATTACHED tap '…/tap.log' exists=True len=74 offset=74 from=tail cueMap '…/cue-map.json' voices=39 journal '…/journal' fit=anaconda ring=absent
[tap] shot 2 appended @ 12:14:13  (tap.log = 148 B) — app stopped @ 12:14:19
```

`weapons-clock.log` in that run (`%EDMOZA_WEAPONS_LOG_DIR%` redirected to a scratch dir):

```
clock tick=… wall=12:14:09.7xx     <- last beat of instance 1
clock tick=78  wall=12:14:10.705   <- first beat of instance 2, ~1 s later
clock tick=… wall=12:14:18.745
```

What this shows, on the shipped binary:

- **re-attach works and is announced** — the second instance attached to an already-running tap and
  wrote the full verdict, including the resolved cue map and `voices=39`;
- **boot protection is intact** — the second instance snapped its watermark to `offset=74`, the live
  END of the log (the trailing shot-1 line included, so a half-written line is not latched past),
  and its tick restarted at the tail instead of replaying pre-attach history;
- **the clock resumes with no game restart**.

What this does *not* show: a classified fire in the second instance. The synthetic event carries a
`obj` id that no real journal ever bound to a hardpoint, so the per-hardpoint attribution drops it
and `weapons-fires.log` stays quiet — that is the correct behaviour for an unknown emitter
(t_a164eae3), not a restart fault. The fire half of acceptance criterion 1 therefore stays with the
operator, and the two commands needed are:

```
# 1. with Elite running and the app running, note the app's start time, then fire one shot
grep -n "ATTACHED\|NOT ATTACHED" "%LOCALAPPDATA%\EDMozaTap\weapons-runtime.log"
# 2. restart only the app, fire again, and compare the last lines of all four files
tail -3 "%LOCALAPPDATA%\EDMozaTap\weapons-runtime.log" "%LOCALAPPDATA%\EDMozaTap\weapons-clock.log" "%LOCALAPPDATA%\EDMozaTap\weapons-fires.log"
```

Expected: `weapons: ATTACHED … from=tail` at the restart second, a `clock …` line in the same second,
and `weapons-fires` `id=… voice=…` within the first fire. If instead `weapons: NOT ATTACHED - …`
appears, the reason is now on disk; if `weapons: DETACHED - the tap published N event(s) but this
runtime consumed 0 …` appears, the ring and the log belong to different installs.