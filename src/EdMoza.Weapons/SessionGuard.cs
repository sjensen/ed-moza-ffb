namespace EdMoza.Weapons;

/// <summary>
/// Runtime gate between the cue map and the stick.
///
/// The cue map is learned from captures taken on particular hulls. Ids are not proven stable across
/// sessions or ships, so a map entry is a *hypothesis* until this session confirms it. The guard makes
/// that explicit:
///  * a cue whose family the ship is not carrying is suppressed, not fired - a wrong cue is worse than
///    a missing one, because the player feels it immediately and cannot tell why;
///  * the first time a cue fires with a family the ship does carry, that (id, family) pair is recorded
///    as confirmed for this session;
///  * nothing is ever promoted to "confirmed" from the map alone.
/// </summary>
public sealed class SessionGuard
{
    public sealed record Decision(WeaponHit Hit, bool Allowed, string Reason);

    private readonly JournalFit? _fit;
    private readonly HashSet<(uint id, string family)> _confirmed = new();
    private readonly Dictionary<uint, string> _suppressed = new();

    public int Suppressed { get; private set; }
    public int Confirmed => _confirmed.Count;

    public SessionGuard(JournalFit? fit) => _fit = fit;

    /// <summary>Ids suppressed this session, with the family they were claimed to be.</summary>
    public IReadOnlyDictionary<uint, string> SuppressedIds => _suppressed;

    public Decision Evaluate(WeaponHit hit)
    {
        // Only real fires are worth gating. Non-force dispositions (dedupe, refresh, release) carry no
        // force, so they must PASS THROUGH: dropping them here would starve the scheduler of the beam
        // keepalives and release a held beam mid-hold.
        if (hit.Disposition != "fired") return new Decision(hit, true, hit.Disposition);

        if (_fit is null)
            return new Decision(hit, true, "no journal fit available - map trusted as-is");

        if (_fit.Carries(hit.Family))
        {
            _confirmed.Add((hit.EventId, hit.Family));
            return new Decision(hit, true, "family carried by ship");
        }

        Suppressed++;
        _suppressed[hit.EventId] = hit.Family;
        return new Decision(hit, false, $"ship carries no {hit.Family}");
    }

    /// <summary>
    /// Ids that fired with a family the ship does carry. Anything outside this set is still a guess,
    /// even if the cue map says otherwise.
    /// </summary>
    public IReadOnlyCollection<(uint id, string family)> ConfirmedForSession => _confirmed;
}

/// <summary>Engine + guard, so a caller cannot accidentally use the engine without the gate.</summary>
public sealed class WeaponRuntime
{
    public WeaponEngine Engine { get; }
    public SessionGuard Guard { get; }
    public JournalFit? Fit { get; }

    public WeaponRuntime(CueMap map, JournalFit? fit, WeaponEngine.Options? options = null)
    {
        Engine = new WeaponEngine(map, options);
        Guard = new SessionGuard(fit);
        Fit = fit;
    }

    /// <summary>Hits that should actually reach the base, in order.</summary>
    public IReadOnlyList<WeaponHit> Process(TapEvent e)
    {
        var allowed = new List<WeaponHit>(2);
        foreach (var hit in Engine.Process(e))
            if (Guard.Evaluate(hit).Allowed) allowed.Add(hit);
        return allowed;
    }

    /// <summary>Release held voices that stopped being refreshed (the idle tick calls this).</summary>
    public IReadOnlyList<WeaponHit> ReleaseExpired(long nowMs)
    {
        var allowed = new List<WeaponHit>();
        foreach (var hit in Engine.ReleaseExpired(nowMs))
            if (Guard.Evaluate(hit).Allowed) allowed.Add(hit);
        return allowed;
    }

    public IReadOnlyList<WeaponHit> FlushAll(long nowMs)
    {
        var allowed = new List<WeaponHit>();
        foreach (var hit in Engine.FlushAll(nowMs))
            if (Guard.Evaluate(hit).Allowed) allowed.Add(hit);
        return allowed;
    }
}
