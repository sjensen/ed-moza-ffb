using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace EdMoza.Harness.Models;

/// <summary>
/// epic t_20e2567c — NAMED VOICE data model (V0).
///
/// A named voice is one or more parallel TRACKS played as one labelled gesture;
/// WITHIN a track is a SEQUENCE of timed primitives played one after another.
/// This is a pure DATA container that reuses every existing primitive field
/// (type/mag/dur_ms/period_ms/axis/dir_x/dir_y/phase) — no new primitive
/// semantics, only a NAMING + COMPOSITION wrapper. Three composition rules:
///   - Sequence  = multiple steps in one track's seq, one after another.
///   - Layered   = multiple tracks, each on its OWN block, started together.
///   - Pause     = a mag:0 (constant 0.0) step that holds the block silent for dur_ms.
///
/// Serialized under the config "voices:" section. The seed library keeps a
/// ONE-FOR-ONE snapshot of every existing source-built tuned voice so nothing
/// the operator tuned is lost. NON-DESTRUCTIVE: the existing flat EffectSpec
/// defaults + recorded-defaults overlay are never touched by this model.
/// </summary>
public sealed record Voice(
    /// <summary>Display name shown in the Configure UI (e.g. "Cargo Scoop Down").</summary>
    [property: JsonPropertyName("name")] string Name,
    /// <summary>Block strategy: "auto" (allocate a fresh block) or a fixed slot id.
    /// Every seed voice uses "auto" (the safest default — auto-allocate + release).</summary>
    [property: JsonPropertyName("block")] string Block,
    /// <summary>The parallel tracks played together as one gesture.</summary>
    [property: JsonPropertyName("tracks")] IReadOnlyList<VoiceTrack> Tracks,
    /// <summary>True for ENGINE-SIDE live seams (e.g. the FSD charge sweep — a
    /// live-frequency build, not a fixed primitive list). A seam voice's seq carries
    /// only its BASE feel (start period) for documentation/show==run; the player (V1)
    /// must delegate to the engine seam rather than treat it as a fixed timeline.
    /// Default false = a normal fully-sequenced voice.</summary>
    [property: JsonPropertyName("sweepSeam")] bool SweepSeam = false)
{
    /// <summary>Resolve this voice's single-track primitive timeline into the
    /// engine's <see cref="ScoopPhase"/> representation (the migration seam). For
    /// a 1-track voice this is the ordered sequence of <paramref name="trackIndex"/>
    /// mapped to phases; multi-track voices are layered and must be pinned per track
    /// by the player (V1), not flattened here.</summary>
    public IReadOnlyList<ScoopPhase> ToScoopPhases(int trackIndex = 0)
    {
        if (Tracks is null || Tracks.Count == 0) return Array.Empty<ScoopPhase>();
        var track = Tracks[Math.Clamp(trackIndex, 0, Tracks.Count - 1)];
        if (track.Seq is null || track.Seq.Count == 0) return Array.Empty<ScoopPhase>();
        return track.Seq.Select(s => s.ToScoopPhase()).ToList();
    }
}

/// <summary>One parallel layer of a voice — a SEQUENCE of timed primitives.</summary>
public sealed record VoiceTrack(
    [property: JsonPropertyName("seq")] IReadOnlyList<VoiceStep> Seq);

/// <summary>
/// One timed primitive in a track's sequence. Every field is the existing
/// SDD-8 primitive surface, renamed to the JSON shape: type/mag/dur_ms/
/// period_ms/axis/dir_x/dir_y/phase. A mag:0 step = a pause (holds silent for
/// dur_ms). Intentionally immutable; the JSON deserializer is tolerant (missing
/// optional fields fall back to the engine's conventional defaults).
/// </summary>
public sealed record VoiceStep(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("mag")] double Mag,
    [property: JsonPropertyName("dur_ms")] int DurMs,
    [property: JsonPropertyName("period_ms")] int PeriodMs = WaveformPeriod.DefaultPeriodMs,
    [property: JsonPropertyName("axis")] string Axis = "y",
    [property: JsonPropertyName("dir_x")] int DirX = 0,
    [property: JsonPropertyName("dir_y")] int DirY = 0,
    [property: JsonPropertyName("phase")] int Phase = 0)
{
    /// <summary>Convert this step into the engine's <see cref="ScoopPhase"/>, the
    /// representation FireScoopSequence already paces. A step's dir_x/dir_y are the
    /// phase corners (0 = FORWARD, 18000 = BACKWARD, 9000/27000 lateral), matching
    /// ScoopPhase's DirectionX/DirectionY semantics exactly.</summary>
    public ScoopPhase ToScoopPhase() => new(
        string.IsNullOrWhiteSpace(Type) ? "constant" : Type.Trim().ToLowerInvariant(),
        Mag,
        Math.Max(0, DurMs),
        PeriodMs > 0 ? PeriodMs : WaveformPeriod.DefaultPeriodMs,
        string.IsNullOrWhiteSpace(Axis) ? "y" : Axis.Trim().ToLowerInvariant(),
        DirX,
        DirY,
        Phase);
}
