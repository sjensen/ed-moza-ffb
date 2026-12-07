// t_db04bb99 — HARDENING: absorb the exit-to-menu / game-close journal burst.
//
// OPERATOR (Scott, 2026-09-29): closing ED down or exiting to the main menu
// writes a FLURRY of journal entries at once. These are session-teardown
// artifacts, NOT live state transitions — the reader must not act on them
// (no spurious FFB, no errant mode flips, no bogus samples). The canonical
// session-end marker is the "Shutdown" event; everything after it in the same
// teardown is absorbed, and processing resumes only at the next session
// boundary — the "Fileheader" that opens a new journal file, or a "LoadGame"
// that loads into a new session (exit-to-menu without a full restart).
//
// The guard is deliberately a tiny, PURE state machine so it is deterministically
// testable and single-sourced: LiveBridge consults it once per journal event and
// skips the cause-log / tracker-mutation / FFB paths entirely for an absorbed
// event, so the burst never reaches VehicleModeTracker, AtmosphereStateTracker,
// or EffectEngine.
//
// NOTE on Stop->Start: each LiveBridge owns a FRESH guard (HarnessHost builds a
// new bridge per StartLive). If the harness were restarted in the tiny window
// between the game's Shutdown being written and its trailing burst being drained,
// a fresh guard would not know it is mid-burst. That corner is not operator-
// observed (the harness is normally left running while the game closes) and the
// resume watermark already sits past the burst once it drains; the primary,
// observed case — the harness holding a live tail while ED closes — is fully
// covered.

using System;

namespace EdMoza.Harness.Telemetry;

/// <summary>
/// Decides which journal events belong to the exit-to-menu / game-close teardown
/// burst and must be ABSORBED (never logged, never applied to state trackers,
/// never fired as FFB). Suppression arms on "Shutdown" and clears only at the
/// next session-start marker ("Fileheader" / "LoadGame").
/// </summary>
public sealed class SessionBoundarySuppressor
{
    /// <summary>
    /// Journal events that BEGIN a fresh session. Seeing one ends the teardown
    /// burst: processing resumes and the event itself is delivered (it is live —
    /// a new journal file's Fileheader, or a LoadGame that reloads a save).
    /// </summary>
    private static readonly IReadOnlySet<string> SessionStartMarkers = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase)
    {
        "Fileheader",
        "LoadGame",
    };

    private bool _suppressed;

    /// <summary>
    /// True once a "Shutdown" has been observed and no new session marker has
    /// yet resumed live processing — i.e. the teardown burst is assumed still
    /// in flight.
    /// </summary>
    public bool IsSuppressing
    {
        get { return _suppressed; }
    }

    /// <summary>
    /// t_f255ee6e: mark the boundary where a bridge finishes draining its pre-start
    /// JOURNAL HISTORY and becomes a live tail. Any "Shutdown" resident in that
    /// history is a stale teardown from a prior session, NOT an in-flight burst the
    /// bridge is observing — it must not leave suppression armed, or every live
    /// journal event that follows (StartJump/SupercruiseEntry) would be swallowed
    /// until a new Fileheader/LoadGame, while Status-flag events (which bypass the
    /// suppressor) kept firing. Clearing to the not-teardowning baseline here means
    /// only a Shutdown the bridge observes WHILE live (a later Step) arms suppression.
    /// </summary>
    public void StartLiveBaseline()
    {
        _suppressed = false;
    }

    /// <summary>
    /// Decide whether a journal event must be absorbed as part of the teardown
    /// burst. Returns true (absorb, do not act) for the "Shutdown" that ends a
    /// session and every trailing teardown event, until a new-session marker
    /// (Fileheader / LoadGame) arrives — which ends suppression and is itself
    /// delivered as a live event (returns false). A null/empty event carries no
    /// signal and simply preserves the current suppression state.
    /// </summary>
    public bool Absorb(string? eventName)
    {
        if (eventName is null || eventName.Length == 0)
            return _suppressed;   // no signal -> keep current state

        if (!_suppressed)
        {
            if (string.Equals(eventName, "Shutdown", StringComparison.OrdinalIgnoreCase))
            {
                // Session teardown begins: absorb the Shutdown and everything
                // that follows until the game starts a new session.
                _suppressed = true;
                return true;
            }
            return false;   // normal live event
        }

        // Absorbing the teardown burst: only a new-session marker ends it.
        if (SessionStartMarkers.Contains(eventName))
        {
            _suppressed = false;   // new session: resume live processing
            return false;          // this marker IS live (starts the new session)
        }
        return true;   // still teardown noise
    }
}