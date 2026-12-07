// MOZA ED event suppression (t_c2893dab + per-event opt-in t_85278799): MOZA
// Cockpit fires all 8 predefined ED events natively, so our engine SKIPS every
// overlapping recipe by default (complementary coverage — each in-game moment is
// covered by exactly one side, no double FFB). Enabling a toggle TAKES that event
// OVER from MOZA: our engine fires it instead, removing its overlaps from the
// suppressed set. With all toggles off (the default) every overlapping our-recipe
// is suppressed; with all toggles on nothing is suppressed.

using EdMoza.AvaloniaUI.ViewModels;
using System.Text.Json;

namespace EdMoza.AvaloniaUI.Tests;

public class MozaEventSuppressionTests
{
    [Fact]
    public void Moza_Event_List_Is_The_Canonical_Eight()
    {
        Assert.Equal(8, MozaEvents.All.Count);
        var names = MozaEvents.All.Select(e => e.DisplayName).ToList();
        Assert.Contains("FSD Startup", names);
        Assert.Contains("Hyperspace Jump", names);
        Assert.Contains("FSD Shutdown", names);
        Assert.Contains("Orbital Cruise", names);
        Assert.Contains("Ship Landing Gear Motion", names);
        Assert.Contains("Overheat Warning", names);
        Assert.Contains("System Shutdown", names);
        Assert.Contains("Weapon Hardpoint Deployment", names);
    }

    [Fact]
    public void Default_Moza_Events_Are_All_On()
    {
        // t_ac868897: requirement change — ALL EIGHT ON by default. MOZA fires all 8
        // natively and our engine TAKES them over, so a fresh config must ship with
        // every toggle selected (matching the operator's intent on a new deployment).
        var config = new Config();
        Assert.True(config.MozaEvents.FsdStartup);
        Assert.True(config.MozaEvents.HyperspaceJump);
        Assert.True(config.MozaEvents.FsdShutdown);
        Assert.True(config.MozaEvents.OrbitalCruise);
        Assert.True(config.MozaEvents.LandingGear);
        Assert.True(config.MozaEvents.OverheatWarning);
        Assert.True(config.MozaEvents.SystemShutdown);
        Assert.True(config.MozaEvents.WeaponHardpoint);
    }

    [Fact]
    public void Fresh_MozaEventConfig_Defaults_All_Eight_To_On()
    {
        // Regression (t_ac868897): a brand-new MozaEventConfig (default constructor,
        // no deserialization) must select all 8 MOZA ED events by default, so a fresh
        // deployment ships with every event wanted for FFB.
        var cfg = new MozaEventConfig();
        Assert.True(cfg.FsdStartup);
        Assert.True(cfg.HyperspaceJump);
        Assert.True(cfg.FsdShutdown);
        Assert.True(cfg.OrbitalCruise);
        Assert.True(cfg.LandingGear);
        Assert.True(cfg.OverheatWarning);
        Assert.True(cfg.SystemShutdown);
        Assert.True(cfg.WeaponHardpoint);
    }

    [Fact]
    public void MozaEvents_Roundtrip_Through_Json()
    {
        var config = new Config
        {
            MozaEvents = new MozaEventConfig
                        {
                            FsdStartup = false,
                            HyperspaceJump = true,
                            FsdShutdown = true,
                            OrbitalCruise = false,
                            LandingGear = true,
                            OverheatWarning = false,
                            SystemShutdown = true,
                            WeaponHardpoint = true
                        }
        };

        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        var back = JsonSerializer.Deserialize<Config>(json) ?? new Config();

        Assert.False(back.MozaEvents.FsdStartup);
        Assert.True(back.MozaEvents.HyperspaceJump);
        Assert.True(back.MozaEvents.FsdShutdown);
        Assert.False(back.MozaEvents.OrbitalCruise);
        Assert.True(back.MozaEvents.LandingGear);
        Assert.False(back.MozaEvents.OverheatWarning);
        Assert.True(back.MozaEvents.SystemShutdown);
        Assert.True(back.MozaEvents.WeaponHardpoint);
    }

    [Fact]
    public void Overlapping_Our_Effect_Ids_Are_Complete()
    {
        var ids = MozaEvents.OverlappingOurEffectIds();
        Assert.Contains("StartJump", ids);
        Assert.Contains("FsdCharging", ids);
        Assert.Contains("FSDJump", ids);
        Assert.Contains("SupercruiseExit", ids);
        Assert.Contains("FsdCooldown", ids);
        Assert.Contains("Supercruise", ids);
        Assert.Contains("Gear", ids);
        Assert.Contains("Overheating", ids);
        Assert.Contains("Died", ids);
        Assert.Contains("CockpitBreached", ids);
        Assert.Contains("Hardpoints", ids);
    }

    // ---- Complementary model: all-off suppresses every overlap; enabling takes over ----

    [Fact]
    public void All_Toggles_Off_Suppresses_Every_Overlap_At_Runtime()
    {
        // With every toggle off our engine skips EVERY overlapping recipe — the full
        // overlap catalog is the suppressed set, and ToRuntime drops those specs.
        var config = new Config
        {
            MozaEvents = new MozaEventConfig
            {
                FsdStartup = false, HyperspaceJump = false, FsdShutdown = false,
                OrbitalCruise = false, LandingGear = false, OverheatWarning = false,
                SystemShutdown = false, WeaponHardpoint = false
            }
        };
        config.Effects.Clear();
        config.Effects.Add(new Effect("FSDJump", true, EffectType.sine, 0.55, 400, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
        config.Effects.Add(new Effect("Gear", true, EffectType.square, 0.35, 120, EffectAxis.y,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));
        config.Effects.Add(new Effect("UnderAttack", true, EffectType.square, 0.60, 400, EffectAxis.y,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));

        var rt = ConfigMapper.ToRuntime(config);

        var names = rt.Effects.Select(e => e.Name).ToList();
        Assert.DoesNotContain("FSDJump", names);    // overlapping → suppressed by default
        Assert.DoesNotContain("Gear", names);       // overlapping → suppressed by default
        Assert.Contains("UnderAttack", names);      // non-overlapping → kept
        Assert.NotNull(rt.SuppressedEffects);
        Assert.Contains("FSDJump", rt.SuppressedEffects!);
        Assert.Contains("Gear", rt.SuppressedEffects!);
    }

    [Fact]
    public void Enabling_Toggle_Removes_Its_Overlaps_From_Suppression()
    {
        // Enabling "FSD Startup" TAKES that event OVER from MOZA: our engine now fires
        // FSDJump's family, so those overlaps leave the suppressed set — but the OTHER
        // overlapping recipes (Gear, Hardpoints, Overheating) stay suppressed because
        // MOZA still fires their events natively.
        var config = new Config
        {
            MozaEvents = new MozaEventConfig
            {
                FsdStartup = true,
                HyperspaceJump = false, FsdShutdown = false, OrbitalCruise = false,
                LandingGear = false, OverheatWarning = false,
                SystemShutdown = false, WeaponHardpoint = false
            }
        };
        config.Effects.Clear();
        foreach (var id in new[]
        {
            "FSDJump",        // overlap of FsdStartup (+ HyperspaceJump) — now taken over
            "Gear",           // overlap of LandingGear (NOT enabled) — still suppressed
            "Hardpoints",     // overlap of WeaponHardpoint (NOT enabled) — still suppressed
            "Overheating",    // overlap of OverheatWarning (NOT enabled) — still suppressed
            "UnderAttack"     // no overlap at all — always kept
        })
            config.Effects.Add(new Effect(id, true, EffectType.sine, 0.5, 300, EffectAxis.both,
                new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));

        var rt = ConfigMapper.ToRuntime(config);

        Assert.Contains("FSDJump", rt.Effects.Select(e => e.Name));   // taken over → fires
        Assert.DoesNotContain("Gear", rt.Effects.Select(e => e.Name));        // still suppressed
        Assert.DoesNotContain("Hardpoints", rt.Effects.Select(e => e.Name)); // still suppressed
        Assert.DoesNotContain("Overheating", rt.Effects.Select(e => e.Name)); // still suppressed
        Assert.Contains("UnderAttack", rt.Effects.Select(e => e.Name));       // kept (no overlap)
        // The runtime suppression set the engine gates on must match the remaining overlaps.
        Assert.NotNull(rt.SuppressedEffects);
        Assert.DoesNotContain("FSDJump", rt.SuppressedEffects!);
        Assert.Contains("Gear", rt.SuppressedEffects!);
        Assert.Contains("Hardpoints", rt.SuppressedEffects!);
        Assert.Contains("Overheating", rt.SuppressedEffects!);
    }

    [Fact]
    public void Enabling_All_Toggles_Suppresses_Nothing()
    {
        // Take every event over from MOZA and our engine fires the whole catalog —
        // the suppressed set is empty, so nothing is dropped.
        var config = new Config
        {
            MozaEvents = new MozaEventConfig
            {
                FsdStartup = true,
                HyperspaceJump = true,
                FsdShutdown = true,
                OrbitalCruise = true,
                LandingGear = true,
                OverheatWarning = true,
                SystemShutdown = true,
                WeaponHardpoint = true
            }
        };
        config.Effects.Clear();
        config.Effects.Add(new Effect("FSDJump", true, EffectType.sine, 0.55, 400, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
        config.Effects.Add(new Effect("Gear", true, EffectType.square, 0.35, 120, EffectAxis.y,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));

        var rt = ConfigMapper.ToRuntime(config);

        Assert.Contains("FSDJump", rt.Effects.Select(e => e.Name));
        Assert.Contains("Gear", rt.Effects.Select(e => e.Name));
        Assert.Null(rt.SuppressedEffects);   // nothing to gate
    }

    [Fact]
    public void Suppression_Does_Not_Mutate_The_Config_Enabled_Flags()
    {
        // Suppression is a runtime mapping decision, NOT a destructive edit to the
        // user's catalog — the Enabled flags are untouched regardless of the toggles.
        var config = new Config();
        config.Effects.Clear();
        config.Effects.Add(new Effect("FSDJump", true, EffectType.sine, 0.55, 400, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));

        ConfigMapper.ToRuntime(config);

        Assert.True(config.Effects[0].Enabled);   // untouched
    }

    // ---- ViewModel: the per-event toggles drive the suppression indication ----

    [Fact]
    public void ViewModel_All_Off_Marks_Overlap_Rows_Suppressed()
    {
        // With every toggle off MOZA fires all 8 natively, so the overlapping
        // Configured-Actions rows are dimmed as suppressed.
        var config = new Config
        {
            MozaEvents = new MozaEventConfig
            {
                FsdStartup = false, HyperspaceJump = false, FsdShutdown = false,
                OrbitalCruise = false, LandingGear = false, OverheatWarning = false,
                SystemShutdown = false, WeaponHardpoint = false
            }
        };
        config.Effects.Clear();
        config.Effects.Add(new Effect("FSDJump", true, EffectType.sine, 0.55, 400, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
        config.Effects.Add(new Effect("UnderAttack", true, EffectType.square, 0.60, 400, EffectAxis.y,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));
        var vm = new ConfigureViewModel { Config = config };

        Assert.True(vm.EffectItems[0].IsSuppressed);    // FSDJump overlaps a MOZA event
        Assert.False(vm.EffectItems[1].IsSuppressed);   // UnderAttack overlaps none
    }

    [Fact]
    public void ViewModel_Enabling_Toggle_Unsuppresses_Its_Overlaps_Live()
    {
        // Flipping a toggle in the UI must re-evaluate the Configured-Actions rows
        // immediately (not on the next config swap).
        var config = new Config
        {
            MozaEvents = new MozaEventConfig
            {
                FsdStartup = false, HyperspaceJump = false, FsdShutdown = false,
                OrbitalCruise = false, LandingGear = false, OverheatWarning = false,
                SystemShutdown = false, WeaponHardpoint = false
            }
        };
        config.Effects.Clear();
        config.Effects.Add(new Effect("FSDJump", true, EffectType.sine, 0.55, 400, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
        var vm = new ConfigureViewModel { Config = config };
        Assert.True(vm.EffectItems[0].IsSuppressed);    // suppressed by default (all toggles off)

        vm.MozaFsdStartup = true;      // take FSD Startup over from MOZA

        Assert.False(vm.EffectItems[0].IsSuppressed);   // FSDJump now fires from our engine

        vm.MozaFsdStartup = false;     // back off → MOZA covers it again

        Assert.True(vm.EffectItems[0].IsSuppressed);
    }

    [Fact]
    public void ViewModel_Config_Swap_Reflects_Loaded_Toggles()
    {
        // A whole Config swap (Load/Import/app-start auto-load) must re-advertise the
        // eight MOZA toggles, refreshing the suppression rows so the UI matches
        // whatever config was just loaded.
        var vm = new ConfigureViewModel();
        Assert.True(vm.MozaFsdStartup);   // fresh config default = on

        var loaded = new Config();
        loaded.MozaEvents.FsdStartup = false;
        vm.Config = loaded;

        Assert.False(vm.MozaFsdStartup);
    }

    // ---- t_c2cc76f5 Bug1(c): with all MOZA toggles OFF (default) + MOZA native,
    //      the overlapping recipes (incl. Hardpoints deploy/retract) are fully suppressed ----

    [Fact]
    public void All_Toggles_Off_Suppressed_Set_Covers_Hardpoints_Gear_Supercruise_Overheating()
    {
        // With all toggles OFF, the engine's suppression set MUST include the
        // overlapping status-flag recipes the operator hit (runaway prevention).
        var config = new Config
        {
            MozaEvents = new MozaEventConfig
            {
                FsdStartup = false, HyperspaceJump = false, FsdShutdown = false,
                OrbitalCruise = false, LandingGear = false, OverheatWarning = false,
                SystemShutdown = false, WeaponHardpoint = false
            }
        };
        var rt = ConfigMapper.ToRuntime(config);

        Assert.NotNull(rt.SuppressedEffects);
        Assert.Contains("Hardpoints", rt.SuppressedEffects!);
        Assert.Contains("Gear", rt.SuppressedEffects!);
        Assert.Contains("Supercruise", rt.SuppressedEffects!);
        Assert.Contains("Overheating", rt.SuppressedEffects!);
        Assert.Contains("FSDJump", rt.SuppressedEffects!);
        Assert.Contains("FsdCharging", rt.SuppressedEffects!);
    }

    [Fact]
    public void Hardpoints_Deploy_Recipe_Is_Not_Forwarded_When_All_Toggles_Off()
    {
        // ConfigMapper must not forward the Hardpoints spec to the engine when the
        // Weapon Hardpoint toggle is OFF (MOZA native covers it). It must STILL be
        // present for firing if the operator takes the event over.
        var config = new Config
        {
            MozaEvents = new MozaEventConfig
            {
                FsdStartup = false, HyperspaceJump = false, FsdShutdown = false,
                OrbitalCruise = false, LandingGear = false, OverheatWarning = false,
                SystemShutdown = false, WeaponHardpoint = false
            }
        };
        config.Effects.Clear();
        config.Effects.Add(new Effect("Hardpoints", true, EffectType.sine, 0.35, 1500, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));
        config.Effects.Add(new Effect("UnderAttack", true, EffectType.square, 0.60, 400, EffectAxis.y,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));

        var rt = ConfigMapper.ToRuntime(config);

        var names = rt.Effects.Select(e => e.Name).ToList();
        Assert.DoesNotContain("Hardpoints", names);   // suppressed by default → not forwarded
        Assert.Contains("UnderAttack", names);        // non-overlapping → kept
    }

    // ---- t_c2cc76f5 Bug1(b): legacy single-source "ours" configs migrate on load ----

    [Fact]
    public void Legacy_All_True_MozaEvents_With_FfbSource_Ours_Migrates_To_All_Off()
    {
        // The operator's OLD build (edmoza-gui-ffb-20261014) saved ffbSource:"ours" and ALL 8
        // mozaEvents true — under the old XOR single-source model that meant "our engine
        // handles all 8". Under the new complementary model that shape would mean "take over
        // EVERY event from MOZA" → our engine fires each overlap while MOZA native also fires
        // it (runaway). It MUST migrate to the complementary default (all toggles OFF).
        var json = """
            {
              "ffbSource": "ours",
              "mozaEvents": {
                "fsdStartup": true, "hyperspaceJump": true, "fsdShutdown": true,
                "orbitalCruise": true, "landingGear": true, "overheatWarning": true,
                "systemShutdown": true, "weaponHardpoint": true
              }
            }
            """;

        var cfg = Config.FromPersistedJson(json, out bool migrated);

        Assert.True(migrated);
        Assert.False(cfg.MozaEvents.FsdStartup);
        Assert.False(cfg.MozaEvents.HyperspaceJump);
        Assert.False(cfg.MozaEvents.FsdShutdown);
        Assert.False(cfg.MozaEvents.OrbitalCruise);
        Assert.False(cfg.MozaEvents.LandingGear);
        Assert.False(cfg.MozaEvents.OverheatWarning);
        Assert.False(cfg.MozaEvents.SystemShutdown);
        Assert.False(cfg.MozaEvents.WeaponHardpoint);
    }

    [Fact]
    public void Legacy_Migration_Leaves_Mixed_Toggles_Alone()
    {
        // Only the FULL all-true legacy single-source shape (all 8 toggles true + the
        // ffbSource marker) is migrated. A partial take-over with the marker present is not
        // the old XOR shape and must be preserved as-is.
        var json = """
            {
              "ffbSource": "ours",
              "mozaEvents": {
                "fsdStartup": true, "hyperspaceJump": false, "fsdShutdown": false,
                "orbitalCruise": false, "landingGear": false, "overheatWarning": false,
                "systemShutdown": false, "weaponHardpoint": true
              }
            }
            """;

        var cfg = Config.FromPersistedJson(json, out bool migrated);

        Assert.False(migrated);
        Assert.True(cfg.MozaEvents.FsdStartup);
        Assert.True(cfg.MozaEvents.WeaponHardpoint);
        Assert.False(cfg.MozaEvents.HyperspaceJump);
    }

    [Fact]
    public void AllTrue_Without_Legacy_Marker_Is_A_Real_TakeOver_Not_Migrated()
    {
        // A NEW-model config where the operator deliberately took over every event (no
        // ffbSource:"ours" marker) is a legitimate choice — it must NOT be clobbered back
        // to off. Only the legacy single-source shape (with the marker) triggers migration.
        var json = """
            {
              "mozaEvents": {
                "fsdStartup": true, "hyperspaceJump": true, "fsdShutdown": true,
                "orbitalCruise": true, "landingGear": true, "overheatWarning": true,
                "systemShutdown": true, "weaponHardpoint": true
              }
            }
            """;

        var cfg = Config.FromPersistedJson(json, out bool migrated);

        Assert.False(migrated);
        Assert.True(cfg.MozaEvents.WeaponHardpoint);
        Assert.True(cfg.MozaEvents.AllEnabled());
    }
}
