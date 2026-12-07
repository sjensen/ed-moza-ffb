// EffectTestFirer — t_84d726f1 "Test" button on the Configure screen + the
// shared blast path for the ffb-fire CLI (operator priority 2026-10-16).
//
// The operator wants to FEEL a recipe before trusting it: pressing Test on any
// Configured Action row or Status Flag Trigger row (or running `ffb-fire`)
// programs that voice (type, mag, duration, axis, frequency) onto the base
// immediately. This class is the write-path side of that. It shares the
// SignalCommand / EffectSpec vocabulary with the live engine, but drives the
// MozaSdkAdapter directly so a press emits a crisp register -> send -> start
// burst rather than depending on a journal/status cause that hasn't happened yet.
//
// Because the base has only 80 effect blocks, a Test press must never leak one:
// every press supersedes the previous (stop+free the old block) and schedules an
// automatic release of its own block once the effect's hold elapses. A single
// runtime instance owns that bookkeeping, so rapid taps re-arm one release
// instead of piling up timers and blocks.

using System;
using System.Threading;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Models;

namespace EdMoza.Sdk.Write;

public sealed class EffectTestFirer
{
    private readonly MozaSdkAdapter _adapter;
    private readonly object _sync = new();
    private Timer? _releaseTimer;
    private int _liveBlock;

    public EffectTestFirer(MozaSdkAdapter adapter) => _adapter = adapter;

    /// <summary>
    /// Register + program + start <paramref name="spec"/> on the base and schedule
    /// its automatic release. Returns the effect-block index (1-80) the base used.
    /// The periodic period comes from the spec's PeriodMs (the effect's tuned
    /// period, already resolved from FrequencyHz by the caller's builder).
    /// </summary>
    public int Fire(EffectSpec spec, int dirX = 0, int dirY = 0)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));

        lock (_sync)
        {
            ReleaseLiveLocked();                     // supersede any previous test burst
            // The SDK effect-block index must be 1..80 (0 is rejected). Pass an
            // explicit block there (releasing the prior one first) — null resolved
            // to 0 and every NewEffect timed out out-of-range.
            int block = _adapter.RegisterEffect(spec.TypeCode, 1);
            int holdMs = HoldMs(spec);
            SendWaveform(block, spec, holdMs, dirX, dirY);
            _adapter.EffectOperation(block, FfbOperation.Start);
            _liveBlock = block;
            ArmReleaseLocked(block, holdMs);
            return block;
        }
    }

    /// <summary>Synchronously stop+free the currently live test block (safe on any thread).</summary>
    public void ReleaseNow()
    {
        lock (_sync) { ReleaseLiveLocked(); }
    }

    private void ReleaseLiveLocked()
    {
        if (_liveBlock == 0) return;
        int block = _liveBlock;
        _liveBlock = 0;
        if (_releaseTimer is not null)
            _releaseTimer.Change(Timeout.Infinite, Timeout.Infinite);
        TryStopFree(block);
    }

    private void ArmReleaseLocked(int block, int holdMs)
    {
        if (holdMs <= 0) return;
        _releaseTimer ??= new Timer(_ => ReleaseIfLive(block), null, Timeout.Infinite, Timeout.Infinite);
        _releaseTimer.Change(TimeSpan.FromMilliseconds(holdMs), Timeout.InfiniteTimeSpan);
    }

    private void ReleaseIfLive(int block)
    {
        lock (_sync)
        {
            if (_liveBlock != block) return;         // superseded by a newer press
            _liveBlock = 0;
            TryStopFree(block);
        }
    }

    private void TryStopFree(int block)
    {
        try { _adapter.EffectOperation(block, FfbOperation.Stop); } catch (Exception) { }
        try { _adapter.EffectOperation(block, FfbOperation.Free); } catch (Exception) { }
    }

    private void SendWaveform(int block, EffectSpec spec, int durationMs, int dirX = 0, int dirY = 0)
    {
        switch (spec.EffectType)
        {
            case "constant":
                _adapter.SendConstant(block, spec.Magnitude, durationMs, spec.Axis, dirX, dirY);
                break;
            case "ramp":
                // A flat ramp is a perceptible constant push; start == end keeps its
                // magnitude steady across the hold like the engine's windowed ramp.
                _adapter.SendRamp(block, spec.Magnitude, spec.Magnitude, durationMs, spec.Axis, dirX, dirY);
                break;
            case "damper":
            case "spring":
            case "inertia":
            case "friction":
                _adapter.SetCondition(block, spec.Magnitude, durationMs, spec.Axis);
                break;
            default: // square / sine / triangle / sawtooth_up / sawtooth_down
                long period = spec.PeriodMs > 0 ? spec.PeriodMs : SignalToCommand.DefaultPeriodMs;
                _adapter.SendPeriodic(block, spec.Magnitude, period, durationMs, spec.Axis, dirX, dirY);
                break;
        }
    }

    /// <summary>
    /// How long a test burst physically holds before auto-release: a bounded,
    /// perceptible window. A zero/continuous (loop) recipe becomes a short 1.2s
    /// burst so the operator hears the voice without an endless hum; a finite
    /// recipe is clamped to a comfortable 400ms-5s feel.
    /// </summary>
    private static int HoldMs(EffectSpec spec)
        => spec.DurationMs <= 0 ? 1200 : Math.Clamp(spec.DurationMs, 400, 5000);
}