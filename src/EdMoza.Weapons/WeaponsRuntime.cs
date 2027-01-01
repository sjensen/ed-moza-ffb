using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Weapons;

/// <summary>
/// W7 (t_e313bf76): options for the live <see cref="WeaponsRuntime"/>.
/// Blank override paths mean "use the repo's resolution conventions"; the runtime
/// is created but inert (no threads, no file handles, no log noise) when
/// <see cref="Enabled"/> is false.
/// </summary>
public sealed class WeaponsRuntimeOptions
{
    /// <summary>Master gate. False => the factory returns null and nothing is started.</summary>
    public bool Enabled { get; init; }

    /// <summary>Blank = %LOCALAPPDATA%\EDMozaTap\tap.log (overridable via EDMOZA_TAP_LOG).</summary>
    public string TapLogPath { get; init; } = "";

    /// <summary>Blank = EDMOZA_JOURNAL_DIR / EDMOZA_TELEMETRY_DIR / platform default.</summary>
    public string JournalDir { get; init; } = "";

    /// <summary>Cue map the runtime gates on; default matches the CLI's shipped map.</summary>
    public string CueMapPath { get; init; } = "data/cue-map-20261219.json";

    /// <summary>
    /// Live convention (same as LiveBridge's fresh-start fix): open at the END of the existing
    /// tap log so pre-bridge history is never replayed. Offline tests set this false to read a
    /// whole capture from the start.
    /// </summary>
    public bool StartAtTail { get; init; } = true;

    /// <summary>
    /// Tests only: no reactor thread, the caller drives <see cref="WeaponsRuntime.Step"/>.
    /// </summary>
    public bool ManualStep { get; init; }

    /// <summary>
    /// Fixed poll interval. The weapons runtime deliberately does not inherit LiveBridge's lazy fallback:
    /// a FileSystemWatcher wake is OS-scheduled and may be delayed or coalesced by tens of milliseconds,
    /// and on a 156 ms autocannon cadence that jitter is exactly the "close but not exactly in sync" the
    /// operator reports. The tap file is tiny and local, so an 8 ms poll costs nothing and removes the
    /// watcher's latency from the path.
    /// </summary>
    public double FallbackPollSec { get; init; } = 0.008;

    /// <summary>
    /// W16 (t_037b47fe): inline <c>{"voices":[...]}</c> table (the operator-facing config section).
    /// When present and valid it is the active table at startup; fallback is <see cref="TablePath"/>.
    /// </summary>
    public string TableJson { get; init; } = "";

    /// <summary>
    /// W16 (t_037b47fe): the voice profile table file, hot-reloaded on save. Used when
    /// <see cref="TableJson"/> is empty. Blank = the shipped default data/weapons-voices.json.
    /// An invalid save keeps the previous table running and logs the reason.
    /// </summary>
    public string TablePath { get; init; } = "data/weapons-voices.json";

    /// <summary>
    /// t_e6bccf5e: the tick&lt;-&gt;wall heartbeat file. Blank = weapons-clock.log beside the tap log
    /// (%LOCALAPPDATA%\EDMozaTap\). This file is the ONLY witness that the reactor is alive: it is
    /// written once a second from Step() whether or not the tap ever produces an event, so a
    /// heartbeat with no matching fires proves the runtime is running but NOT attached — which is
    /// exactly the state that used to be indistinguishable from "the app is closed".
    /// </summary>
    public string ClockLogPath { get; init; } = "";

    /// <summary>
    /// t_e6bccf5e: the durable runtime log. Blank = weapons-runtime.log beside the clock log.
    /// Every line the runtime emits (attach verdict, refusal reason, re-arm, unparsable tail) is
    /// appended here as well as to the caller's log, because the GUI's log target is an in-memory
    /// collection: before this, NOTHING the runtime said outlived the app process, so a restart
    /// that failed to attach left no evidence anywhere.
    /// </summary>
    public string RuntimeLogPath { get; init; } = "";

    /// <summary>
    /// t_e6bccf5e: how long an INERT runtime waits before trying to arm again (cue map unreadable,
    /// voice registration failed). Recovery must never need an app restart, so the failure is a
    /// retry state — not a latch. 0 = retry on every Step (tests).
    /// </summary>
    public double ArmRetrySec { get; init; } = 1.0;

    /// <summary>
    /// t_e6bccf5e: how often the ring's published-event counter is cross-checked against what this
    /// runtime has consumed. Two consecutive windows where the tap published and this runtime
    /// consumed nothing logs <c>weapons: DETACHED</c> - the "attached but playing nothing" state the
    /// field could not see at all. 0 = every Step (tests).
    /// </summary>
    public double TailCheckSec { get; init; } = 5.0;
}

/// <summary>
/// The live weapon-haptics loop (W7, t_e313bf76): tails the tap log incrementally, gates every
/// cue through the journal Loadout fit, and drives the shared EffectEngine through the same
/// pipeline the offline `simulate` uses:
///
///     tap log (incremental tail) -> WeaponEngine -> SessionGuard -> VoicePlan
///         -> HapticScheduler -> IHapticSink
///
/// The runtime is a reactor on LiveBridge's two-speed pattern (FileSystemWatcher wake +
/// fixed fallback poll). Every failure is survivable: a missing tap log, a missing journal
/// dir, or an unreadable cue map logs ONE clear line and the rest of the bridge keeps
/// running — the runtime never throws out of its public surface.
/// </summary>
public sealed partial class WeaponsRuntime : IDisposable
{
    private readonly EffectEngine _engine;
    private readonly IHapticSink _sink;
    private readonly Action<string>? _log;
    private readonly WeaponsRuntimeOptions _options;
    private readonly double _fallbackPoll;

    private CueMap? _map;                 // null => cue map failed to load; the runtime stays inert
    private JournalFit? _fit;
    private WeaponRuntime? _weaponRuntime;
    private HapticScheduler? _scheduler;
    private string[] _installedVoiceIds = Array.Empty<string>();

    private VoiceProfileTable _table = VoiceProfileTable.FromProfiles(Array.Empty<VoiceProfile>());
    private string _tablePath = "";         // the resolved table file (hot-reloaded when set)
    private string? _voicesSig;             // (path, length, mtime) change detector for the table file
    private bool _voicesUnreadableLogged;

    private long _tapOffset;              // byte watermark into the tap log (complete lines only)
    private DateTime _tapStampUtc;        // last-write stamp at the watermark (replacement detection)
    private readonly UnmappedReportLog _unmapped = new(); // bounded, locked: last N distinct ids (t_3ea650e5)
    private readonly RefusalLog _refusals = new();   // t_db9ab802: last N refused events + counts
    private long _lastTickMs;
    private string? _journalSig;          // (newest journal file, length, mtime) change detector
    private int _commandCount;
    private DateTime _lastEventWall = DateTime.UtcNow;   // wall clock of the last tap event
    private DateTime _lastClockLog = DateTime.MinValue;  // throttles the tick<->clock heartbeat
    private DateTime? _lastEventUtc;                     // W15: last haptic traffic (snapshot staleness)
    private int _auditionCount;           // manual voice-audition plays (kept SEPARATE from live traffic)
    private int _unattributedUnmapped;    // fired hits refused for a family with no measured envelope
    // Raw tap lines for ids whose family has no measured envelope (tiny set): a lone shot reaches
    // the sink from the drain flush, where the line is gone (t_6da02fdb item 4).
    private readonly Dictionary<uint, string> _unattributedRawLine = new();

    private bool _noRecipeLogged;         // one clear line per session, not one per shot
    private bool _tapMissingLogged;
    private bool _journalMissingLogged;
    private bool _stopped;

    // t_e6bccf5e: arm/attach bookkeeping. Silent-inert was the field bug: an inert runtime is a
    // RETRY state (the reactor keeps pumping Step()) and every verdict is written to disk.
    private string? _offReason;                  // why the runtime is not armed (null = armed)
    private string? _offCategory;                // the short stable token the panel shows
    private DateTime _lastArmAttemptUtc = DateTime.MinValue;
    private DateTime _lastArmRefusalLogUtc = DateTime.MinValue;
    private string _lastArmRefusalKey = "";      // (reason) of the last refusal actually logged
    private bool _sweepDone;                     // the startup silence sweep runs once, on the first arm
    private int _armCount;
    private long _consumedTotal;                 // tap events processed this session
    private bool _unparsableTailLogged;          // the tail holds complete lines that parse to nothing
    private DateTime _lastTailCheck = DateTime.MinValue;  // detached check cadence (5 s, live only)
    private DateTime _lastStatusLog = DateTime.MinValue;  // "tail offset/len" status throttle (30 s)
    private bool _detachedLogged;
    private ulong _lastRingIndex;                // ring publication counter at the previous check
    private long _lastRingConsumed;              // events consumed at the previous check
    private int _ringStalled;                    // consecutive checks: ring grew, we consumed nothing
    private string _clockPath = "";
    private string _runtimeLogPath = "";
    private string _cueMapPath = "data/cue-map-20261219.json";  // the RESOLVED map path (what was read)

    private CancellationTokenSource? _cts;
    private FileSystemWatcher? _watcher;
    private AutoResetEvent? _wake;
    private Task? _reactorTask;

    private WeaponsRuntime(WeaponsRuntimeOptions options, EffectEngine engine, IHapticSink sink, Action<string>? log)
    {
        _options = options;
        _engine = engine;
        _sink = sink;
        _clockPath = ResolveDiagnosticsPath(options.ClockLogPath, "weapons-clock.log");
        _runtimeLogPath = ResolveDiagnosticsPath(options.RuntimeLogPath, "weapons-runtime.log");
        // t_e6bccf5e: every line the runtime emits also lands in weapons-runtime.log, so an
        // attach/refusal verdict outlives the app (the GUI sink is an in-memory collection).
        // The per-second clock line is excluded: it already has its own file.
        _log = log is null
            ? null
            : line =>
            {
                log(line);
                if (!line.StartsWith("clock ", StringComparison.Ordinal))
                    AppendRuntimeLog(_runtimeLogPath, line);
            };
        _fallbackPoll = options.FallbackPollSec > 0 ? options.FallbackPollSec : 0.008;
        _tablePath = ResolveTablePath(options.TablePath);
    }

    /// <summary>The resolved tap log path.</summary>
    public string TapLog => ResolveTapLog(_options.TapLogPath);

    /// <summary>The resolved journal dir (null when nothing resolves — no fit then).</summary>
    public string? JournalDir => ResolveJournalDir(_options.JournalDir);

    /// <summary>The fit currently gating cues (null = map trusted as-is).</summary>
    public JournalFit? Fit => _fit;

    /// <summary>The sink all haptic traffic lands on (a RecordingSink in offline tests).</summary>
    public IHapticSink Sink => _sink;

    /// <summary>The live scheduler (null while inert).</summary>
    public HapticScheduler? Scheduler => _scheduler;

    /// <summary>True when the cue map failed to load — the runtime is deliberately inert.</summary>
    public bool Inert => _map is null;

    /// <summary>The active voice profile table (W16). Null while inert.</summary>
    public VoiceProfileTable? Table => _map is null ? null : _table;

    /// <summary>The resolved voice profile table file (blank when only inline config voices were used).</summary>
    public string TablePath => _tablePath;

    /// <summary>Number of haptic commands submitted — the offline `simulate` parity counter.</summary>
    public int CommandCount => _commandCount;

    /// <summary>Layer events merged into shots this session (the duplicate commands removed).</summary>
    public int Collapsed => _weaponRuntime?.Collapsed ?? 0;

    /// <summary>
    /// The unmapped-event report: one row per DISTINCT unmapped event id seen live, each with its
    /// first-seen wall clock, the exact raw tap line that produced the first sighting, and how many
    /// occurrences the row has folded in since (duplicates update the count, never add a row).
    /// First-seen order; empty when nothing unmapped has been reported.
    ///
    /// BOUNDED (t_3ea650e5): at most <see cref="UnmappedReportLog.Capacity"/> rows, oldest
    /// first-seen evicted first — see <see cref="UnmappedReportLog"/> for the policy. Read through
    /// the report's lock, so this is safe to call from the UI thread while the reactor records.
    /// </summary>
    public IReadOnlyList<UnmappedReportEntry> UnmappedReport => _unmapped.Snapshot().Entries;

    /// <summary>
    /// Fired shots refused because their FAMILY has no measured envelope (t_6da02fdb item 4). They
    /// are counted here and folded into <see cref="UnmappedReport"/> with their family named, so a
    /// new weapon family shows up as a report row instead of an invented thump on the stick.
    /// </summary>
    public int UnattributedUnmapped => _unattributedUnmapped;

    /// <summary>Fired shots with no free hardpoint of their family — cue size + counted (unmapped).</summary>
    public int SizeUnmapped => _weaponRuntime?.SizeUnmapped ?? 0;

    /// <summary>Of the unmapped: no fit was available to resolve sizes from.</summary>
    public int NoFitUnmapped => _weaponRuntime?.NoFitUnmapped ?? 0;

    /// <summary>Of the unmapped: the fit defined hardpoints but none for the base family.</summary>
    public int NotPairedUnmapped => _weaponRuntime?.NotPairedUnmapped ?? 0;

    /// <summary>Of the unmapped: a hardpoint existed but every slot was already bound.</summary>
    public int ExhaustedUnmapped => _weaponRuntime?.ExhaustedUnmapped ?? 0;

    /// <summary>Manual voice-audition plays (W15). Kept separate from live-traffic counters.</summary>
    public int AuditionCount => _auditionCount;


    /// <summary>Current ship name from the fit, or null.</summary>
    public string? Ship => _fit?.Ship;

    /// <summary>The cue map path the runtime is gating on (as configured).</summary>
    public string CueMapPath => _options.CueMapPath;

    /// <summary>Number of distinct voices installed from the cue map (the map's voice count).</summary>
    public int VoiceCount => _installedVoiceIds.Length;

    /// <summary>The distinct cue families in map order — the voice-audition button set.</summary>
    public IReadOnlyList<string> Families =>
        _map?.Cues.Select(c => c.Family).Distinct().ToArray() ?? Array.Empty<string>();

    /// <summary>The last time a tap event produced haptic traffic (null = never — a stale stream reads as null).</summary>
    public DateTime? LastEventUtc => _lastEventUtc;

    /// <summary>Human-readable fit summary for the status block, or empty when no fit is known.</summary>
    public string FitSummary => _fit is null
        ? ""
        : $"{_fit.Ship} \"{_fit.ShipName}\" - {_fit.Weapons.Count} hardpoints";

    /// <summary>
    /// Read-only snapshot of everything the weapons panel shows: the ACTIVE/OFF state plus the
    /// exact reason when off, the live pipeline counters, and the running engine/guard/scheduler
    /// tallies. The UI reads this whole struct once per refresh tick — no crawling internals.
    /// </summary>
    public sealed record StatusSnapshot(
        bool Active,            // !Inert && running and wired
        string? OffReason,      // why it is off when !Active (else null)
        string CueMapPath,
        int VoiceCount,
        string? Ship,           // from the live fit, may be null
        string FitSummary,      // e.g. anaconda "DAUNTLESS" - 8 hardpoints ("" = no fit)
        string TapLog,
        DateTime? LastEventUtc, // null = no traffic yet / stale stream
        int ShotsSeen,          // WeaponEngine.Fired
        int CommandsEmitted,    // runtime command counter
        int Auditions,          // manual voice-audition plays (separate from live traffic)
        int DuplicatesCollapsed,// WeaponEngine.Deduped
        int Unmapped,           // WeaponEngine.Unmapped
        int RateCapped,         // WeaponEngine.RateCapped
        int Suppressed,         // SessionGuard.Suppressed
        int Confirmed,          // SessionGuard.Confirmed
        int Started,            // HapticScheduler.Started
        int Stopped,            // HapticScheduler.Stopped
        IReadOnlyList<UnmappedReportEntry> UnmappedEvents, // distinct unmapped ids + first-seen + raw line (bounded)
        int UnmappedDistinctIds,                           // distinct unmapped ids recorded this session (retained + evicted)
        int UnmappedEvicted,                               // rows the cap dropped => the report is truncated
        IReadOnlyList<RefusalEntry> Refusals,              // last N refused events (t_db9ab802)
        IReadOnlyDictionary<RefusalCode, int> RefusalCounts); // counts by reason code, same buffer

    /// <summary>
    /// Build today's status snapshot. Never throws from an inert/stopped runtime — including while
    /// the reactor thread is recording unmapped events (the report and the refusal buffer are both
    /// read under their own locks; QA t_fb56d04e caught the unlocked enumeration throwing
    /// ArgumentException out of this method and silently killing the panel refresh).
    /// </summary>
    public StatusSnapshot SnapshotStatus()
    {
        var engine = _weaponRuntime?.Engine;
        var guard = _weaponRuntime?.Guard;
        var report = _unmapped.Snapshot();   // one consistent read of rows + totals
        return new StatusSnapshot(
            Active: !Inert && !_stopped && _scheduler is not null && _weaponRuntime is not null,
            OffReason: Inert
                ? (_offCategory ?? "cue map unreadable")
                : _stopped ? "runtime stopped" : null,
            CueMapPath,
            VoiceCount,
            Ship,
            FitSummary,
            TapLog,
            _lastEventUtc,
            engine?.Fired ?? 0,
            _commandCount,
            _auditionCount,
            engine?.Deduped ?? 0,
            engine?.Unmapped ?? 0,
            engine?.RateCapped ?? 0,
            guard?.Suppressed ?? 0,
            guard?.Confirmed ?? 0,
            _scheduler?.Started ?? 0,
            _scheduler?.Stopped ?? 0,
            report.Entries,
            report.DistinctIds,
            report.Evicted,
            _refusals.Snapshot(),
            _refusals.Counts());
    }

    /// <summary>Empty the refusal-reason buffer (W18 "Clear" action). Engine state is untouched.</summary>
    public void ClearRefusals() => _refusals.Clear();

    /// <summary>Zero the engine, guard, scheduler and runtime command counters (W15 Reset button).</summary>
    public void ResetCounters()
    {
        _weaponRuntime?.Engine.ResetCounters();
        _weaponRuntime?.Guard.ResetCounters();
        _scheduler?.ResetCounters();
        _commandCount = 0;
        _auditionCount = 0;
        // Per runtime session, like the counters: the report is in-memory only and is cleared here
        // and on runtime start. Nothing is persisted, so a restart shows 0 rows / 0 counter and a
        // replay re-stamps first-seen — documented in docs/WEAPON-HAPTICS-DESIGN-R3.md (W6).
        _unmapped.Clear();
    }

    /// <summary>
    /// Voice audition (W15): play one cue family's voice through the EXACT force path a real shot
    /// takes — pick the family's most representative cue, classify it as a fired hit, and submit it
    /// through the same HapticScheduler / sink / EffectEngine the live loop uses (not a test tone).
    /// A beam (continuous shape) is held for a short demo window then released through the scheduler
    /// — but ONLY when this call actually STARTED it, so an audition can never release a voice the
    /// operator is live-firing.
    ///
    /// Auditions stay out of the live indicators: they do NOT set <see cref="LastEventUtc"/> (a
    /// stale tap stream must still read as stale) and do NOT increment <see cref="CommandCount"/>;
    /// they only bump <see cref="AuditionCount"/>. Returns the voice id played, or null if the
    /// family is not in the map / the runtime is off.
    ///
    /// Prefer <see cref="TryAudition"/> from the UI: this overload cannot say WHY nothing played.
    /// </summary>
    public string? Audition(string family) => AuditionCore(family, null).Voice;

    /// <summary>
    /// Voice audition for ONE family x size (the settings table's Test button). The cue is chosen
    /// from the map's cues of that family AT THAT SIZE; when the map carries no cue for the size
    /// the family's representative cue is played instead, so the operator still hears the voice
    /// this row's level tunes. Same force path and counter rules as <see cref="Audition(string)"/>.
    /// Returns the voice id played, or null when the family is not in the map / the runtime is off.
    /// </summary>
    public string? Audition(string family, string size) => AuditionCore(family, size).Voice;

    /// <summary>
    /// One audition's outcome. <see cref="Played"/> is TRUE only when this press actually submitted
    /// a NEW voice (a re-press of a voice that is already held counts as not played, so the caller
    /// must say so). <see cref="Message"/> is always non-empty: it names the voice and shape that
    /// played, or exactly why nothing did. The UI shows this line verbatim, so a press can never
    /// look dead without stating its reason.
    /// </summary>
    public readonly record struct AuditionOutcome(bool Played, string? Voice, string Message);

    /// <summary>
    /// The voice id a family x size audition plays (exact size when the map has one, otherwise the
    /// family's representative cue). Null when the family has no cue at all. This is the id the
    /// settings table shows in its read-only Voice column, so what is shown is what is played.
    /// </summary>
    public string? VoiceIdFor(string family, string size)
        => _map is null ? null : SelectCue(family, size)?.Voice;

    /// <summary>
    /// Deterministic, observable audition (fix for the "sometimes works" presses): every call
    /// returns an outcome that either names the voice it played or states the exact refusal. It also
    /// timestamps the audition on the runtime's CURRENT condition clock, not the last tap event's
    /// game tick — the old stamp left an audition after &gt;600 ms of quiet already past its
    /// scheduler expiry, so the very next idle tick stopped it and the press felt dead.
    /// </summary>
    public AuditionOutcome TryAudition(string family, string size)
    {
        if (_stopped)
            return new(false, null, "refused: the weapons pipeline is stopped - press Start first");
        if (_map is null)
            return new(false, null, "refused: the cue map is not loaded (weapons pipeline OFF)");
        if (_scheduler is null || _weaponRuntime is null)
            return new(false, null, "refused: the weapons engine is not built yet - retry in a moment");

        var cue = SelectCue(family, size);
        if (cue is null)
            return new(false, null, $"refused: no cue for family '{family}' in the cue map");

        var atMs = NowMs();
        var hit = new WeaponHit(atMs, cue.EventId, 0, cue.Voice, cue.Family, cue.Size,
            cue.Continuous ? "start" : cue.Kind, cue.Magnitude, "fired");
        var cmd = VoicePlan.Plan(hit);
        if (cmd is null)
            return new(false, null, $"refused: family '{cue.Family}' has no measured envelope in VoicePlan");

        bool started = _scheduler.Submit(cmd.Value);
        _auditionCount++;
        var restruck = false;
        if (!started)
        {
            // A deliberate operator Test must be FELT. The scheduler's "already running" refresh
            // rule exists for live shots re-posting the same continuous voice; for an audition it
            // would swallow the press. Release the voice this audition is about to play, then
            // submit again, so the press always re-strikes.
            _scheduler.Release(cmd.Value.Voice, atMs);
            started = _scheduler.Submit(cmd.Value);
            restruck = started;
        }

        if (!started)
        {
            var dead = $"not played: {cmd.Value.Voice} could not be started (the curator refused it) - check the log";
            _log?.Invoke($"weapons: audition '{family}' {dead}");
            return new(false, cmd.Value.Voice, dead);
        }

        _log?.Invoke(restruck
            ? $"weapons: audition '{family}' re-struck {cmd.Value.Voice} ({cmd.Value.Shape})"
            : $"weapons: audition '{family}' started {cmd.Value.Voice} ({cmd.Value.Shape})");

        // Only release a voice this call STARTED. If the voice was already running (real fire), it
        // was released and re-started above, so this call owns the new instance.
        if (cmd.Value.Shape == "continuous")
            ScheduleAuditionRelease(cmd.Value.Voice, atMs);

        var sizeTag = string.IsNullOrWhiteSpace(size) ? "" : $" [{cue.Size}]";
        return new(true, cmd.Value.Voice,
            restruck
                ? $"played {cmd.Value.Voice}{sizeTag} (re-struck; it was already held)"
                : $"played {cmd.Value.Voice}{sizeTag} ({cmd.Value.Shape}, gain {cmd.Value.Gain:0.00})");
    }

    /// <summary>
    /// The runtime's current condition clock in tap-tick milliseconds: the last tap tick plus the
    /// wall time elapsed since that event. This is the same clock <see cref="IdleTick"/> expires
    /// voices on, so an audition timestamp is always CURRENT instead of pinned to a stale event.
    /// </summary>
    private long NowMs()
        => _lastTickMs + Math.Max(0, (long)(DateTime.UtcNow - _lastEventWall).TotalMilliseconds);

    private AuditionOutcome AuditionCore(string family, string? size)
    {
        var outcome = TryAudition(family, size ?? "");
        return outcome;
    }

    /// <summary>
    /// The single most representative cue of a family (or of one size of it) for audition: prefer
    /// the literal 'fire'/'discharge' cue (rail's staged charge is a ramp toward the discharge, not
    /// the shot the operator wants to evaluate), otherwise the strongest single shot in the set
    /// (e.g. burst medium over small). Deterministic tie-break: the first such cue in map order.
    /// Null when the family is absent. When <paramref name="size"/> names a size the map carries,
    /// only cues of that size are considered; otherwise every cue of the family is.
    /// </summary>
    private Cue? SelectCue(string family, string? size)
    {
        var cues = _map?.Cues.Where(c => c.Family == family).ToList();
        if (cues is null || cues.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(size) && size != VoiceProfile.AnySize)
        {
            var sized = cues
                .Where(c => string.Equals(c.Size, size, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (sized.Count > 0) cues = sized;
        }

        var fire = cues.FirstOrDefault(c => c.Voice.EndsWith("_fire", StringComparison.Ordinal));
        if (fire is not null) return fire;
        return cues.MaxBy(c => c.Magnitude) ?? cues[0];
    }

    private async void ScheduleAuditionRelease(string voice, long atMs)
    {
        try
        {
            await Task.Delay(AuditionHoldMs).ConfigureAwait(false);
            if (_stopped) return;
            _scheduler?.Release(voice, atMs + AuditionHoldMs);
            _log?.Invoke($"weapons: audition '{voice}' released after {AuditionHoldMs} ms");
        }
        catch (Exception) { /* the release must never crash the UI */ }
    }

    private const int AuditionHoldMs = 700;

    /// <summary>
    /// Start the live weapon runtime. Returns null when the feature is disabled — the bridge then
    /// behaves exactly as it does today: no threads, no file handles, no log noise.
    /// </summary>
    public static WeaponsRuntime? TryStart(
        WeaponsRuntimeOptions options,
        EffectEngine engine,
        IHapticSink? sink = null,
        Action<string>? log = null)
    {
        if (options is null || !options.Enabled) return null;
        var runtime = new WeaponsRuntime(options, engine, sink ?? new MozaHapticSink(engine), log);
        runtime.Start();
        return runtime;
    }

    private void Start()
    {
        _log?.Invoke($"weapons: runtime starting (tap '{TapLog}', journal '{JournalDir ?? "(none)"}')");

        // t_e6bccf5e: arming is a RETRY state, not a latch. If the cue map or the voice
        // registration fails here the runtime used to stay inert for the whole app session - no
        // fires, no clock line, nothing on disk - and only an app restart could re-arm it. Now
        // Step() retries every ArmRetrySec, so the runtime re-attaches on its own.
        TryArm();

        // The reactor (skipped in ManualStep so tests drive Step() deterministically). It runs
        // even while inert: that loop is what retries the arm AND what keeps weapons-clock.log
        // ticking, so "running but not attached" is visible instead of looking like "app closed".
        if (!_options.ManualStep) StartReactor();
    }

    /// <summary>
    /// t_e6bccf5e: one arm attempt, rate-limited by <see cref="WeaponsRuntimeOptions.ArmRetrySec"/>
    /// so a permanently bad cue map cannot spin the log. Returns true once armed; false with a
    /// durable, deduplicated reason while the runtime stays inert.
    /// </summary>
    private bool TryArm()
    {
        if (_stopped) return false;
        if (_map is not null) return true;

        var now = DateTime.UtcNow;
        var retry = _options.ArmRetrySec > 0 ? TimeSpan.FromSeconds(_options.ArmRetrySec) : TimeSpan.Zero;
        if (_lastArmAttemptUtc != DateTime.MinValue && now - _lastArmAttemptUtc < retry) return false;
        _lastArmAttemptUtc = now;

        // 1. Cue map first: unreadable => one clear line, stay inert, never crash the app.
        //    t_e6bccf5e: the path is resolved against the app base directory as well as the CWD, so
        //    "launched from a different working directory" can no longer disarm the whole runtime.
        var cueMapPath = ResolveResourcePath(_options.CueMapPath, "data/cue-map-20261219.json");
        _cueMapPath = cueMapPath;
        try
        {
            _map = CueMap.Load(cueMapPath);
        }
        catch (Exception e)
        {
            Refuse("cue map unreadable", $"cue map '{cueMapPath}' unreadable ({e.Message}) - weapon haptics off, retrying");
            return false;
        }

        // 1b. Voice profile table (W16): the inline config section wins, else the table file.
        //     Invalid or unreadable at startup logs once and runs the compiled defaults - the
        //     runtime still starts, it just doesn't know the operator's exact gains yet.
        _table = LoadTableAtStart();

        // 2. Register the map's voices through the catalog (the only seam; EffectEngine is
        //    untouched). W14 (t_435679a9): the mount binder rewrites a cue voice to the journal
        //    hardpoint's size (weapon_cannon_huge -> weapon_cannon_small), so every size variant
        //    of every cue voice must be installed or a bound small cannon would play nothing.
        //    W16 (t_037b47fe): the literal profile ids are a subset of those variants, so the
        //    same registration covers both the literal-gain and banded-compat paths.
        _installedVoiceIds = _map.Cues.Select(c => c.Voice)
            .SelectMany(v => WeaponVoiceCatalog.SizeVariants(v).Append(v))
            .Distinct(StringComparer.Ordinal).ToArray();
        try
        {
            WeaponVoiceCatalog.InstallLiteral(_engine, _installedVoiceIds, _table);
        }
        catch (Exception e)
        {
            Refuse("voice registration failed", $"voice registration failed ({e.Message}) - weapon haptics off, retrying");
            _map = null; // stay inert rather than fire voices that cannot resolve
            return false;
        }
        _voicesSig = VoiceSignature();

        // 3. Fit from the newest journal Loadout. A missing journal dir logs once and the
        //    guard trusts the map until a journal appears.
        // Start silent: a previous process killed mid-hold can leave a block engaged in the base.
        // Once per session, on the FIRST successful arm (a re-arm has no holds of its own).
        if (!_sweepDone && _sink is MozaHapticSink sweeper)
        {
            _sweepDone = true;
            try { sweeper.SilenceAll(_installedVoiceIds, 0); }
            catch (Exception e) { _log?.Invoke($"weapons: startup silence sweep failed ({e.Message})"); }
        }

        _fit = LoadFit(logMissing: _armCount == 0);
        if (_fit is not null)
            _log?.Invoke($"weapons: fit {_fit.Ship} \"{_fit.ShipName}\" {_fit.ShipIdent} - {_fit.Weapons.Count} hardpoints");
        RebuildRuntime();

        // 4. Tail watermark: live starts at the current end (never replay pre-bridge history);
        //    tests start at 0 to read a whole capture. t_e6bccf5e: the watermark is snapped to a
        //    LINE BOUNDARY, so attaching in the middle of the tap's in-flight write cannot latch
        //    the reader past a half-written line (that event would never be read at all), and a
        //    re-arm after an inert stretch resumes at the live end instead of replaying the
        //    events the tap recorded while this runtime was down.
        if (_options.StartAtTail) SnapTailToLineBoundary();
        _journalSig = JournalSignature();

        _armCount++;
        _offReason = null;
        _offCategory = null;
        EmitAttachVerdict();
        return true;
    }

    /// <summary>
    /// t_e6bccf5e: the durable attach verdict. One line, always written to weapons-runtime.log,
    /// naming every input that decides whether events can be consumed: the tap log it tails, the
    /// byte offset it starts from, the cue map and voice count it armed with, the journal fit, and
    /// the LIVE ring header (game pid / session / write index / heartbeat age). "Attached while
    /// consuming nothing" is therefore no longer a silent state - the next restart shows exactly
    /// which input was wrong.
    /// </summary>
    private void EmitAttachVerdict()
    {
        var tap = TapLog;
        var exists = false;
        long len = 0;
        try
        {
            var fi = new FileInfo(tap);
            exists = fi.Exists;
            if (exists) len = fi.Length;
        }
        catch (Exception) { /* the verdict must never break arming */ }

        _log?.Invoke(
            $"weapons: ATTACHED tap '{tap}' exists={exists} len={len} offset={_tapOffset} " +
            $"from={(_options.StartAtTail ? "tail" : "start")} " +
            $"cueMap '{_cueMapPath}' voices={_installedVoiceIds.Length} " +
            $"journal '{(JournalDir ?? "(none)")}' fit={(_fit?.Ship ?? "(none)")} " +
            $"ring={RingSnapshot()}");
    }

    /// <summary>
    /// t_e6bccf5e: the tap ring's live identity, as one token for the attach verdict. Reads the
    /// 64-byte header the tap publishes (never writes it) and checks the pid it names is alive, so
    /// a header left behind by a dead game process is reported as such instead of being trusted.
    /// </summary>
    private string RingSnapshot()
    {
        try
        {
            var bin = Path.Combine(Path.GetDirectoryName(TapLog) ?? ".", "tap.bin");
            var header = TapRingProbe.Read(bin);
            if (header.Status == TapRingHeaderStatus.Absent) return "absent";
            if (header.Status == TapRingHeaderStatus.Unreadable) return $"unreadable({header.Reason})";

            var buf = new byte[TapRingProbe.HeaderBytes];
            int got;
            using (var fs = new FileStream(bin, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.None))
                got = fs.Read(buf, 0, buf.Length);
            if (got < buf.Length) return "short-header";

            var pid = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(12));
            var session = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(16));
            var writeIndex = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(24));
            var age = header.HeartbeatUtc is null
                ? "never"
                : $"{(int)(DateTime.UtcNow - header.HeartbeatUtc.Value).TotalSeconds}s";
            return $"pid={pid}{(pid == 0 ? "(none)" : ProcessAlive(pid) ? "" : "(dead)")} " +
                   $"session={session} writeIndex={writeIndex} beat={age}";
        }
        catch (Exception e)
        {
            return $"unreadable({e.Message})";
        }
    }

    private static bool ProcessAlive(uint pid)
    {
        try
        {
            System.Diagnostics.Process.GetProcessById((int)pid);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// t_e6bccf5e: place the watermark at the end of the last COMPLETE line. An attach that lands
    /// mid-write used to set the offset past the partial line, so the remainder of that line could
    /// never be parsed: the event was silently dropped for good. Backing up to the last newline
    /// means the in-flight line is re-read once the writer completes it. Pre-bridge history before
    /// that point is still never replayed - only the one line being written right now can be.
    /// </summary>
    private void SnapTailToLineBoundary()
    {
        var path = TapLog;
        _tapOffset = 0;
        _tapStampUtc = default;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return;
            var len = fi.Length;
            _tapStampUtc = fi.LastWriteTimeUtc;
            _tapOffset = Math.Max(0, len);
            if (len == 0) return;

            const int window = 4096;
            var start = Math.Max(0, len - window);
            var buf = new byte[len - start];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(start, SeekOrigin.Begin);
                var got = fs.Read(buf, 0, buf.Length);
                if (got <= 0) return;
                if (got < buf.Length) Array.Resize(ref buf, got);
            }

            var lastNl = Array.LastIndexOf(buf, (byte)'\n');
            if (lastNl >= 0) _tapOffset = start + lastNl + 1;
            // No newline anywhere in the window: a single huge partial line is not worth
            // re-reading from the start of the file, so stay at the end.
        }
        catch (Exception) { _tapOffset = 0; }
    }

    /// <summary>
    /// Refuse to arm with one durable reason. Deduplicated: the same reason is written once per
    /// 5 minutes, so a retry loop cannot flood the file while the operator is still reading it.
    /// </summary>
    private void Refuse(string category, string reason)
    {
        _offReason = reason;
        _offCategory = category;
        var now = DateTime.UtcNow;
        if (_lastArmRefusalKey == reason && now - _lastArmRefusalLogUtc < TimeSpan.FromMinutes(5)) return;
        _lastArmRefusalKey = reason;
        _lastArmRefusalLogUtc = now;
        _log?.Invoke($"weapons: NOT ATTACHED - {reason}");
    }

    /// <summary>
    /// One drain pass: read every NEW complete line of the tap log and feed it through the
    /// pipeline, then check the journal for a fit change (ship swap / re-fit). In ManualStep
    /// mode the caller drives this; in live mode the reactor calls it on every wake.
    /// </summary>
    public void Step()
    {
        if (_stopped) return;

        // t_e6bccf5e: the heartbeat runs BEFORE the inert gate. weapons-clock.log is the witness
        // that the reactor is alive; it must tick even when the runtime is not armed, otherwise a
        // refused attach looks identical to an app that is not running.
        if (!_options.ManualStep) Heartbeat(TickNow());

        // An inert runtime re-attempts the arm here, so recovery needs no app restart.
        if (_map is null && !TryArm()) return;
        if (_scheduler is null || _weaponRuntime is null) return;

        DrainTap();
        CheckJournalChange();
        // Live only: in ManualStep the caller owns the clock (and the offline parity tests compare this
        // path against `simulate`, which has no wall clock to advance).
        if (!_options.ManualStep) IdleTick();

        // W16: hot reload of the voice profile table - a save swaps the table without a restart.
        CheckVoicesChange();
    }

    /// <summary>The tick the runtime would report right now (see <see cref="NowMs"/>).</summary>
    private long TickNow() => NowMs();

    /// <summary>
    /// Release what stopped being refreshed. The engine can only expire a held voice when it is asked,
    /// and until now it was only asked while other events arrived - so letting go of the beam left it
    /// running until the next shot of any weapon. The reactor calls this every ~100 ms on its own.
    /// </summary>
    private void IdleTick()
    {
        if (_weaponRuntime is null || _scheduler is null) return;
        var now = TickNow();

        Heartbeat(now);

        _scheduler.Tick(now);
        foreach (var hit in _weaponRuntime.ReleaseExpired(now))
        {
            var cmd = VoicePlan.Plan(hit);
            if (cmd is null) continue;
            _commandCount++;
            _scheduler.Submit(cmd.Value);
        }
    }

    /// <summary>
    /// t_e6bccf5e: the tick&lt;-&gt;wall-clock heartbeat, once a second. The tap only records game ticks,
    /// so a journal event (which has a real timestamp) could never be matched to a tap id - that is
    /// why "which id is the docking denied sound" could not be answered from the logs. One line a
    /// second makes it answerable. It is emitted from Step() BEFORE the inert gate, so a runtime
    /// that is alive but not attached still leaves its heartbeat on disk: a heartbeat with no
    /// fires is the signature of "running, not attached", which used to be invisible.
    /// </summary>
    private void Heartbeat(long now)
    {
        if ((DateTime.UtcNow - _lastClockLog).TotalSeconds < 1) return;
        _lastClockLog = DateTime.UtcNow;
        var line = $"clock tick={now} wall={DateTime.Now:HH:mm:ss.fff}\n";
        _log?.Invoke(line.TrimEnd());
        try
        {
            AppendRuntimeLog(_clockPath, line);
        }
        catch (Exception) { /* diagnostics must never kill the loop */ }
    }

    private void DrainTap()
    {
        var events = ReadNewEvents();
        if (events is null) return; // missing/unreadable tap log: logged once, keep waiting
        _consumedTotal += events.Count;
        foreach (var (e, line) in events) ProcessEvent(e, line);
        // W14 (t_435679a9): shots waiting for a possible layer pair are emitted at the end of the
        // drain, so a lone cannon shot never lags behind its own feed clunk (+3.8 s later).
        foreach (var hit in _weaponRuntime!.FlushCollapsed()) HandleHit(hit, _lastTickMs);
        TailStatus();
    }

    /// <summary>
    /// t_e6bccf5e: the "is this runtime actually consuming?" check. The tap's ring is the
    /// authoritative publication counter, so a ring index that grows while this runtime's consumed
    /// count does not is a DETACHED runtime - the one state the card calls the worst outcome,
    /// because it logs "attached" and plays nothing. Detectable and now detected, once, with the
    /// numbers that identify it. A 30 s status line also records offset vs length so a later
    /// restart can be compared against what this one had.
    /// </summary>
    private void TailStatus()
    {
        var now = DateTime.UtcNow;
        var cadence = _options.TailCheckSec > 0 ? TimeSpan.FromSeconds(_options.TailCheckSec) : TimeSpan.Zero;
        if (_lastTailCheck != DateTime.MinValue && now - _lastTailCheck < cadence) return;
        _lastTailCheck = now;

        long len = 0;
        try
        {
            var fi = new FileInfo(TapLog);
            if (fi.Exists) len = fi.Length;
        }
        catch (Exception) { /* diagnostics must never kill the loop */ }

        var ringIndex = RingWriteIndex();
        if (ringIndex is not null && _lastRingIndex != 0 && ringIndex > _lastRingIndex &&
            _consumedTotal == _lastRingConsumed)
        {
            if (++_ringStalled >= 2 && !_detachedLogged)
            {
                _detachedLogged = true;
                _log?.Invoke(
                    $"weapons: DETACHED - the tap published {ringIndex - _lastRingIndex} event(s) but this " +
                    $"runtime consumed 0 (tap offset={_tapOffset} len={len}) - tap.log and tap.bin may " +
                    $"belong to different installs, or the tail watermark is stale");
            }
        }
        else _ringStalled = 0;
        if (ringIndex is not null) _lastRingIndex = ringIndex.Value;
        _lastRingConsumed = _consumedTotal;

        if (_options.ManualStep) return;                  // the periodic status line is a live aid only
        if (now - _lastStatusLog < TimeSpan.FromSeconds(30)) return;
        _lastStatusLog = now;
        _log?.Invoke(
            $"weapons: tail offset={_tapOffset} len={len} consumed={_consumedTotal} tick={_lastTickMs} " +
            $"ring={(ringIndex is null ? "n/a" : ringIndex.Value.ToString())}");
    }

    /// <summary>
    /// t_e6bccf5e: the ring's published-event counter, or null when there is no ring to read.
    /// Read-only; never throws.
    /// </summary>
    private ulong? RingWriteIndex()
    {
        try
        {
            var bin = Path.Combine(Path.GetDirectoryName(TapLog) ?? ".", "tap.bin");
            var header = TapRingProbe.Read(bin);
            if (!header.IsOurProtocol) return null;
            var buf = new byte[32];
            using var fs = new FileStream(bin, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.None);
            if (fs.Read(buf, 0, buf.Length) < buf.Length) return null;
            return BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(24));
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Read the bytes appended since the watermark, advancing it over COMPLETE lines only so a
    /// partial trailing write is re-read when the writer finishes it. Returns null when the
    /// file is missing/unreadable (one clear log line, then keep polling for it to appear).
    /// Each entry carries the event AND the exact raw line it was parsed from, so the unmapped
    /// report can show the tap line without re-reading the log later (t_8f138f68 retention).
    /// </summary>
    private List<(TapEvent Event, string Line)>? ReadNewEvents()
    {
        var path = TapLog;
        if (!File.Exists(path))
        {
            LogOnce(ref _tapMissingLogged, $"weapons: tap log '{path}' not found - waiting for it to appear");
            return null;
        }
        try
        {
            var fi = new FileInfo(path);
            var len = fi.Length;
            var stamp = fi.LastWriteTimeUtc;

            // Nothing new only when BOTH the length is unchanged AND the file was not rewritten:
            // a replaced log of the same byte length is otherwise indistinguishable from a quiet
            // poll and its events would be silently skipped forever.
            if (len == _tapOffset && stamp == _tapStampUtc) return new List<(TapEvent, string)>();
            if (len < _tapOffset || (len == _tapOffset && stamp != _tapStampUtc))
                _tapOffset = 0; // truncated or rewritten in place: the file is a fresh session, read from its start
            _tapStampUtc = stamp;

            var bytes = new byte[len - _tapOffset];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(_tapOffset, SeekOrigin.Begin);
                int got = 0;
                while (got < bytes.Length)
                {
                    int n = fs.Read(bytes, got, bytes.Length - got);
                    if (n <= 0) break;
                    got += n;
                }
                if (got < bytes.Length) Array.Resize(ref bytes, got);
            }

            var text = Encoding.UTF8.GetString(bytes);
            int lastNl = text.LastIndexOf('\n');
            if (lastNl < 0) return new List<(TapEvent, string)>(); // only a partial line so far: wait
            var complete = text[..(lastNl + 1)];
            _tapOffset += Encoding.UTF8.GetByteCount(complete);

            var events = new List<(TapEvent, string)>();
            var lines = 0;
            foreach (var chunk in complete.Split('\n'))
            {
                var line = chunk.TrimEnd('\r');
                if (line.Length > 0) lines++;
                if (Replay.TryParseLine(line, out var ev)) events.Add((ev, line));
            }

            // t_e6bccf5e: complete lines that parse to NOTHING is the "attached, consuming nothing"
            // state (a tap writing a format this build does not understand). It used to advance the
            // watermark in silence; now it says so once, with a sample line, so the next field
            // report names the format instead of describing absent haptics.
            if (lines > 0 && events.Count == 0 && !_unparsableTailLogged)
            {
                _unparsableTailLogged = true;
                var sample = complete.TrimEnd('\n').TrimEnd('\r');
                if (sample.Length > 160) sample = sample[..160] + "...";
                _log?.Invoke($"weapons: tail has {lines} complete line(s) that parse to no tap event " +
                             $"(offset={_tapOffset - Encoding.UTF8.GetByteCount(complete)} len={len}) " +
                             $"sample '{sample}' - is this tap.log from another build?");
            }
            return events;
        }
        catch (Exception e)
        {
            LogOnce(ref _tapMissingLogged, $"weapons: tap log '{path}' unreadable ({e.Message}) - waiting for it to appear");
            return null;
        }
    }

    /// <summary>
    /// The exact per-event pipeline the CLI `simulate` uses, so the live and offline paths
    /// produce identical traffic: scheduler.Tick first, refreshes forwarded without restart,
    /// only planned commands submitted. The raw tap line rides along so an unmapped event
    /// is captured with the line that produced it (t_8f138f68).
    /// </summary>
    private void ProcessEvent(TapEvent e, string rawLine)
    {
        _lastTickMs = e.TickMs;
        _lastEventWall = DateTime.UtcNow;
        _scheduler!.Tick(e.TickMs);
        foreach (var hit in _weaponRuntime!.Process(e))
        {
            // Record the unmapped sighting at the point the engine reports it: first sighting pins
            // the wall clock + raw line, every later one only folds into the count.
            if (hit.Disposition == "unmapped") RecordUnmapped(e.EventId, "", rawLine, DateTime.UtcNow);
            HandleHit(hit, e.TickMs, rawLine);
        }

        // The shot collapser can HOLD a lone shot until the drain-end flush (it is waiting to see
        // whether a layer pair follows), and the flush has no tap line any more. Keep the line for
        // exactly the ids whose family has no measured envelope - a tiny, bounded set - so their
        // unmapped-report row still shows the raw tap line that produced it (t_6da02fdb item 4).
        if (_weaponRuntime!.Engine.TryGetCue(e.EventId, out var seen) && !VoicePlan.IsMapped(seen.Family))
            _unattributedRawLine[e.EventId] = rawLine;
    }

    /// <summary>True for a real fire whose family <see cref="VoicePlan"/> has no measured envelope for.</summary>
    private static bool IsUnattributed(WeaponHit hit)
        => hit.Disposition == "fired" && !VoicePlan.IsMapped(hit.Family);

    /// <summary>
    /// Report one unattributed shot: it joins the unmapped report under its event id WITH the family
    /// named (so the panel can say which row is missing), and the session log gets ONE clear line —
    /// never one per shot. Nothing is played: an invented envelope feels identical to a measured one
    /// at the stick, which is exactly the failure the map's evidence rule exists to prevent.
    /// </summary>
    private void ReportUnattributed(WeaponHit hit, string rawLine)
    {
        _unattributedUnmapped++;
        RecordUnmapped(hit.EventId, hit.Family, rawLine, DateTime.UtcNow);
        LogOnce(ref _noRecipeLogged,
            $"weapons: no measured envelope for family '{hit.Family}' (id {hit.EventId}) - " +
            "reported unmapped, nothing fired");
    }

    /// <summary>
    /// Dedupe one unmapped sighting into the report by event id: a new id becomes a row with its
    /// first-seen clock and the exact raw tap line; a repeat id only bumps occurrence count and
    /// last-seen — it never creates a second row. An id the map never named carries no family (the
    /// UI reads it as "(unknown)"); an id whose FAMILY has no measured envelope does, so the
    /// operator can see which row of the map is missing.
    ///
    /// The report is BOUNDED (<see cref="UnmappedReportLog.Capacity"/> rows, oldest first-seen
    /// evicted first) and locks internally, so this is safe against a concurrent UI snapshot
    /// (t_3ea650e5), while the family survives a repeat sighting (t_6da02fdb).
    /// </summary>
    private void RecordUnmapped(uint id, string family, string rawLine, DateTime seenUtc)
        => _unmapped.Record(id, family, rawLine, seenUtc);

    /// <summary>The shared per-hit pipeline (live events and drain-end collapsed flushes).</summary>
    private void HandleHit(WeaponHit hit, long atMs, string rawLine = "")
    {
        // Fired-voice trail: which tap id produced which voice, with a real clock. Without this, a
        // haptic felt at a known moment (a docking denial, say) cannot be traced back to its id.
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EDMozaTap");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "weapons-fires.log"),
                $"{DateTime.Now:HH:mm:ss.fff} id={hit.EventId} voice={hit.Voice} disp={hit.Disposition} tick={atMs}\n");
        }
        catch (Exception) { /* diagnostics must never kill the loop */ }

        var scheduler = _scheduler!;
        if (hit.Disposition == "refreshed")
        {
            scheduler.Refresh(hit.Voice, atMs);
            // Held voices must vary as they refresh (the beam alternates its two emitters).
            if (_sink is MozaHapticSink moza) moza.RefreshContinuous(hit.Voice, atMs);
            return;
        }
        var cmd = VoicePlan.Plan(hit);
        if (cmd is null)
        {
            // A FIRED hit whose family has no measured envelope is unattributed, not silent
            // (t_6da02fdb item 4): it joins the unmapped report under its id WITH the family named,
            // and nothing is played. An invented "default impulse" feels identical to a measured
            // envelope at the stick, which is the failure the map's evidence rule exists to prevent.
            if (IsUnattributed(hit))
                ReportUnattributed(hit, rawLine.Length > 0
                    ? rawLine
                    : _unattributedRawLine.GetValueOrDefault(hit.EventId, ""));
            return;
        }
        _commandCount++;
        _lastEventUtc = DateTime.UtcNow;   // W15: staleness clock for the panel snapshot
        scheduler.Submit(cmd.Value);
    }

    /// <summary>
    /// Ship-change detection: when the newest journal file's identity changes (new file, size,
    /// or write time), reload the fit from the newest Loadout. A different hull or a re-fit
    /// stops everything the previous fit was driving and rebuilds the gate — the old hull's
    /// weapons never keep firing after a mid-session ship swap.
    /// </summary>
    private void CheckJournalChange()
    {
        var sig = JournalSignature();
        if (sig == _journalSig) return;
        _journalSig = sig;

        var fit = LoadFit(logMissing: false);
        if (SameFit(fit, _fit)) return;

        _log?.Invoke($"weapons: fit changed {_fit?.Ship ?? "(none)"} -> {fit?.Ship ?? "(none)"} - previous hull's weapons stopped");
        _fit = fit;
        try { _scheduler?.Flush(_lastTickMs); }
        catch (Exception) { /* flushing must never kill the loop */ }
        RebuildRuntime();
    }

    private string? JournalSignature()
    {
        var dir = JournalDir;
        if (dir is null || !Directory.Exists(dir)) return null;
        try
        {
            var newest = Directory.EnumerateFiles(dir, "Journal*.log")
                .Where(p => File.Exists(p))
                .OrderByDescending(p => new FileInfo(p).LastWriteTimeUtc)
                .ThenByDescending(p => p, StringComparer.Ordinal)
                .FirstOrDefault();
            if (newest is null) return null;
            var fi = new FileInfo(newest);
            return $"{newest}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception) { return null; }
    }

    private JournalFit? LoadFit(bool logMissing)
    {
        var dir = JournalDir;
        if (dir is null || !Directory.Exists(dir))
        {
            if (logMissing) LogOnce(ref _journalMissingLogged,
                $"weapons: journal dir '{dir ?? "(none)"}' not found - running without a fit (cue map trusted)");
            return null;
        }
        try { return JournalFit.LoadLatest(dir); }
        catch (Exception e)
        {
            if (logMissing) _log?.Invoke($"weapons: journal Loadout unreadable ({e.Message}) - running without a fit");
            return null;
        }
    }

    private void RebuildRuntime()
    {
        // The gain resolver reads the live _table field, so a hot-reload that swaps the table
        // changes the next fired command's gain without rebuilding the engine.
        _weaponRuntime = new WeaponRuntime(_map!, _fit,
            new WeaponEngine.Options { ProfileGain = (family, size) => _table.Resolve(family, size)?.Gain },
            _log, _refusals);
        _scheduler = new HapticScheduler(_sink);
        _lastTickMs = 0;
    }

    private static bool SameFit(JournalFit? a, JournalFit? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return a.Ship == b.Ship && a.ShipIdent == b.ShipIdent && a.Timestamp == b.Timestamp;
    }

    /// <summary>
    /// Re-register the weapon voices on the shared engine. The GUI re-applies the config
    /// (SetVoices) on every live edit, which would otherwise drop the weapon set mid-session;
    /// the wiring calls this right after ApplyConfig.
    /// </summary>
    public void ReinstallVoices()
    {
        if (_stopped || _map is null || _installedVoiceIds.Length == 0) return;
        try { WeaponVoiceCatalog.InstallLiteral(_engine, _installedVoiceIds, _table); }
        catch (Exception e) { _log?.Invoke($"weapons: voice re-registration failed ({e.Message})"); }
    }

    // ---- W16 (t_037b47fe): voice profile table load + hot reload --------------------------------

    /// <summary>Startup table: inline config section wins, else the table file. Never throws.</summary>
    private VoiceProfileTable LoadTableAtStart()
    {
        if (!string.IsNullOrWhiteSpace(_options.TableJson))
        {
            var inline = VoiceProfileTable.FromConfig(_options.TableJson);
            if (inline.IsValid) return inline;
            _log?.Invoke($"weapons: inline voices invalid - using the table file/compiled defaults ({inline.Error})");
        }

        var t = ReadTableFile();
        if (t is not null && t.IsValid) return t;
        return VoiceProfileTable.FromProfiles(Array.Empty<VoiceProfile>()); // compiled defaults
    }

    /// <summary>Read + validate the table file. Null only on a hard read failure (keep the old table).</summary>
    private VoiceProfileTable? ReadTableFile()
    {
        if (string.IsNullOrWhiteSpace(_tablePath))
            return VoiceProfileTable.FromProfiles(Array.Empty<VoiceProfile>());
        try
        {
            if (!File.Exists(_tablePath))
            {
                LogOnce(ref _voicesUnreadableLogged,
                    $"weapons: voices table '{_tablePath}' not found - running compiled defaults");
                return VoiceProfileTable.FromProfiles(Array.Empty<VoiceProfile>());
            }
            return VoiceProfileTable.FromConfig(File.ReadAllText(_tablePath));
        }
        catch (Exception e)
        {
            LogOnce(ref _voicesUnreadableLogged,
                $"weapons: voices table '{_tablePath}' unreadable ({e.Message}) - keeping previous table");
            return null;
        }
    }

    /// <summary>
    /// Hot reload: re-read the table file. When the new table is valid it is swapped in and the
    /// literal voices re-registered so the next shot feels it; an invalid table keeps the previous
    /// one running and logs the reason. Returns the accepted table, or null when unreadable/invalid.
    /// </summary>
    public VoiceProfileTable? ReloadVoices()
    {
        if (_stopped || _map is null) return null;
        var t = ReadTableFile();
        if (t is null) return null;                       // unreadable: keep everything, log once
        if (!t.IsValid)
        {
            _log?.Invoke($"weapons: voices change rejected - keeping previous table ({t.Error})");
            return null;
        }

        var changed = DiscoverChanged(_table, t);
        _table = t;
        _voicesUnreadableLogged = false;
        try { WeaponVoiceCatalog.InstallLiteral(_engine, _installedVoiceIds, _table); }
        catch (Exception e) { _log?.Invoke($"weapons: voice re-registration failed ({e.Message})"); }
        _log?.Invoke(changed.Length == 0
            ? "weapons: voices hot-reloaded (accepted; no profile fields changed)"
            : $"weapons: voices hot-reloaded - {changed}");
        return t;
    }

    /// <summary>
    /// Apply a table directly (the GUI path: it owns config.json and calls this after ApplyConfig,
    /// exactly as it already calls <see cref="ReinstallVoices"/>). Same validate-then-swap contract.
    /// </summary>
    public VoiceProfileTable? ApplyVoices(VoiceProfileTable? table)
    {
        if (_stopped || _map is null) return null;
        if (table is null || !table.IsValid)
        {
            if (table is not null) _log?.Invoke($"weapons: voices rejected - keeping previous table ({table.Error})");
            return null;
        }
        var changed = DiscoverChanged(_table, table);
        _table = table;
        try { WeaponVoiceCatalog.InstallLiteral(_engine, _installedVoiceIds, _table); }
        catch (Exception e) { _log?.Invoke($"weapons: voice re-registration failed ({e.Message})"); }
        if (changed.Length > 0) _log?.Invoke($"weapons: voices applied - {changed}");
        return table;
    }

    /// <summary>Re-read the table file when its (path, length, mtime) identity changes.</summary>
    private void CheckVoicesChange()
    {
        if (_stopped || _map is null || string.IsNullOrWhiteSpace(_tablePath)) return;
        var sig = VoiceSignature();
        if (sig is null) return;                    // missing/unreadable now: retry next poll, stay quiet
        if (sig == _voicesSig) return;
        _voicesSig = sig;
        ReloadVoices();
    }

    private string? VoiceSignature()
    {
        try
        {
            if (!File.Exists(_tablePath)) return null;
            var fi = new FileInfo(_tablePath);
            return $"{_tablePath}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception) { return null; }
    }

    /// <summary>One compact line naming the entries whose profile changed (added or gain edited).</summary>
    private static string DiscoverChanged(VoiceProfileTable old, VoiceProfileTable newTable)
    {
        var lines = new List<string>();
        foreach (var p in newTable.Entries)
        {
            var before = old.Entries.FirstOrDefault(o => o.Family == p.Family && o.Size == p.Size);
            if (before is null) lines.Add($"{p.Key} added (gain {p.Gain:0.000})");
            else if (before.Gain != p.Gain) lines.Add($"{p.Key} gain {before.Gain:0.000}->{p.Gain:0.000}");
        }
        return string.Join(", ", lines);
    }

    /// <summary>Resolve the table file path (env-expanded override or the shipped default).</summary>
    public static string ResolveTablePath(string? overridePath)
    {
        // t_e6bccf5e: same CWD-independent resolution as the cue map - a voices table that only
        // resolves from one working directory is the same silent-disarm trap.
        return ResolveResourcePath(overridePath, "data/weapons-voices.json");
    }

    /// <summary>
    /// Stop the loop and release anything still running: cancel the reactor, drop the watcher,
    /// then flush the scheduler so the base is left silent. Safe to call twice and on an inert
    /// runtime; never throws.
    /// </summary>
    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;

        _cts?.Cancel();
        if (_watcher is not null)
        {
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
            }
            catch (Exception) { /* disposal must not throw on shutdown */ }
            _watcher = null;
        }
        _wake?.Set();
        var task = _reactorTask;
        _reactorTask = null;
        if (task is not null)
        {
            try { task.Wait(); }
            catch (Exception) { /* the reactor is self-contained */ }
        }
        _cts?.Dispose();
        _cts = null;
        _wake?.Dispose();
        _wake = null;

        try { _scheduler?.Flush(_lastTickMs); }
        catch (Exception) { /* flushing must never throw on shutdown */ }
        _log?.Invoke("weapons: runtime stopped");
    }

    public void Dispose() => Stop();

    private void StartReactor()
    {
        _cts = new CancellationTokenSource();
        _wake = new AutoResetEvent(false);

        // Watch only the tap log's directory for the tap file itself. If the directory does not
        // exist yet (or the watcher fails to arm), the fixed fallback poll still drains.
        var dir = Path.GetDirectoryName(TapLog);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            try
            {
                _watcher = new FileSystemWatcher(dir)
                {
                    Filter = Path.GetFileName(TapLog),
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    EnableRaisingEvents = true,
                };
                _watcher.Changed += OnFsEvent;
                _watcher.Created += OnFsEvent;
                _watcher.Renamed += OnFsRenamed;
                _watcher.Error += (_, _) => { }; // watcher loss is covered by the fallback poll
            }
            catch (Exception) { /* fallback poll still drains */ }
        }

        _reactorTask = Task.Run(() => Reactor(_cts.Token));
    }

    private void Reactor(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            // 10 ms ceiling: the watcher wake handles the fast path, but a shot that lands between
            // wakes must not wait a whole poll interval - that lag is what the operator hears as "almost
            // in sync". The idle tick also needs to run often enough to stop a held voice promptly.
            _wake?.WaitOne(TimeSpan.FromSeconds(System.Math.Min(_fallbackPoll, 0.01)));
            if (token.IsCancellationRequested) break;
            try { Step(); }
            catch (Exception) { /* keep the reactor alive */ }
        }
    }

    private void OnFsEvent(object _, FileSystemEventArgs e) => _wake?.Set();
    private void OnFsRenamed(object _, RenamedEventArgs e) => _wake?.Set();

    private void LogOnce(ref bool latched, string line)
    {
        if (latched) return;
        latched = true;
        _log?.Invoke(line);
    }

    /// <summary>
    /// Tap log resolution: explicit override (env-expanded), then EDMOZA_TAP_LOG, then the
    /// platform default %LOCALAPPDATA%\EDMozaTap\tap.log.
    /// </summary>
    public static string ResolveTapLog(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Environment.ExpandEnvironmentVariables(overridePath);
        var env = Environment.GetEnvironmentVariable("EDMOZA_TAP_LOG");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(local))
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) return Path.Combine("EDMozaTap", "tap.log");
        return Path.Combine(local, "EDMozaTap", "tap.log");
    }

    /// <summary>
    /// t_e6bccf5e: where a diagnostics file goes. Explicit override wins (tests point this at a
    /// sandbox); otherwise it sits beside the tap log in %LOCALAPPDATA%\EDMozaTap - the same folder
    /// the operator already reads, so a failed attach is found without hunting.
    /// </summary>
    public static string ResolveDiagnosticsPath(string? overridePath, string fileName)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Environment.ExpandEnvironmentVariables(overridePath);
        // Tests (and an operator running two installs) can redirect every diagnostics file.
        var dir = Environment.GetEnvironmentVariable("EDMOZA_WEAPONS_LOG_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            var tap = ResolveTapLog(null);
            dir = Path.GetDirectoryName(tap);
        }
        if (string.IsNullOrWhiteSpace(dir)) dir = ".";
        return Path.Combine(dir, fileName);
    }

    /// <summary>
    /// t_e6bccf5e: append one line to a diagnostics file. Bounded (rotates to <c>.1</c> at 1 MB) and
    /// never throws - a log write may never break the reactor. Public so the GUI can record its own
    /// arm decisions ("weapons disabled by config") in the same file the runtime uses.
    /// </summary>
    public static void AppendRuntimeLog(string path, string line)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            if (line.Length > 0 && line[^1] != '\n') line += "\n";
            var fi = new FileInfo(path);
            if (fi.Exists && fi.Length > 1_048_576)
            {
                var rotated = path + ".1";
                try { File.Copy(path, rotated, overwrite: true); } catch (Exception) { }
                try { File.WriteAllText(path, ""); } catch (Exception) { }
            }
            File.AppendAllText(path, line);
        }
        catch (Exception) { /* diagnostics must never throw */ }
    }

    /// <summary>
    /// t_e6bccf5e: resolve a config-supplied resource (cue map, voices table) so the runtime arms
    /// the same way whatever directory the app was launched from. A RELATIVE path used to be read
    /// against the process CWD only (<see cref="File.ReadAllText(string)"/> semantics), so a launch
    /// route with a different working directory disarmed the whole runtime - silently, because the
    /// reason only ever reached the in-memory UI log. Order: the path as given (CWD), then the app
    /// base directory, then up to 10 parent directories of the base directory, then the shipped
    /// default. The first candidate that EXISTS wins; else the CWD-relative path is returned so the
    /// failure message names what was actually tried.
    /// </summary>
    public static string ResolveResourcePath(string? configured, string shippedDefault)
    {
        var raw = string.IsNullOrWhiteSpace(configured) ? shippedDefault : configured;
        raw = Environment.ExpandEnvironmentVariables(raw);
        if (raw.Length == 0) return raw;
        if (Path.IsPathRooted(raw))
        {
            if (File.Exists(raw)) return raw;
            var rootedDefault = Path.Combine(AppContext.BaseDirectory, shippedDefault);
            return File.Exists(rootedDefault) ? rootedDefault : raw;
        }

        if (File.Exists(raw)) return raw;

        var candidates = new List<string>();
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var hop = 0; hop < 10 && dir is not null; hop++)
            {
                candidates.Add(Path.Combine(dir.FullName, raw));
                dir = dir.Parent;
            }
        }
        catch (Exception) { /* fall through to the CWD-relative path */ }

        foreach (var candidate in candidates)
            if (File.Exists(candidate)) return candidate;

        // No fallback to the shipped default for an EXPLICIT path: substituting a different cue map
        // than the operator configured would fire the wrong voices. Return what was asked for so
        // the refusal message names it.
        return raw;
    }

    /// <summary>
    /// Journal dir resolution, reusing the repo's conventions: explicit override (env-expanded),
    /// then EDMOZA_JOURNAL_DIR (the weapons CLI's variable), then the live bridge's
    /// EDMOZA_TELEMETRY_DIR / platform default.
    /// </summary>
    public static string? ResolveJournalDir(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Environment.ExpandEnvironmentVariables(overridePath);
        var journal = Environment.GetEnvironmentVariable("EDMOZA_JOURNAL_DIR");
        if (!string.IsNullOrWhiteSpace(journal)) return journal;
        return LiveBridge.ResolveTelemetryDir(null);
    }
}
