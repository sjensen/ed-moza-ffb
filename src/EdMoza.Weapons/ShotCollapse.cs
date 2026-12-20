namespace EdMoza.Weapons;

/// <summary>
/// W14 (t_435679a9) - one shot is one thump.
///
/// The tap posts a cannon press as a LAYER PAIR: two event ids on the same tick, same object,
/// same family - and both map to voices, so one press plays twice (operator live test: "still 2
/// thumps"). This stage merges co-occurring layers of ONE shot into a single hit:
///   * same object + same family within ≤ <see cref="WindowMs"/> ms = one shot;
///   * the collapsed hit keeps the EARLIEST timestamp and the MAX magnitude of the set
///     (never the sum);
///   * burst and pulse trains are exempt - they legitimately repeat at their own cadence;
///   * a continuous start is exempt too: the scheduler already refuses to re-strike it, and
///     holding it until the next event would starve the beam of its refresh keepalives;
///   * the feed clunk is a different family, so it can never merge with the shot it follows.
///
/// Groups are held until <see cref="Flush"/> (the end of the drain / capture) and emitted in
/// arrival order, so a lone shot is never lost, never lags behind its own feed clunk (the feed
/// is a later drain in real-time, or a later insertion in a capture - both emit chronologically),
/// and - critically for the mount binder - the FIRST shot of an object is always the earliest
/// shot of that object, keeping the "first fire binds the hardpoint" rule exact. Because a closed
/// window is never emitted mid-drain, a same-key shot that follows a layer pair cannot jump the
/// queue ahead of shots from other objects that are still pending.
/// </summary>
public sealed class ShotCollapser
{
    /// <summary>Layers closer than this are one shot (the measured pairs are 0 ms apart).</summary>
    public const int WindowMs = 30;

    private static readonly HashSet<string> ExemptFamilies = new(StringComparer.Ordinal) { "burst", "pulse" };

    private readonly Dictionary<(ulong GameObject, string Family), Pending> _pending = new();
    private readonly List<Pending> _closed = new(); // windows that closed mid-drain, emitted at Flush

    private sealed record Pending(WeaponHit First, double MaxMagnitude, long Sequence);

    private long _sequence;

    /// <summary>Layer events absorbed into a shot - the duplicate commands removed.</summary>
    public int Merged { get; private set; }

    /// <summary>
    /// Feed one allowed "fired" hit. Returns a pass-through (non-collapsible) hit, or nothing
    /// while the hit is held for a possible layer pair. A group whose window closes (a next shot
    /// for the same key starts) is QUEUED rather than returned, and emitted by <see cref="Flush"/>
    /// in arrival order - the binder must see each object's first shot first.
    /// </summary>
    public IReadOnlyList<WeaponHit> Push(WeaponHit hit)
    {
        if (hit.Disposition != "fired" || hit.Kind == "start" || ExemptFamilies.Contains(hit.Family))
            return new[] { hit };

        var key = (hit.GameObject, hit.Family);
        if (_pending.TryGetValue(key, out var pending))
        {
            // Same object + family inside the window: a layer of the SAME shot.
            if (hit.AtMs - pending.First.AtMs <= WindowMs)
            {
                _pending[key] = pending with { MaxMagnitude = Math.Max(pending.MaxMagnitude, hit.Magnitude) };
                Merged++;
                return Array.Empty<WeaponHit>();
            }

            // Window closed: the pending shot is complete, this hit opens the next shot.
            _pending[key] = new Pending(hit, hit.Magnitude, _sequence++);
            _closed.Add(pending);
            return Array.Empty<WeaponHit>();
        }

        _pending[key] = new Pending(hit, hit.Magnitude, _sequence++);
        return Array.Empty<WeaponHit>();
    }

    /// <summary>Emit everything still held (end of the event batch), earliest timestamps intact.</summary>
    public IReadOnlyList<WeaponHit> Flush()
    {
        if (_pending.Count == 0 && _closed.Count == 0) return Array.Empty<WeaponHit>();
        // Every shot arrives through Push in tap order, whether its window closed mid-drain or is
        // still open at the flush - so sort the union by arrival sequence. This keeps the mount
        // binder's "first fire per object" exact: a shot whose window closed can never jump the
        // queue ahead of an earlier object's still-pending first shot.
        var hits = _closed.Concat(_pending.Values).OrderBy(p => p.Sequence)
            .Select(Emit).ToList();
        _closed.Clear();
        _pending.Clear();
        return hits;
    }

    private static WeaponHit Emit(Pending pending)
        => pending.First with { Magnitude = pending.MaxMagnitude };
}

/// <summary>
/// W14 (t_435679a9) - the thump must know the mount.
///
/// The cue map bakes the size of the CAPTURE's hardpoint into every entry (the operator's grep:
/// every cannon is "huge", because the capture was the huge cannon), so a shared id cannot tell a
/// small cannon from a huge one. This binder learns object -&gt; hardpoint ONCE per session from the
/// journal Loadout and the first fire per object:
///   * the Loadout lists hardpoints in mount order, so each family has an ordered slot list
///     (the Anaconda's cannon: [HugeHardpoint1 = huge, SmallHardpoint2 = small]);
///   * the first object to fire family F binds the next unbound F hardpoint in mount order and
///     keeps it for the session (the tap's object ids are stable within a session);
///   * a bound size rewrites the voice label (weapon_cannon_small vs weapon_cannon_huge) AND
///     scales the gain by the size ratio so the LEVEL BAND differs, not just the name;
///   * where no hardpoint remains, the shot falls back to the cue's captured size, is counted,
///     and is logged once per (object, family) - a wrong size is never silently guessed.
///
/// The rewrite applies to continuous refreshes and releases too: the scheduler keys running
/// voices by id, so a bound beam would otherwise refresh an unregistered id mid-hold and release.
/// </summary>
public sealed class MountBinder
{
    private readonly Dictionary<(ulong GameObject, string BaseFamily), string> _bound = new();
    private readonly Dictionary<string, Queue<string>> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<ulong>> _unmappedReported = new(StringComparer.Ordinal);
    private readonly Action<string>? _log;

    // TEMP-DIAG t_08804e04: env-gated trace of every Resolve decision (no behaviour change).
    private readonly string? _tracePath = Environment.GetEnvironmentVariable("EDMOZA_BIND_TRACE");

    /// <summary>Fired shots whose object no hardpoint could be bound - counted, never silent.</summary>
    public int SizeUnmapped { get; private set; }

    /// <summary>Free hardpoint sizes per base family, in loadout mount order.</summary>
    public IReadOnlyDictionary<string, int> FreeSlots =>
        _slots.ToDictionary(kv => kv.Key, kv => kv.Value.Count, StringComparer.Ordinal);

    public MountBinder(JournalFit? fit, Action<string>? log = null)
    {
        _log = log;
        if (fit is null) return;
        foreach (var w in fit.Weapons)
        {
            if (w.Family == "other" || w.Size == "unknown") continue;
            var baseFamily = JournalFit.BaseFamily(w.Family);
            if (!_slots.TryGetValue(baseFamily, out var queue))
            {
                queue = new Queue<string>();
                _slots[baseFamily] = queue;
            }
            queue.Enqueue(w.Size);
        }
    }

    /// <summary>
    /// Resolve the mount size for a hit: bind on first fire, rewrite voice + gain when bound,
    /// fall back to the cue size and count when no hardpoint remains.
    /// </summary>
    public WeaponHit Resolve(WeaponHit hit)
    {
        if (_slots.Count == 0)
        {
            Trace("no_fit", hit, "slots:0");
            return hit; // no fit: the cue map is trusted as-is
        }

        var baseFamily = JournalFit.BaseFamily(hit.Family);
        if (!_slots.TryGetValue(baseFamily, out var slots))
        {
            Trace("family_unfitted", hit, $"base:{baseFamily}");
            return hit; // family not fitted (guard already handled fired hits)
        }

        var key = (hit.GameObject, baseFamily);
        if (!_bound.TryGetValue(key, out var size))
        {
            if (hit.Disposition == "fired" && slots.Count > 0)
            {
                _bound[key] = size = slots.Dequeue();
                Trace("mapped_bind", hit, $"base:{baseFamily} bound:{size} slotsLeft:{slots.Count}");
            }
            else
            {
                if (hit.Disposition == "fired") { SizeUnmapped++; Trace("unmapped_exhausted", hit, $"base:{baseFamily} slotsLeft:{slots.Count}"); }
                else Trace("unbounded_nonfired", hit, $"base:{baseFamily} slotsLeft:{slots.Count}");
                LogOnce(key, $"object {hit.GameObject} fires '{hit.Family}' but no free '{baseFamily}' hardpoint "
                             + "remains in the fit - using the cue's captured size (unmapped)");
                return hit;
            }
        }
        else
        {
            Trace("mapped_reuse", hit, $"base:{baseFamily} bound:{size}");
        }

        // Bound: the voice must carry the mount size, and the gain must land in the matching band.
        var voice = WeaponVoiceCatalog.WithSize(hit.Voice, size) ?? hit.Voice;
        var gain = hit.Magnitude
                   * WeaponVoiceCatalog.SizeScaleOf(size)
                   / WeaponVoiceCatalog.SizeScaleOf(hit.Size);
        return hit with { Voice = voice, Size = size, Magnitude = gain };
    }

    private void Trace(string kind, WeaponHit hit, string extra)
    {
        if (_tracePath is null) return;
        try
        {
            System.IO.File.AppendAllText(_tracePath,
                $"{kind}\t{hit.AtMs}\t{hit.GameObject}\t{hit.EventId}\t{hit.Family}\t{hit.Size}\t{hit.Disposition}\t{extra}\n");
        }
        catch (Exception) { /* diagnostics must never break the pipeline */ }
    }

    private void LogOnce((ulong GameObject, string BaseFamily) key, string line)
    {
        if (!_unmappedReported.TryGetValue(key.BaseFamily, out var objs))
        {
            objs = new HashSet<ulong>();
            _unmappedReported[key.BaseFamily] = objs;
        }
        if (!objs.Add(key.GameObject)) return;
        _log?.Invoke("weapons: " + line);
    }
}
