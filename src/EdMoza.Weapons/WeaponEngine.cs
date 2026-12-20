namespace EdMoza.Weapons;

/// <summary>
/// Turns tap events into weapon hits. Deliberately boring rules, each one measurable:
///  * ignore ids the capture proved are not weapons (ambience, heat alarm, shared discharge);
///  * dedupe is keyed on (event_id, game_object) - two mounts firing the same weapon are two
///    shots, one emitter posting twice is one;
///  * continuity is a property of the CUE, not of the event kind. The tap's kind=2 shows up on
///    multi-cannon cycles and on plasma tails as well, so "kind == 2" must never mean "beam started";
///  * a continuous cue refreshes one voice instead of restarting it, and releases on silence, on an
///    explicit stop, or on flush - a held beam posts every ~500 ms, so the default release window is
///    600 ms of silence for continuous cues;
///  * a token bucket caps starts per second and concurrent continuous voices, because the tap is not
///    trusted to be well behaved;
/// Unknown event ids are reported as unmapped, never silently dropped.
/// </summary>
public sealed class WeaponEngine
{
    public sealed record Options
    {
        public int DedupeMs { get; init; } = 8;
        public int StartsPerSecond { get; init; } = 40;   // measured: a full Anaconda salvo posts >20 events/s
        public int MaxConcurrentContinuous { get; init; } = 3;
        public int HitRatingMs { get; init; } = 1000;   // token bucket window
        public int ContinuousTimeoutMs { get; init; } = 600;

        /// <summary>
        /// W16 (t_037b47fe): optional per-shot gain resolver (family, size) -> force. When it
        /// returns a non-null value the fired command's gain is that literal force (0.35 stays
        /// 0.35, never rounded to a band); a null result falls back to the measured magnitude x
        /// mount size as today. The live runtime wires this over the current voice table so a hot
        /// reload changes the next shot without rebuilding the engine.
        /// </summary>
        public Func<string, string, double?>? ProfileGain { get; init; }
    }

    private readonly CueMap _map;
    private readonly Dictionary<uint, Cue> _byId;
    private readonly Dictionary<uint, IgnoredId> _ignored;
    private readonly Options _opt;

    private readonly Dictionary<(uint, ulong), long> _lastFire = new();
    private readonly Dictionary<(uint, ulong), (long at, string voice)> _active = new();
    private readonly Queue<long> _recentStarts = new();

    public int Fired { get; private set; }
    public int Refreshed { get; private set; }
    public int Deduped { get; private set; }
    public int RateCapped { get; private set; }
    public int Unmapped { get; private set; }

    /// <summary>Start/stop markers that arrived for a one-shot cue and were correctly not fired.</summary>
    public int KindIgnored { get; private set; }
    public int IgnoredCount { get; private set; }
    public int Released { get; private set; }

    public WeaponEngine(CueMap map, Options? options = null)
    {
        _map = map;
        _opt = options ?? new Options();
        _byId = map.Cues.ToDictionary(c => c.EventId);
        _ignored = map.Ignored.ToDictionary(i => i.EventId);
    }

    public IReadOnlyList<WeaponHit> Process(TapEvent e)
    {
        var hits = new List<WeaponHit>(2);
        hits.AddRange(ReleaseExpired(e.TickMs));

        if (_ignored.ContainsKey(e.EventId))
        {
            IgnoredCount++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, "", "", "", "ignored", 0, "ignored"));
            return hits;
        }

        if (!_byId.TryGetValue(e.EventId, out var cue))
        {
            Unmapped++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, "", "", "", "post", 0, "unmapped"));
            return hits;
        }

        // A one-shot cue answers to POST events only. The game also posts a kind=2 "start" marker
        // later in the same shot's life - the cannon does it exactly 1250 ms after firing - and
        // treating that marker as a fire is what made one cannon press feel like two thumps.
        if (!cue.Continuous && e.Kind != TapEvent.KindPost)
        {
            KindIgnored++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, cue.Voice,
                cue.Family, cue.Size, cue.Kind, 0, "kind_ignored"));
            return hits;
        }

        var key = (e.EventId, e.GameObject);

        // An explicit stop only matters for continuous cues; impulse cues ignore it.
        if (e.Kind == TapEvent.KindStop && cue.Continuous)
        {
            if (_active.Remove(key, out var was))
            {
                Released++;
                hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, was.voice,
                    cue.Family, cue.Size, "stop", 0, "released"));
            }
            return hits;
        }

        if (_lastFire.TryGetValue(key, out var last) && e.TickMs - last < _opt.DedupeMs)
        {
            Deduped++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, cue.Voice,
                cue.Family, cue.Size, cue.Kind, 0, "deduped"));
            return hits;
        }

        // A held beam re-posts every ~500 ms: refresh the running voice, do not re-strike the stick.
        if (cue.Continuous && _active.TryGetValue(key, out var running))
        {
            _active[key] = (e.TickMs, running.voice);
            _lastFire[key] = e.TickMs;
            Refreshed++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, running.voice,
                cue.Family, cue.Size, "refresh", 0, "refreshed"));
            return hits;
        }

        PruneStarts(e.TickMs);
        if (_recentStarts.Count >= _opt.StartsPerSecond)
        {
            RateCapped++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, cue.Voice,
                cue.Family, cue.Size, cue.Kind, 0, "rate_capped"));
            return hits;
        }

        if (cue.Continuous && _active.Count >= _opt.MaxConcurrentContinuous)
        {
            RateCapped++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, cue.Voice,
                cue.Family, cue.Size, cue.Kind, 0, "rate_capped"));
            return hits;
        }

        _lastFire[key] = e.TickMs;
        _recentStarts.Enqueue(e.TickMs);
        Fired++;

        if (cue.Continuous)
            _active[key] = (e.TickMs, cue.Voice);

        // Size scales the force: the mount that fired decides how hard the stick is hit, so the
        // huge cannon and the small cannon on the same event id no longer feel identical. When a
        // profile table names this (family, size) the profile gain is the literal force instead.
        var gain = ResolveGain(cue);
        hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, cue.Voice,
            cue.Family, cue.Size, cue.Kind, gain, "fired"));
        return hits;
    }

    /// <summary>
    /// W16: the fired force for a cue. A profile table's literal gain wins when it exists; the
    /// measured magnitude x mount size is the fallback, unchanged from before the table arrived.
    /// </summary>
    private double ResolveGain(Cue cue)
    {
        if (_opt.ProfileGain is { } pg)
        {
            var literal = pg(cue.Family, cue.Size);
            if (literal is not null) return Math.Round(Math.Clamp(literal.Value, 0.0, 1.0), 2);
        }
        return Math.Round(Math.Clamp(cue.Magnitude * WeaponVoiceCatalog.SizeScale(cue.Size), 0.0, 1.0), 2);
    }

    /// <summary>Release continuous voices that stopped being refreshed.</summary>
    public IReadOnlyList<WeaponHit> ReleaseExpired(long nowMs)
    {
        if (_active.Count == 0) return Array.Empty<WeaponHit>();
        var hits = new List<WeaponHit>();
        foreach (var kv in _active.ToList())
        {
            var cue = _byId[kv.Key.Item1];
            var window = cue.TimeoutMs > 0 ? cue.TimeoutMs : _opt.ContinuousTimeoutMs;
            if (nowMs - kv.Value.at <= window) continue;

            _active.Remove(kv.Key);
            Released++;
            hits.Add(new WeaponHit(nowMs, kv.Key.Item1, kv.Key.Item2, kv.Value.voice,
                cue.Family, cue.Size, "stop", 0, "released"));
        }
        return hits;
    }

    /// <summary>Explicit flush, e.g. on game exit or feature disable; releases everything.</summary>
    public IReadOnlyList<WeaponHit> FlushAll(long nowMs) => ReleaseExpired(long.MaxValue / 4);

    private void PruneStarts(long nowMs)
    {
        while (_recentStarts.Count > 0 && nowMs - _recentStarts.Peek() > _opt.HitRatingMs)
            _recentStarts.Dequeue();
    }
}
