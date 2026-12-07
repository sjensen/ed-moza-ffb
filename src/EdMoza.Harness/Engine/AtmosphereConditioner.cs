// t_37863d97: the haptic-conditioning stage for the atmosphere channel — turns the
// raw speed + journal planet-state into a BOUNDED, smooth stick force (the same
// haptic-not-motion discipline as the HapticConditioner: gating -> envelope ->
// damping/low-pass -> magnitude scaling, output in [0,1]).
//
// Deterministic and testable with a scripted clock: the envelope target (air
// resistance vs inertial mass) is low-passed, then ramped via an attack/decay
// envelope so a regime change (planet -> void space) eases off instead of snapping.
// A disabled channel always resolves to silence.

namespace EdMoza.Harness.Engine;

/// <summary>
/// Stateful per-tick conditioner for the atmosphere channel. Single-threaded owner
/// is the MemoryBridge tick (the same sampler thread that owns the HapticConditioner).
/// </summary>
public sealed class AtmosphereConditioner
{
    private readonly AtmosphereForceConfig _config;
    private double _smoothed;   // low-pass state (damping)
    private double _current;    // envelope state (attack/decay target approach)
    private double _lastT = Double.NaN;

    public AtmosphereConditioner(AtmosphereForceConfig config)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));
        _config = config;
    }

    public AtmosphereForceConfig Config => _config;

    public void Reset()
    {
        _smoothed = 0.0;
        _current = 0.0;
        _lastT = Double.NaN;
    }

    /// <summary>
    /// Condition one tick of (planet-state, speed) at monotonic time <paramref name="nowSec"/>.
    /// Returns a bounded, smoothed force. Successive calls with the same time advance no
    /// envelope time (idempotent per timestamp). A disabled channel returns silence.
    /// </summary>
    public ConditionedForce Step(AtmosphereState state, double speed, double nowSec)
    {
        if (!_config.Enabled) return ConditionedForce.Silent(_config.Axis);
        double dt = (Double.IsNaN(_lastT) || nowSec <= _lastT) ? 0.0 : nowSec - _lastT;
        if (!Double.IsNaN(nowSec)) _lastT = nowSec;

        double target = AtmosphereEnvelope.Target(state, speed, _config);

        // Damping / low-pass: exponential moving average rejects speed jitter.
        double alpha = Math.Clamp(_config.DampingAlpha, 0.02, 1.0);
        _smoothed += alpha * (target - _smoothed);
        double desired = _smoothed;

        // Attack / decay envelope: ease toward the target rather than snapping.
        double ratePerSec = (desired >= _current)
            ? 1000.0 / Math.Max(1, _config.AttackMs)
            : 1000.0 / Math.Max(1, _config.DecayMs);
        _current = (desired >= _current)
            ? Math.Min(desired, _current + dt * ratePerSec)
            : Math.Max(desired, _current - dt * ratePerSec);

        double mag = Math.Max(0.0, Math.Min(1.0, _current));
        return new ConditionedForce(mag, _config.Axis, mag > 0.0);
    }
}