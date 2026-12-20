using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Weapons;

/// <summary>
/// Weapon voices as the bridge understands them. A cue map entry names a voice
/// ("weapon_plasma_large"); this turns that name into a real sequence the EffectEngine can play.
///
/// The engine's voice path plays a FIXED magnitude per voice, so a per-cue level needs a voice per
/// level: every weapon voice is registered four times, "<id>_g1".."<id>_g4", and the sink picks the band
/// from the cue's measured magnitude. In banded mode the SIZE is only a label on the id - the level
/// comes from the band - and a staged rail charge scales the band so the ramp is felt building.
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
            ["cannon"]         = ("constant", 0.60, 95, 200),    // single sharp thump (operator: too strong at 0.95)
            ["cannon_feed"]    = ("sine",     0.35, 120, 40),
            ["frag"]           = ("constant", 0.70, 200, 200),   // thump, not a buzz (operator, live test)
            ["plasma"]         = ("constant", 0.80, 350, 200),
            ["rail"]           = ("constant", 0.85, 260, 200),
            ["rail_charge"]    = ("ramp",     0.50, 950, 200),
            ["missile"]        = ("constant", 0.60, 250, 200),
            ["beam"]           = ("sine",     0.35, 500, 50),
        };

    /// <summary>
    /// A mount size is a physical fact, not a label: a huge cannon hits the hull harder than a small
    /// one. The engine multiplies the cue's measured level by this before choosing a band, so a
    /// small hardpoint genuinely lands in a lower band than a huge one on the same event id.
    /// </summary>
    public static double SizeScale(string size) => size switch
    {
        "small" => 0.55,
        "medium" => 0.70,
        "large" => 0.85,
        "huge" => 1.00,
        _ => 0.70,
    };

    /// <summary>
    /// Split a cue voice id into family, size and (for the rail) a charge stage.
    ///
    /// The ids are NOT uniform "&lt;family&gt;_&lt;size&gt;": the cue map carries `weapon_cannon_huge_feed`
    /// (size in the middle), `weapon_rail_fire`, and `weapon_rail_charge_1..3` (a trailing stage). Every
    /// one of those failed to build in the first pass and would have played nothing on the real base,
    /// so the parser takes the tokens apart instead of assuming an order.
    /// </summary>
    public static (string family, string size)? Parse(string voiceId)
        => ParseFull(voiceId) is { } full ? (full.family, full.size) : null;

    public static (string family, string size, int? stage)? ParseFull(string voiceId)
    {
        if (!voiceId.StartsWith(Prefix, StringComparison.Ordinal)) return null;

        var tokens = voiceId[Prefix.Length..].Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (tokens.Count == 0) return null;

        // A charge stage is a trailing bare number: rail_charge_1 .. _3.
        int? stage = null;
        if (tokens.Count > 1 && int.TryParse(tokens[^1], out var n) && n is >= 1 and <= 9)
        {
            stage = n;
            tokens.RemoveAt(tokens.Count - 1);
        }

        // Size can appear anywhere in the id (cannon_huge_feed), so find it, do not assume the end.
        var size = "medium";
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is "small" or "medium" or "large" or "huge")
            {
                size = tokens[i];
                tokens.RemoveAt(i);
                break;
            }
        }

        var family = string.Join('_', tokens);
        if (family.Length == 0) return null;

        // The rail discharges with the id "..._fire"; the discharge itself is the plain rail recipe.
        if (family.EndsWith("_fire", StringComparison.Ordinal))
            family = family[..^5];

        return Families.ContainsKey(family) || family == "rail_charge" || family == "cannon_feed"
            ? (family, size, stage)
            : null;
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

    /// <summary>
    /// W16 (t_037b47fe): the compiled default profile for a (family, size) — the last step of the
    /// resolution order. Derived from today's Families dictionary (the feel the operator just
    /// approved), scaled by the mount size so a small hardpoint lands lower than a huge one even
    /// before an operator table names it. dirY is the family's recoil direction; no tail. Returns
    /// null only when the family has no recipe anywhere — the catalog refuses to guess.
    /// </summary>
    public static VoiceProfile? CompiledDefault(string family, string size)
    {
        if (!Families.TryGetValue(family, out var f)) return null;
        var gain = Math.Round(Math.Clamp(f.Mag * SizeScale(size), 0.0, 1.0), 2);
        return new VoiceProfile(family, size, gain, f.Type, f.DurMs, RecoilDirY(family), null);
    }

    /// <summary>Which way the kick pushes the stick, in the engine's direction-corner encoding:
    /// 0 = FORWARD, 18000 = BACK (see the corner semantics in Models/Voice.cs and
    /// ThrustVector.DirY_Backward). A gun that fires forward recoils backward, so every
    /// recoiling family pushes BACK; beams and pulse/burst lasers have no recoil and stay neutral.
    /// Defaulting to 0 pushed every shot forward, which the operator felt immediately on the cannon.
    /// </summary>
    public static int RecoilDirY(string family) => family switch
    {
        "cannon" or "cannon_feed" or "multicannon" or "frag" or "plasma" or "rail" or "missile" => 18000,
        _ => 0,
    };

    /// <summary>Build the Voice for one id; null when the family has no recipe.</summary>
    public static Voice? Build(string voiceId)
    {
        var parsed = ParseFull(voiceId);
        if (parsed is null) return null;
        var (family, size, stage) = parsed.Value;
        if (!Families.TryGetValue(family, out var f)) return null;

        // A staged charge climbs: stage 1 half, stage 3 full, so the ramp is felt building.
        var stageScale = stage is { } s ? 0.5 + 0.25 * (s - 1) : 1.0;
        var mag = Math.Round(Math.Clamp(f.Mag * SizeScale(size) * stageScale, 0.0, 1.0), 2);
        var dirY = RecoilDirY(family);
        var steps = new List<VoiceStep>
        {
            new(f.Type, mag, f.DurMs, f.PeriodMs, "y", DirY: dirY),
        };

        // No tail on plasma: the 2.2 s sine was the bolt travelling away from the ship, which the
        // hull does not transmit, so it has no business on the stick (operator, live test).

        var track = new VoiceTrack(steps);
        return new Voice(voiceId, VoiceLibrary.BlockAuto, new[] { track });
    }

    /// <summary>One voice per level band for a cue voice id.</summary>
    public static IEnumerable<KeyValuePair<string, Voice>> BuildBanded(string voiceId)
    {
        var parsed = ParseFull(voiceId);
        if (parsed is null) yield break;
        var (family, _, stage) = parsed.Value;
        if (!Families.TryGetValue(family, out var f)) yield break;

        // The stage must survive banding, or rail stages 2 and 3 both land on band 2 at the same
        // magnitude and the "ramp builds" claim is only 1->2 (W9-QA nit 2).
        var stageScale = stage is { } s ? 0.5 + 0.25 * (s - 1) : 1.0;

        for (var band = 1; band <= BandCount; band++)
        {
            var mag = Math.Round(Math.Clamp(BandLevels[band - 1] * stageScale, 0.0, 1.0), 2);
            var dirY = RecoilDirY(family);
            var steps = new List<VoiceStep> { new(f.Type, mag, f.DurMs, f.PeriodMs, "y", DirY: dirY) };
            yield return new(BandedId(voiceId, band),
                new Voice(BandedId(voiceId, band), VoiceLibrary.BlockAuto, new[] { new VoiceTrack(steps) }));
        }
    }

    /// <summary>
    /// W16 (t_037b47fe): build the LITERAL voice for a cue id from a resolved voice profile. The
    /// profile's <c>gain</c> is the force on the stick verbatim — 0.35 plays as 0.35, never rounded
    /// up or down to a band. A staged rail charge still climbs so the ramp is felt; every other
    /// stage scale is 1.0. The profile's shape/duration/dirY and optional tail are honoured. Returns
    /// null when the family has no recipe anywhere (refuse to guess).
    /// </summary>
    public static Voice? BuildLiteral(string voiceId, VoiceProfileTable table)
    {
        var parsed = ParseFull(voiceId);
        if (parsed is null || table is null) return null;
        var (family, size, stage) = parsed.Value;
        var profile = table.Resolve(family, size);
        if (profile is null) return null;

        var stageScale = stage is { } s ? 0.5 + 0.25 * (s - 1) : 1.0;
        var mag = Math.Round(Math.Clamp(profile.Gain * stageScale, 0.0, 1.0), 2);
        var steps = new List<VoiceStep>
        {
            new(profile.Shape, mag, profile.DurationMs, PeriodOf(family, profile.Shape), "y", DirY: profile.DirY),
        };
        if (profile.Tail is not null)
            steps.Add(new(profile.Tail!, Math.Round(mag * 0.6, 2), 180, 20, "y", DirY: profile.DirY));
        var track = new VoiceTrack(steps);
        return new Voice(voiceId, VoiceLibrary.BlockAuto, new[] { track });
    }

    private static int PeriodOf(string family, string shape)
        => Families.TryGetValue(family, out var f) ? f.PeriodMs : (shape == "sine" ? 12 : 200);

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

    /// <summary>
    /// W16 (t_037b47fe): install seed + banded (compat) + LITERAL profile voices for the ids.
    /// The banded set stays so banded-only offline tools (and a fallback during a refused literal)
    /// still have a voice; the literal id (e.g. "weapon_cannon_huge") is registered at the profile's
    /// exact gain so the operator's number is the force on the stick.
    /// </summary>
    public static IReadOnlyDictionary<string, Voice> InstallLiteral(
        EffectEngine engine, IEnumerable<string> voiceIds, VoiceProfileTable table)
    {
        var merged = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in VoiceLibrary.Seed()) merged[kv.Key] = kv.Value;
        foreach (var kv in BuildAll(voiceIds)) merged[kv.Key] = kv.Value;
        foreach (var id in voiceIds.Distinct(StringComparer.OrdinalIgnoreCase))
            if (BuildLiteral(id, table) is { } lit) merged[lit.Name] = lit;
        engine.SetVoices(merged);
        return merged;
    }
}
