using System.Runtime.CompilerServices;
using EdMoza.Harness.Weapons;

namespace EdMoza.Weapons;

/// <summary>
/// W10 (t_79621b29): the weapons side of the harness-CLI seam. The harness
/// project cannot reference this project (EdMoza.Weapons -> EdMoza.Harness is a
/// one-way edge), so the harness loads this assembly at runtime — enabled config
/// only — and this module initializer self-registers the real runtime starter
/// into <see cref="WeaponsBridge"/>. Nothing here runs unless the assembly is
/// loaded, which is exactly the point: disabled stays silent and inert.
/// </summary>
public static class WeaponsBridgeRegistration
{
    /// <summary>Self-register the real runtime starter the moment the assembly loads.</summary>
    [ModuleInitializer]
    internal static void Register()
        => WeaponsBridge.Starter = (section, engine, log) =>
            ToStatus(section, WeaponsRuntime.TryStart(ToOptions(section), engine, null, log));

    /// <summary>Map the harness's config section onto the runtime options
    /// (internal so the registration tests can pin the mapping verbatim).</summary>
    internal static WeaponsRuntimeOptions ToOptions(WeaponsConfig section) => new()
    {
        Enabled = section.Enabled,
        TapLogPath = section.TapLog,
        JournalDir = section.JournalDir,
        CueMapPath = section.CueMap,
        TablePath = section.VoicesFile,
        LocalRadiusM = section.LocalRadiusM,
    };

    private static WeaponsStartStatus? ToStatus(WeaponsConfig section, WeaponsRuntime? runtime)
    {
        if (runtime is null) return null;
        return new WeaponsStartStatus(
            Active: !runtime.Inert,
            Ship: runtime.Ship,
            CueMap: section.CueMap,
            TapLog: runtime.TapLog,
            Runtime: runtime);
    }
}
