// M3-UI-WIRING + M3-MEM-WIRE seam: the data contract the AvaloniaUI editor hands
// the harness engine, plus the diagnostics snapshot it reads back. Lives in the
// harness so the wiring is reproduced and tested by the harness test project —
// the UI just delegates to it.

using System.Collections.Generic;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Host;

/// <summary>
/// The runtime subset of the UI config that drives the engine. Effects are
/// already translated to <see cref="EffectSpec"/> (only enabled ones) by the UI
/// via <see cref="HarnessEffectBuilder"/>. Memory carries the read+force surface
/// of the memory-motion path (its independent kill-switch), or null when off.
/// There is deliberately NO StatusPollHz here anymore (t_277c3858): ingest is
/// event-driven (FileSystemWatcher) with only a fixed internal fallback poll,
/// so a user-facing poll-rate knob would be dead config.
/// </summary>
public sealed record EngineRuntimeConfig(
    string? TelemetryDir,
    double MasterGain,
    IReadOnlyList<EffectSpec> Effects,
    MemoryRuntimeConfig? Memory = null,
    // t_85278799: the overlap suppression set — cause names whose recipes must never
    // fire (MOZA covers them natively by default, so our engine skips them at the
    // fire-point gate; enabling a toggle removes that event's overlaps so ours fires
    // them instead). Fed to the engine's fire-point gate so NO our-recipe (override
    // or EffectMap default) double-fires. Null/empty here means nothing is suppressed
    // (engine seam default); a normal config supplies the full set via ConfigMapper.
    IReadOnlySet<string>? SuppressedEffects = null,
    // t_b3e5a391: the STATUS FLAG TRIGGERS section — the per-flag voices the
    // Configure UI binds. Null/empty = no owned flags (today's existing flag
    // behavior unchanged). Fed to the engine's HandleFlagTransition gate.
    IReadOnlyList<StatusFlagTriggerSpec>? StatusFlagTriggers = null,
    // t_f2113616 V3: the NAMED VOICE LIBRARY — the id→Voice map the engine resolves
    // voiceBindings (and any PlayVoice call) against. Null/empty = the engine's
    // library stays empty (today's behavior). Fed via HarnessHost.ApplyConfig →
    // EffectEngine.SetVoices. Without this the production rig never seeds its
    // library and every named voice resolves as unknown — this closes that gap.
    IReadOnlyDictionary<string, Voice>? Voices = null,
    // t_f2113616 V3: the VOICE BINDINGS map — event-or-flag-transition key →
    // named voice id (the config "voiceBindings:" section). Null/empty = no
    // bindings (legacy flat behavior preserved). Fed via HarnessHost.ApplyConfig →
    // EffectEngine.SetVoiceBindings. Resolution precedence: voice binding →
    // per-effect override → flat EffectSpec default; suppression/overlap and
    // SRV-vs-ship gating apply identically to a bound cause.
    IReadOnlyDictionary<string, string>? VoiceBindings = null)
{
    /// <summary>True when a memory-motion source should be run under this config.</summary>
    public bool MemoryEnabled => Memory is not null && Memory.Enabled;
}

/// <summary>Diagnostics summary for the memory-motion path (M3-MEM-WIRE).</summary>
public sealed record MemoryStatus(
    bool Enabled,          // whether the path was requested (config kill-switch)
    string State,          // "on" | "stale" | "no-process" | "off" | "no-signal" | "replay"
    string Source,         // "live" | "replay" | "none"
    int Signals,           // real count of memory-motion signals the bridge emitted
    int? AttachedPid = null,  // OS pid of the attached process, surfaced separately
                            // — never stuffed into the Signals slot
    // t_e1df8409: the LOCKED-STRUCT live readout. LockedBase is "the specific mem address
    // that has been set" — the winner the tracker narrowed to. When it is set (with a
    // non-empty CandidateReadout), the Diagnostics pane surfaces the LIVE per-tick table
    // (each survivor's Speed/Pitch/Roll/Yaw) so the operator watches which struct tracks
    // the stick. GameState rides the journal-driven game-state alongside. All default
    // null/absent so memory off / not-yet-set stays as before.
    long? LockedBase = null,
    string? CandidateReadout = null,
    string? GameState = null,
    // t_6c6bb70a: the always-on "Live Values" panel is fed by the constant monitor.
    // The bridge RETAINS the last RAW sample it read into LastSample, surfaced here so
    // the Diagnostics pane can show the CURRENT values the engine reads (Yaw/Pitch/Roll/
    // Surge/Sway/Heave/Speed) regardless of the attached process or rung. Null until the
    // first successful read / whenever the bridge has no recent sample.
    MemorySample? LiveSample = null,
    // W13 rework (t_eab859f7): the version gate must be VISIBLE, not just a warn line. These
    // carry the live game version the journal reported, the offset table version actually
    // served/selected, the classification verdict (match / point-drift / assume-latest /
    // stale), whether that table is verified for this build, and the honest one-line reason
    // the Diagnostics pane renders (e.g. "no offset table for live 4.6.0.1 — service refused;
    // restart after updating offsets"). All default null/true so existing construction sites
    // are untouched.
    string? LiveGameVersion = null,
    string? TableVersion = null,
    string? OffsetsVerdict = null,
    bool OffsetsVerified = true,
    string? StatusDetail = null)
{
    public static MemoryStatus Off() => new(false, "off", "none", 0);

    /// <summary>True when a specific lock address has been set and carries a live readout —
    /// the gate that makes the Diagnostics "Locked Struct (live)" pane visible.</summary>
    public bool HasLockedCandidates
        => LockedBase is not null && !string.IsNullOrEmpty(CandidateReadout);

    /// <summary>True when the memory monitor has a current raw sample to show — the gate
    /// that makes the Diagnostics "Live Values" pane show real values (else the placeholder).</summary>
    public bool HasLiveSample => LiveSample is not null;
}

/// <summary>
/// The snapshot of live engine state a diagnostics tab should display: cause /
/// signal totals, dropped-without-effect count, latency stats (target ≤50ms /
/// desired ≤100ms), the recent event log, and the M3-MEM-WIRE memory-path status.
/// </summary>
public sealed record HarnessSnapshot(
    bool Running,
    string Mode,               // "live" | "replay" | "idle"
    string? TelemetryDir,
    int TotalCauses,
    int TotalSignals,
    int DroppedNoEffect,
    LatencySummary Latency,
    double LiveLatencyMs,
    IReadOnlyList<LogRecord> Log,
    MemoryStatus? Memory = null,
    // t_clockcomp: Diagnostics-visible clock-drift state (0 / Unobserved when n/a).
    double ClockOffsetSeconds = 0.0,
    string ClockOffsetStatus = "Unobserved");