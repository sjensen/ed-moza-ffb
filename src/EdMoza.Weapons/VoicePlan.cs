namespace EdMoza.Weapons;

/// <summary>
/// What the base is asked to do for one hit. Deliberately separate from the engine: the engine decides
/// "this was a plasma shot", the plan decides "how long and how hard", and only the plan knows about
/// envelopes. That split is what lets the timing be checked offline against the captures.
/// </summary>
public readonly record struct HapticCommand(
    long AtMs,
    string Voice,
    double Gain,        // 0..1, already scaled by cue magnitude
    int AttackMs,
    int DecayMs,
    string Shape,       // impulse | continuous | ramp
    int SustainMs,      // continuous only: 0 = until released
    string Note);

public static class VoicePlan
{
    /// <summary>Global weapon force trim from the cue map (1.0 = untrimmed).</summary>
    public static double Trim { get; set; } = 1.0;

    /// <summary>Per-family trim from the cue map; families not listed are untouched.</summary>
    public static IReadOnlyDictionary<string, double> FamilyTrim { get; set; } =
        new Dictionary<string, double>(StringComparer.Ordinal);

    public static double TrimFor(string family) =>
        Trim * (FamilyTrim.TryGetValue(family, out var t) ? t : 1.0);

    private sealed record Recipe(int AttackMs, int DecayMs, string Shape, int SustainMs, string Note);

    // Every number here traces to the capture document: the beam refreshes at 500 ms and must not
    // re-strike; the cannon's feed clunk is 3.85 s behind the shot. Plasma carries no tail: the sine
    // that used to sit after it was the bolt travelling, not the ship.
    private static readonly Dictionary<string, Recipe> Recipes = new(StringComparer.Ordinal)
    {
        ["beam"] = new(80, 120, "continuous", 0,
            "gentle high-frequency buzz modulated at the ~2 Hz emitter cycle; release on 600 ms silence"),
        ["pulse"] = new(12, 60, "impulse", 0, "single sharp strike, 281 ms repeat while held"),
        ["burst"] = new(12, 70, "impulse", 0, "three-round train, 78/78/450 ms groups"),
        ["multicannon"] = new(4, 45, "impulse", 0, "mechanical rounds; cadence 156 ms medium / 250 ms huge; 4 ms attack = crack, not push"),
        ["cannon"] = new(15, 220, "impulse", 0, "heavy single bang with a 1 s tail"),
        ["cannon_feed"] = new(10, 120, "impulse", 0, "magazine feed clunk, arrives 3.85 s after the shot"),
        ["frag"] = new(18, 180, "impulse", 0, "one event per shot, 3.25 s reload"),
        ["plasma"] = new(20, 350, "impulse", 0, "thump only - the old 2.2 s tail was the bolt in flight, not the ship (operator)"),
        ["rail"] = new(5, 260, "impulse", 0, "discharge after a 950 ms staged charge"),
        ["rail_charge"] = new(0, 120, "impulse", 0, "buzz arrives at full level immediately; a 200 ms ramp attack made it feel late"),
        ["missile"] = new(30, 250, "impulse", 0, "launch impulse only; flight and impact are out of scope"),
    };

    public static HapticCommand? Plan(WeaponHit hit)
    {
        // A release is the whole point of a held voice: dropping it here is what left the beam running
        // after the trigger came up. It plans as a zero-gain continuous command, i.e. the engine's stop.
        if (hit.Disposition == "released")
            return new HapticCommand(hit.AtMs, hit.Voice, 0.0, 0, 0, "stop", 0,
                "release the held voice (engine stop contract: gain 0 through the same effect)");

        if (hit.Disposition != "fired") return null;

        // The tap proves the rail posts its three charge stages AND the discharge inside ~55 ms, all at
        // the moment the slug leaves - there is no charge event to ride. So the charge is synthesized:
        // the buzz runs from the event and the punch is pushed back by a rail-only delay, which is the
        // only way the operator hears charge-then-release instead of both at once.
        // The charge stages are family=rail in the map, so the discharge's lead must NOT be added to
        // them: doing that pushed all four voices to +270 ms and the ladder collapsed onto the punch.
        var at = hit.AtMs
               + ChargeStageOffsetMs(hit.Voice)
               + (IsRailChargeStage(hit.Voice) ? 0 : ReleaseDelayMs(hit.Family));
        if (!Recipes.TryGetValue(hit.Family, out var r))
            return new HapticCommand(at, hit.Voice, hit.Magnitude, 15, 120, "impulse", 0,
                $"no recipe for family '{hit.Family}' - default impulse used");

        return new HapticCommand(at, hit.Voice, hit.Magnitude, r.AttackMs, r.DecayMs, r.Shape, r.SustainMs, r.Note);
    }

    /// <summary>
    /// Simulated charge lead, per family. Rails have no charge event in the tap, so the discharge is
    /// delayed to sit after the synthesized buzz. Every other family is 0: their events already carry
    /// the true timing and delaying them would put the haptic behind the gun.
    /// </summary>
    public static int ReleaseDelayMs(string family) => family switch
    {
        // Three charge stages at ChargeStageMs each, then the punch: the tap posts all of them inside
        // ~100 ms at the moment the slug leaves, so the ladder is laid out here instead of trusted.
        "rail" => 3 * ChargeStageMs,
        _ => 0,
    };

    /// <summary>Length of one synthesized rail charge stage.</summary>
    public const int ChargeStageMs = 75;

    /// <summary>
    /// Stage n of a rail charge lands (n-1)*ChargeStageMs after the event, so the three buzzes are
    /// evenly spaced instead of stacking on the same tick. Parses the trailing _1/_2/_3 of a voice id;
    /// anything else is 0 and unaffected.
    /// </summary>
    public static bool IsRailChargeStage(string voice) =>
        voice.StartsWith("weapon_rail_charge_", StringComparison.Ordinal);

    public static int ChargeStageOffsetMs(string voice)
    {
        if (!IsRailChargeStage(voice)) return 0;
        var tail = voice[^1];
        return tail is >= '1' and <= '9' ? (tail - '1') * ChargeStageMs : 0;
    }
}
