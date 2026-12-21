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

    /// <summary>
    /// Emit only the groups whose window has ACTUALLY elapsed at <paramref name="nowMs"/>; keep the
    /// rest pending across the drain boundary (t_164a891b defect 2).
    ///
    /// The tap writes each layer line with its own flush, so one press can land in two 8 ms polls.
    /// Flushing every pending group at the end of a drain therefore split a layer pair in two and the
    /// engine's (event_id, object) dedupe could not merge the two ids: one press, two impulses. A
    /// group is safe to emit once no later layer of the same shot can still arrive, i.e. once
    /// <c>nowMs - First.AtMs &gt; WindowMs</c> (Push merges at <c>&lt;= WindowMs</c>).
    /// </summary>
    public IReadOnlyList<WeaponHit> FlushDue(long nowMs)
    {
        if (_pending.Count == 0 && _closed.Count == 0) return Array.Empty<WeaponHit>();

        var due = new List<Pending>(_closed);
        _closed.Clear();
        foreach (var kv in _pending.ToList())
        {
            if (nowMs - kv.Value.First.AtMs <= WindowMs) continue; // still inside its window
            _pending.Remove(kv.Key);
            due.Add(kv.Value);
        }
        if (due.Count == 0) return Array.Empty<WeaponHit>();
        return due.OrderBy(p => p.Sequence).Select(Emit).ToList();
    }

    /// <summary>Groups still waiting for a possible layer pair (diagnostics / flush assertions).</summary>
    public int PendingCount => _pending.Count + _closed.Count;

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
///   * a cue that names its mount's HARDPOINT size (<see cref="Cue.MountSize"/>) binds that slot
///     deterministically, whatever fired first and whether or not any other id fires; a fit without
///     that slot is counted as a size mismatch instead of being re-labelled (t_164a891b).
///
/// The rewrite applies to continuous refreshes and releases too: the scheduler keys running
/// voices by id, so a bound beam would otherwise refresh an unregistered id mid-hold and release.
/// </summary>
public sealed class MountBinder
{
    // Object-keyed binding keeps the legacy first-fire-per-object semantics for cues that carry no
    // mount identity (synthetic maps and untouched ids). Mount-keyed binding collapses every id that
    // posts on the same physical hardpoint into ONE slot, so a mount seen on 12 GameObjects binds
    // once and every object reuses its size instead of each consuming a fresh slot.
    private readonly Dictionary<(ulong GameObject, string BaseFamily), string> _boundObject = new();
    private readonly Dictionary<(string Mount, string BaseFamily), string> _boundMount = new();
    private readonly Dictionary<string, Queue<string>> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _unmappedReported = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, (string Mount, string Size)> _mountOf = new();
    private readonly Action<string>? _log;

    // Three per-step failure counters (W17, t_87c4ee5c) - never collapsed into one. All three fall
    // back to the cue size and are described as "with no hardpoint", but each records WHERE resolution
    // stopped. NoFit = the fit defines no hardpoints at all; NotPaired = the fit has no hardpoint for
    // this base family (the object cannot be paired to a mount); Exhausted = a hardpoint exists but
    // every slot of it is already bound to earlier objects. SizeUnmapped is their total and drives the
    // operator-facing "mount binding: N shot(s) with no hardpoint" line.
    public int NoFitUnmapped { get; private set; }
    public int NotPairedUnmapped { get; private set; }
    public int ExhaustedUnmapped { get; private set; }

    /// <summary>
    /// Fired shots that could not be bound to a hardpoint, across every reason.
    /// </summary>
    public int SizeUnmapped => NoFitUnmapped + NotPairedUnmapped + ExhaustedUnmapped;

    /// <summary>
    /// Fired shots that DID bind, but to a hardpoint whose size is not the size the cue named
    /// (t_164a891b defect 3). Kept separate from <see cref="SizeUnmapped"/>, which means "no hardpoint
    /// at all": here a hardpoint was found, so the shot plays - but the cue's size evidence and the
    /// fit disagree, and the operator must be able to see that instead of a silent voice rewrite.
    /// Two causes, one counter: (a) the cue declares a mount size the fit does not carry (the shot is
    /// NOT bound and keeps its captured size), and (b) the cue names no mount size and the binder had
    /// to take a different-size slot (the shot binds and plays that slot's voice).
    /// </summary>
    public int SizeMismatch { get; private set; }

    /// <summary>Free hardpoint sizes per base family, in loadout mount order.</summary>
    public IReadOnlyDictionary<string, int> FreeSlots =>
        _slots.ToDictionary(kv => kv.Key, kv => kv.Value.Count, StringComparer.Ordinal);

    public MountBinder(JournalFit? fit, Action<string>? log = null, CueMap? map = null)
    {
        _log = log;
        if (map is not null)
            foreach (var c in map.Cues)
                if (c.Mount.Length > 0) _mountOf[c.EventId] = (c.Mount, c.MountSize);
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
        var baseFamily = JournalFit.BaseFamily(hit.Family);

        // Step 1 - no fit: no hardpoints to resolve against at all; the cue map is trusted as-is.
        if (_slots.Count == 0)
        {
            if (hit.Disposition == "fired") NoFitUnmapped++;
            return hit;
        }

        // Step 2 - not paired: the fit defines hardpoints but none for this base family, so the object
        // cannot be attributed to a mount (e.g. a feed-only id whose family the loadout lacks).
        if (!_slots.TryGetValue(baseFamily, out var slots))
        {
            if (hit.Disposition == "fired") NotPairedUnmapped++;
            return hit;
        }

        // A cue-level mount identity (W17) lets all the GameObjects of one hardpoint share a single
        // slot; without it we keep the legacy per-object binding. The identity carries the mount's
        // HARDPOINT size (t_164a891b): that, not the cue's captured size, decides which slot it takes.
        var identity = _mountOf.TryGetValue(hit.EventId, out var mi) ? mi : default;
        var mount = identity.Mount ?? "";
        var declaredSize = identity.Size ?? "";
        string? size = mount.Length > 0
            ? (_boundMount.TryGetValue((mount, baseFamily), out var sm) ? sm : null)
            : (_boundObject.TryGetValue((hit.GameObject, baseFamily), out var so) ? so : null);
        var bound = size is not null;

        if (!bound)
        {
            if (hit.Disposition == "fired" && slots.Count > 0)
            {
                if (mount.Length > 0)
                {
                    if (declaredSize.Length > 0)
                    {
                        // Declared hardpoint size: pick that slot, whatever fired first. A fit that
                        // does not carry it is a real disagreement - count it and keep the cue's
                        // captured size rather than pretending the mount resolved.
                        if (TryTakeSlot(slots, declaredSize, out var taken))
                            _boundMount[(mount, baseFamily)] = size = taken;
                        else
                        {
                            CountSizeMismatch(baseFamily, mount, hit, declaredSize,
                                "the fit carries no '" + declaredSize + "' " + baseFamily + " hardpoint");
                            return hit;
                        }
                    }
                    else
                    {
                        // No declared identity: the cue's captured size is the only evidence. Prefer
                        // the slot whose size matches it; when the fit has none, take the first free
                        // slot (the mount is real, the capture was a different size) and COUNT it.
                        string chosen = slots.Peek();
                        foreach (var s in slots)
                            if (s == hit.Size) { chosen = s; break; }
                        if (chosen != slots.Peek())
                        {
                            // Dequeue the size-match while preserving the rest of the queue order.
                            var retained = new Queue<string>();
                            while (slots.Count > 0)
                            {
                                var s = slots.Dequeue();
                                if (s == chosen) continue;
                                retained.Enqueue(s);
                            }
                            _boundMount[(mount, baseFamily)] = size = chosen;
                            foreach (var s in retained) slots.Enqueue(s);
                        }
                        else _boundMount[(mount, baseFamily)] = size = slots.Dequeue();
                        if (size != hit.Size)
                            CountSizeMismatch(baseFamily, mount, hit, hit.Size,
                                "the fit's free " + baseFamily + " hardpoints are '" + size +
                                "' - bound the mount to it");
                    }
                }
                else
                {
                    var first = slots.Dequeue();
                    _boundObject[(hit.GameObject, baseFamily)] = size = first;
                    if (first != hit.Size)
                        CountSizeMismatch(baseFamily, hit.GameObject.ToString(), hit, hit.Size,
                            "the fit's free " + baseFamily + " hardpoints are '" + first +
                            "' - bound the object to it");
                }
            }
            else
            {
                // Step 3 - exhausted: no slot remains for this family (fired) or the object was never
                // registered (refresh/release of an unbound identity). Fired shots are counted; the
                // non-fired pass-throughs are not, so the held-voice scheduler is never starved.
                if (hit.Disposition == "fired") ExhaustedUnmapped++;
                LogOnce(baseFamily, mount.Length > 0 ? mount : hit.GameObject.ToString(),
                    $"object {hit.GameObject} fires '{hit.Family}' but no free '{baseFamily}' hardpoint "
                    + "remains in the fit - using the cue's captured size (unmapped)");
                return hit;
            }
        }

        // Bound: the voice must carry the mount size, and the gain must land in the matching band.
        // `size` is still typed string? , but every path past the bind block set it (either the
        // bound lookup hit or the fired bind assigned a dequeued slot) - so forgive the container.
        var voice = WeaponVoiceCatalog.WithSize(hit.Voice, size!) ?? hit.Voice;
        var gain = hit.Magnitude
                   * WeaponVoiceCatalog.SizeScaleOf(size!)
                   / WeaponVoiceCatalog.SizeScaleOf(hit.Size);
        return hit with { Voice = voice, Size = size!, Magnitude = gain };
    }

    /// <summary>
    /// Dequeue the slot of exactly <paramref name="size"/> while preserving the mount order of the
    /// rest. False when the fit has no such slot (the caller then counts a mismatch).
    /// </summary>
    private static bool TryTakeSlot(Queue<string> slots, string size, out string taken)
    {
        taken = "";
        if (!slots.Contains(size)) return false;
        var retained = new Queue<string>();
        while (slots.Count > 0)
        {
            var s = slots.Dequeue();
            if (taken.Length == 0 && s == size) { taken = s; continue; }
            retained.Enqueue(s);
        }
        foreach (var s in retained) slots.Enqueue(s);
        return true;
    }

    /// <summary>
    /// Record a cue-size vs hardpoint-size disagreement: counted per shot, logged once per identity so
    /// the operator sees it in the panel and in the log without a line per shot.
    /// </summary>
    private void CountSizeMismatch(string baseFamily, string identity, WeaponHit hit, string cueSize,
        string detail)
    {
        if (hit.Disposition == "fired") SizeMismatch++;
        LogOnce(baseFamily + "|mismatch", identity,
            $"object {hit.GameObject} fires '{hit.Family}' with cue size '{cueSize}' but {detail} " +
            "(size mismatch - counted)");
    }

    private void LogOnce(string baseFamily, string identity, string line)
    {
        if (!_unmappedReported.TryGetValue(baseFamily, out var ids))
        {
            ids = new HashSet<string>();
            _unmappedReported[baseFamily] = ids;
        }
        if (!ids.Add(identity)) return;
        _log?.Invoke("weapons: " + line);
    }
}
