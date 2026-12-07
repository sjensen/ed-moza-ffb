// t_37863d97: journal-driven planet-state lock — the atmosphere/glide gate for the
// AIR-RESISTANCE haptic. Mirrors VehicleModeTracker's design discipline: which
// regime the atmosphere channel feels must come from journal evidence, never from
// inferring the telemetry values.
//
// The derivation is deliberately conservative (the "never guess" rule): a ship is
// OnPlanet only on explicit journal evidence — approaching a body in normal space
// (ApproachBody) or arriving at a body via SupercruiseExit (the glide / atmo
// approach). Leaving the body (LeaveBody), entering supercruise, hyperjumping away
// (FSDJump/StartJump) or docking clear it to InSpace. A fresh load resets to
// Unknown. Everything else leaves the state unchanged.

namespace EdMoza.Harness.Engine;

/// <summary>
/// Tracks OnPlanet / InSpace / Unknown from journal events. The single owner of the
/// planet-state the atmosphere channel samples with; the LiveBridge feeds journal
/// events in, the memory bridge reads Current out.
/// </summary>
public sealed class AtmosphereStateTracker
{
    private readonly object _lock = new();
    private AtmosphereState _state = AtmosphereState.Unknown;

    /// <summary>The current planet-state (Unknown unless the journal says otherwise).</summary>
    public AtmosphereState Current
    {
        get { lock (_lock) return _state; }
    }

    /// <summary>Fold one journal event name into the planet-state.</summary>
    public void HandleEvent(string? eventName)
    {
        if (eventName is null) return;
        lock (_lock)
        {
            switch (eventName)
            {
                // In a planet's airspace / gliding towards it -> air resistance.
                case "ApproachBody":
                case "SupercruiseExit":
                    _state = AtmosphereState.OnPlanet;
                    break;
                // Left its proximity / back in supercruise / hyperjumped away / docked.
                case "LeaveBody":
                case "SupercruiseEntry":
                case "StartJump":
                case "FSDJump":
                case "Docked":
                    _state = AtmosphereState.InSpace;
                    break;
                // A fresh session carries no planet-state evidence.
                case "LoadGame":
                case "Loadout":
                case "StartUp":
                    _state = AtmosphereState.Unknown;
                    break;
                // No default: leave the state unchanged on every other event.
            }
        }
    }
}