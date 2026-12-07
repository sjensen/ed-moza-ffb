// Transient-overflow suppressor for the live motion surface (t_16559c14).
//
// Observation (operator, live SRV test 2026-09-27, t_033d19d9 #16): during an
// EXTREME maneuver (e.g. an SRV rolling over at high rate) a channel's transient
// value can momentarily exceed the representable range and read non-finite
// (NaN, or a float overflowed to +/-Inf) — OR read a huge-but-finite value that
// blows past the sanity bound. The nuisance is not the maneuver; it is that the
// implausible read is a REJECTION-AS-NaN, so the tick records NO value and the raw
// surface can present a NaN/"no value" (and, conditioned up, a huge-but-finite read
// would have ramped toward a full-force FFB spike).
//
// That is distinct from the two LEGITIMATE NaN states the read layer must keep:
//   #2  supercruise        — a channel that is structurally unavailable (e.g.
//                            Speed has no meaning in supercruise) stays NaN.
//   #11 no-session         — no game-world structure exists yet (main menu), so
//                            the chain deref collapses: resolvedAddr == 0.
//
// Discriminator: an extreme-maneuver transient only makes sense on a LIVE, anchored
// struct (resolvedAddr > 0) that has been reading SANE values recently. The guard
// therefore:
//   * records the last sane (finite, in-domain) value per channel as a baseline;
//   * on an implausible read of an ANCHORED channel that HAS a baseline, suppresses
//     the spike with a CLEAN HOLD of that last sane value for a short window — a brief
//     rollover transient never leaks as a NaN/Inf/huge spike, and never fabricates
//     (it holds a REAL prior value, per the read layer's never-fabricate rule);
//   * after the hold window (a genuinely persistent bad read / legit supercruise /
//     no-session) falls back to the LEGITIMATE no-signal NaN — the window is what
//     distinguishes a fleeting transient from a genuine, persistent NaN state; and
//   * dead chains (resolvedAddr <= 0) are handled immediately as no-signal — a
//     reachable-pointer failure is structural, never a maneuver transient, and it
//     does NOT consume any of a channel's transient-suppression budget.
//
// A struct that has never read sane (constant garbage/NaN from attach) never gets a
// baseline, so it reads no-signal every tick — the existing quiet-garbage protection
// (t_3ff243e9 etc.) is unchanged.

using System.Collections.Generic;

namespace EdMoza.Memory.Reading;

/// <summary>
/// Per-channel debounce that converts a brief implausible read (overflow NaN/Inf, or an
/// extreme-but-real value beyond the sanity bound) on an anchored, previously-sane channel
/// into a CLEAN HOLD of the last sane value, falling back to no-signal once the hold window
/// exhausts or the channel was never sane. Single-threaded; the live sampling loop owns it.
/// </summary>
public sealed class TransientOverflowGuard
{
    /// <summary>
    /// Consecutive implausible ticks an anchored, previously-sane channel may be suppressed
    /// to a clean hold before we fall back to legitimate no-signal. At the live sample rate
    /// this is a fraction of a second — long enough to absorb a brief extreme-maneuver spike,
    /// short enough that a genuinely dead or supercruise channel (which never re-sanes)
    /// returns to NaN promptly.
    /// </summary>
    public const int HoldTicks = 4;

    private readonly Dictionary<string, double> _lastSane = new();
    private readonly Dictionary<string, int> _badRun = new();

    /// <summary>
    /// Feed one field read and get the outgoing decision.
    /// </summary>
    /// <param name="field">Canonical channel name ("Speed", "Surge", ...).</param>
    /// <param name="resolvedAddr">Resolved final float address (0 when the chain deref
    /// collapsed — an unreachable struct / no-session, <c>not</c> a maneuver transient).</param>
    /// <param name="plausible">True when <paramref name="raw"/> is finite and in-domain
    /// (<see cref="Offsets.SanityLimits.Plausible"/>) — i.e. a read that passed the sanity gate.</param>
    /// <param name="raw">The raw value read this tick (only used to (re-)establish the
    /// baseline when <paramref name="plausible"/> is true; never fabricated).</param>
    /// <param name="heldValue">Set to the last REAL sane value when the read must be
    /// suppressed; otherwise <see cref="double.NaN"/>.</param>
    /// <param name="reason">Why: "pass", "hold", "dead-chain", or "no-signal".</param>
    /// <returns>True when this implausible read must be suppressed to a clean hold
    /// (<paramref name="heldValue"/> is the value to emit). False when the caller emits
    /// its own decision as-is (for a plausible read, or an implausible read with no
    /// baseline / a dead chain — i.e. the legitimate no-signal NaN).</returns>
    public bool ForRead(string field, long resolvedAddr, bool plausible, double raw,
        out double heldValue, out string reason)
    {
        heldValue = double.NaN;

        // A sane read re-baselines this channel and clears any bad run; pass it through.
        if (plausible)
        {
            _lastSane[field] = raw;
            _badRun[field] = 0;
            reason = "pass";
            return false;
        }

        // An implausible read on an UNREACHABLE chain is structural no-signal
        // (no-session / a collapsed deref), never a maneuver transient — emit it as-is
        // and do NOT consume a bad-run tick toward a hold expiry.
        if (resolvedAddr <= 0)
        {
            reason = "dead-chain";
            return false;
        }

        // Anchored chain but implausible value: a likely extreme-maneuver transient.
        if (_lastSane.TryGetValue(field, out var last))
        {
            var run = _badRun.TryGetValue(field, out var r) ? r : 0;
            _badRun[field] = run + 1;
            if (_badRun[field] <= HoldTicks)
            {
                heldValue = last;
                reason = "hold";
                return true;
            }
            // Held past the window -> the bad read is persistent, not a transient;
            // expire the baseline and fall back to legitimate no-signal (e.g. the channel
            // legitimately left normal space for supercruise, or the struct died mid-run).
            _lastSane.Remove(field);
            _badRun.Remove(field);
            reason = "no-signal";
            return false;
        }

        // No baseline (never read sane): a constant-garbage / dead read from attach.
        // Remain no-signal — the existing quiet-garbage rejection (t_3ff243e9) is preserved.
        reason = "no-signal";
        return false;
    }
}