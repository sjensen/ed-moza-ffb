// t_43f966d9: the Diagnostics WEAPONS block's data model.
//
// Three readouts, all sourced from the LIVE runtime and never from a default:
//
//   1. TAP STATE      — the twelve install states from the re-scoped W4 (R3.8). W4's state machine
//                       has not landed yet, so the accessor currently also surfaces the OBSERVED
//                       tap age / heartbeat as evidence. When the state machine lands, the reported
//                       tag flows through the SAME accessor (TapStateReadout.Read) — one line.
//   2. CUE MAP vs GAME BUILD — both values side by side, with an explicit mismatch flag. A tag that
//                       is not a build number is reported as "cannot compare", never guessed into a
//                       mismatch.
//   3. JOURNAL FIT VERDICT   — the verdict the runtime already reaches when it loads (or fails to
//                       load) the journal Loadout. The UI never recomputes it.
//
// RULE ENFORCED HERE: a readout can only display a state the runtime reported. Anything else reads
// as "NotReported" / "not reported" — there is no healthy default.

namespace EdMoza.Weapons.Diagnostics;

/// <summary>How alarming a readout is. Drives the badge + colour class in the UI.</summary>
public enum DiagnosticsSeverity
{
    /// <summary>The runtime has not reported this value. Never rendered as a healthy default.</summary>
    Unknown = 0,
    Ok = 1,
    Warn = 2,
    Error = 3,
}

/// <summary>Operator-facing copy for one tap install state (R3.8: each state needs its own
/// copy, icon and action).</summary>
public sealed record TapStateInfo(
    string Tag,
    DiagnosticsSeverity Severity,
    string Description,
    string Action);

/// <summary>
/// The tap-state vocabulary: the twelve install states from the re-scoped W4 plus the skip-nothing
/// statuses the design names — <see cref="Bypassed"/> (R3.8 §6) and the
/// <see cref="NotReported"/> sentinel this panel renders when the runtime reported nothing.
/// </summary>
public static class TapStates
{
    /// <summary>Sentinel: the runtime has not reported a tap state (W4's state machine not wired).</summary>
    public const string NotReported = "NotReported";

    // ---- the twelve W4 install states (docs/WEAPON-HAPTICS-DESIGN-R3.md §R3.8) --------------
    public const string NotInstalled = "NotInstalled";
    public const string InstalledNotLoaded = "InstalledNotLoaded";
    public const string Running = "Running";
    public const string Stale = "Stale";
    public const string InstallFailed = "InstallFailed";
    public const string AccessDenied = "AccessDenied";
    public const string ProxyConflict = "ProxyConflict";
    public const string ProtocolMismatch = "ProtocolMismatch";
    public const string MapStale = "MapStale";
    public const string AttributionUnavailable = "AttributionUnavailable";
    public const string GameVersionUnknown = "GameVersionUnknown";
    public const string SecondInstance = "SecondInstance";

    /// <summary>R3.8 §6: the tap's own machine-readable "installed nothing" status.</summary>
    public const string Bypassed = "Bypassed";

    private static readonly TapStateInfo[] Installed =
    {
        new(NotInstalled, DiagnosticsSeverity.Warn,
            "The tap's ring file (tap.bin) is absent, so the tap is not installed for this game build.",
            "Install the tap."),
        new(InstalledNotLoaded, DiagnosticsSeverity.Warn,
            "The tap file is present but no heartbeat has ever been seen from the game.",
            "Launch the game; if it persists, check the version log."),
        new(Running, DiagnosticsSeverity.Ok,
            "The tap is installed, loaded and its heartbeat is fresh.",
            "None."),
        new(Stale, DiagnosticsSeverity.Warn,
            "The tap heartbeat is older than 2 s - the game closed or the tap hung.",
            "Restart the game."),
        new(InstallFailed, DiagnosticsSeverity.Error,
            "The tap install write, verify or rename failed.",
            "Retry the install; details are in the install log."),
        new(AccessDenied, DiagnosticsSeverity.Error,
            "Elevation was refused or denied - the tap could not be written.",
            "Relaunch the bridge as administrator."),
        new(ProxyConflict, DiagnosticsSeverity.Error,
            "Another dinput8.dll already occupies the tap slot.",
            "Remove the other proxy or skip the tap."),
        new(ProtocolMismatch, DiagnosticsSeverity.Error,
            "The tap ring header protocol version does not match what this bridge expects.",
            "Reinstall the matching tap."),
        new(MapStale, DiagnosticsSeverity.Warn,
            "The cue map is older than the live game build.",
            "Warning only - haptics still run; new event ids report as unmapped."),
        new(AttributionUnavailable, DiagnosticsSeverity.Error,
            "The tap listener transform was never observed, so haptics are off.",
            "Report the session; the fallback is silence, never a guessed voice."),
        new(GameVersionUnknown, DiagnosticsSeverity.Warn,
            "The journal game version could not be read (W13), so offsets assume latest.",
            "Warning shown; check the journal directory if this persists."),
        new(SecondInstance, DiagnosticsSeverity.Error,
            "Another bridge already owns the force-feedback base.",
            "Close the other bridge instance."),
        new(Bypassed, DiagnosticsSeverity.Error,
            "The tap could not resolve its hooks, so it installed nothing and the game runs unmodified.",
            "No haptics will be felt - follow the bypass reason in the tap status."),
        new(NotReported, DiagnosticsSeverity.Unknown,
            "The tap install state is not reported: the ring header could not be read (the reason is in the evidence).",
            "Check that the tap is installed for this build - the evidence line says what the probe observed."),
    };

    /// <summary>The twelve W4 install states, in the design's order.</summary>
    public static IReadOnlyList<string> InstallStateTags { get; } = new[]
    {
        NotInstalled, InstalledNotLoaded, Running, Stale, InstallFailed, AccessDenied,
        ProxyConflict, ProtocolMismatch, MapStale, AttributionUnavailable, GameVersionUnknown,
        SecondInstance,
    };

    /// <summary>Every tag this build knows about (twelve states + Bypassed + NotReported).</summary>
    public static IReadOnlyList<TapStateInfo> All { get; } = Installed;

    /// <summary>Look up a tag. False when this build does not know it (never guessed into a state).</summary>
    public static bool TryGet(string? tag, out TapStateInfo info)
    {
        var match = tag is null ? null : Installed.FirstOrDefault(i => i.Tag == tag);
        info = match ?? new TapStateInfo("", DiagnosticsSeverity.Unknown, "", "");
        return match is not null;
    }
}

/// <summary>
/// What the runtime OBSERVED about the tap. Every member is optional on purpose: a null means "the
/// runtime did not report it", which the readout renders as not-reported rather than a default.
/// </summary>
public sealed record TapStateFacts(
    string? ReportedState = null,          // install-state tag the runtime established from the ring
    bool? TapLogPresent = null,            // did the runtime find the tap log it tails?
    DateTime? TapLogLastWriteUtc = null,   // tap age: the tap log's last write
    DateTime? HeartbeatUtc = null,         // tap heartbeat from the ring header (null = never published)
    string? RingEvidence = null);          // what the ring probe observed (t5_9f673a05)

/// <summary>One rendered tap-state reading: the state (reported or NotReported) plus the observed
/// evidence. Never both: an unreported state is never upgraded to a healthy one.</summary>
public sealed record TapStateReading(
    string Tag,
    DiagnosticsSeverity Severity,
    string Description,
    string Action,
    bool IsReported,
    string Source,
    TimeSpan? TapAge,
    TimeSpan? HeartbeatAge,
    string Evidence)
{
    /// <summary>True only for a REPORTED, healthy state - the one thing "working tap" means.</summary>
    public bool IsHealthy => IsReported && Severity == DiagnosticsSeverity.Ok;

    /// <summary>The operator-facing age of the tap log, or "not observed".</summary>
    public string TapAgeText => TapAge is null ? "not observed" : FormatAge(TapAge.Value);

    /// <summary>The operator-facing heartbeat age, or "not reported".</summary>
    public string HeartbeatText => HeartbeatAge is null ? "not reported" : FormatAge(HeartbeatAge.Value);

    internal static string FormatAge(TimeSpan age)
    {
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;
        return age.TotalSeconds < 60
            ? $"{age.TotalSeconds:0.0} s ago"
            : $"{age.TotalMinutes:0} m ago";
    }
}

/// <summary>
/// THE single tap-state accessor. When W4's state machine lands, its reported tag is handed to
/// <see cref="Read"/> (see WeaponsRuntime.Diagnostics) and this class says the rest — no other code
/// in the UI knows how a tap state is derived.
/// </summary>
public static class TapStateReadout
{
    public const string SourceStateMachine = "state machine";
    public const string SourceNotReported = "not reported";

    /// <summary>Read the tap state from the facts the runtime reported (null = nothing at all).</summary>
    public static TapStateReading Read(TapStateFacts? facts, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        facts ??= new TapStateFacts();

        var tapAge = facts.TapLogLastWriteUtc is { } write ? Clamp(now - write) : (TimeSpan?)null;
        var beatAge = facts.HeartbeatUtc is { } beat ? Clamp(now - beat) : (TimeSpan?)null;
        var evidence = Evidence(facts, tapAge, beatAge);

        var reported = facts.ReportedState?.Trim();
        if (!string.IsNullOrEmpty(reported))
        {
            if (TapStates.TryGet(reported, out var info))
            {
                return new TapStateReading(info.Tag, info.Severity, info.Description, info.Action,
                    IsReported: !string.Equals(info.Tag, TapStates.NotReported, StringComparison.Ordinal),
                    Source: SourceStateMachine, tapAge, beatAge, evidence);
            }

            // A tag this build does not know: surface it verbatim, never claim it is healthy.
            return new TapStateReading(reported, DiagnosticsSeverity.Error,
                $"Unrecognised tap state '{reported}' reported by the runtime - this build does not know it.",
                "Update the bridge so the state is understood; do not assume the tap is working.",
                IsReported: false, Source: SourceStateMachine, tapAge, beatAge, evidence);
        }

        var sentinel = new TapStateInfo(TapStates.NotReported, DiagnosticsSeverity.Unknown,
            "The tap install state is not reported: the ring header could not be read (the reason is in the evidence).",
            "Check that the tap is installed for this build - the evidence line says what the probe observed.");
        return new TapStateReading(sentinel.Tag, sentinel.Severity, sentinel.Description, sentinel.Action,
            IsReported: false, Source: SourceNotReported, tapAge, beatAge, evidence);
    }

    private static TimeSpan Clamp(TimeSpan age) => age < TimeSpan.Zero ? TimeSpan.Zero : age;

    private static string Evidence(TapStateFacts facts, TimeSpan? tapAge, TimeSpan? beatAge)
    {
        var tap = facts.TapLogPresent switch
        {
            true when tapAge is not null => $"tap log last written {TapStateReading.FormatAge(tapAge.Value)}",
            true => "tap log present, write time not observed",
            false => "no tap log observed",
            _ => "tap log not observed",
        };
        var beat = beatAge is null
            ? "heartbeat not reported"
            : $"heartbeat {TapStateReading.FormatAge(beatAge.Value)}";

        // t_9f673a05: when the ring was probed, ITS observation leads — it is the primary evidence
        // for the state. The heartbeat age is rendered in its own field, so it is not repeated.
        return facts.RingEvidence is { Length: > 0 } ring
            ? $"{ring}; {tap}"
            : $"{tap}; {beat}";
    }
}

// ---- cue map version vs live game build ------------------------------------------------------

public enum CueMapBuildVerdict
{
    /// <summary>One or both values were not reported (or the tags are not comparable).</summary>
    NotReported = 0,
    Match = 1,
    Mismatch = 2,
    /// <summary>Both values exist but are not build numbers, so no honest comparison exists.</summary>
    Incomparable = 3,
}

/// <summary>
/// Cue map version vs the live game build, side by side, with an explicit mismatch flag. Numeric
/// tags are compared numerically (trailing-zero tolerant). A prose tag - the shipped map carries
/// "Elite Dangerous Odyssey 4.33 (captures 2026-12-19)" - is reported as incomparable; it is never
/// turned into a guessed mismatch, and never into a silent match.
/// </summary>
public sealed record CueMapBuildCheck(
    string? CueMapVersion,
    string? GameBuild,
    CueMapBuildVerdict Verdict,
    string Detail)
{
    public bool IsReported => Verdict is CueMapBuildVerdict.Match or CueMapBuildVerdict.Mismatch;
    public bool IsMismatch => Verdict == CueMapBuildVerdict.Mismatch;

    public string CueMapVersionText => string.IsNullOrWhiteSpace(CueMapVersion) ? "not reported" : CueMapVersion!;
    public string GameBuildText => string.IsNullOrWhiteSpace(GameBuild) ? "not reported" : GameBuild!;

    public string VerdictText => Verdict switch
    {
        CueMapBuildVerdict.Match => "match",
        CueMapBuildVerdict.Mismatch => "MISMATCH - the cue map was learned on a different game build",
        CueMapBuildVerdict.Incomparable => "cannot compare (the cue map tag is not a build number)",
        _ => "not reported",
    };

    /// <summary>Not reported for a stated reason (runtime off / value absent).</summary>
    public static CueMapBuildCheck NotReported(string reason)
        => new(null, null, CueMapBuildVerdict.NotReported, reason);

    /// <summary>Compare the map's tag with the live game build the runtime probed.</summary>
    public static CueMapBuildCheck Compare(string? cueMapVersion, string? gameBuild)
    {
        if (string.IsNullOrWhiteSpace(cueMapVersion))
            return new CueMapBuildCheck(cueMapVersion, gameBuild, CueMapBuildVerdict.NotReported,
                "cue map version not reported by the runtime");
        if (string.IsNullOrWhiteSpace(gameBuild))
            return new CueMapBuildCheck(cueMapVersion, gameBuild, CueMapBuildVerdict.NotReported,
                "live game build not reported (no readable journal Fileheader) - not guessed");

        var map = cueMapVersion!.Trim();
        var build = gameBuild!.Trim();

        if (EdMoza.Memory.Offsets.OffsetDataCatalog.VersionsEqual(map, build))
            return new CueMapBuildCheck(map, build, CueMapBuildVerdict.Match, $"{map} == {build}");

        if (IsNumericVersion(map) && IsNumericVersion(build))
            return new CueMapBuildCheck(map, build, CueMapBuildVerdict.Mismatch,
                $"mismatch: cue map {map} vs live game build {build}");

        // One side is prose. Only exact containment is evidence; anything else is honestly
        // incomparable (the "cue map older than the live build" state belongs to W4's machine).
        if (ContainsToken(map, build) || ContainsToken(build, map))
            return new CueMapBuildCheck(map, build, CueMapBuildVerdict.Match,
                $"live game build {build} appears in the cue map tag '{map}'");

        return new CueMapBuildCheck(map, build, CueMapBuildVerdict.Incomparable,
            $"cannot compare: cue map tag '{map}' is not a build number - not guessed against live build {build}");
    }

    private static bool IsNumericVersion(string v)
        => v.Length > 0 && v.Split('.').All(p => p.Length > 0 && p.All(char.IsAsciiDigit));

    private static bool ContainsToken(string haystack, string needle)
        => needle.Length > 0 &&
           haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
}

// ---- journal fit verdict ---------------------------------------------------------------------

public enum JournalFitVerdictKind
{
    /// <summary>The runtime never reached the fit step (not started, or inert on an unreadable map).</summary>
    NotReported = 0,
    /// <summary>A Loadout was read from the journals; this is the fit gating the cues.</summary>
    Ok = 1,
    NoJournalDirectory = 2,
    NoLoadout = 3,
}

/// <summary>
/// The journal-fit verdict the runtime already reaches. The UI only displays it — it never re-reads
/// the journals and never decides for itself whether the fit is good.
/// </summary>
public sealed record JournalFitVerdict(
    JournalFitVerdictKind Kind,
    string Detail,
    string? Ship = null,
    int Hardpoints = 0,
    string? JournalFile = null)
{
    public bool IsReported => Kind != JournalFitVerdictKind.NotReported;
    public bool IsHealthy => Kind == JournalFitVerdictKind.Ok;

    public string VerdictText => Kind switch
    {
        JournalFitVerdictKind.Ok => $"fit ok - {Ship ?? "ship unknown"}, {Hardpoints} hardpoints",
        JournalFitVerdictKind.NoJournalDirectory => "no fit - no journal directory (cue map trusted as-is)",
        JournalFitVerdictKind.NoLoadout => "no fit - no readable Loadout event (cue map trusted as-is)",
        _ => "not reported",
    };

    public static JournalFitVerdict NotReported(string detail)
        => new(JournalFitVerdictKind.NotReported, detail);

    public static JournalFitVerdict NoJournalDirectory(string detail)
        => new(JournalFitVerdictKind.NoJournalDirectory, detail);

    public static JournalFitVerdict NoLoadout(string detail)
        => new(JournalFitVerdictKind.NoLoadout, detail);

    /// <summary>The verdict for a fit the runtime actually loaded.</summary>
    public static JournalFitVerdict FromFit(JournalFit fit)
        => new(JournalFitVerdictKind.Ok,
            $"{fit.Ship} \"{fit.ShipName}\" - {fit.Weapons.Count} hardpoints from {fit.JournalFile}",
            fit.Ship, fit.Weapons.Count, fit.JournalFile);
}

/// <summary>
/// W18 (t_4e2c3eaa): what the runtime observed about its own STOP-ALL control (R2 §R2.5).
/// The diagnostics tab renders this verbatim — it never assumes a press happened or that the
/// base control op reached the hardware. <see cref="LastControlSent"/> is the runtime's own
/// report of whether the host's FfbControl(StopAll) send actually succeeded.
/// </summary>
public sealed record StopAllReadout(
    int PressCount,
    DateTime? LastUtc,
    int LastVoicesReleased,
    bool LastControlSent)
{
    public bool EverPressed => PressCount > 0;

    public string Text
    {
        get
        {
            if (!EverPressed)
                return "never pressed - no stop-all requested this session";
            var at = LastUtc is { } t ? t.ToString("HH:mm:ss") + " UTC" : "time not reported";
            return LastControlSent
                ? $"pressed {PressCount}x - last {at} released {LastVoicesReleased} voice(s); " +
                  "FfbControl(StopAll) sent"
                : $"pressed {PressCount}x - last {at} released {LastVoicesReleased} voice(s); " +
                  "FfbControl(StopAll) NOT sent (no base control path)";
        }
    }
}

/// <summary>
/// The whole Diagnostics weapons block as the runtime reports it. <see cref="RuntimeReported"/> is
/// false when no runtime was running, which is itself a reported fact (not a silent empty block).
/// </summary>
public sealed record WeaponsDiagnosticsReport(
    bool RuntimeReported,
    string RuntimeNote,
    TapStateReading Tap,
    CueMapBuildCheck CueMap,
    JournalFitVerdict Fit)
{
    /// <summary>
    /// W18: the runtime's report of its own stop-all control. Null only for a report built before
    /// the runtime existed (<see cref="NotStarted"/>), which the UI renders as "not reported".
    /// </summary>
    public StopAllReadout? StopAll { get; init; }

    /// <summary>The report for "no weapons runtime is running" — every value not reported.</summary>
    public static WeaponsDiagnosticsReport NotStarted(string reason)
        => new(false, reason,
            TapStateReadout.Read(null),
            CueMapBuildCheck.NotReported(reason),
            JournalFitVerdict.NotReported(reason));
}
