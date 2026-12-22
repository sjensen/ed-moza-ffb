using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// M3-UI-WIRING: converts the UI editor's <see cref="Config"/> into the
    /// harness's <see cref="EngineRuntimeConfig"/> so the engine runs off the
    /// SAME values the user edits. Only enabled effects are forwarded; the
    /// logical effect id becomes the engine override key.
    /// </summary>
    public static class ConfigMapper
    {
        public static EngineRuntimeConfig ToRuntime(Config config)
        {
            // t_85278799 + complementary-model scope change: BOTH sources coexist —
            // there is no source switch. MOZA fires all 8 ED events natively, so our
            // engine SKIPS every overlapping recipe by default (all toggles off);
            // enabling a toggle TAKES that event OVER from MOZA, removing its overlaps
            // from the suppressed set so OUR engine fires them instead. This is a
            // mapping decision only — the user's catalog Enabled flags are untouched.
            var suppressed = config.MozaEvents.SuppressedOverlappingOurEffectIds();
            // Normalize: null or empty both mean "nothing suppressed"; keep it a single
            // null when the operator has taken over every overlapping event.
            if (suppressed is not null && suppressed.Count == 0) suppressed = null;

            var effects = new List<EffectSpec>();
            foreach (var e in config.Effects)
            {
                if (suppressed is not null && suppressed.Contains(e.Id))
                    continue; // overlapping effect — MOZA covers it by default, skip to avoid double FFB
                // t_84d726f1 / ffb-save: a recorded default (EffectTuning overlay,
                // written by `ffb-save --voice <id>` / GUI Record-as-default) wins over
                // the config row so the ENGINE runs what was recorded. shown is kept in
                // sync on load via ReconcileRecordedDefaults; here is the run-side seam.
                string ovType = "sine"; double ovMag = 0; int ovDur = 0;
                string ovAxis = "y"; int ovPeriod = 200; int ovDirX = 0; int ovDirY = 0;
                if (EdMoza.Harness.Engine.EffectTuning.TryResolveVoice(e.Id,
                        ref ovType, ref ovMag, ref ovDur, ref ovAxis, ref ovPeriod,
                        ref ovDirX, ref ovDirY))
                {
                    var ovSpec = HarnessEffectBuilder.Build(e.Id, e.Enabled, ovType, ovMag,
                        ovDur, ovAxis, frequencyHz: 0, periodMsOverride: ovPeriod,
                        directionX: ovDirX, directionY: ovDirY);
                    if (ovSpec is not null) effects.Add(ovSpec);
                    continue;
                }
                // Direction MUST ride the config path: the AB6 only engages the X motor when a
                // valid lateral corner (9000 left / 27000 right) is on the wire, so a
                // direction-less X effect is silently dead. Dropping it here is why the locked
                // DockingDenied recipe (square 0.05 / x / dirX 9000) could not be felt and got
                // "fixed" by moving it to Y at 9x the magnitude (operator: wrong voice, 2026-12-22).
                var dir = e.Direction ?? Array.Empty<int>();
                var spec = HarnessEffectBuilder.Build(
                    e.Id, e.Enabled, e.Type.ToString(), e.Mag, e.DurationMs, e.Axis.ToString(),
                    e.FrequencyHz,
                    directionX: dir.Length > 0 ? dir[0] : 0,
                    directionY: dir.Length > 1 ? dir[1] : 0);
                if (spec is not null) effects.Add(spec);
            }

            return new EngineRuntimeConfig(
                config.TelemetryDir,
                config.MasterGain,
                effects,
                ToMemory(config),
                // t_85278799: pass the suppressed cause set to the engine's fire-point
                // gate as well — dropping the override alone would let the EffectMap
                // DEFAULT recipe re-emit on the same cause, so the set is what actually
                // guarantees no double-fire at the engine layer.
                suppressed,
                // t_b3e5a391: the Status Flag triggers section (per-flag voices + edge).
                ToStatusTriggers(config),
                // t_f2113616 V3: the named VOICE LIBRARY (id→Voice) + the voiceBindings
                // map (event-or-flag key → named voice id). Forwarded to the engine via
                // HarnessHost.ApplyConfig → SetVoices / SetVoiceBindings. This closes the
                // production-seeding gap: without it the rig's engine library stays empty
                // and every named voice resolves as unknown. Empty maps → null (no change).
                config.Voices is { Count: > 0 } ? config.Voices : null,
                config.VoiceBindings is { Count: > 0 } ? config.VoiceBindings : null);
        }

        /// <summary>
        /// t_b3e5a391: fold the Configure UI's Status Flag triggers into the engine's
        /// voice set. Only ENABLED flags are forwarded (each carries its bound edge);
        /// disabled rows are dropped so an unused flag can never preempt the generic
        /// flag row. Null means "no owned flags" — today's unchanged behavior.
        /// </summary>
        private static List<StatusFlagTriggerSpec>? ToStatusTriggers(Config config)
        {
            var triggers = config.StatusFlagTriggers;
            if (triggers is null || triggers.Count == 0) return null;
            var list = new List<StatusFlagTriggerSpec>();
            foreach (var (flag, t) in triggers)
            {
                if (t is null || !t.Enabled) continue;
                var spec = HarnessEffectBuilder.Build(
                    flag, true, t.Type.ToString(), t.Mag, t.DurationMs, t.Axis.ToString(),
                    t.FrequencyHz);
                if (spec is null) continue;
                list.Add(new StatusFlagTriggerSpec(flag, spec, ToEngineEdge(t.Edge)));
            }
            return list.Count == 0 ? null : list;
        }

        private static StatusFlagEdge ToEngineEdge(FlagEdge e) => e switch
        {
            FlagEdge.Set => StatusFlagEdge.Set,
            FlagEdge.Cleared => StatusFlagEdge.Cleared,
            _ => StatusFlagEdge.Both,
        };

        /// <summary>
        /// M3-MEM-WIRE: fold the two independent UI memory surfaces — the read
        /// telemetry config (kill-switch on MemoryTelemetry.Enabled) and the
        /// separate force surface (memoryForces) — into the harness runtime
        /// memory config. When the kill-switch is off, memory is fully off.
        /// </summary>
        private static MemoryRuntimeConfig? ToMemory(Config config)
        {
            var tel = config.MemoryTelemetry;
            if (tel is null || !tel.Enabled) return MemoryRuntimeConfig.Off();

            var f = config.MemoryForces;
            var force = f is null
                ? EdMoza.Harness.Engine.MemoryForceConfig.Defaults()
                : new EdMoza.Harness.Engine.MemoryForceConfig(
                    f.Enabled,
                    string.IsNullOrWhiteSpace(f.Channel) ? "Surge" : f.Channel.Trim(),
                    string.IsNullOrWhiteSpace(f.Axis) ? "both" : f.Axis.Trim().ToLowerInvariant(),
                    Clamp(f.Threshold, 0.0, 1000.0),
                    Clamp(f.Scale, 0.0, 10.0),
                    Clamp(f.MaxForce, 0.0, 1.0),
                    Clamp(f.Damping, 0.0, 1.0),
                    Max0(f.AttackMs),
                    Max0(f.DecayMs));

            return new MemoryRuntimeConfig(
                true,
                string.IsNullOrWhiteSpace(tel.ProcessName) ? "EliteDangerous64" : tel.ProcessName.Trim(),
                string.IsNullOrWhiteSpace(tel.Source) ? "wagnard-xml" : tel.Source.Trim(),
                tel.GameVersion ?? "",
                (int)Clamp((double)tel.SampleHz, 1.0, 200.0),
                force,
                ParseSurvivorBases(tel.SurvivorBases),
                // t_37863d97: arm the atmosphere/glide air-resistance channel by default
                // whenever memory telemetry is enabled, so the operator FEELS it out of
                // the box (its own Enabled flag still gates). No UI toggle yet — the
                // config surface it lands on is the knob, hence PROTO-2-calibrate.
                EdMoza.Harness.Engine.AtmosphereForceConfig.Defaults(),
                // t_c58e1c60: arm the MOZA FFB TRANSLATION layer (the vector-matched
                // force: Surge→constant G-pull, Sway/Heave→sine texture) by default
                // whenever memory telemetry is enabled. Without this the vector voices
                // are never emitted (the GUI path left Translation=null → layer OFF);
                // Defaults() carries its own per-voice Enabled kill-switches.
                // t_thrustperaxis (2026-10-16): the operator's per-axis enable switches
                // + curve exponent on the 360 thrust voice flow straight through — a
                // disabled axis is silent on the wire, and the exponent is the G-curve.
                ThrustTranslation(f),
                // t_a5017a23: arm the GLIDE SWAY channel by default whenever memory
                // telemetry is enabled, so the operator FEELS the subtle directional
                // sway on glide entry out of the box (its own Enabled/Amplitude knobs
                // still gate and are the PROTO-2-calibrate surface). Null → channel OFF.
                EdMoza.Harness.Engine.GlideSwayConfig.Defaults(),
                // t_360thrust: arm the SWAY FIGURE-8 TEXTURE by default — a gentle, slow
                // "sideways-8" swell on the lateral (X) sway magnitude of the thrust voice
                // (its own Enabled/Amplitude knobs still gate and are the calibrate surface).
                EdMoza.Harness.Engine.SwayFigure8Config.Defaults(),
                // t_6bd03ec5 / W13-DEV: version-matched offsets at startup — carry the
                // operator's mandate (autoUpdateOffsets defaults TRUE; offsetsSource
                // defaults to the pinned Wagnard URL) straight onto the runtime surface.
                // The host fetches a version-matched table (bounded, verified-before-adopt)
                // only when auto-update is on AND no local table matches.
                tel.AutoUpdateOffsets,
                string.IsNullOrWhiteSpace(tel.OffsetsSource) ? null : tel.OffsetsSource.Trim());
        }

        /// <summary>
        /// t_thrustperaxis (2026-10-16): build the 360 thrust translation config from the
        /// GUI "Thrust Vectors" section — honoring the operator's per-axis enable switches
        /// (EnableThrustX/Y silence the sway/X or surge/Y axis on the wire, independently)
        /// and the curve exponent (the G-curve the write path applies). Falls back to the
        /// shipped Defaults() when the section is absent.
        /// </summary>
        private static MotionTranslationConfig ThrustTranslation(MemoryForceConfig? f)
        {
            if (f is null) return MotionTranslationConfig.Defaults();
            // v3.4 / v3.4.1: the GUI "SRV Surge Scale" / "SRV Sway Scale (X)" knobs map onto
            // the harness thrust config's SRV-only per-axis scales. Clamped [0,2] like the
            // surge/sway per-axis gains.
            return MotionTranslationConfig.Thrust(
                exponent: Clamp(f.Exponent, 0.1, 5.0),
                enableX: f.EnableThrustX,
                enableY: f.EnableThrustY,
                gMax: Clamp(f.GMax, 1.0, 10.0),
                surgeGain: Clamp(f.SurgeGain, 0.0, 2.0),
                swayGain: Clamp(f.SwayGain, 0.0, 2.0),
                srvSurgeScale: Clamp(f.SrvSurgeScale, 0.0, 2.0),
                srvSwayScale: Clamp(f.SrvSwayScale, 0.0, 2.0),
                // v3.6 (operator): the FSD/supercruise thrust GAIN knob, clamped [0,2] exactly
                // like the per-axis/SRV scales so a bad/bogus value cannot overshoot the motor.
                fsdThrustScale: Clamp(f.FsdThrustScale, 0.0, 2.0));
        }

        /// <summary>
        /// Parse the operator's memscan narrowing feed (--bases / config field) — a
        /// comma-separated hex base list like "1000002000,1000020588". Malformed tokens are
        /// dropped so no garbage address reaches the live tracker. Empty => full re-scan.
        /// </summary>
        public static IReadOnlyList<long> ParseSurvivorBases(string? raw)
        {
            var result = new List<long>();
            if (string.IsNullOrWhiteSpace(raw)) return result;
            foreach (var tok in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (long.TryParse(tok.Trim(), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out long baseVal))
                    result.Add(baseVal);
            }
            return result;
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
        private static int Max0(int v) => v < 0 ? 0 : v;
    }
}
