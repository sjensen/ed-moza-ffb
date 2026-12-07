// Overlap map: links actions the harness already maps (SDD §5 — journal events
// and Status flags) to the continuous "motion surface" this module can now
// supply from process memory (PRD §2). Where an existing discrete cause also has
// a natural continuous correlate in the seven memory channels, the engine can
// drive a per-tick FFB component from it instead of only a fixed pulse.
//
// Each row also carries the force CHARACTER the M3-MEM-RESEARCH-2 deliverable
// (docs/DCS-FFB-MAPPING.md, PR #16) derives for that action — the DCS recipe
// analog and its resulting character on a real FFB stick. Character is the
// effect SHAPE; Signal is the continuous channel the effect modulates.
//
// This is associative metadata (v1, conservative: "best motion correlate" for
// each action), not a scientific causation claim. Every Signal must be one of
// the seven canonical MemorySample fields.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Memory.Models;

namespace EdMoza.Memory.Mapping;

/// <summary>Force characters the M3-MEM-RESEARCH-2/DCS recipe implies for an action.</summary>
public enum ForceCharacter
{
    Thump,   // single short low-frequency event bump
    Pull,    // constant-force ramp (axis push/pull)
    Rumble,  // sustained periodic low-frequency shake
    Buzz,    // higher-frequency texture
    Pulse,   // medium-frequency decaying wave
    Clunk,   // sharp transient pair
    Damper,  // velocity-proportional weight (mass-lock, hydraulic-dampening)
}

/// <summary>One overlap: a mapped ED action ↔ a continuous memory channel + its
/// research-derived force character.</summary>
public sealed record OverlapEntry(
    string ActionKey,
    string Kind,             // "flag" or "event"
    string Signal,           // canonical memory field: Speed/Surge/Sway/Heave/Roll/Pitch/Yaw
    ForceCharacter Force,    // DCS-recipe character this action should deliver (§4)
    string? DcsAnalog,       // short DCS recipe analog (§4 table source cell)
    string? Note)
{
    public bool IsValid => Array.IndexOf(MemorySample.Fields, Signal) >= 0;
}

/// <summary>A resolved, validated motion channel: the canonical field the map
/// correlates plus the DCS force character dominant among its actions.</summary>
public sealed record ChannelProfile(
    string Channel,
    ForceCharacter Character,
    IReadOnlyList<OverlapEntry> Actions)
{
    /// <summary>True when the channel has at least one correlated action.</summary>
    public bool Known => Actions.Count > 0;
}

/// <summary>The default overlap table. Keyed by (Kind, ActionKey). Characters and
/// analogs are sourced from docs/DCS-FFB-MAPPING.md §4 (research card t_bf213338).</summary>
public static class OverlapMap
{
    private static readonly OverlapEntry[] Entries =
    {
        // --- Status-flag actions (continuous, per-tick reads are meaningful) ---
        new("Supercruise",    "flag", "Speed", ForceCharacter.Pull,  "airspeed→dynamic-spring",        "cruise holds a constant forward speed"),
        new("FsdCharging",    "flag", "Surge", ForceCharacter.Rumble,"spool-up rumble (jet power ramp)","FSD spool classic 'charging' forward G build"),
        new("FsdCooldown",    "flag", "Yaw",   ForceCharacter.Rumble,"spool-down decay","post-jump reorientation, yaw redecision"),
        new("Scooping",       "flag", "Heave", ForceCharacter.Buzz,  "gear-buffet / turbulence impulses","scoop aborts over terrain = vertical turbulence"),
        new("MassLocked",     "flag", "Speed", ForceCharacter.Damper,"low-hydraulic dampening weight","mass lock suppresses forward motion authority"),
        new("Overheating",    "flag", "Surge", ForceCharacter.Buzz,  "engine overheat rumble","engine load scales with forward thrust activity"),
        new("CargoScoop",     "flag", "Heave", ForceCharacter.Buzz,  "gear-buffet / turbulence impulses","scoop hatch lowering = vertical motion"),
        new("Gear",           "flag", "Heave", ForceCharacter.Thump, "gear motion: vibrate + end clunks","undercarriage drop = vertical motion"),

        // --- Journal-event actions ---
        new("StartJump",        "event", "Surge", ForceCharacter.Pull, "spool-up rumble ramp (FSD charge)","jump charge accumulator ramps forward G"),
        new("FSDJump",          "event", "Surge", ForceCharacter.Pull, "G-load ramp + release-center drop","jump-away = a forward surge"),
        new("SupercruiseEntry", "event", "Speed", ForceCharacter.Pulse,"deceleration push (braking)","transition to constant cruise speed"),
        new("SupercruiseExit",  "event", "Speed", ForceCharacter.Pulse,"deceleration pull (release)","transition out of constant cruise speed"),
        new("Interdiction",     "event", "Roll",  ForceCharacter.Buzz,  "aggressive periodic (gunfire-vibration analog)","being pulled = roll / spiral path"),
        new("EscapeInterdiction","event","Yaw",   ForceCharacter.Buzz,  "aggressive periodic (gunfire-vibration analog)","escape = hard yaw to break tether"),
        new("HullDamage",       "event", "Sway",  ForceCharacter.Thump, "damage: short bump, random direction","impact arrives as lateral shock"),
        new("UnderAttack",      "event", "Sway",  ForceCharacter.Buzz,  "aggressive periodic 8-10 Hz while flag on","incoming fire = lateral displacement"),
        new("LiftOff",          "event", "Heave", ForceCharacter.Pull,  "touchdown-jolt inverse (light lift-pull)","leaving surface = vertical motion"),
        new("Touchdown",        "event", "Heave", ForceCharacter.Thump, "touchdown jolt scaled by landing G","touching down = vertical deceleration"),
        new("ApproachBody",     "event", "Pitch", ForceCharacter.Buzz,  "ETL-band shudder (speed-band texture)","holding descent attitude = a pitch task"),
        new("ApproachSettlement","event","Pitch", ForceCharacter.Buzz,  "ETL-band shudder (speed-band texture)","settlement approach = pitch descent"),
        new("LaunchSRV",        "event", "Surge", ForceCharacter.Thump, "mechanism motion vibrate + clunk","SRV deploy = forward engagement"),
        new("DockSRV",          "event", "Surge", ForceCharacter.Thump, "mechanism motion vibrate + clunk","SRV recall = forward engagement"),
        new("Undocked",         "event", "Surge", ForceCharacter.Pulse, "soft release tick","leaving pad = forward thrust"),
        new("Docked",           "event", "Heave", ForceCharacter.Pulse, "gentle constant nudge (confirmation)","arriving = vertical settle"),
    };

    private static readonly IReadOnlyList<OverlapEntry> All = Entries.OrderBy(e => e.Kind).ThenBy(e => e.ActionKey).ToList();

    /// <summary>All overlaps, ordered by Kind then ActionKey.</summary>
    public static IReadOnlyList<OverlapEntry> Listing() => All;

    /// <summary>Look up an action's overlapping memory channel + force character, or null.</summary>
    public static OverlapEntry? ForAction(string actionKey, string kind)
    {
        foreach (var e in All) if (e.Kind == kind && e.ActionKey == actionKey) return e;
        return null;
    }

    /// <summary>All actions correlated to a given memory channel, or empty.</summary>
    public static IReadOnlyList<OverlapEntry> ForSignal(string field)
        => All.Where(e => e.Signal == field).ToList();

    /// <summary>Map a configured channel name to its canonical form, or null when
    /// it is not one of the seven motion surfaces the map correlates. Case- and
    /// whitespace-insensitive; "surge " → "Surge".</summary>
    public static string? CanonicalChannel(string? channel)
    {
        if (channel is null) return null;
        if (string.IsNullOrWhiteSpace(channel)) return null;
        var trimmed = channel.Trim();
        foreach (var field in MemorySample.Fields)
            if (string.Equals(field, trimmed, StringComparison.OrdinalIgnoreCase)) return field;
        return null;
    }

    /// <summary>Resolve a configured channel through the map: its canonical motion
    /// surface plus the DCS character dominant among the correlated actions. Null
    /// when it is not a recognized surface — the gate that stops the memory path
    /// sampling an unknown channel (PRD §7: the map is the sampling authority).</summary>
    public static ChannelProfile? ResolveChannel(string? channel)
    {
        var canonical = CanonicalChannel(channel);
        if (canonical is null) return null;
        var actions = ForSignal(canonical);
        return new ChannelProfile(canonical, DominantCharacter(actions), actions);
    }

    private static ForceCharacter DominantCharacter(IReadOnlyList<OverlapEntry> actions)
    {
        // Highest-frequency character among the correlated actions. Iteration over
        // the deterministic Entries ordering makes the tie-break (first max) stable.
        if (actions.Count == 0) return ForceCharacter.Pull;
        ForceCharacter best = actions[0].Force;
        int bestCount = 0;
        for (int i = 0; i < actions.Count; i++)
        {
            var count = 0;
            for (int j = 0; j < actions.Count; j++)
                if (actions[j].Force == actions[i].Force) count++;
            if (count > bestCount) { bestCount = count; best = actions[i].Force; }
        }
        return best;
    }
}