// Canonical Status.json flag registry (PRD §9.1, mirror of M1-T2 reference).
// Bit ordering and names are the single source of truth shared by the loaders
// (live) and the replay engine, so causes map to effects deterministically.

using System.Collections.Generic;

namespace EdMoza.Harness.Engine;

public static class FlagBits
{
    /// <summary>Bit-ordered flag names matching PRD §9.1 / SDD §5.1 exactly.</summary>
    /// <remarks>
    /// t_b3e5a391: the full 32-bit `Flags` set is enumerated (bits 0–31) so the
    /// Configure UI can expose EVERY status flag as a configurable FFB trigger.
    /// Bits 0–20 keep their established short names (the single source already used
    /// by the EffectMap and tests); bits 21–31 use the reference names from
    /// docs/FLIGHT-STATE-HAPTIC-REFERENCE.md lines 31–37.
    /// </remarks>
    public static readonly IReadOnlyList<(int Bit, string Name)> Registry = new[]
    {
        (0, "Docked"),          (1, "Landed"),        (2, "Gear"),
        (3, "Shields"),         (4, "Supercruise"),   (5, "FlightAssistOff"),
        (6, "Hardpoints"),      (7, "InWing"),        (8, "Lights"),
        (9, "CargoScoop"),      (10, "SilentRunning"),(11, "Scooping"),
        (12, "SrvHandbrake"),   (13, "SrvUsingTurretView"), (14, "SrvTurretRetracted"),
        (15, "SrvDriveAssist"), (16, "MassLocked"),   (17, "FsdCharging"),
        (18, "FsdCooldown"),    (19, "LowFuel"),      (20, "Overheating"),
        (21, "HasLatLong"),     (22, "IsInDanger"),   (23, "BeingInterdicted"),
        (24, "InMainShip"),     (25, "InFighter"),    (26, "InSRV"),
        (27, "HudAnalysisMode"),(28, "NightVision"),  (29, "AltitudeFromAverageRadius"),
        (30, "fsdJump"),        (31, "srvHighBeam"),
    };

    // t_a5017a23: the Odyssey `Flags2` field of Status.json — separate bit namespace
    // from `Flags`. Registered flags here are read live alongside `Flags` and diffed
    // for transitions. t_b3e5a391: the full confirmed `Flags2` set is now enumerated
    // (bits 0–16 and 19 per docs/FLIGHT-STATE-HAPTIC-REFERENCE.md lines 38–42 so the
    // Configure UI can expose every Odyssey flag too; bits 17/18 are not Status flags).
    // Glide Mode (bit 12) remains the authoritative "in the glide" signal. Names are
    // globally unique across both fields, so the two Expand results merge into one
    // flag dictionary safely.
    public static readonly IReadOnlyList<(int Bit, string Name)> Registry2 = new[]
    {
        (0, "OnFoot"),        (1, "InTaxi"),          (2, "InMulticrew"),
        (3, "OnFootInStation"),(4, "OnFootOnPlanet"), (5, "AimDownSight"),
        (6, "LowOxygen"),     (7, "LowHealth"),       (8, "Cold"),
        (9, "Hot"),           (10, "VeryCold"),       (11, "VeryHot"),
        (12, "GlideMode"),    (13, "OnFootInHangar"), (14, "OnFootSocialSpace"),
        (15, "OnFootExterior"),(16, "BreathableAtmosphere"),
        (19, "FsdHyperdriveCharging"),
    };

    /// <summary>All tracked flag names across both `Flags` and `Flags2` (unique).</summary>
    public static IReadOnlyList<string> AllNames
    {
        get
        {
            var names = new List<string>(Registry.Count + Registry2.Count);
            foreach (var (_, name) in Registry) names.Add(name);
            foreach (var (_, name) in Registry2) names.Add(name);
            return names;
        }
    }

    private static readonly Dictionary<string, int> ByName = BuildByName();
    private static readonly Dictionary<int, string> ByBit = BuildByBit();

    private static Dictionary<string, int> BuildByName()
    {
        var d = new Dictionary<string, int>();
        foreach (var (bit, name) in Registry) d[name] = bit;
        return d;
    }

    private static Dictionary<int, string> BuildByBit()
    {
        var d = new Dictionary<int, string>();
        foreach (var (bit, name) in Registry) d[bit] = name;
        return d;
    }

    /// <summary>Canonical bit index for a flag name, or -1 if unknown.</summary>
    public static int NameToBit(string name)
        => ByName.TryGetValue(name, out int bit) ? bit : -1;

    /// <summary>Canonical name for a bit, or null if untracked.</summary>
    public static string? BitToName(int bit)
        => ByBit.TryGetValue(bit, out string? name) ? name : null;

    /// <summary>Expand an integer Flags bitfield into name→bool map (tracked bits only).</summary>
    public static Dictionary<string, bool> Expand(long flags)
    {
        var result = new Dictionary<string, bool>();
        foreach (var (bit, name) in Registry)
            result[name] = (flags & (1L << bit)) != 0;
        return result;
    }

    /// <summary>t_a5017a23: expand an integer `Flags2` bitfield into name→bool map.</summary>
    public static Dictionary<string, bool> Expand2(long flags)
    {
        var result = new Dictionary<string, bool>();
        foreach (var (bit, name) in Registry2)
            result[name] = (flags & (1L << bit)) != 0;
        return result;
    }
}