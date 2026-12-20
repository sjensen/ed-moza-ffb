using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using EdMoza.Harness.Engine;

namespace EdMoza.Harness.Weapons;

/// <summary>
/// Outcome of a weapons-start attempt, carrying just enough for the operator's
/// one-line observability (ship / cue map / tap log) without the harness ever
/// referencing the weapons assembly.
/// </summary>
/// <param name="Active">True when the runtime is live (cue map loaded, voices
/// registered). False = the runtime started but is deliberately inert (bad cue
/// map / voice registration) — its own single log line is the notice.</param>
/// <param name="Ship">Current ship from the journal fit, or null.</param>
/// <param name="CueMap">The cue map path the runtime gated on.</param>
/// <param name="TapLog">The resolved tap log path being tailed.</param>
/// <param name="Runtime">The running runtime; dispose it on shutdown.</param>
public sealed record WeaponsStartStatus(
    bool Active, string? Ship, string CueMap, string TapLog, IDisposable? Runtime);

/// <summary>
/// W10 (t_79621b29): the seam that lets the harness CLI start the weapon-haptics
/// runtime without a project reference. EdMoza.Weapons -> EdMoza.Harness is a
/// one-way edge, so a harness -> weapons reference would be a dependency cycle;
/// instead the weapons assembly self-registers <see cref="Starter"/> here via a
/// module initializer the moment the harness loads it (enabled config only).
/// Disabled stays fully silent — the bridge behaves byte-for-byte as today.
/// Every failure logs ONE clear line and returns null; TryStart never throws.
/// </summary>
public static class WeaponsBridge
{
    /// <summary>
    /// Maps a config section + engine to the runtime status. Set by the
    /// EdMoza.Weapons module initializer (production) or a test fake.
    /// </summary>
    public static Func<WeaponsConfig, EffectEngine, Action<string>?, WeaponsStartStatus?>? Starter;

    /// <summary>Test seam: when set, ONLY these paths are probed for the weapons assembly.</summary>
    internal static string[]? ProbeOverride;

    /// <summary>
    /// Start the weapon-haptics runtime from the bridge's weapons section.
    /// Returns null when disabled or nothing could start — a normal,
    /// silent-at-info outcome, exactly as today's startup behaves. Never throws.
    /// </summary>
    public static WeaponsStartStatus? TryStart(WeaponsConfig? section, EffectEngine engine, Action<string>? log = null)
    {
        if (section is null || !section.Enabled) return null;

        var starter = Starter;
        if (starter is null)
        {
            var reason = TryLoadWeaponsAssembly();
            if (reason is not null)
            {
                log?.Invoke($"weapons: enabled but {reason} - weapon haptics off");
                return null;
            }
            starter = Starter;
            if (starter is null)
            {
                log?.Invoke("weapons: enabled but the EdMoza.Weapons assembly did not register a starter - weapon haptics off");
                return null;
            }
        }

        try
        {
            var status = starter(section, engine, log);
            if (status is { Active: true })
                log?.Invoke($"weapons: ACTIVE ship={status.Ship ?? "unknown"} cue={status.CueMap} tap={status.TapLog}");
            return status;
        }
        catch (Exception e)
        {
            log?.Invoke($"weapons: start failed ({e.Message}) - weapon haptics off");
            return null;
        }
    }

    /// <summary>Load the weapons assembly from the probe candidates. Returns null
    /// on success, otherwise the reason it could not be started (one clear line).
    /// Loads into the DEFAULT context (not Assembly.LoadFrom's private context):
    /// the weapons bin also carries its own EdMoza.Harness.dll copy, and loading
    /// that into a private context would give the module initializer a SECOND
    /// WeaponsBridge static — the harness would never see the registration.</summary>
    private static string? TryLoadWeaponsAssembly()
    {
        foreach (var candidate in ProbeCandidates())
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate);
                // Automatic module-initializer invocation is NOT guaranteed for
                // assemblies loaded via LoadFromAssemblyPath into an already
                // running default context (verified on .NET 8.0.34: the weapons
                // registration was skipped). RunModuleConstructor is the
                // documented, idempotent way to force the [ModuleInitializer]
                // methods to run — and the registration must land on THIS
                // context's WeaponsBridge static.
                RuntimeHelpers.RunModuleConstructor(asm.ManifestModule.ModuleHandle);
                return null;
            }
            catch (Exception e)
            {
                return $"EdMoza.Weapons.dll at '{candidate}' could not be loaded ({e.Message})";
            }
        }
        return "no EdMoza.Weapons.dll found (set EDMOZA_WEAPONS_DLL or place it beside the bridge)";
    }

    /// <summary>
    /// Where the weapons assembly may live: EDMOZA_WEAPONS_DLL, beside the bridge
    /// binary (deployed layout), then the repo's weapons build output relative to
    /// the CWD or the repo root (dev <c>dotnet run</c> layout). Deduped by probe
    /// so the same path is never tried twice.
    /// </summary>
    internal static IEnumerable<string> ProbeCandidates()
    {
        if (ProbeOverride is not null)
        {
            foreach (var p in ProbeOverride) yield return p;
            yield break;
        }

        var env = Environment.GetEnvironmentVariable("EDMOZA_WEAPONS_DLL");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;

        var baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "EdMoza.Weapons.dll");

        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Directory.GetCurrentDirectory(),
            FindRepoRoot(baseDir) ?? "",
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root)) continue;
            foreach (var cfg in new[] { "Debug", "Release" })
                yield return Path.Combine(root, "src", "EdMoza.Weapons", "bin", cfg, "net8.0", "EdMoza.Weapons.dll");
        }
    }

    /// <summary>The repo root (a dir containing src/EdMoza.Harness), found by
    /// walking up from a start dir; null when not found.</summary>
    internal static string? FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        for (int i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "EdMoza.Harness")))
                return dir.FullName;
        return null;
    }
}
