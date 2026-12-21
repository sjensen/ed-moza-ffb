// t_43f966d9: the LIVE runtime's Diagnostics report (the other half of the Diagnostics weapons
// block). Kept in its own file as a partial of WeaponsRuntime so the (concurrently edited)
// WeaponsRuntime.cs only needs to be declared `partial` — nothing in it is rewritten.
//
// Every value here is what THIS runtime observed: the cue map it loaded, the game build it probed
// from the newest journal Fileheader, the fit it loaded (or the reason it has none), the tap ring
// header it read (t_9f673a05) and the tap log it tails. Nothing is defaulted into looking healthy.

using System.IO;
using EdMoza.Harness.Telemetry;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Weapons;

public sealed partial class WeaponsRuntime
{
    /// <summary>How long a probed game build is reused before the journal is re-read.</summary>
    private static readonly TimeSpan GameBuildProbeTtl = TimeSpan.FromSeconds(10);

    private string? _gameBuild;
    private bool _gameBuildProbed;
    private DateTime _gameBuildProbedUtc = DateTime.MinValue;

    /// <summary>
    /// The tap ring file that carries the live heartbeat. The tap writes it NEXT TO the tap log it
    /// also writes (%LOCALAPPDATA%\EDMozaTap\{tap.log,tap.bin}), so it is derived from the (already
    /// resolved, env-expanded) tap log path — an operator who relocated the tap log relocates the
    /// ring with it. EDMOZA_TAP_RING overrides the derivation explicitly.
    /// </summary>
    public string TapRingPath => ResolveTapRing(TapLog);

    /// <summary>The ring path for a given tap log path (see <see cref="TapRingPath"/>).</summary>
    public static string ResolveTapRing(string tapLogPath)
    {
        var env = Environment.GetEnvironmentVariable("EDMOZA_TAP_RING");
        if (!string.IsNullOrWhiteSpace(env)) return Environment.ExpandEnvironmentVariables(env);
        var dir = string.IsNullOrWhiteSpace(tapLogPath) ? null : Path.GetDirectoryName(tapLogPath);
        return string.IsNullOrWhiteSpace(dir) ? "tap.bin" : Path.Combine(dir, "tap.bin");
    }

    /// <summary>The cue map's own version tag (empty when no map loaded — never a constant).</summary>
    public string CueMapVersion => _map?.GameVersion ?? "";

    /// <summary>
    /// The LIVE game build, probed from the newest journal's Fileheader (the same W13 source the
    /// offset picker uses). Null when no journal is readable — reported as not-reported, not guessed.
    /// </summary>
    public string? GameBuild
    {
        get
        {
            var now = DateTime.UtcNow;
            if (_gameBuildProbed && now - _gameBuildProbedUtc < GameBuildProbeTtl) return _gameBuild;
            _gameBuildProbed = true;
            _gameBuildProbedUtc = now;
            try { _gameBuild = GameVersionProbe.FromNewestJournal(JournalDir); }
            catch (Exception) { _gameBuild = null; }
            return _gameBuild;
        }
    }

    /// <summary>
    /// The journal-fit verdict THIS runtime reached. The UI displays it verbatim; it never re-reads
    /// the journals itself.
    /// </summary>
    public JournalFitVerdict CurrentFitVerdict()
    {
        if (_map is null)
            return JournalFitVerdict.NotReported("weapons runtime inert (cue map unreadable) - no fit evaluated");
        // t_9f673a05: a fit the runtime DID load is reported even when the weapon runtime object is
        // not up (e.g. after Stop, or between a hot reload) — it is an observed fact either way.
        if (_fit is not null)
            return JournalFitVerdict.FromFit(_fit);
        if (_weaponRuntime is null)
            return JournalFitVerdict.NotReported("weapons runtime has not evaluated a fit yet");

        var dir = JournalDir;
        if (dir is null || !Directory.Exists(dir))
            return JournalFitVerdict.NoJournalDirectory(
                $"journal directory '{dir ?? "(none)"}' not found - cue map trusted as-is");
        return JournalFitVerdict.NoLoadout($"no Loadout event under '{dir}' - cue map trusted as-is");
    }

    /// <summary>
    /// The whole Diagnostics weapons block, sourced from this runtime. Never throws; safe to call
    /// every refresh tick, before Start and after Stop.
    /// </summary>
    public WeaponsDiagnosticsReport Diagnostics(DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var note = _map is null
            ? "weapons runtime inert: cue map unreadable"
            : _stopped
                ? "weapons runtime stopped (last observed values shown)"
                : "weapons runtime running";

        return new WeaponsDiagnosticsReport(
            RuntimeReported: _map is not null,
            RuntimeNote: note,
            Tap: TapStateReadout.Read(CollectTapStateFacts(now), now),
            CueMap: CueMapBuildCheck.Compare(CueMapVersion, GameBuild),
            Fit: CurrentFitVerdict())
        {
            // W18 (t_4e2c3eaa): the stop-all control's own record (never pressed / which voices the
            // last press released / whether FfbControl(StopAll) actually reached the base).
            StopAll = StopAllReport(),
        };
    }

    /// <summary>
    /// Gather the tap facts this runtime can actually observe. The INSTALL STATE and the HEARTBEAT
    /// come from the live ring header (t_9f673a05) — the only honest source; the tap log's presence
    /// and last write are added as supporting evidence, never as a substitute for the state.
    /// One read-only peek per Diagnostics call: the header is 64 bytes and the panel refreshes at
    /// 500 ms, so no cache is needed (and none can go stale).
    /// </summary>
    private TapStateFacts CollectTapStateFacts(DateTime nowUtc)
    {
        var facts = TapRingProbe.ToFacts(TapRingProbe.Read(TapRingPath), nowUtc);

        bool? present = null;
        DateTime? lastWrite = null;
        try
        {
            var path = TapLog;
            if (File.Exists(path))
            {
                present = true;
                lastWrite = File.GetLastWriteTimeUtc(path);
            }
            else
            {
                present = false;
            }
        }
        catch (Exception) { /* unreadable path: leave both unobserved */ }

        return facts with { TapLogPresent = present, TapLogLastWriteUtc = lastWrite };
    }
}
