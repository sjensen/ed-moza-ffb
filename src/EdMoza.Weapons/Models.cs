namespace EdMoza.Weapons;

/// <summary>
/// One tap record, as written by EdMoza.Tap.dll into the shared ring and, unchanged, into a
/// capture file. Field types are fixed by the protocol: event_id is unsigned and can exceed
/// int.MaxValue (e.g. 3203014093), so it is uint everywhere.
/// </summary>
public readonly record struct TapEvent(
    ulong Seq,
    long TickMs,
    long UnixMs,
    ulong GameObject,
    uint EventId,
    ushort Kind,
    uint Flags,
    float DistanceM,
    float AzimuthDeg,
    bool LocalVerified)
{
    public const ushort KindPost = 1;
    public const ushort KindStart = 2;
    public const ushort KindStop = 3;

    public bool IsContinuous => Kind is KindStart or KindStop;
}

/// <summary>Header of the SPSC ring / capture file. Session identity is part of the contract:
/// a reader that attaches to a stale section must be able to tell.</summary>
public sealed class TapRingHeader
{
    public const uint Magic = 0x454D_5450; // "EMTP"
    public const ushort ProtocolVersion = 2;

    public uint MagicValue { get; set; } = Magic;
    public ushort Version { get; set; } = ProtocolVersion;
    public uint Capacity { get; set; } = 4096;
    public ulong SessionId { get; set; }
    public ulong WriteIndex { get; set; }
    public long HeartbeatMs { get; set; }
    public ulong DroppedCount { get; set; }
    public ushort OverflowPolicy { get; set; } // 1 = drop newest, 2 = overwrite oldest

    public bool IsCompatible => MagicValue == Magic && Version == ProtocolVersion;
}

/// <summary>A cue: what one event id means and how it should feel.</summary>
public sealed class Cue
{
    public uint EventId { get; set; }
    public string Family { get; set; } = "";
    public string Size { get; set; } = "";
    public string Voice { get; set; } = "";
    public string Kind { get; set; } = "post";     // post | start | stop
    public double Magnitude { get; set; } = 0.5;   // 0..1 after all gains

    /// <summary>
    /// Play only one in every N posts of this id (1 = every post). A weapon with two barrels that
    /// alternate posts one event per round, so the operator feels two hits per trigger pull; stride 2
    /// collapses that pair into a single hit without inventing an id the game never posted.
    /// </summary>
    public int Stride { get; set; } = 1;

    /// <summary>
    /// Burst gate: a projectile weapon keeps posting its rounds for seconds after the trigger pull
    /// (the round in flight, on several objects). Play only the first <see cref="BurstMax"/> posts of
    /// a burst and ignore the rest until this many ms of silence have passed. 0 disables the gate.
    /// Operator: "the stick is moving without me firing" — that was the flight tail, not new shots.
    /// </summary>
    public int BurstGapMs { get; set; }

    /// <summary>How many posts at the head of a burst still play (2 = a twin-projectile gun).</summary>
    public int BurstMax { get; set; } = 1;

    /// <summary>
    /// Physical-mount identity shared by the ids of ONE hardpoint (W17, t_87c4ee5c). The tap posts one
    /// physical mount on many GameObjects (a cannon shot id fires on 12+ objects), so object-keyed
    /// binding lets every extra object consume a slot and exhaust the fit. When a non-empty mount is
    /// present the binder keys the binding by mount + base family instead of object, so all the layer
    /// ids of one hardpoint reuse a single slot and its real size. Empty = legacy object-keyed binding
    /// (synthetic maps and untouched ids behave exactly as before).
    /// </summary>
    public string Mount { get; set; } = "";

    /// <summary>
    /// The HARDPOINT SIZE of the physical mount <see cref="Mount"/> names (W17 rework, t_164a891b).
    ///
    /// <see cref="Size"/> is the size of the mount the CAPTURE was taken on, so it cannot identify a
    /// mount on a different hull or a different fit: the shipped map records the small cannon's id at
    /// the huge cannon's captured size, and using that as the identity evidence made the small mount
    /// bind the huge slot whenever the huge mount had not fired first. This field is the identity, in
    /// hardpoint terms: with it the binder picks the fit's slot of exactly this size, independent of
    /// fire order and of whether any other id fires. When the fit has no such slot the shot is counted
    /// as a size mismatch and keeps the cue's captured size - it is never silently re-labelled.
    /// Empty = no declared identity: the binder falls back to the cue size as evidence (legacy).
    /// </summary>
    public string MountSize { get; set; } = "";

    /// <summary>
    /// True when the id is re-posted for as long as the trigger is held and the voice should sustain
    /// instead of restarting (beam: measured 500 ms refresh). Decided by the cue, never by the event
    /// kind - the tap's kind=2 also appears on ballistic cycles and on plasma tails, so it does not mean
    /// "continuous started".
    /// </summary>
    public bool Continuous { get; set; }

    /// <summary>Silence after which a continuous voice releases. 0 = engine default.</summary>
    public int TimeoutMs { get; set; }

    public string Evidence { get; set; } = "";     // capture id / note, never a guess
}

/// <summary>An event id that must never become a voice, with the measurement that says why.</summary>
public sealed class IgnoredId
{
    public uint EventId { get; set; }
    public string Reason { get; set; } = "";
    public string Evidence { get; set; } = "";
}

public sealed class CueMap
{
    public string GameVersion { get; set; } = "";
    public string Source { get; set; } = "capture";  // capture | derived (informational only)
    public string CapturedAt { get; set; } = "";
    public List<Cue> Cues { get; set; } = new();
    public List<IgnoredId> Ignored { get; set; } = new();

    /// <summary>
    /// Per-family force trim, e.g. {"cannon": 0.75}. Separate from a global trim because the operator
    /// approved the other families at their current levels and only the cannon needed cutting.
    /// </summary>
    public Dictionary<string, double> GainTrimByFamily { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Global force trim applied to every family (1.0 = untrimmed).</summary>
    public double GainTrim { get; set; } = 1.0;

    /// <summary>
    /// Load a cue map with the project's JSON conventions (snake_case, comments allowed, trailing
    /// commas tolerated). The single loader both the CLI and the live runtime use, so the offline
    /// pipeline and the live one can never disagree about what a cue means.
    /// </summary>
    public static CueMap Load(string path)
    {
        var opts = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        var map = System.Text.Json.JsonSerializer.Deserialize<CueMap>(System.IO.File.ReadAllText(path), opts)
                  ?? throw new System.IO.InvalidDataException($"{path}: empty cue map");
        if (map.Cues.Count == 0) throw new System.IO.InvalidDataException($"{path}: no cues");
        // One place, so the CLI and the live runtime can never disagree about force levels.
        VoicePlan.Trim = map.GainTrim;
        VoicePlan.FamilyTrim = map.GainTrimByFamily;
        return map;
    }
}

/// <summary>
/// One distinct unmapped event id in the live report: its first-seen wall clock, the exact raw
/// tap line that produced the FIRST sighting, and how many occurrences have been folded into
/// this row since (duplicate ids never create duplicate rows — later sightings only update
/// <see cref="Occurrences"/> and <see cref="LastSeenUtc"/>).
/// </summary>
public sealed record UnmappedReportEntry(
    uint Id,
    string Family,        // "" when the runtime cannot attribute a family (the usual unmapped case)
    DateTime FirstSeenUtc,
    string RawTapLine,
    int Occurrences,
    DateTime LastSeenUtc);

/// <summary>One classified shot / weapon action produced by the engine.</summary>
public readonly record struct WeaponHit(
    long AtMs,
    uint EventId,
    ulong GameObject,
    string Voice,
    string Family,
    string Size,
    string Kind,
    double Magnitude,
    string Disposition); // fired | deduped | rate_capped | released | unmapped
