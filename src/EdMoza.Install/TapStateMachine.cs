// W4 §R3.8 (t_cf045e18): the twelve-state machine, in one place.
//
// Every W4 state is an OBSERVATION:
//   * the installer saw the slot occupied           -> ProxyConflict
//   * the installer's write was denied/rolled back  -> AccessDenied / InstallFailed
//   * our tap file is not in the game directory     -> NotInstalled
//   * the ring header is foreign/other version      -> ProtocolMismatch
//   * another bridge owns the FFB base              -> SecondInstance
//   * the tap log says 0 of 6 hooks resolved        -> Bypassed
//   * a heartbeat exists: fresh -> Running, stale -> Stale, never -> InstalledNotLoaded
//   * events published, none positioned             -> AttributionUnavailable
//   * cue map older than the live build             -> MapStale (warning; haptics still run)
//   * journal game version unreadable               -> GameVersionUnknown (warning shown)
//
// Precedence is fixed and documented here (and pinned by tests): a blocking observation wins over a
// warning, a warning only becomes the reported state when the tap is otherwise healthy, and with no
// observation at all the machine reports NO state — never a healthy default.
//
// InputsFor(tag) reproduces each of the twelve states on demand, for the UI's state drill and for
// the tests that hold the rendering to its own copy.

using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Install;

/// <summary>Everything the machine is allowed to reason from. Every member is optional: unset means
/// "not observed", which is never turned into a state.</summary>
public sealed record TapStateInputs(
    string? InstallState = null,
    bool? Installed = null,
    bool? OccupiedByForeignDll = null,
    TapRingHeader? Ring = null,
    TapHookObservation? Hooks = null,
    bool? ListenerObserved = null,
    bool? SecondInstance = null,
    bool? GameVersionUnknown = null,
    bool? MapStale = null,
    TimeSpan? HeartbeatAge = null);

/// <summary>The single reported state (or none) plus the reason, the heartbeat it observed and the
/// warnings that ride along with it.</summary>
public sealed record TapStateDecision(
    string? State,
    DiagnosticsSeverity Severity,
    string Reason,
    DateTime? HeartbeatUtc,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> Warnings);

public static class TapStateMachine
{
    /// <summary>The heartbeat age beyond which the tap is stale (design §R3.8: 2 s).</summary>
    public static readonly TimeSpan FreshHeartbeat = TapRingProbe.FreshHeartbeat;

    public static TapStateDecision Derive(TapStateInputs inputs, DateTime nowUtc)
    {
        var decision = DeriveCore(inputs, nowUtc);

        // A warning that did not become the reported state still reaches the operator: a stale tap
        // with an old cue map must say both things.
        var warnings = decision.Warnings.ToList();
        if (inputs.MapStale == true && decision.State != TapStates.MapStale)
            warnings.Add($"{TapStates.MapStale}: the cue map is older than the live game build (warning only; haptics still run)");
        if (inputs.GameVersionUnknown == true && decision.State != TapStates.GameVersionUnknown)
            warnings.Add($"{TapStates.GameVersionUnknown}: the journal game version could not be read (W13)");

        return decision with { Warnings = warnings.ToArray() };
    }

    private static TapStateDecision DeriveCore(TapStateInputs inputs, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        var evidence = new List<string>();
        var warnings = new List<string>();

        // A ring header that parsed proves the tap loaded, which is an honest way to establish that
        // the file is installed even when the caller did not observe the directory.
        var installed = inputs.Installed
                        ?? (inputs.Ring is { Status: TapRingHeaderStatus.Read } ? true : null);

        var heartbeat = inputs.HeartbeatAge is { } age
            ? nowUtc - age
            : inputs.Ring?.HeartbeatUtc;

        // ---- blocking observations, in precedence order -----------------------------------
        if (inputs.InstallState is TapStates.AccessDenied or TapStates.InstallFailed or TapStates.ProxyConflict)
        {
            var reason = inputs.InstallState switch
            {
                TapStates.AccessDenied => "the tap install write was denied and elevation did not provide it",
                TapStates.InstallFailed => "the tap install write, verify or rename failed and was rolled back",
                _ => "another dinput8.dll already occupies the tap slot",
            };
            return Decide(inputs.InstallState!, reason, heartbeat, evidence, warnings);
        }

        if (inputs.OccupiedByForeignDll == true)
            return Decide(TapStates.ProxyConflict,
                "another dinput8.dll occupies the tap slot and was left untouched", heartbeat, evidence, warnings);

        if (installed == false)
            return Decide(TapStates.NotInstalled,
                "no tap file is installed in the game directory for this build", heartbeat, evidence, warnings);

        if (inputs.Ring is { Status: TapRingHeaderStatus.Read } ring)
        {
            if (ring.LengthBytes == 0)
            {
                evidence.Add("the ring file is present but empty: the tap has never published a header");
                return Decide(TapStates.InstalledNotLoaded,
                    "the tap file is installed but the tap has never loaded (no ring header published)",
                    heartbeat, evidence, warnings);
            }

            if (!ring.MagicMatches || !ring.VersionMatches)
            {
                evidence.Add(TapRingProbe.Evidence(ring));
                return Decide(TapStates.ProtocolMismatch,
                    $"the tap ring speaks a different protocol (magic 0x{ring.Magic:X8}, version {ring.Version}; " +
                    $"this bridge expects 0x{TapRingProbe.Magic:X8}, version {TapRingProbe.SupportedVersion})",
                    heartbeat, evidence, warnings);
            }

            evidence.Add(TapRingProbe.Evidence(ring));
        }

        if (inputs.SecondInstance == true)
            return Decide(TapStates.SecondInstance,
                "another bridge instance already owns the force-feedback base", heartbeat, evidence, warnings);

        if (inputs.Hooks is { Bypassed: true } hooks)
        {
            evidence.Add(hooks.Evidence);
            return Decide(TapStates.Bypassed,
                $"the tap resolved none of its hooks, so it published nothing: {hooks.Reason}",
                heartbeat, evidence, warnings);
        }

        if (inputs.Hooks is { } partial && !partial.FullyResolved)
        {
            warnings.Add($"tap hooks: {partial.Reason}");
            evidence.Add(partial.Evidence);
        }

        // ---- tap observability -------------------------------------------------------------
        if (installed != true)
        {
            return new TapStateDecision(null, DiagnosticsSeverity.Unknown,
                "no observation reported a tap state - nothing was guessed", null,
                evidence, warnings);
        }

        if (inputs.Ring is { Status: TapRingHeaderStatus.Unreadable } unreadable)
        {
            evidence.Add(unreadable.Reason ?? "the ring header could not be read");
            return Decide(TapStates.InstalledNotLoaded,
                "the tap file is installed but the ring header could not be read, so no heartbeat is reported",
                null, evidence, warnings);
        }

        if (heartbeat is null)
            return Decide(TapStates.InstalledNotLoaded,
                "the tap file is installed but no heartbeat has ever been published", null, evidence, warnings);

        var beatAge = nowUtc - heartbeat.Value;
        if (beatAge < TimeSpan.Zero) beatAge = TimeSpan.Zero;

        if (beatAge >= FreshHeartbeat)
            return Decide(TapStates.Stale,
                $"the tap heartbeat is {beatAge.TotalSeconds:0.0} s old (over {FreshHeartbeat.TotalSeconds:0} s)",
                heartbeat, evidence, warnings);

        if (inputs.ListenerObserved == false)
        {
            evidence.Add("published events carry no positioned flag: the listener transform was never observed");
            return Decide(TapStates.AttributionUnavailable,
                "the tap listener transform was never observed, so haptics are off (fallback is silence)",
                heartbeat, evidence, warnings);
        }

        if (inputs.MapStale == true)
            return Decide(TapStates.MapStale,
                "the cue map is older than the live game build - warning only, haptics still run",
                heartbeat, evidence, warnings);

        if (inputs.GameVersionUnknown == true)
            return Decide(TapStates.GameVersionUnknown,
                "the journal game version could not be read (W13), so offsets assume latest",
                heartbeat, evidence, warnings);

        return Decide(TapStates.Running,
            $"the tap heartbeat is {beatAge.TotalSeconds:0.0} s old", heartbeat, evidence, warnings);
    }

    /// <summary>
    /// Reproduce one of the twelve W4 states on demand: the inputs that establish it, and nothing
    /// else it could accidentally also establish.
    /// </summary>
    public static TapStateInputs InputsFor(string tag)
    {
        var healthyRing = SampleRing(heartbeat: null);

        return tag switch
        {
            TapStates.NotInstalled => new TapStateInputs(Installed: false),
            TapStates.InstalledNotLoaded => new TapStateInputs(Installed: true, Ring: healthyRing,
                Hooks: TapHookProbe.FullyResolved()),
            TapStates.Running => new TapStateInputs(Installed: true, Ring: healthyRing,
                Hooks: TapHookProbe.FullyResolved(), HeartbeatAge: TimeSpan.FromMilliseconds(400)),
            TapStates.Stale => new TapStateInputs(Installed: true, Ring: healthyRing,
                Hooks: TapHookProbe.FullyResolved(), HeartbeatAge: TimeSpan.FromSeconds(10)),
            TapStates.InstallFailed => new TapStateInputs(InstallState: TapStates.InstallFailed),
            TapStates.AccessDenied => new TapStateInputs(InstallState: TapStates.AccessDenied),
            TapStates.ProxyConflict => new TapStateInputs(OccupiedByForeignDll: true),
            TapStates.ProtocolMismatch => new TapStateInputs(Installed: true,
                Ring: SampleRing(heartbeat: null, version: (ushort)(TapRingProbe.SupportedVersion + 1)),
                Hooks: TapHookProbe.FullyResolved()),
            TapStates.MapStale => new TapStateInputs(Installed: true, Ring: healthyRing,
                Hooks: TapHookProbe.FullyResolved(), HeartbeatAge: TimeSpan.FromMilliseconds(400), MapStale: true),
            TapStates.AttributionUnavailable => new TapStateInputs(Installed: true, Ring: healthyRing,
                Hooks: TapHookProbe.FullyResolved(), HeartbeatAge: TimeSpan.FromMilliseconds(400),
                ListenerObserved: false),
            TapStates.GameVersionUnknown => new TapStateInputs(Installed: true, Ring: healthyRing,
                Hooks: TapHookProbe.FullyResolved(), HeartbeatAge: TimeSpan.FromMilliseconds(400),
                GameVersionUnknown: true),
            TapStates.SecondInstance => new TapStateInputs(Installed: true, Ring: healthyRing,
                Hooks: TapHookProbe.FullyResolved(), HeartbeatAge: TimeSpan.FromMilliseconds(400),
                SecondInstance: true),
            _ => throw new ArgumentException(
                $"'{tag}' is not one of the twelve W4 install states this build can reproduce", nameof(tag)),
        };
    }

    /// <summary>
    /// Hand the decision to the Diagnostics readout as runtime facts. The reported state and the
    /// heartbeat travel together so the rendered age and the state come from one observation.
    /// </summary>
    public static TapStateFacts ToFacts(TapStateDecision decision, TapRingHeader? ring, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return new TapStateFacts(
            ReportedState: decision.State,
            HeartbeatUtc: decision.HeartbeatUtc ?? ring?.HeartbeatUtc,
            RingEvidence: ring is null ? null : TapRingProbe.Evidence(ring));
    }

    /// <summary>A ring header that parsed and matches this bridge's protocol (test/repro fixture).</summary>
    public static TapRingHeader SampleRing(DateTime? heartbeat, ushort version = 0)
    {
        var effective = version == 0 ? TapRingProbe.SupportedVersion : version;
        return new TapRingHeader(TapRingHeaderStatus.Read, "tap.bin", TapRingProbe.Magic, effective,
            (ushort)TapRingProbe.HeaderBytes, 1, heartbeat, 16_448);
    }

    private static TapStateDecision Decide(string tag, string reason, DateTime? heartbeat,
        List<string> evidence, List<string> warnings)
    {
        // The severity and the copy come from the one vocabulary the UI already renders, so the
        // state machine cannot disagree with the panel about how alarming a state is.
        var severity = TapStates.TryGet(tag, out var info) ? info.Severity : DiagnosticsSeverity.Unknown;

        return new TapStateDecision(tag, severity, reason, heartbeat, evidence.ToArray(), warnings.ToArray());
    }
}