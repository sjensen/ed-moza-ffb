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
            ["pulse"]          = ("sine",     0.55, 60,  18),   // slower waveform - operator wanted the voice a little lower
            ["burst"]          = ("sine",     0.55, 70,  12),
            ["multicannon"]    = ("constant", 0.75, 18, 200),  // bullets, not slugs: 18 ms crack (operator)  // sharp pop per round, NOT a buzz (operator); 30 ms reads crisper against the 156 ms cadence
            ["cannon"]         = ("constant", 0.60, 95, 200),    // single sharp thump (operator: too strong at 0.95)
            ["cannon_feed"]    = ("sine",     0.35, 120, 40),
            ["frag"]           = ("constant", 0.90, 65,  200),    // cannon punch, shorter: same force, less of it (operator)
            ["plasma"]         = ("constant", 0.80, 350, 200),
            ["rail"]           = ("sine",     0.55, 140, 25),   // discharge as a low rumble, not a directional kick: NHOE renders weapon shots as 20/52 Hz sines and tolerates the event offset that a sharp punch reads as "late" (operator 2026-12-22)
            ["rail_charge"]    = ("sine",     0.50, 150, 20),  // one pulse per charge event; 60 ms at low level was below the felt floor (aborts buzzed nothing)   // one 90 ms stage of the three-step charge ladder (operator: 3 buzzes, rising, then the punch)
            ["missile"]        = ("ramp",     0.60, 220, 200),    // push must finish before the missile is away (operator)
            ["beam"]           = ("sine",     0.35, 410, 50),
            ["repeater"]       = ("constant", 0.60, 12, 200),    // SRV plasma repeater: 12 ms crack per round - the 22 ms square pulse's hard cut read as a second thump; impulse is not felt on this path at all
        };

    /// <summary>
    /// A mount size is a physical fact, not a label: a huge cannon hits the hull harder than a small
    /// one. The engine multiplies the cue's measured level by this before choosing a band, so a
    /// small hardpoint genuinely lands in a lower band than a huge one on the same event id.
    /// </summary>
    /// <summary>
    /// The beam's two emitters alternate inside the weapon and the tap only reports the mount, re-posting
    /// every ~500 ms. The switch is therefore represented as a rhythm: six short pulses per refresh with
    /// dead air between them (360 ms total, 16 transitions a second), so the operator feels the emitters
    /// taking turns and the whole thing stops within a third of a second of release. The sink's continuous path cannot express a gap, so the beam cue is a re-posted impulse.
    /// </summary>
    private static List<VoiceStep> BeamPulses(double mag, int dirY)
    {
        var steps = new List<VoiceStep>();
        for (var i = 0; i < 6; i++)
        {
            // 20 ms sine period = 50 Hz carrier; 24 ms on / 24 ms off = 20.8 Hz envelope.
            // Was 25 ms / 30-30 (40 Hz carrier, 16.7 Hz envelope) - the 16.7 Hz envelope is in the
            // desk-shaking band, so the operator asked for it raised (2026-12-22, large beam).
            steps.Add(new VoiceStep("sine", mag, 24, 20, "y", DirY: dirY));
            steps.Add(new VoiceStep("constant", 0.0, 24, 0, "y", DirY: dirY));
        }
        return steps;
    }

    /// <summary>
    /// Period of the continuous (held) waveform, in ms. The sink used to hardcode 50 ms for every
    /// continuous voice, which is a 20 Hz buzz - no matter what the family asked for. The beam's two
    /// emitters alternate and the tap cannot see the switch. Operator wants a buzz, not a pulse, so the
    /// beam runs a 30 ms sine (~33 Hz) - high enough to read as vibration rather than a rocking pulse.
    /// </summary>
    /// <summary>True when the family's emitters alternate, so the voice should alternate with them.</summary>
    public static bool IsAlternating(string voice) => voice.Contains("beam", StringComparison.Ordinal);

    public static int ContinuousPeriod(string voice)
    {
        foreach (var family in Families.Keys)
            if (voice.Contains(family, StringComparison.Ordinal))
                return family == "beam" ? 30 : 50;
        return 50;
    }

    public static double SizeScale(string size) => size switch
    {
        "small" => 0.55,
        "medium" => 0.70,
        "large" => 0.85,
        "huge" => 1.00,
        _ => 0.70,
    };

    /// <summary>
    /// Public size scale: the ratio a journal-bound hardpoint size applies to a cue level captured
    /// on a different size mount (W14, t_435679a9). The captured magnitude stays untouched; the
    /// per-shot gain is scaled so the level band tracks the mount, not the capture.
    /// </summary>
    public static double SizeScaleOf(string size) => SizeScale(size);

    /// <summary>
    /// Rewrite a cue voice id for a different hardpoint size, preserving the id's token layout:
    /// weapon_cannon_huge -&gt; weapon_cannon_small, weapon_cannon_huge_feed -&gt;
    /// weapon_cannon_small_feed (the size stays wherever it was). Returns null when the id carries
    /// no size token (e.g. weapon_rail_fire) - the caller then keeps the id and the size still
    /// drives the level band through the gain scaling.
    /// </summary>
    public static string? WithSize(string voiceId, string size)
    {
        if (!voiceId.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var tokens = voiceId[Prefix.Length..].Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (tokens.Count == 0) return null;

        // A charge stage is a trailing bare number (rail_charge_1..3); keep it at the end.
        int? stage = null;
        if (tokens.Count > 1 && int.TryParse(tokens[^1], out var n) && n is >= 1 and <= 9)
        {
            stage = n;
            tokens.RemoveAt(tokens.Count - 1);
        }

        var idx = tokens.FindIndex(t => t is "small" or "medium" or "large" or "huge");
        if (idx < 0) return null;

        tokens[idx] = size;
        if (stage is { } s) tokens.Add(Convert.ToString(s));
        return Prefix + string.Join('_', tokens);
    }

    /// <summary>
    /// Every size variant of a voice id (small/medium/large/huge). Used by the live runtime to
    /// install every id the mount binder can produce, so a bound weapon always resolves.
    /// </summary>
    public static IEnumerable<string> SizeVariants(string voiceId)
        => new[] { "small", "medium", "large", "huge" }
            .Select(s => WithSize(voiceId, s))
            .Where(v => v is not null)
            .Select(v => v!) // id carries no size token (e.g. weapon_rail_fire): no variants
            .Distinct(StringComparer.Ordinal);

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
        "cannon" or "cannon_feed" or "multicannon" or "frag" or "plasma" or "rail" or "rail_charge"
            or "missile" or "repeater" => 18000,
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
        var stageScale = stage is { } s ? RailChargeWeight(s) : 1.0;
        var mag = Math.Round(Math.Clamp(f.Mag * SizeScale(size) * stageScale * VoicePlan.TrimFor(family), 0.0, 1.0), 2);
        var dirY = RecoilDirY(family);
        var steps = new List<VoiceStep>
        {
            new(f.Type, mag, f.DurMs, f.PeriodMs, "y", DirY: dirY),
        };
        // A beam's two emitters alternate inside the weapon and the tap only reports the mount, so the
        // switch is represented as a rhythm, not an invented second voice: two pulses per 500 ms refresh
        // with a dead zone between them, which is the part the operator can actually feel.
        if (family == "beam")
            steps = BeamPulses(mag, dirY);
        if (family == "rail" && stage is null)
            steps = RailDischarge(mag, dirY);
        // Stage 3 carries the discharge punch, not a louder buzz (operator: buzz on 1 and 2, punch on 3,
        // nothing on the discharge event).
        if (family == "rail_charge" && stage == 3)
            steps = new List<VoiceStep> { new("constant", mag, 80, 0, "y", DirY: dirY) };
        if (family == "rail_charge" && stage == 1)
            steps = new List<VoiceStep> { new("sine", mag, 60, 20, "y", DirY: dirY) };


        // No tail on plasma: the 2.2 s sine was the bolt travelling away from the ship, which the
        // hull does not transmit, so it has no business on the stick (operator, live test).

        var track = new VoiceTrack(steps);
        return new Voice(voiceId, VoiceLibrary.BlockAuto, new[] { track });
    }

    /// <summary>
    /// The rail discharge is a PUNCH, not a crack (operator: 'remove the crack... replace the crack with a
    /// punch'). Kept as a named recipe so the shape lives in one place.
    /// </summary>
    /// <summary>
    /// Per-stage weight for a rail charge. The old linear 0.5/0.75/1.0 curve halved stage 1, which is why
    /// the opening buzz could never be felt no matter what the map asked for (operator, live test).
    /// Stage 2 is the only event an ABORTED charge posts, so it must be a buzz; stage 3 carries the punch.
    /// Stage 3's voice is a CONSTANT with zero attack: the kick lands on the event, with no build-up.
    /// </summary>
    private static double RailChargeWeight(int stage) => stage switch
    {
        1 => 0.85,
        2 => 0.85,
        3 => 1.00,
        _ => 1.00,
    };

    private static List<VoiceStep> RailDischarge(double mag, int dirY) => new()
    {
        new("constant", mag, 90, 0, "y", DirY: dirY),
    };

    /// <summary>One voice per level band for a cue voice id.</summary>
    public static IEnumerable<KeyValuePair<string, Voice>> BuildBanded(string voiceId)
    {
        var parsed = ParseFull(voiceId);
        if (parsed is null) yield break;
        var (family, _, stage) = parsed.Value;
        if (!Families.TryGetValue(family, out var f)) yield break;

        // The stage must survive banding, or rail stages 2 and 3 both land on band 2 at the same
        // magnitude and the "ramp builds" claim is only 1->2 (W9-QA nit 2).
        var stageScale = stage is { } s ? RailChargeWeight(s) : 1.0;

        for (var band = 1; band <= BandCount; band++)
        {
            var mag = Math.Round(Math.Clamp(BandLevels[band - 1] * stageScale, 0.0, 1.0), 2);
            var dirY = RecoilDirY(family);
            var steps = new List<VoiceStep> { new(f.Type, mag, f.DurMs, f.PeriodMs, "y", DirY: dirY) };
            if (family == "beam")
                steps = BeamPulses(mag, dirY);
            // BuildAll installs ONLY banded voices, so the discharge recipe must be applied here too -
            // without it the crack+punch gesture never reached the engine.
            if (family == "rail" && stage is null)
                steps = RailDischarge(mag, dirY);
            if (family == "rail_charge" && stage == 3)
                steps = new List<VoiceStep> { new("constant", mag, 80, 0, "y", DirY: dirY) };
            // Stage 1 must END before the punch lands 62 ms later, or its tail masks the punch attack
            // (operator: "slight delay on the punch").
            if (family == "rail_charge" && stage == 1)
                steps = new List<VoiceStep> { new("sine", mag, 60, 20, "y", DirY: dirY) };
            // Stage 2 holds until stage 3 lands (~407 ms later). Without it there is a quarter second of
            // dead air after the buzz, which reads as the punch arriving late (operator, live test).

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
