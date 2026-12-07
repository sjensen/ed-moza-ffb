// t_a5017a23: the GLIDE SWAY generator — turns GlideState + time into a BOUNDED,
// signed, low-frequency directional sway (the hyperspace-turbulence character),
// gated so it is exactly silent outside the glide. Deterministic and headless-testable
// with a scripted clock.
//
// Pipeline (mirrors the conditioning discipline of the translation/atmosphere lanes):
//   gate (Gliding?) -> low-freq oscillation -> attack/decay envelope -> amplitude ->
//   [-1,1] clamp. The output is SIGNED: a signed `constant` FFB effect renders it as a
//   directional push that slowly reverses — the "sway" — not a texture buzz.
//
// Zero-crossing floor: a signed sine passes through 0 every half cycle; the engine's
// continuous manager treats magnitude <= 0 as RELEASE. To keep the sway smoothly
// engaged for the whole glide (no flutter pulse at each reversal) the output is
// floored at a small magnitude while gliding so it never reads as exactly zero. Only
// during the exit DECAY does it ease through zero to a clean release (a gentle end).

namespace EdMoza.Harness.Engine;

/// <summary>
/// Stateful per-tick generator for the glide sway. Single-threaded owner is the
/// MemoryBridge tick. Output magnitude is signed and bounded [-1,1].
/// </summary>
public sealed class GlideSwayGenerator
{
    /// <summary>Floor magnitude kept while gliding so the effect never reads as a
    /// release (below the engine's 2% hysteresis band, so no bus spam).</summary>
    internal const double CrossCountFloor = 0.02;

    private readonly GlideSwayConfig _config;
    private double _phase;      // oscillation phase (radians)
    private double _envelope;   // attack/decay state [0,1]
    private double _lastT = double.NaN;

    public GlideSwayGenerator(GlideSwayConfig config)
    {
        _config = config ?? throw new System.ArgumentNullException(nameof(config));
    }

    public GlideSwayConfig Config => _config;

    public void Reset()
    {
        _phase = 0.0;
        _envelope = 0.0;
        _lastT = double.NaN;
    }

    /// <summary>
    /// Compute one signed sway magnitude at monotonic time <paramref name="nowSec"/>.
    /// Successive calls with the same time advance no envelope phase (idempotent per
    /// timestamp). Not gliding (or Unknown) yields silence; a disabled channel is
    /// always silent.
    /// </summary>
    public double Step(GlideState state, double nowSec)
    {
        if (!_config.Enabled) return 0.0;

        double dt = (double.IsNaN(_lastT) || nowSec <= _lastT) ? 0.0 : nowSec - _lastT;
        if (!double.IsNaN(nowSec)) _lastT = nowSec;

        bool gliding = state == GlideState.Gliding;

        // Advance the oscillation continuously so the wave is smooth across engages.
        if (dt > 0.0) _phase += dt * 2.0 * System.Math.PI * ClampFreq(_config.FrequencyHz);

        // Attack/decay envelope: ease toward the glide level rather than snapping.
        double target = gliding ? 1.0 : 0.0;
        double ratePerSec = (target >= _envelope)
            ? 1000.0 / System.Math.Max(1.0, _config.AttackMs)
            : 1000.0 / System.Math.Max(1.0, _config.DecayMs);
        _envelope = (target >= _envelope)
            ? System.Math.Min(target, _envelope + dt * ratePerSec)
            : System.Math.Max(target, _envelope - dt * ratePerSec);

        if (_envelope <= 0.0) return 0.0;

        double raw = System.Math.Min(1.0, _config.Amplitude) * System.Math.Sin(_phase) * _envelope;
        double mag = raw;

        // Zero-crossing floor while gliding AND engaged: keep the effect held across
        // each directional reversal (no engine release / flutter). During the exit
        // decay we let it pass through zero to a clean low-level release instead.
        if (gliding && System.Math.Abs(mag) < CrossCountFloor)
        {
            double sign = System.Math.Sin(_phase) >= 0.0 ? 1.0 : -1.0;
            if (System.Math.Abs(System.Math.Sin(_phase)) < 1e-9)
                sign = System.Math.Cos(_phase) >= 0.0 ? 1.0 : -1.0;
            mag = sign * CrossCountFloor;
        }

        return System.Math.Max(-1.0, System.Math.Min(1.0, mag));
    }

    private static double ClampFreq(double hz) => hz <= 0.0 ? 0.1 : (hz > 20.0 ? 20.0 : hz);
}