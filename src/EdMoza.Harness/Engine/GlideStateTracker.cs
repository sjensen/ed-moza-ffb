// t_a5017a23: the glide-state lock — the GLIDE SWAY gate. Mirrors the design
// discipline of VehicleModeTracker / AtmosphereStateTracker: which regime the glide
// sway feels must come from authoritative game evidence, never from inferring the
// telemetry values.
//
// ED exposes glide through a single, definitive Odyssey Status signal — `Flags2`
// bit 12 `Glide Mode` (FLIGHT-STATE-HAPTIC-REFERENCE.md S16). There is NO clean
// journal event for the glide Descent itself (ApproachBody marks the approach-cruise
// regime, not the glide), so a careless heuristic would guess wrong. This tracker
// makes the flag the SOLE discriminator: GlideMode ON -> Gliding, OFF -> NotGliding,
// and nothing else ever toggles it. Unknown until the flag has been observed.

namespace EdMoza.Harness.Engine;

/// <summary>Which regime the glide-sway channel feels.</summary>
public enum GlideState
{
    /// <summary>No GlideMode evidence observed yet (never "in glide").</summary>
    Unknown,
    /// <summary>`Flags2` bit 12 Glide Mode is set — the ship is in the glide descent.</summary>
    Gliding,
    /// <summary>Glide Mode is cleared / was never armed — not gliding.</summary>
    NotGliding,
}

/// <summary>
/// Tracks Gliding / NotGliding / Unknown from the authoritative `GlideMode` Status
/// flag. The single owner of the glide-state the glide-sway channel gates with;
/// the LiveBridge routes Status flag transitions in, the memory bridge reads
/// Current out.
/// </summary>
public sealed class GlideStateTracker
{
    private readonly object _lock = new();
    private GlideState _state = GlideState.Unknown;

    /// <summary>The current glide-state (Unknown unless the GlideMode flag says otherwise).</summary>
    public GlideState Current
    {
        get { lock (_lock) return _state; }
    }

    /// <summary>Fold one Status flag transition into the glide-state. Only the
    /// authoritative `GlideMode` flag changes it — everything else is ignored.</summary>
    public void HandleFlagTransition(string? flag, bool on)
    {
        if (string.IsNullOrEmpty(flag)) return;
        lock (_lock)
        {
            if (string.Equals(flag, "GlideMode", System.StringComparison.OrdinalIgnoreCase))
                _state = on ? GlideState.Gliding : GlideState.NotGliding;
        }
    }
}