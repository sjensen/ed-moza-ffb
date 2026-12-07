// Continuous motion telemetry sample drawn from Elite Dangerous process memory.
// This is the "motion surface" the journal/Status source cannot provide (§ PRD §2).
// All magnitudes are the raw game values; conditioning to bounded stick force is a
// separate (proto-2) concern — this module only transports the raw sample.

namespace EdMoza.Memory.Models;

/// <summary>Which vehicle the sample applies to (ships and SRVs use different pointer sets).</summary>
public enum VehicleMode
{
    Ship,
    Srv,
}

/// <summary>
/// One captured continuous-motion snapshot: speed, 3-axis acceleration and orientation.
/// </summary>
/// <param name="EmittedAtSec">Monotonic clock (seconds) when the sample was read.</param>
/// <param name="Mode">Ship or SRV (distinguishes the pointer set the read used).</param>
/// <param name="Speed">Ship/SRV velocity magnitude (m/s in-game units).</param>
/// <param name="Surge">Fore/aft acceleration (G).</param>
/// <param name="Sway">Lateral acceleration, left/right (G).</param>
/// <param name="Heave">Vertical acceleration, up/down (G).</param>
/// <param name="Roll">Roll orientation / rotation rate.</param>
/// <param name="Pitch">Pitch orientation / rotation rate.</param>
/// <param name="Yaw">Yaw orientation / rotation rate.</param>
public sealed record MemorySample(
    double EmittedAtSec,
    VehicleMode Mode,
    double Speed,
    double Surge,
    double Sway,
    double Heave,
    double Roll,
    double Pitch,
    double Yaw)
{
    /// <summary>The seven motion fields a memory source provides, in canonical order.</summary>
    public static readonly string[] Fields = { "Speed", "Surge", "Sway", "Heave", "Roll", "Pitch", "Yaw" };

    /// <summary>A convenience array of the seven field values in <see cref="Fields"/> order.</summary>
    public double[] Values() => new double[] { Speed, Surge, Sway, Heave, Roll, Pitch, Yaw };

    /// <summary>
    /// A copy of this sample with every motion channel nulled to 0 (same emitted
    /// timestamp and mode). Used by the harness to null the motion output when the
    /// game is AtRest (Docked/Landed — t_f8ea1ddd): the game may stop updating a leaf
    /// and freeze it at a stale non-zero, which must never reach FFB as a constant
    /// force. Nulling here keeps the raw read evidence intact (the source log still
    /// shows the frozen raw value) while the OUTPUT is truthfully 0 for a stationary ship.
    /// </summary>
    public MemorySample Nulled() => new(EmittedAtSec, Mode, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0);

    /// <summary>Field value by canonical name ("Speed", "Surge", ...). Returns 0 for unknown.</summary>
    public double Field(string name) => name switch
    {
        "Speed" => Speed,
        "Surge" => Surge,
        "Sway" => Sway,
        "Heave" => Heave,
        "Roll" => Roll,
        "Pitch" => Pitch,
        "Yaw" => Yaw,
        _ => 0.0,
    };
}