// M3-MEM-WIRE: journal-driven vehicle mode lock (PRD §2, §8 + research §4.2).
// Which pointer set (Ship vs SRV) a memory read uses MUST come from the journal,
// never from inferring the telemetry values — the ecosystem's fragile zero-sum
// heuristic (all axes == 0 ⇒ SRV) silently mis-modes on menu/pause/foot/stale
// reads and is structurally absent here by design.
//
// The derivation is intentionally conservative: LaunchSRV means the player is in
// the SRV; Docked (ship docked / reboarded) returns to Ship. Mode only moves on
// explicit journal evidence, and the reader itself never flips it.

using EdMoza.Memory.Models;

namespace EdMoza.Harness.Engine;

/// <summary>
/// Tracks Ship/SRV from journal events. The single owner of the mode the memory
/// path samples with; the LiveBridge feeds journal events in, the memory source
/// reads Current out.
/// </summary>
public sealed class VehicleModeTracker
{
    private readonly object _lock = new();
    private VehicleMode _mode = VehicleMode.Ship;

    /// <summary>The current vehicle mode (Ship unless the journal says SRV).</summary>
    public VehicleMode Current
    {
        get { lock (_lock) return _mode; }
    }

    /// <summary>Fold one journal event name into the mode state.</summary>
    /// <param name="eventName">The journal event name.</param>
    /// <param name="srv">For <c>Embark</c>, that line's boolean SRV flag: true when the
    /// player boards an SRV, false when they board the ship. Ignored otherwise.</param>
    public void HandleEvent(string? eventName, bool? srv = null)
    {
        if (eventName is null) return;
        lock (_lock)
        {
            switch (eventName)
            {
                case "LaunchSRV":
                    _mode = VehicleMode.Srv;
                    break;
                case "Embark":
                    // Re-boarding an ALREADY DEPLOYED SRV emits Embark SRV=true and NO
                    // LaunchSRV at all, so LaunchSRV alone leaves the tracker on Ship:
                    // the reader then uses the ship pointer set inside the SRV, the
                    // sanity gate rejects the wrong cell and every motion channel reads
                    // NaN (observed 2026-12-22: a session with Embark SRV=true at 03:42
                    // and 03:44 and no LaunchSRV in the file at all).
                    // srv == true -> SRV; srv == false -> ship. A missing flag proves
                    // nothing, so it leaves the mode unchanged like any other event.
                    if (srv == true) _mode = VehicleMode.Srv;
                    else if (srv == false) _mode = VehicleMode.Ship;
                    break;
                case "Docked":
                case "DockSRV":
                    // Ship docked at a station / reboarded (or SRV recalled into
                    // the ship) => back in the ship. t_6f00a5e7: DockSRV is the
                    // journal evidence that the operator recalls + boards the
                    // ship, so ship-class events are live again subsequently.
                    _mode = VehicleMode.Ship;
                    break;
                case "LoadGame":
                case "Loadout":
                case "StartUp":
                    _mode = VehicleMode.Ship;
                    break;
                // No default: leave mode unchanged on every other event.
            }
        }
    }
}