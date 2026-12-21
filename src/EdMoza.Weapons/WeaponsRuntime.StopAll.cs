// W18 (t_4e2c3eaa): STOP ALL FORCES (R2 §R2.5) — the panic control's runtime half.
//
// One press must leave NOTHING holding force on the stick:
//   1. release every voice the HapticScheduler owns (held continuous voices AND impulses in flight);
//   2. push zero force through every installed weapon voice (the MozaHapticSink sweep that covers a
//      voice whose release was lost with a crashed session);
//   3. emit FfbControl(StopAll) on the base, through the host-supplied control path.
//
// Everything here is reported honestly: a press with no wired control path, or one whose native send
// threw, reports ControlSent=false so the Diagnostics readout can never claim the base was reached.

using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Weapons;

public sealed partial class WeaponsRuntime
{
    private int _stopAllCount;
    private DateTime? _lastStopAllUtc;
    private int _lastStopAllVoices;
    private bool _lastStopAllControlSent;

    /// <summary>
    /// The host's FfbControl(StopAll) path (production: the bridge's MOZA write adapter). Returns
    /// TRUE only when the control op was actually handed to the base. Null when the host wired no
    /// base control path (an offline runtime, the CLI's `plan`/`simulate` runs) — the runtime then
    /// reports the press as "control NOT sent" instead of pretending.
    /// </summary>
    public Func<bool>? StopAllControl { get; set; }

    /// <summary>What one stop-all press achieved. Never throws.</summary>
    public sealed record StopAllResult(int VoicesReleased, bool ControlSent);

    /// <summary>
    /// STOP ALL FORCES. Releases every held voice and emits FfbControl(StopAll). Safe to call any
    /// number of times, from the UI thread, before Start and after Stop — the panic path must never
    /// throw, and the base control is attempted even on an inert/stopped runtime because a force
    /// stranded by an earlier session still has to be cleared.
    /// </summary>
    public StopAllResult StopAllForces()
    {
        const string reason = "stop-all";
        int released = 0;

        // 1. Everything the scheduler is holding: continuous voices + impulses in flight.
        try
        {
            var now = _lastTickMs;
            if (_scheduler is not null) released = _scheduler.FlushAll(now, reason);
        }
        catch (Exception e)
        {
            _log?.Invoke($"weapons: stop-all scheduler flush failed ({e.Message})");
        }

        // 2. The zero-force sweep over every installed voice (a restart after a crashed session
        //    inherits held force the scheduler never saw).
        try
        {
            if (_sink is MozaHapticSink moza && _installedVoiceIds.Length > 0)
                moza.SilenceAll(_installedVoiceIds, _lastTickMs);
        }
        catch (Exception e)
        {
            _log?.Invoke($"weapons: stop-all silence sweep failed ({e.Message})");
        }

        // 3. The base-level control op. Attempted even when inert/stopped: clearing a stranded
        //    force is exactly the case this control exists for.
        bool controlSent = false;
        try
        {
            controlSent = StopAllControl?.Invoke() ?? false;
        }
        catch (Exception e)
        {
            _log?.Invoke($"weapons: stop-all FfbControl(StopAll) failed ({e.Message})");
        }

        _stopAllCount++;
        _lastStopAllUtc = DateTime.UtcNow;
        _lastStopAllVoices = released;
        _lastStopAllControlSent = controlSent;

        _log?.Invoke(controlSent
            ? $"weapons: STOP ALL FORCES - released {released} voice(s), FfbControl(StopAll) sent"
            : $"weapons: STOP ALL FORCES - released {released} voice(s), FfbControl(StopAll) NOT sent (no base control path)");

        return new StopAllResult(released, controlSent);
    }

    /// <summary>The runtime's own stop-all record for the Diagnostics block.</summary>
    internal StopAllReadout StopAllReport()
        => new(_stopAllCount, _lastStopAllUtc, _lastStopAllVoices, _lastStopAllControlSent);
}
