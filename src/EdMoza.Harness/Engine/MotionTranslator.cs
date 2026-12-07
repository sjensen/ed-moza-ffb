// M3-MEM-WIRE + t_c58e1c60: the MOZA FFB translation-layer conditioner — turns the
// raw multi-axis memory motion (Surge/Sway/Heave G) into a bundle of BOUNDED stick
// forces, one per recipe voice, each with its own conditioning (this is the PRD
// §4b #3 "haptic feedback not a motion rig" rule applied per axis).
//
// 360 THRUST (2026-10-16, ffb-couple verified): the DEFAULT recipe is a SINGLE
// "Thrust" voice that produces TWO INDEPENDENT AXIS FORCES from live surge + sway
// (see ThrustVector):
//   (1) a Y-axis constant scaled to surge (forward/back),
//   (2) an X-axis constant scaled to sway (left/right).
// Each is on its OWN effect block; the AB6 composites them into the correct
// diagonal, giving a CONTINUOUS 360 (no corner snap, no 8-point routing). The
// heave Z-axis voice is REMOVED (caused the 2026-10-16 oscillation regression).
// Legacy single-channel voices (Surge/Sway/Heave) still pass through the generic
// per-channel conditioning unchanged, so programmatic multi-voice configs work.
//
// Voice conditioning pipeline (PRD §4b #3 ordering, mirrors HapticConditioner):
//   gating/threshold -> high-pass (texture only, rejects DC drift so a constant
//   offset can't grind the stick) -> attack/decay envelope -> low-pass damping ->
//   magnitude scaling -> per-voice MaxForce cap -> layer MasterGain.
//
// Output magnitudes are in [0,1]. An absent channel (NaN from a sanity-gated /
// stale read), a below-threshold value, a disabled voice, or no-signal all resolve
// to silence — never garbage, never fabricated motion. Deterministic and bounded so
// the WIRE is unit-testable headlessly with synthetic memory samples / replay.

using System;
using System.Linq;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Engine;

/// <summary>One translated voice: ready for the effect engine on its own block.</summary>
public sealed record TranslatedVoice(
    string EffectName,
    string EffectType,
    double Magnitude,
    string Axis,
    bool Engaged,
    int DirectionX = 0,    // lateral direction corner for single-X constant; 0 otherwise
    int DirectionY = 0)    // longitudinal direction corner for single-Y constant; 0 otherwise
{
    public static TranslatedVoice Silent(TranslationVoiceConfig cfg)
        => new(cfg.EffectName, cfg.EffectType, 0.0, cfg.Axis, false);
    public bool IsSilent => Magnitude <= 0.0;
}

/// <summary>The full translation output for one tick — one bounded force per voice.</summary>
public sealed record MotionTranslation(IReadOnlyList<TranslatedVoice> Voices)
{
    public static MotionTranslation Empty() => new(Array.Empty<TranslatedVoice>());
    public bool IsSilent => Voices.All(v => v.IsSilent);
}

/// <summary>
/// Stateful per-tick translator. Thread-safe via the owning bridge (a single
/// sampler thread owns Step); Reset() clears smoothing/envelope/high-pass state.
/// Applies the layer MasterGain to every enabled voice and clamps to [0,1].
/// </summary>
public sealed class MotionTranslator
{
    private readonly MotionTranslationConfig _config;
    private readonly VoiceState[] _voices;
    private readonly SwayFigure8Config? _figure8;   // t_360thrust sway texture (null = off)
    // Sway (X/lateral) softness is now a per-axis GAIN on the MotionTranslationConfig
    // (SwayGain default 0.6) — the operator's Thrust Vectors surge/sway lightening knobs
    // (2026-10-16, Option B). Surge (Y) gain default 1.0.
    private double _figure8Phase;                    // slow Lissajous phase (rad)
    private double _lastStepT = double.NaN;          // figure-8 dt anchor

    public MotionTranslator(MotionTranslationConfig config, SwayFigure8Config? figure8 = null)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));
        _config = config;
        _figure8 = figure8;
        _voices = (config.Voices ?? Array.Empty<TranslationVoiceConfig>())
            .Select(v => new VoiceState(v))
            .ToArray();
    }

    public MotionTranslationConfig Config => _config;

    /// <summary>
    /// Wire a change-gated thrust telemetry line (t_logflood 2026-10-16): the operator
    /// wants to SEE the exact surge/sway -> Y/X magnitudes sent per frame to tune sway.
    /// The bridge routes this to the EventLog (durable file + Live Log). Setting it
    /// arms per-StepThrust emission; null (default) = quiet. Forwarded to every voice
    /// (each owns its thrust-axis emission state).
    /// </summary>
    public void SetThrustTelemetry(Action<string>? telemetry)
    {
        foreach (var v in _voices) v.SetThrustTelemetry(telemetry);
    }

    public void Reset()
    {
        foreach (var v in _voices) v.Reset();
        _figure8Phase = 0.0;
        _lastStepT = double.NaN;
    }

    /// <summary>
    /// Translate one memory sample at monotonic time <paramref name="nowSec"/> into
    /// a bundle of bounded, smoothed per-voice forces. Successive calls with the
    /// same time advance no envelope time (idempotent per timestamp). A null sample
    /// or a disabled layer resolves to silence (never fabricated motion).
    /// </summary>
    public MotionTranslation Step(MemorySample? sample, double nowSec, double? surgeGainOverride = null,
        double? swayGainOverride = null)
    {
        if (_config is null || !_config.Enabled) return MotionTranslation.Empty();
        if (sample is null) return Silent();

        var result = new List<TranslatedVoice>(_voices.Length * 2);
        // t_360thrust sway figure-8: advance the slow Lissajous phase for this tick and
        // derive a gain in [figure8Low, 1] applied ONLY to the lateral (X) sway magnitude —
        // a gentle lazy "sideways-8" swell on the throttle axis, never on the Y/surge axis.
        double figure8Gain = 1.0;
        if (_figure8 is not null && _figure8.Enabled)
        {
            double dt = (double.IsNaN(_lastStepT) || nowSec <= _lastStepT) ? 0.0 : nowSec - _lastStepT;
            _lastStepT = nowSec;
            double hz = Math.Max(0.001, ClampFigure8Hz(_figure8.FrequencyHz));
            _figure8Phase += dt * 2.0 * Math.PI * hz;
            // Slow Lissajous wave in [0,1]; gain oscillates [1-Amp, 1] so the axial sway
            // push stays as the legible floor while the crest traverses a gentle figure-8.
            double amp = Math.Clamp(_figure8.Amplitude, 0.0, 1.0);
            double wave = 0.5 + 0.5 * Math.Sin(_figure8Phase);
            figure8Gain = (1.0 - amp) + amp * wave;      // in [1-Amp, 1]
        }

        for (int i = 0; i < _voices.Length; i++)
        {
            var v = _voices[i];
            if (string.Equals(v.Cfg.Channel, "Thrust", StringComparison.OrdinalIgnoreCase))
            {
                // Thrust always expands to its two axis voices (Y=surge, X=sway) so the
                // write path sees stable distinct blocks; a disabled thrust voice yields
                // both axes silent (still distinct ids, so a later enable re-engages cleanly).
                result.AddRange(!v.Cfg.Enabled
                    ? SilentThrustAxes(v.Cfg)
                    : v.Step(sample, nowSec, _config.MasterGain, figure8Gain,
                        _config.EnableThrustX, _config.EnableThrustY, _config.GMax,
                        surgeGainOverride ?? _config.SurgeGain,
                        swayGainOverride ?? _config.SwayGain));
                continue;
            }
            if (!v.Cfg.Enabled)
            {
                result.Add(TranslatedVoice.Silent(v.Cfg));
                continue;
            }
            result.AddRange(v.Step(sample, nowSec, _config.MasterGain, 1.0)); // figure-8 is thrust-X only
        }
        return new MotionTranslation(result);
    }

    private static IReadOnlyList<TranslatedVoice> SilentThrustAxes(TranslationVoiceConfig cfg)
    {
        var y = ThrustVector.SurgeSwayToAxes(0.0, 0.0);
        return new TranslatedVoice[]
        {
            new(cfg.EffectName + "_y", cfg.EffectType, 0.0, "y", false, 0, y.YDir),
            new(cfg.EffectName + "_x", cfg.EffectType, 0.0, "x", false, y.XDir, 0),
        };
    }

    private MotionTranslation Silent()
        => new MotionTranslation(_voices.Select(v => TranslatedVoice.Silent(v.Cfg)).ToArray());

    private static double ClampFigure8Hz(double hz) => hz <= 0.0 ? 0.1 : (hz > 2.0 ? 2.0 : hz);

    /// <summary>Independent envelope + low-pass state for ONE axis of a voice.</summary>
    private sealed class AxisEnvelope
    {
        public double LpState;   // low-pass (damping) state
        public double Current;   // envelope state (attack/decay target approach)
        public void Reset()
        {
            LpState = 0.0;
            Current = 0.0;
        }
    }

    /// <summary>Per-voice conditioning state (high/low-pass + envelope).</summary>
    private sealed class VoiceState
    {
        public readonly TranslationVoiceConfig Cfg;
        private double _hpState;     // high-pass low state (texture DC rejection)
        private readonly AxisEnvelope[] _env = { new(), new() }; // [0]=Y/surge, [1]=X/sway (INDEPENDENT — t_swaysoft)
        private double _lastT = Double.NaN;
        // t_logflood thrust telemetry: change-gated X/Y magnitude line, wired by the
        // bridge to the EventLog (durable file + Live Log). Null = off (tests).
        private Action<string>? _telemetry;
        private double _lastTelemetryY = double.NaN;
        private double _lastTelemetryX = double.NaN;
        private long _telemetryTick;

        public VoiceState(TranslationVoiceConfig cfg)
        {
            Cfg = cfg ?? throw new ArgumentNullException(nameof(cfg));
        }

        public void SetThrustTelemetry(Action<string>? telemetry)
        {
            _telemetry = telemetry;
            _lastTelemetryY = double.NaN;
            _lastTelemetryX = double.NaN;
            _telemetryTick = 0;
        }

        public void Reset()
        {
            _env[0].Reset();
            _env[1].Reset();
            _hpState = 0.0;
            _lastT = Double.NaN;
        }

        public IReadOnlyList<TranslatedVoice> Step(MemorySample sample, double nowSec, double masterGain, double figure8Gain,
            bool enableX = true, bool enableY = true, double gMax = 4.0,
            double surgeGain = 1.0, double swayGain = 0.6)
        {
            // t_360thrust: the Thrust channel produces TWO independent axis forces
            // (Y=surge, X=sway) — each on its own block; the base composites them.
            if (string.Equals(Cfg.Channel, "Thrust", StringComparison.OrdinalIgnoreCase))
                return StepThrust(sample, nowSec, masterGain, figure8Gain, enableX, enableY, gMax, surgeGain, swayGain);

            return new[] { StepSingleChannel(sample, nowSec, masterGain) };
        }

        /// <summary>Generic single-channel voice (legacy Surge/Sway/Heave rows).</summary>
        private TranslatedVoice StepSingleChannel(MemorySample sample, double nowSec, double masterGain)
        {
            double dt = (Double.IsNaN(_lastT) || nowSec <= _lastT) ? 0.0 : nowSec - _lastT;
            if (!Double.IsNaN(nowSec)) _lastT = nowSec;

            double raw = sample.Field(Cfg.Channel);
            bool valid = Double.IsFinite(raw);

            // High-pass (texture only): subtract a slow DC estimate so a constant
            // offset / drift cannot hold the stick engaged (rest-chatter rejection).
            double signal = valid ? raw : 0.0;
            double hpAlpha = Math.Clamp(Cfg.HighPassAlpha, 0.02, 1.0);
            _hpState += hpAlpha * (signal - _hpState);          // low-pass of the signal
            double texture = signal - _hpState;                 // = high-passed residual
            double abs = Math.Abs(signal);
            bool above = valid && abs >= Cfg.Threshold;

            double maxForce = Math.Clamp(Cfg.MaxForce, 0.0, 1.0);
            double scaled = above ? Math.Min(1.0, abs * Cfg.MagnitudeScale) : 0.0;
            double exponent = Math.Max(0.0, Cfg.Exponent);
            double curved = above && exponent != 1.0
                ? Math.Pow(Math.Max(0.0, scaled), exponent)
                : scaled;
            double target = above ? Math.Min(maxForce, Math.Min(1.0, curved)) : 0.0;

            double desired;
            if (above)
            {
                var env = _env[0];
                double alpha = Math.Clamp(Cfg.DampingAlpha, 0.02, 1.0);
                env.LpState += alpha * (target - env.LpState);
                desired = env.LpState;
            }
            else
            {
                var env = _env[0];
                env.LpState = 0.0;
                desired = 0.0;
            }

            if (Cfg.AttackMs > 0 || Cfg.DecayMs > 0 || Math.Abs(desired - _env[0].Current) > 1e-9)
            {
                var env = _env[0];
                double ratePerSec = (desired >= env.Current)
                    ? 1000.0 / Math.Max(1, Cfg.AttackMs)
                    : 1000.0 / Math.Max(1, Cfg.DecayMs);
                env.Current = (desired >= env.Current)
                    ? Math.Min(desired, env.Current + dt * ratePerSec)
                    : Math.Max(desired, env.Current - dt * ratePerSec);
            }
            else
            {
                _env[0].Current = desired;
            }

            double level = Math.Max(0.0, Math.Min(1.0, _env[0].Current * Math.Clamp(masterGain, 0.0, 1.0)));
            bool directional = string.Equals(Cfg.EffectType, "constant", StringComparison.OrdinalIgnoreCase);
            double sign = directional ? (raw < 0.0 ? 1.0 : -1.0) : 1.0;
            double mag = Math.Max(-1.0, Math.Min(1.0, level * sign));
            return new TranslatedVoice(Cfg.EffectName, Cfg.EffectType, mag, Cfg.Axis, Math.Abs(mag) > 0.0);
        }

        /// <summary>
        /// The 360 surge+sway thrust voice (t_360thrust). Resolves the two independent
        /// axis forces (Y=surge, X=sway) and conditions each magnitude through the
        /// same envelope/damping pipeline. Returns TWO voices — one per axis — so each
        /// gets its own effect block and the AB6 composites them into the diagonal.
        /// </summary>
        private IReadOnlyList<TranslatedVoice> StepThrust(MemorySample sample, double nowSec, double masterGain, double figure8Gain,
            bool enableX = true, bool enableY = true, double gMax = 4.0, double surgeGain = 1.0, double swayGain = 0.6)
        {
            double dt = (Double.IsNaN(_lastT) || nowSec <= _lastT) ? 0.0 : nowSec - _lastT;
            if (!Double.IsNaN(nowSec)) _lastT = nowSec;

            // Option B (2026-10-16 operator): NET-G master-magnitude resolver. The single
            // resultant G drives one root-curved master force, split across axes by component
            // ratio, then each axis is lightened by its per-axis gain (surge 1.0 / sway 0.6).
            var axes = ThrustVector.SurgeSwayToAxes(sample.Surge, sample.Sway);
            bool valid = Double.IsFinite(sample.Surge) && Double.IsFinite(sample.Sway);

            double maxForce = Math.Clamp(Cfg.MaxForce, 0.0, 1.0);
            double alpha = Math.Max(0.0, Cfg.Exponent);
            double gMaxEff = Math.Max(0.001, gMax);
            double surgeGainEff = Math.Max(0.0, surgeGain);
            double swayGainEff = Math.Max(0.0, swayGain);

            // t_boostcurve (2026-10-16, operator: the 1G cap was WRONG — boost reads ~4 G
            // and must out-feel full thrust): sub-linear ROOT curve on the MASTER G so the
            // stick clearly separates full 1 G Mil (~0.425) from the ~4 G boost (~0.85),
            // ratio ~2x not 4x. force = MaxForce * (min(1, netG/GMax))^alpha, gated to
            // silence below Threshold (deadband). Then split by YWeight/XWeight and lighten
            // per-axis (surgeGain / swayGain). Scoped to the thrust voice.
            double master = ThrustRoot(valid, axes.NetG, maxForce, alpha, gMaxEff);

            // t_peraxisgain: disabled axis held SILENT; the other keeps its split share
            // (netG master is unchanged by a disabled axis — that axis just reads 0).
            double yTarget = (valid && enableY) ? master * axes.YWeight * surgeGainEff : 0.0;
            double yLevel = Envelope(0, yTarget, dt);

            double xTarget = (valid && enableX) ? master * axes.XWeight * swayGainEff : 0.0;
            double xLevel = Envelope(1, xTarget, dt);

            double gain = Math.Clamp(masterGain, 0.0, 1.0);

            // Y (surge): single-Y block, direction = fwd(0)/back(18000) by surge sign.
            double yMag = Math.Max(0.0, Math.Min(1.0, yLevel * gain));
            var y = new TranslatedVoice(Cfg.EffectName + "_y", Cfg.EffectType, yMag, "y",
                Math.Abs(yMag) > 0.0, 0, axes.YDir);

            // X (sway): single-X block, direction = left(9000)/right(27000) by sway sign.
            // t_360thrust figure-8 texture: the lateral magnitude rides a gentle slow
            // Lissajous swell (in [1-Amp,1]) so it reads as the driver's "sideways 8"
            // while the axial sway direction stays legible. NEVER touches the Y/surge axis.
            double f8 = Math.Clamp(figure8Gain, 0.0, 1.0);
            double xMag = Math.Max(0.0, Math.Min(1.0, xLevel * gain * f8));
            var x = new TranslatedVoice(Cfg.EffectName + "_x", Cfg.EffectType, xMag, "x",
                Math.Abs(xMag) > 0.0, axes.XDir, 0);

            // t_logflood: change-gated telemetry line — the operator's live X-vs-Y
            // magnitude view for tuning sway softness (wired by the bridge to the EventLog).
            EmitThrustTelemetry(sample, axes, yTarget, xTarget, yMag, xMag);

            return x.IsSilent && y.IsSilent
                ? new TranslatedVoice[] { new(Cfg.EffectName + "_y", Cfg.EffectType, 0.0, "y", false, 0, axes.YDir),
                    new(Cfg.EffectName + "_x", Cfg.EffectType, 0.0, "x", false, axes.XDir, 0) }
                : new TranslatedVoice[] { y, x };
        }

        /// <summary>
        /// Change-gated thrust telemetry (t_logflood 2026-10-16): emit ONE concise line
        /// when the sent X or Y magnitude moves by >0.01 (or every ~25 ticks as a slow
        /// heartbeat so a healthy-but-flat thrust still breathes). The line shows the raw
        /// surge/sway, the resolved and post-scale targets, the final wire magnitudes, and
        /// the direction corners — exactly what the operator looks for to tune sway.
        /// </summary>
        private void EmitThrustTelemetry(MemorySample sample, ThrustAxes axes,
            double yTarget, double xTarget, double yMag, double xMag)
        {
            var cb = _telemetry;
            if (cb is null) return;
            bool first = double.IsNaN(_lastTelemetryY) || double.IsNaN(_lastTelemetryX);
            bool moved = Math.Abs(yMag - _lastTelemetryY) > 0.01 || Math.Abs(xMag - _lastTelemetryX) > 0.01;
            bool heartbeat = ++_telemetryTick % 25 == 0;
            if (!(first || moved || heartbeat)) return;
            _lastTelemetryY = yMag;
            _lastTelemetryX = xMag;

            string dirX = axes.XDir switch { ThrustVector.DirX_Left => "LEFT", ThrustVector.DirX_Right => "RIGHT", _ => "?" };
            string dirY = axes.YDir switch { ThrustVector.DirY_Forward => "FWD", ThrustVector.DirY_Backward => "BACK", _ => "?" };
            cb($"thrust: surge={sample.Surge:F2} sway={sample.Sway:F2} " +
               $"-> tgt Y={yTarget:F3} X={xTarget:F3} wire Y={yMag:F3} X={xMag:F3} " +
               $"(resolved X={axes.XMag:F3} Y={axes.YMag:F3}) [push {dirY}/{dirX}]");
        }

        /// <summary>
        /// t_boostcurve (2026-10-16): the thrust voice's sub-linear G→force map —
        /// force = maxForce * (min(1, G/gMax))^alpha, gated to silence when G &lt;
        /// Threshold (deadband). alpha is the curve knob (0.5 default root; &lt;1 keeps
        /// full 1 G thrust lighter and boost relatively harder; 1.0 linear; &gt;1 punchy
        /// only near gMax). Bounded [0, maxForce]. Scoped to the THRUST voice only; the
        /// legacy single-channel path (StepSingleChannel) keeps its own conditioning.
        /// </summary>
        private double ThrustRoot(bool valid, double g, double maxForce, double alpha, double gMax)
        {
            if (!(valid && g >= Cfg.Threshold)) return 0.0;
            double clamped = Math.Clamp(g / gMax, 0.0, 1.0);
            double curved = alpha != 1.0 ? Math.Pow(clamped, alpha) : clamped;
            return maxForce * curved;   // Min(1,G/GMax)^alpha in [0,1], so result <= MaxForce ceiling
        }

        /// <summary>Low-pass damping then attack/decay envelope on ONE axis's independent state; returns the smoothed level.</summary>
        private double Envelope(int axis, double target, double dt)
        {
            var env = _env[axis];
            double desired;
            if (target > 0.0)
            {
                double alpha = Math.Clamp(Cfg.DampingAlpha, 0.02, 1.0);
                env.LpState += alpha * (target - env.LpState);
                desired = env.LpState;
            }
            else
            {
                env.LpState = 0.0;
                desired = 0.0;
            }

            if (Cfg.AttackMs > 0 || Cfg.DecayMs > 0 || Math.Abs(desired - env.Current) > 1e-9)
            {
                double ratePerSec = (desired >= env.Current)
                    ? 1000.0 / Math.Max(1, Cfg.AttackMs)
                    : 1000.0 / Math.Max(1, Cfg.DecayMs);
                env.Current = (desired >= env.Current)
                    ? Math.Min(desired, env.Current + dt * ratePerSec)
                    : Math.Max(desired, env.Current - dt * ratePerSec);
            }
            else
            {
                env.Current = desired;
            }
            return env.Current;
        }
    }
}