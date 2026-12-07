// Recipe catalog for the ED→FFB effects named on the M2 card. Each recipe is
// the README-level name a pilot would recognise, bound to the harness
// cause→effect mapping (SDD §5) and the SDK command family that delivers it.
//
// The single source of truth for the effect *parameters* is EffectMap.cs
// (SDD §5). This catalog exists so the intended set is explicit, documented and
// regression-guarded: each named recipe must resolve to a mapped effect and a
// supported SDK effect type, so a future mapping change can't silently drop a
// requested feel.

using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Write;

namespace EdMoza.Sdk;

/// <summary>One named ED feel and the causes + effect types that deliver it.</summary>
/// <param name="Name">Pilot-recognisable recipe name (M2 card).</param>
/// <param name="Causes">Journal events / Status flags that trigger it.</param>
/// <param name="EffectType">SDK effect family delivered (Command Guide §3).</param>
/// <param name="Description">What it should feel like in the stick.</param>
public sealed record Recipe(
    string Name, IReadOnlyList<string> Causes, string EffectType, string Description);

public static class Recipes
{
    /// <summary>The requested ED effect recipes (M2 card, SDD §5.1/§5.2).</summary>
    public static readonly IReadOnlyList<Recipe> All = new Recipe[]
    {
        new("HardpointsDeployThump",  new[] { "Hardpoints:ON" },  "sine",     "hardpoint deploy vibration-then-soft-thunk (~1.5s, SDD §5.1 bit 6)"),
        new("HardpointsRetractThump", new[] { "Hardpoints:OFF" }, "sine",     "hardpoint retract vibration-then-soft-thunk (~1.5s, SDD §5.1 bit 6)"),
        new("LandingGear",            new[] { "Gear:ON", "Gear:OFF" }, "sine",   "gear slight-vibration -> limit stop (landing-gear limit stop, ~2s, SDD §5.1 bit 2)"),
        new("Boost",                  new[] { "SupercruiseEntry", "Liftoff" },
            "ramp",                                               "boost/supercruise entry surge (SDD §5.2 travel)"),
        // t_90bac8f4: the FSD-charge voice is the MOZA StartJump electricity/rotor
        // buzz — a continuous PERIODIC sine engaged by StartJump/FSDCharge and the
        // FsdCharging flag, released on FsdCharging:OFF (and at FSDJump, which then
        // fires the FsdJumpKick ramp).
        new("FsdChargeShake",         new[] { "StartJump", "FSDCharge", "FsdCharging:ON", "FsdCharging:OFF" },
            "sine",                                               "FSD-charge electricity/rotor buzz, released on OFF (SDD §5.1/§5.2)"),
        new("FsdJumpKick",            new[] { "FSDJump" },        "ramp",     "one-shot jump ramp kick at FSDJump (SDD §5.2)"),
        new("DamageRumble",           new[] { "HullDamage", "CockpitBreached", "Died" },
            "sine",                                               "hull-damage judder (SDD §5.2 combat)"),
        new("HeatRumble",             new[] { "Overheating:ON", "Overheating:OFF" },
            "sine",                                               "sustained overheating rumble, released on OFF (SDD §5.3)"),
        // t_25373a37 MOZA-mirror set — 4 events MOZA's native ED module surfaces
        // that we did not map distinctly. Each is a named recipe wired to its
        // journal/status cause so a pilot can bind and configure it.
        new("OrbitalCruise",           new[] { "ApproachBody" },
            "ramp",                                               "near-planet supercruise phase: approach shimmy as supercruise drops into the orbital-cruise zone (SDD §5.2 travel)"),
        new("SystemShutdown",          new[] { "SystemsShutdown" },
            "constant",                                           "ship systems power-down (Thargoid shutdown field / weapon kill) — wired to the SystemsShutdown journal event, which survives SessionBoundarySuppressor (SDD §5.2); the plain Shutdown teardown marker is deliberately unmapped"),
        new("ShipLanding",             new[] { "Docked", "Touchdown" },
            "square",                                             "ship landing/lock cue (SDD §5.2 deployment/docking)"),
        new("FsdShutdown",             new[] { "FsdCooldown:ON", "FsdCooldown:OFF" },
            "sine",                                               "FSD cooldown/shutdown vibration, released on OFF (SDD §5.1 bit 18)"),
    };

    /// <summary>Look a recipe up by name; null if absent.</summary>
    public static Recipe? ByName(string name)
        => All.FirstOrDefault(r => r.Name == name);

    /// <summary>True if every recipe resolves to a mapped effect with a supported type.</summary>
    public static bool ValidateAll()
    {
        foreach (var r in All)
        {
            if (!HasMappedCause(r)) return false;
            if (SignalToCommand.TypeCodeOf(r.EffectType) == 0) return false;
            if (SignalToCommand.ParamCommandIdFor(r.EffectType) == 0) return false;
        }
        return true;
    }

    private static bool HasMappedCause(Recipe r)
    {
        foreach (var cause in r.Causes)
        {
            if (cause.Contains(":"))
            {
                var parts = cause.Split(":");
                int bit = FlagBits.NameToBit(parts[0]);
                if (bit < 0) return false;
                bool on = parts[1] == "ON";
                // A cause is valid if it maps to an effect, or if OFF releases a
                // continuous ON effect from the same flag (SDD §5.3 release path).
                if (EffectMap.ForFlag(bit, on) is null
                    && EffectMap.ForFlag(bit, !on) is null) return false;
            }
            else if (EffectMap.ForJournalEvent(cause) is null) return false;
        }
        return true;
    }
}