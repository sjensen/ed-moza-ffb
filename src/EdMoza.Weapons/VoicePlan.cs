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
        ["rail"] = new(0, 90, "impulse", 0, "discharge: instant attack, short decay - a snap, not a 260 ms shove"),
        ["rail_charge"] = new(0, 120, "impulse", 0, "buzz arrives at full level immediately; a 200 ms ramp attack made it feel late"),
        ["missile"] = new(30, 250, "impulse", 0, "launch impulse only; flight and impact are out of scope"),
        // SRV + F63 Condor repeater. Measured, not invented: the SRV capture posts 11-12 rounds at a
        // 55-59 ms cadence in one burst, so the envelope must be shorter than the cadence or the
        // rounds smear into one long push. 4 ms attack = the same "crack, not push" the multicannon
        // needed; 40 ms decay clears a 55 ms gap. Before this row existed the family fell through to
        // the guessed default impulse (t_6da02fdb item 4).
        ["repeater"] = new(4, 40, "impulse", 0,
            "SRV/F63 repeater: 11-12 rounds at 55-59 ms cadence; 4 ms attack = sharp round, not a push"),
    };

    /// <summary>
    /// True when <paramref name="family"/> has a measured envelope. A family with no recipe is NOT
    /// planned at all: an invented envelope feels exactly like a measured one at the stick, so the
    /// caller must report the id as unmapped instead of guessing (t_6da02fdb item 4).
    /// </summary>
    public static bool IsMapped(string family) => Recipes.ContainsKey(family);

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
        // No synthesized ladder: the tap posts the real thing. Measured over 17 clean shots, charge 1
        // lands at charge start, charge 2 +62 ms, charge 3 +469 ms and the discharge +969 ms, all with
        // ~15 ms of variance. Fake spacing only ever made the punch late.
        var at = hit.AtMs;
        // No recipe = no plan. Returning a "default impulse" here made an unmeasured family
        // indistinguishable from a measured one at the stick (t_6da02fdb item 4): the caller reports
        // the id through the unmapped path instead, so a missing family is visible in Diagnostics.
        if (!Recipes.TryGetValue(hit.Family, out var r)) return null;

        return new HapticCommand(at, hit.Voice, hit.Magnitude, r.AttackMs, r.DecayMs, r.Shape, r.SustainMs, r.Note);
    }

    // Deliberately no delay and no synthesized ladder. Measured over 17 clean shots, the tap already
    // posts the rail charge in real time: charge_1 at 0, charge_2 +62 ms, charge_3 +469 ms, discharge
    // +969 ms, with ~15 ms of variance. Adding our own spacing only ever pushed the punch late.
}
