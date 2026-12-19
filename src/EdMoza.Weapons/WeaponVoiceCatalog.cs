using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Weapons;

/// <summary>
/// Weapon voices as the bridge understands them. A cue map entry names a voice
/// ("weapon_plasma_large"); this turns that name into a real sequence the EffectEngine can play.
///
/// The engine's voice path plays a FIXED magnitude per voice, so a per-shot level needs a voice per
/// level: every weapon voice is registered four times, "<id>_g1".."<id>_g4", and the sink picks the band
/// from the cue's measured magnitude. Size stays in the id (it selects the base level); the band
/// supplies the shot-to-shot difference.
///
/// Duration still comes from the measured envelope, never from taste.
/// </summary>
public static class WeaponVoiceCatalog
{
    public const string Prefix = "weapon_";

    private static readonly Dictionary<string, (string Type, double Mag, int DurMs, int PeriodMs)> Families =
        new(StringComparer.Ordinal)
        {
            ["pulse"]          = ("sine",     0.55, 60,  12),
            ["burst"]          = ("sine",     0.55, 70,  12),
            ["multicannon"]    = ("sine",     0.70, 90,  25),
            ["cannon"]         = ("constant", 0.90, 220, 200),
            ["cannon_feed"]    = ("sine",     0.35, 120, 40),
            ["frag"]           = ("sine",     0.70, 180, 18),
            ["plasma"]         = ("constant", 0.80, 350, 200),
            ["rail"]           = ("constant", 0.85, 260, 200),
            ["rail_charge"]    = ("ramp",     0.50, 950, 200),
            ["missile"]        = ("constant", 0.60, 250, 200),
            ["beam"]           = ("sine",     0.35, 500, 50),
        };

    private static double SizeScale(string size) => size switch
    {
        "small" => 0.55,
        "medium" => 0.70,
        "large" => 0.85,
        "huge" => 1.00,
        _ => 0.70,
    };

    /// <summary>Split "weapon_plasma_large" into ("plasma","large"). Unknown shapes return null.</summary>
    public static (string family, string size)? Parse(string voiceId)
    {
        if (!voiceId.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var rest = voiceId[Prefix.Length..];
        foreach (var size in new[] { "small", "medium", "large", "huge" })
            if (rest.EndsWith("_" + size, StringComparison.Ordinal))
                return (rest[..^(size.Length + 1)], size);
        return (rest, "medium");
    }

    /// <summary>Level bands. Four is deliberate: enough to feel, few enough to keep the voice list sane.</summary>
    public const int BandCount = 4;

    /// <summary>Centre magnitude of each band, index 0..3.</summary>
    public static readonly double[] BandLevels = { 0.25, 0.50, 0.75, 1.00 };

    /// <summary>Which band a measured magnitude falls in (1..4).</summary>
    public static int BandOf(double gain) => gain switch
    {
        < 0.375 => 1,
        < 0.625 => 2,
        < 0.875 => 3,
        _ => 4,
    };

    /// <summary>The engine voice id for a cue voice at a given band, e.g. weapon_pulse_large_g3.</summary>
    public static string BandedId(string voiceId, int band) => $"{voiceId}_g{Math.Clamp(band, 1, BandCount)}";

    /// <summary>Build the Voice for one id; null when the family has no recipe.</summary>
    public static Voice? Build(string voiceId)
    {
        var parsed = Parse(voiceId);
        if (parsed is null) return null;
        var (family, size) = parsed.Value;
        if (!Families.TryGetValue(family, out var f)) return null;

        var mag = Math.Round(Math.Clamp(f.Mag * SizeScale(size), 0.0, 1.0), 2);
        var steps = new List<VoiceStep>
        {
            new(f.Type, mag, f.DurMs, f.PeriodMs, "y"),
        };

        // The plasma's measured tail: the bolt lingers ~2.2 s and must not cut the next shot.
        if (family == "plasma")
            steps.Add(new VoiceStep("sine", Math.Round(mag * 0.3, 2), 2200, 400, "y"));

        var track = new VoiceTrack(steps);
        return new Voice(voiceId, VoiceLibrary.BlockAuto, new[] { track });
    }

    /// <summary>One voice per level band for a cue voice id.</summary>
    public static IEnumerable<KeyValuePair<string, Voice>> BuildBanded(string voiceId)
    {
        var parsed = Parse(voiceId);
        if (parsed is null) yield break;
        var (family, _) = parsed.Value;
        if (!Families.TryGetValue(family, out var f)) yield break;

        for (var band = 1; band <= BandCount; band++)
        {
            var mag = Math.Round(Math.Clamp(BandLevels[band - 1], 0.0, 1.0), 2);
            var steps = new List<VoiceStep> { new(f.Type, mag, f.DurMs, f.PeriodMs, "y") };
            if (family == "plasma")
                steps.Add(new VoiceStep("sine", Math.Round(mag * 0.3, 2), 2200, 400, "y"));
            yield return new(BandedId(voiceId, band),
                new Voice(BandedId(voiceId, band), VoiceLibrary.BlockAuto, new[] { new VoiceTrack(steps) }));
        }
    }

    /// <summary>Every weapon voice referenced by a cue map, at every level band.</summary>
    public static IReadOnlyDictionary<string, Voice> BuildAll(IEnumerable<string> voiceIds)
    {
        var map = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in voiceIds.Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var kv in BuildBanded(id)) map[kv.Key] = kv.Value;
        return map;
    }

    /// <summary>Merge the seed library with the weapon voices and install them on the engine.</summary>
    public static IReadOnlyDictionary<string, Voice> Install(EffectEngine engine, IEnumerable<string> voiceIds)
    {
        var merged = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in VoiceLibrary.Seed()) merged[kv.Key] = kv.Value;
        foreach (var kv in BuildAll(voiceIds)) merged[kv.Key] = kv.Value;
        engine.SetVoices(merged);
        return merged;
    }
}
