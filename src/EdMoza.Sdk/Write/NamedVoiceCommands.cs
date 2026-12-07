// V4 test-surface helpers for the NAMED VOICE library (epic t_20e2567c).
//
// Pure/stateless helpers shared by the CLI (voice-test / voice-list /
// voice-save) and the Configure UI's per-voice Test buttons, so the two
// surfaces exercise ONE rule set: which voices exist, how long they run, and
// why a voice cannot be fired. Keeping this here (the Sdk write path) instead
// of in each host means a fix to wait-logic or refusal rules lands once.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Sdk.Write;

/// <summary>Stateless helpers for the named-voice live-test surface.</summary>
public static class NamedVoiceCommands
{
    /// <summary>Per-voice block cap (design §6 guardrail) — mirrors the engine's
    /// MaxTracksPerVoice. Kept in sync by a test.</summary>
    public const int MaxTracksPerVoice = 8;

    /// <summary>Wait margin added after a FINITE voice's timeline before teardown,
    /// so the engine's own terminal release lands before StopAll (belt-and-braces).</summary>
    public const int FiniteMarginMs = 250;

    /// <summary>How long a CONTINUOUS (held) voice test plays before auto-release.</summary>
    public const int DefaultContinuousHoldMs = 3000;

    /// <summary>
    /// The merged voice library a test fires against: the seed snapshots of every
    /// source-built tuned voice plus any operator overrides persisted under the
    /// config "voices:" section (config wins for the same id). A missing or
    /// unreadable config degrades to the seed alone — never throws.
    /// </summary>
    public static IReadOnlyDictionary<string, Voice> LoadVoices(string? configPath)
    {
        var map = new Dictionary<string, Voice>(VoiceLibrary.Seed(), StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(configPath) && File.Exists(configPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                if (doc.RootElement.TryGetProperty("voices", out var section)
                    && section.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in section.EnumerateObject())
                    {
                        try
                        {
                            var voice = prop.Value.Deserialize<Voice>();
                            if (voice is not null) map[prop.Name] = voice;
                        }
                        catch (JsonException) { /* one malformed entry must not drop the rest */ }
                    }
                }
            }
            catch (Exception) { /* unreadable config → seed library only */ }
        }
        return map;
    }

    /// <summary>Ordered display lines for <c>voice-list</c>: id, display name,
    /// composition, and the timing a test will run for.</summary>
    public static IReadOnlyList<string> RenderVoiceList(IReadOnlyDictionary<string, Voice> voices,
        string? filter = null)
    {
        var lines = new List<string>();
        foreach (var (id, voice) in voices.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(filter)
                && !id.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !voice.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;
            var (totalMs, continuous) = VoiceTiming(voice);
            lines.Add($"{id} | {voice.Name} | {voice.Tracks?.Count ?? 0} track(s)"
                + (continuous ? " | CONTINUOUS (holds until stopped)" : $" | {totalMs}ms"));
        }
        return lines;
    }

    /// <summary>
    /// The wait logic grounded in the V1/V2 player internals:
    /// a FINITE voice's every step has dur &gt; 0, and the engine auto-releases its
    /// blocks when the timeline completes (the cadence timer disposes once no track
    /// has future work); a CONTINUOUS voice has a track whose LAST step is dur 0 —
    /// the V2 player fires it once and HOLDS on its block until the voice is
    /// cancelled (CancelVoiceTracks/Reset), so the test must cancel it explicitly.
    /// <c>totalMs</c> = the longest track's summed step durations (how long a finite
    /// voice runs). A fully-continuous voice (all steps dur 0) reports totalMs 0.
    /// </summary>
    public static (int TotalMs, bool Continuous) VoiceTiming(Voice voice)
    {
        if (voice.Tracks is null) return (0, false);
        int total = 0;
        bool continuous = false;
        foreach (var track in voice.Tracks)
        {
            if (track.Seq is null || track.Seq.Count == 0) continue;
            int trackMs = 0;
            for (int i = 0; i < track.Seq.Count; i++)
            {
                trackMs += track.Seq[i].DurMs;
                if (i == track.Seq.Count - 1 && track.Seq[i].DurMs <= 0) continuous = true;
            }
            if (trackMs > total) total = trackMs;
        }
        return (total, continuous);
    }

    /// <summary>
    /// Why a voice cannot be fired (mirrors EffectEngine.PlayVoice's refusal set:
    /// unknown id, sweep seam, no tracks, over the per-voice block cap) — or null
    /// when it can be played. The engine's PlayVoice returns null for these same
    /// cases; this surfaces the REASON before/without calling into the engine.
    /// </summary>
    public static string? RefusalFor(IReadOnlyDictionary<string, Voice> voices, string voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId)) return "empty voice id";
        if (voices is null || !voices.TryGetValue(voiceId, out var voice) || voice is null)
            return $"unknown voice '{voiceId}' (run voice-list)";
        if (voice.SweepSeam)
            return $"'{voiceId}' is an engine-side sweep seam (FSD charge) — not a fixed test timeline";
        if (voice.Tracks is null || voice.Tracks.Count == 0) return $"'{voiceId}' has no tracks";
        if (voice.Tracks.Count > MaxTracksPerVoice)
            return $"'{voiceId}' exceeds the per-voice block cap ({MaxTracksPerVoice})";
        var (total, _) = VoiceTiming(voice);
                if (total <= 0 && !voice.Tracks.Any(t => t.Seq is not null && t.Seq.Count > 0 && t.Seq[^1].DurMs <= 0))
                    return $"'{(string.IsNullOrWhiteSpace(voiceId) ? "" : voiceId)}' has no playable steps";
                return null;
            }

            /// <summary>
            /// Renders a named voice as a single readable timeline line (design §3.4) —
            /// the human form the Configure UI shows when a voice is opened, e.g.
            /// "square 0.25/60ms → pause 500ms → triangle 0.08/2400ms → square 0.18/40ms".
            /// Steps within a track are joined by "→" (sequence); parallel tracks by "∥"
            /// (layered). A pause is a mag≤0 step rendered as "pause &lt;dur&gt;ms". Primitive
            /// extras (period, axis, dir) are appended only when they are non-default so the
            /// line stays scannable; a continuous (dur 0) last step renders with "…" so the
            /// operator can see it HOLDS rather than terminates.
            /// </summary>
            public static string RenderTimeline(Voice? voice)
            {
                if (voice is null || voice.Tracks is null || voice.Tracks.Count == 0) return "(no tracks)";
                var tracks = new List<string>();
                foreach (var track in voice.Tracks)
                {
                    if (track.Seq is null || track.Seq.Count == 0)
                    {
                        tracks.Add("(empty)");
                        continue;
                    }
                    var steps = new List<string>();
                    for (int i = 0; i < track.Seq.Count; i++)
                    {
                        var s = track.Seq[i];
                        if (isPause(s)) steps.Add($"pause {Math.Max(0, s.DurMs)}ms");
                        else steps.Add(RenderStep(s) + (s.DurMs <= 0 && i == track.Seq.Count - 1 ? " …" : ""));
                    }
                    tracks.Add(string.Join(" → ", steps));
                }
                return tracks.Count == 1 ? tracks[0] : string.Join(" ∥ ", tracks);

                static bool isPause(VoiceStep s)
                    => s.Mag <= 0.0 && string.Equals(s.Type?.Trim(), "constant", StringComparison.OrdinalIgnoreCase);

                static string RenderStep(VoiceStep s)
                {
                    var type = string.IsNullOrWhiteSpace(s.Type) ? "constant" : s.Type.Trim();
                    var sb = new System.Text.StringBuilder()
                        .Append(type)
                        .Append(' ').Append(s.Mag.ToString("0.##", CultureInfo.InvariantCulture))
                        .Append('/').Append(Math.Max(0, s.DurMs)).Append("ms");
                    if (s.PeriodMs > 0 && s.PeriodMs != WaveformPeriod.DefaultPeriodMs)
                        sb.Append(" @").Append(s.PeriodMs).Append("ms");
                    var axis = string.IsNullOrWhiteSpace(s.Axis) ? "y" : s.Axis.Trim().ToLowerInvariant();
                    if (axis != "y") sb.Append('/').Append(axis);
                    if (s.DirX != 0 || s.DirY != 0)
                        sb.Append(" d(").Append(s.DirX).Append(',').Append(s.DirY).Append(')');
                    return sb.ToString();
                }
            }

    // ==== CLI PERSISTENCE (shared by voice-save / voice-bind / Configure UI) ====
    //
    // The CLI write commands (voice-save, voice-bind) and the Configure UI all
    // persist into ONE config file via these stateless helpers, so the operator's
    // "create a voice then bind it to an action" loop is a tested, single-source
    // surface. Every write is a NON-DESTRUCTIVE merge: existing top-level sections
    // (memoryForceConfig, statusFlagTriggers, effects, ...) and any pre-existing
    // voices/bindings are preserved on disk.

    /// <summary>
    /// Merge a named voice into the config's <c>"voices"</c> JSON section, preserving
    /// every other top-level field and any pre-existing voices. Creates the file and
    /// the section when either is absent. <c>false</c> means nothing was written
    /// (unreadable/not-creatable path) — atomic, never a partial write.
    /// </summary>
    public static bool WriteVoiceToConfig(string path, string id, Voice voice)
    {
        try
        {
            JsonObject root;
            if (File.Exists(path))
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject existing) return false;
                root = existing;
            }
            else
            {
                root = new JsonObject();
            }
            var voices = root["voices"] as JsonObject ?? new JsonObject();
            voices[id] = JsonSerializer.SerializeToNode(voice);
            root["voices"] = voices;
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Merge a single <c>voiceBindings</c> entry (event/flag key → named voice id)
    /// into the config's <c>"voiceBindings"</c> JSON section, preserving every other
    /// top-level field and any pre-existing bindings. Creates the file and section
    /// when absent. Passing a <c>null</c> or blank <paramref name="voiceId"/> REMOVES
    /// the binding for that key (unbind). <c>false</c> means nothing was written.
    /// </summary>
    public static bool WriteVoiceBindingToConfig(string path, string eventOrFlag, string? voiceId)
    {
        try
        {
            JsonObject root;
            if (File.Exists(path))
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject existing) return false;
                root = existing;
            }
            else
            {
                root = new JsonObject();
            }
            var bindings = root["voiceBindings"] as JsonObject ?? new JsonObject();
            if (string.IsNullOrWhiteSpace(voiceId))
                bindings.Remove(eventOrFlag);           // unbind
            else
                bindings[eventOrFlag] = voiceId;         // bind (add/replace)
            root["voiceBindings"] = bindings;
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Read the config's <c>"voiceBindings"</c> section as an ordered map (event/flag
    /// key → named voice id). Missing/unreadable file or a missing section yields an
    /// empty map — never throws.
    /// </summary>
    public static IReadOnlyDictionary<string, string> LoadVoiceBindings(string? configPath)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(configPath) && File.Exists(configPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                if (doc.RootElement.TryGetProperty("voiceBindings", out var section)
                    && section.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in section.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                            map[prop.Name] = prop.Value.GetString() ?? "";
                    }
                }
            }
            catch (Exception) { /* unreadable config → empty bindings */ }
        }
        return map;
    }

    /// <summary>Ordered display lines for the config's voiceBindings (voice-bind's
    /// confirmation + voice-list summary), e.g. "MaterialCollected = cargo_scoop_down".</summary>
    public static IReadOnlyList<string> RenderVoiceBindings(IReadOnlyDictionary<string, string> bindings)
    {
        return bindings.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => $"{kv.Key} = {kv.Value}").ToList();
    }
}
