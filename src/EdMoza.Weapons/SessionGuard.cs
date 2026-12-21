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

    /// <summary>Zero the suppression counter and clear per-session id/confirmation state.</summary>
    public void ResetCounters()
    {
        Suppressed = 0;
        _confirmed.Clear();
        _suppressed.Clear();
    }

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

/// <summary>
/// Engine + guard, so a caller cannot accidentally use the engine without the gate. W14
/// (t_435679a9): every allowed hit then passes through the shot collapser (a press is one
/// command, not a layer pair) and the mount binder (the thump's size comes from the journal
/// hardpoint the object was bound to, not from the capture).
/// </summary>
public sealed class WeaponRuntime
{
    public WeaponEngine Engine { get; }
    public SessionGuard Guard { get; }
    public JournalFit? Fit { get; }
    public ShotCollapser Collapser { get; }
    public MountBinder Binder { get; }

    /// <summary>Layer events merged into shots this session (the duplicate commands removed).</summary>
    public int Collapsed => Collapser.Merged;

    /// <summary>Fired shots no hardpoint could be bound - fallback to the cue size, counted.</summary>
    public int SizeUnmapped => Binder.SizeUnmapped;

    /// <summary>Of the unmapped shots: no fit was available to resolve sizes from.</summary>
    public int NoFitUnmapped => Binder.NoFitUnmapped;

    /// <summary>Of the unmapped shots: the fit defined hardpoints but none for the base family.</summary>
    public int NotPairedUnmapped => Binder.NotPairedUnmapped;

    /// <summary>Of the unmapped shots: a hardpoint existed but every slot was already bound.</summary>
    public int ExhaustedUnmapped => Binder.ExhaustedUnmapped;

    public WeaponRuntime(CueMap map, JournalFit? fit, WeaponEngine.Options? options = null,
        Action<string>? log = null, RefusalLog? refusals = null,
        float localRadiusM = AttributionGate.LocalRadiusM)
    {
        Engine = new WeaponEngine(map, options);
        Guard = new SessionGuard(fit);
        Fit = fit;
        Collapser = new ShotCollapser();
        Binder = new MountBinder(fit, log, map);
        _refusals = refusals;
        _localRadiusM = AttributionGate.RadiusOrDefault(localRadiusM);
    }

    private readonly RefusalLog? _refusals;

    /// <summary>R2.1 local attribution radius in metres, sanitized once at construction.</summary>
    private readonly float _localRadiusM = AttributionGate.LocalRadiusM;

    private static RefusalCode? RefusalForDisposition(string disposition) => disposition switch
    {
        "unmapped" => RefusalCode.NotInMap,
        "deduped" => RefusalCode.Duplicate,
        "ignored" => RefusalCode.Ignored,
        "kind_ignored" => RefusalCode.KindIgnored,
        "burst_skipped" => RefusalCode.BurstSkipped,
        "stride_skipped" => RefusalCode.StrideSkipped,
        "rate_capped" => RefusalCode.RateCapped,
        _ => null,
    };

    /// <summary>Hits that should actually reach the base, in order.</summary>
    public IReadOnlyList<WeaponHit> Process(TapEvent e)
    {
        // R2.1 attribution gate: a non-local-verified event is refused with its reason code and
        // fires nothing at all (fallback is silence, never assumption). LocalVerified is derived
        // at the SAME radius the predicate just used, so a refused row can never read "yes".
        if (AttributionGate.ReasonFor(e, _localRadiusM) is { } gateCode)
        {
            var family = Engine.TryGetCue(e.EventId, out var cue) ? cue.Family : "";
            _refusals?.Record(new RefusalEntry(
                e.EventId, family, gateCode, e.DistanceM, e.TickMs,
                AttributionGate.IsLocalVerified(e, _localRadiusM)));
            return Array.Empty<WeaponHit>();
        }

        var localVerified = AttributionGate.IsLocalVerified(e, _localRadiusM);
        var allowed = new List<WeaponHit>(2);
        foreach (var hit in Engine.Process(e))
        {
            // Every engine disposition that refused the shot is explained, not discarded.
            if (RefusalForDisposition(hit.Disposition) is { } dispCode)
                _refusals?.Record(new RefusalEntry(
                    e.EventId, hit.Family, dispCode, e.DistanceM, e.TickMs, localVerified));
            if (!Guard.Evaluate(hit).Allowed)
            {
                _refusals?.Record(new RefusalEntry(
                    e.EventId, hit.Family, RefusalCode.FamilyNotCarried, e.DistanceM, e.TickMs, localVerified));
                continue;
            }
            if (hit.Disposition == "fired")
            {
                // One press is one shot: merge layer pairs, then resolve the mount size.
                foreach (var merged in Collapser.Push(hit))
                    allowed.Add(Binder.Resolve(merged));
            }
            else
            {
                // Refreshes and releases carry no force but their voice must still match the
                // bound mount, or a held beam would refresh an unregistered id mid-hold.
                allowed.Add(Binder.Resolve(hit));
            }
        }
        return allowed;
    }

    /// <summary>Release held voices that stopped being refreshed (the idle tick calls this).</summary>
    public IReadOnlyList<WeaponHit> ReleaseExpired(long nowMs)
    {
        var allowed = new List<WeaponHit>();
        foreach (var hit in Engine.ReleaseExpired(nowMs))
            // A release must be bound like any other hit, or a held voice would be stopped on the
            // unregistered id instead of the mount the force is actually riding on.
            if (Guard.Evaluate(hit).Allowed) allowed.Add(Binder.Resolve(hit));
        return allowed;
    }

    /// <summary>Emit any shot still waiting for its layer pair (end of the drain / capture).</summary>
    public IReadOnlyList<WeaponHit> FlushCollapsed()
    {
        var hits = new List<WeaponHit>(2);
        foreach (var hit in Collapser.Flush()) hits.Add(Binder.Resolve(hit));
        return hits;
    }

    public IReadOnlyList<WeaponHit> FlushAll(long nowMs)
    {
        var allowed = new List<WeaponHit>();
        foreach (var hit in Engine.FlushAll(nowMs))
            if (Guard.Evaluate(hit).Allowed) allowed.Add(Binder.Resolve(hit));
        return allowed;
    }
}
