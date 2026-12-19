namespace EdMoza.Weapons;

/// <summary>
/// Turns tap events into weapon hits. Deliberately boring rules, each one measurable:
///  * dedupe is keyed on (event_id, game_object) - two mounts firing the same weapon are two
///    shots, one emitter posting twice is one;
///  * a per-emitter repeat window suppresses the known double-post case (measured, not assumed);
///  * a token bucket caps starts per second and concurrent continuous voices, because the tap
///    is not trusted to be well behaved;
///  * continuous voices are released on stop, on 2 s without a refresh, or on an explicit flush.
/// Unknown event ids are reported as unmapped, never silently dropped.
/// </summary>
public sealed class WeaponEngine
{
    public sealed record Options
    {
        public int DedupeMs { get; init; } = 8;
        public int StartsPerSecond { get; init; } = 20;
        public int MaxConcurrentContinuous { get; init; } = 3;
        public int HitRatingMs { get; init; } = 1000;   // token bucket window
        public int ContinuousTimeoutMs { get; init; } = 2000;
    }

    private readonly CueMap _map;
    private readonly Dictionary<uint, Cue> _byId;
    private readonly Options _opt;

    private readonly Dictionary<(uint, ulong), long> _lastFire = new();
    private readonly Dictionary<(uint, ulong), (long at, string voice)> _active = new();
    private readonly Queue<long> _recentStarts = new();

    public int Fired { get; private set; }
    public int Deduped { get; private set; }
    public int RateCapped { get; private set; }
    public int Unmapped { get; private set; }
    public int Released { get; private set; }

    public WeaponEngine(CueMap map, Options? options = null)
    {
        _map = map;
        _opt = options ?? new Options();
        _byId = map.Cues.ToDictionary(c => c.EventId);
    }

    public IReadOnlyList<WeaponHit> Process(TapEvent e)
    {
        var hits = new List<WeaponHit>(2);
        hits.AddRange(ReleaseExpired(e.TickMs));

        if (!_byId.TryGetValue(e.EventId, out var cue))
        {
            Unmapped++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, "", "", "", "post", 0, "unmapped"));
            return hits;
        }

        var key = (e.EventId, e.GameObject);

        if (e.Kind == TapEvent.KindStop)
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

        PruneStarts(e.TickMs);
        if (_recentStarts.Count >= _opt.StartsPerSecond)
        {
            RateCapped++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, cue.Voice,
                cue.Family, cue.Size, cue.Kind, 0, "rate_capped"));
            return hits;
        }

        if (e.Kind == TapEvent.KindStart && _active.Count >= _opt.MaxConcurrentContinuous)
        {
            RateCapped++;
            hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, cue.Voice,
                cue.Family, cue.Size, cue.Kind, 0, "rate_capped"));
            return hits;
        }

        _lastFire[key] = e.TickMs;
        _recentStarts.Enqueue(e.TickMs);
        Fired++;

        if (e.Kind == TapEvent.KindStart)
            _active[key] = (e.TickMs, cue.Voice);

        hits.Add(new WeaponHit(e.TickMs, e.EventId, e.GameObject, cue.Voice,
            cue.Family, cue.Size, cue.Kind, cue.Magnitude, "fired"));
        return hits;
    }

    /// <summary>Release continuous voices that stopped being refreshed.</summary>
    public IReadOnlyList<WeaponHit> ReleaseExpired(long nowMs)
    {
        if (_active.Count == 0) return Array.Empty<WeaponHit>();
        var expired = _active.Where(kv => nowMs - kv.Value.at > _opt.ContinuousTimeoutMs).ToList();
        var hits = new List<WeaponHit>(expired.Count);
        foreach (var kv in expired)
        {
            _active.Remove(kv.Key);
            Released++;
            var cue = _byId[kv.Key.Item1];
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
