// M3-MEM-WIRE: the haptic-conditioning stage that turns raw continuous motion
// into a BOUNDED stick force — the PRD §4b #3 "we are not driving a sim rig, we
// are sending HAPTIC FEEDBACK to a stick" rule. Raw G/speed data fed through
// naively makes the stick "jump around all the time"; this stage conditions it.
//
// Pipeline (PRD §4b #3 ordering): gating/threshold -> attack/decay envelope ->
// damping/low-pass -> magnitude scaling. Results are deterministic and bounded,
// so the WIRE is unit-testable with synthetic memory samples (no game, no stick).
//
// Output magnitudes are in [0,1]. An absent channel (NaN from sanity-gated /
// stale reads), a below-threshold value, or no-signal all resolve to a silent
// (magnitude 0) force — never garbage, never fabricated motion.

using EdMoza.Memory.Models;

namespace EdMoza.Harness.Engine;

/// <summary>One tick of conditioned haptic force, ready for the effect engine.</summary>
public sealed record ConditionedForce(double Magnitude, string Axis, bool Engaged)
{
    public static ConditionedForce Silent(string axis = "both") => new(0.0, axis, false);
    public bool IsSilent => Magnitude <= 0.0;
}

/// <summary>
/// Stateful per-tick conditioner. Thread-safe via the owning bridge (a single
/// sampler thread owns Step); Reset() clears smoothing/envelope state.
/// </summary>
public sealed class HapticConditioner
{
    private readonly MemoryForceConfig _config;
    private double _smoothed;   // low-pass state (damping)
    private double _current;    // envelope state (attack/decay target approach)
    private double _lastT = Double.NaN;
    private bool _hadActuation;

    public HapticConditioner(MemoryForceConfig config)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));
        _config = config;
    }

    public MemoryForceConfig Config => _config;

    public void Reset()
    {
        _smoothed = 0.0;
        _current = 0.0;
        _lastT = Double.NaN;
        _hadActuation = false;
    }

    /// <summary>
    /// Condition one memory sample at monotonic time <paramref name="nowSec"/>.
    /// Returns a bounded, smoothed force. Successive calls with the same time
    /// advance no envelope time (idempotent per timestamp).
    /// </summary>
    public ConditionedForce Step(MemorySample? sample, double nowSec)
    {
        if (sample is null) return ConditionedForce.Silent();
        double dt = (Double.IsNaN(_lastT) || nowSec <= _lastT) ? 0.0 : nowSec - _lastT;
        if (!Double.IsNaN(nowSec)) _lastT = nowSec;

        double raw = sample.Field(_config.Channel);
        double abs = Math.Abs(raw);
        bool valid = !Double.IsNaN(raw) && Double.IsFinite(raw);

        // 1) Gating / threshold: a sustained force engages only above the
        //    threshold; idle drift and sanity-gated NaN both read as silence.
        bool above = valid && abs >= _config.Threshold;

        // 4) Magnitude scaling: map channel units onto [0,1], honoring the cap.
        double target = above
            ? Math.Min(_config.MaxForce, Math.Min(1.0, abs * _config.MagnitudeScale))
            : 0.0;

        // 3) Damping / low-pass: exponential moving average rejects jitter.
        double alpha = Math.Clamp(_config.DampingAlpha, 0.02, 1.0);
        _smoothed += alpha * (target - _smoothed);
        double desired = _smoothed;

        // 2) Attack / decay envelope: ramp toward the desired level rather than
        //    snapping, at different rates for rise (attack) vs fall (decay).
        double approaching = desired;
        if (_config.AttackMs > 0 || _config.DecayMs > 0 || Math.Abs(desired - _current) > 1e-9)
        {
            double ratePerSec = (desired >= _current)
                ? 1000.0 / Math.Max(1, _config.AttackMs)
                : 1000.0 / Math.Max(1, _config.DecayMs);
            _current = Approach(_current, desired, dt * ratePerSec);
        }
        else
        {
            _current = desired;
        }

        double mag = Math.Max(0.0, Math.Min(1.0, _current));
        bool engaged = mag > 0.0;
        _hadActuation |= engaged;
        return new ConditionedForce(mag, _config.Axis, engaged);
    }

    private static double Approach(double from, double to, double maxStep)
    {
        if (to > from) return Math.Min(to, from + maxStep);
        return Math.Max(to, from - maxStep);
    }
}