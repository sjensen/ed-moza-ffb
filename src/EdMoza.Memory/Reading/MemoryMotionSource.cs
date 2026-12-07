// Integration seam between the offset table / memory view and the harness engine.
// A MemoryMotionSource samples all seven canonical motion channels via the chain
// walker each tick and packages them into an EdMoza.Memory.Models.MemorySample —
// the per-tick "motion surface" the engine can consume (PRD §2). A NaN channel
// (stale/missing offset, or an implausible read rejected by sanity gating) carries
// through as-is; conditioning to a bounded stick force is a later concern, so the
// raw value is never silently zeroed or fabricated here.
//
// Mode is INJECTED by the caller (journal-driven, per M3-MEM-RESEARCH-1 §4.2) — the
// reader never infers ship/SRV from the values, so the fragile zero-sum heuristic is
// structurally absent.

using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Reading;

/// <summary>
/// Mutable offset-refresh state shared across the per-tick reader instances of a
/// single persistent source. The live sample path rebuilds a fresh
/// <see cref="MemoryMotionSource"/> on every tick (MotionMemSource.Sample), so an
/// instance-level refresh flag and a recovered table would reset each tick — re-running
/// the expensive process-memory scan every tick and discarding a successful recovery
/// before it can converge. Hoisting this state onto the attach-lifetime object makes the
/// one-shot bound and any recovered table survive from tick to tick, so a persistently-stale
/// game is re-scanned at most once and then reads the recovered offsets from then on.
/// Null when a source is used standalone (reader/branch path): it then owns its own private
/// per-instance state, exactly as before.
/// </summary>
public sealed class MotionRefreshState
{
    /// <summary>The current effective table: the original bundled set, or the swapped-in
    /// re-validated set after a successful refresh. Shared so the next tick's reader starts
    /// from the recovered offsets rather than re-misreading the stale chain.</summary>
    public OffsetTable? Table { get; set; }

    /// <summary>True after the refresh has fired once for this attach lifetime. Guarantees the
    /// loader (which re-scans process memory) runs at most once per source, never per tick.</summary>
    public bool Attempted { get; set; }
}

/// <summary>
/// R3 per-tick liveness re-check (t_eb9164be, t_96bd1749). The scanner's one-shot live
/// probe proves a candidate is being rewritten at SCAN time; this re-check verifies EVERY
/// tick that the locked struct is still being read successfully. Feed it the seven raw
/// channel bit-patterns as read this tick and it returns whether the struct is LIVE.
///
/// IMPORTANT (t_96bd1749, operator-confirmed): a LIVE-STEADY struct is bit-identical by
/// design. A docked ship or a constant-cruise ship holds every channel constant for many
/// ticks — that value constancy is EXPECTED, not an error, and must read gate=pass, never
/// reject. The liveness re-check therefore does NOT reject on whole-struct constancy. A
/// genuinely unrecoverable read (misaligned/dead chain) manifests as NaN or an
/// out-of-domain value, which the SANITY gate (<see cref="SanityLimits"/>) already rejects
/// upstream — this re-check must never add a false reject on top of a sane, constant read.
/// <c>FrozenTicks</c> is retained only as a diagnostic counter; it never drives a reject.
/// </summary>
public sealed class LiveReGate
{
    /// <summary>Diagnostic window: after this many consecutive bit-identical whole-struct
    /// ticks the counter saturates for logging. Does NOT gate the live decision (a constant
    /// live-steady struct is expected and must keep reading gate=pass).</summary>
    public const int FreezeThreshold = 3;

    private int[] _prev = new int[0];
    private int _frozenTicks = 0;
    private bool _sampled = false;

    /// <summary>Feed one tick's seven raw channel bit-patterns (in <see
    /// cref="MemorySample.Fields"/> order: Speed, Surge, Sway, Heave, Roll, Pitch, Yaw).
    /// Returns true while the struct is LIVE. A struct that is bit-identical across ticks
    /// is still LIVE (steady state / constant cruise is expected); only a caller-facing
    /// missing field is reported as not-live, and genuine stale reads are the SANITY gate's
    /// job. The caller must pass a fresh array each tick (this object keeps the reference).</summary>
    public bool Tick(int[] bits)
    {
        if (bits is null || bits.Length == 0) return true;   // missing fields -> not a liveness signal
        if (_sampled)
            _frozenTicks = SameBits(_prev, bits) ? Math.Min(_frozenTicks + 1, FreezeThreshold) : 0;
        _sampled = true;
        _prev = bits;
        // Constancy is NOT a reject signal: a live-steady struct is bit-identical by design
        // (t_96bd1749 operator-confirmed false positive). Always live — the sanity gate
        // upstream is the sole reject for genuinely unrecoverable/stale reads.
        return true;
    }

    /// <summary>Number of consecutive frozen (bit-identical) ticks counted so far
    /// (diagnostic only — does NOT drive the live decision).</summary>
    public int FrozenTicks => _frozenTicks;

    private static bool SameBits(int[] a, int[] b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }
}

/// <summary>Reads continuous motion samples from a memory view using an offset table.</summary>
public sealed class MemoryMotionSource
{
    private MemoryView _view;
    private OffsetTable _table;
    private readonly VehicleMode _mode;
    private readonly SanityLimits _limits;
    private readonly bool _validateOffsets;
    private readonly Func<MemoryView, Action<string>?, List<OffsetTable>> _refreshOffsets;
    private readonly MotionRefreshState? _shared;
    private readonly Action<string>? _diagnosticLog; // R1 per-field diagnostic sink
    private readonly LiveReGate? _live;              // R3 per-tick whole-struct liveness re-gate
    private readonly VersionGatedCache? _versionGate; // t_b97cc78a Phase 6 version-gated cache
    // t_16559c14 extreme-maneuver transient-NaN suppressor. Attach-lifetime (owned by the
    // live source) so its last-sane baseline survives the per-tick reader rebuild; the
    // standalone/static readers pass null and keep their ungated byte-buffer behaviour.
    private readonly TransientOverflowGuard? _transient;
    private bool _refreshAttempted;   // locals used only when no shared state is supplied

    public MemoryMotionSource(MemoryView view, OffsetTable table, VehicleMode mode = VehicleMode.Ship,
                              SanityLimits? limits = null, bool validateOffsets = false,
                              Func<MemoryView, Action<string>?, List<OffsetTable>>? refreshOffsets = null,
                              MotionRefreshState? shared = null,
                              Action<string>? diagnosticLog = null,
                              LiveReGate? liveRegate = null,
                              VersionGatedCache? versionGate = null,
                              TransientOverflowGuard? transient = null)
    {
        _view = view;
        _mode = mode;
        // Sanity gating is ON by default: a stale/drifted pointer must read as
        // "no signal" (NaN), never as a plausible float. Callers that route around
        // gating supply their own limits.
        _limits = limits ?? SanityLimits.PlaceholderDefaults();
        _validateOffsets = validateOffsets;
        // Refresh seam: re-loads/re-validates the offset table, e.g. against the
        // bundled catalog or a live memory re-scan. Injectable for deterministic
        // tests; production uses the smart loader. The loader receives the R1 scan
        // trace sink so its per-candidate location track lands in bridge.log too.
        _refreshOffsets = refreshOffsets
            ?? ((v, sink) => EdMoza.Memory.Offsets.SmartOffsetLoader.LoadWithValidation(v, null, sink));
        // R1 diagnostic sink: when supplied, every field read emits a per-field line
        // {chain walked, resolved float address, RAW value before gating, sanity gate
        // decision + bound, refresh=FIRED/NOT}. When null, per-field diagnostics go
        // through OffsetLogger (Console) so the standalone/reader path stays observable.
        _diagnosticLog = diagnosticLog;
        // R3 per-tick liveness re-gate. When supplied, the whole struct is re-checked
        // EVERY tick, but — since t_96bd1749 / t_1165ba10 — a constant live-steady struct
        // is EXPECTED (docked / constant cruise) and must keep reading gate=pass. The
        // re-gate therefore NEVER rejects on whole-struct constancy; genuinely unrecoverable
        // reads (NaN / out-of-domain, i.e. misaligned or dead chains) are the SANITY gate's
        // job upstream. Null disables the extra gate (default) so standalone/static readers
        // keep their deterministic byte-buffer behaviour.
        _live = liveRegate;
        // t_b97cc78a Phase 6 version-gated cache (attach-lifetime, forwarded from MotionMemSource).
        // When present it is the PRIMARY read path: its Current table (known/primary chain, or a
        // recovered set re-keyed under the observed version) seeds this tick's reader, so a
        // matching-version read serves it directly and skips the scan. Absent on the standalone /
        // discovery routes, which keep the legacy per-instance/shared refresh path.
        _versionGate = versionGate;
        // t_16559c14 transient-NaN suppressor (attach-lifetime from the live source).
        _transient = transient;
        // Shared state (attach-lifetime) wins: when present, seed from any already-recovered
        // table so THIS tick starts where the previous tick left off. When absent (standalone
        // reader / branch path), the source owns private per-instance refresh state.
        _shared = shared;
        // Phase 6: the version-gated cache is the primary chain source; fall back to shared
        // state, then to the raw constructor table.
        _table = _versionGate?.Current ?? shared?.Table ?? table;
    }

    private OffsetField? ResolveField(string canonical)
    {
        if (_mode == VehicleMode.Srv)
        {
            var srv = _table.Find("SRV_" + canonical);
            if (srv is not null) return srv;
        }
        return _table.Find(canonical);
    }

    private double Field(string canonical, bool live)
    {
        var field = ResolveField(canonical);
        if (field == null) return double.NaN;

        // R1 per-field diagnostic: resolve the chain and its final float address so
        // the log can show WHERE the read happened (the walked chain + resolved
        // address) and the RAW value BEFORE gating — never fabricated, always the
        // actual read/derivation outcome.
        var resolvedAddr = ChainWalker.FloatAddress(field, _view);
        var raw = ChainWalker.Read(field, _view);
        var sane = _limits.Plausible(canonical, raw);

        // Final gate is sanity AND (if a re-gate is configured) whole-struct liveness.
        // Since t_96bd1749 / t_1165ba10 the liveness re-gate NEVER rejects on whole-struct
        // constancy (a constant live-steady struct — docked / constant cruise — is expected
        // and must pass). The ONLY reject for a genuinely dead/stale/unrecoverable struct is
        // the SANITY gate (NaN, or an out-of-domain/implausible value). A passed `live` no
        // longer drives a reject, so the round-2 false-winner protection lives entirely in
        // the sanity gate (Speed sign-floor + magnitude bounds).
        var liveReject = !live;
        var valid = sane && !liveReject;
        var rejectReason = liveReject
            ? $"frozen ticks={(_live is null ? 0 : _live.FrozenTicks)}"
            : (sane ? "" : "sanity");

        // Emit the pre-refresh diagnostic now (chain, resolved addr, RAW value, gate
        // decision + bound, refresh state). Logged BEFORE any refresh so the REJECTED
        // raw read (e.g. NaN stale slot) is preserved as evidence, not overwritten.
        EmitFieldDiag(canonical, field, resolvedAddr, raw, valid, refreshFired: false, rejectReason);

        // Runtime offset validation (the live path constructs the source with
        // validateOffsets=true): an UNRELIABLE read — NaN or out-of-domain after sanity
        // gating, which is exactly how a stale/misaligned offset manifests (a moved base or
        // delta reads garbage/NaN, and an empty chain reads NaN too) — triggers ONE bounded
        // table validate/refresh. This replaces the historic no-op guard
        // `double.IsNaN(field.Offsets[0])` on a long[] (a widened long is never NaN): the
        // REAL "bad offsets" signal is the read VALUE, not the address array. Bounded to a
        // single attempt so a persistently-stale game never re-scans memory on every tick; a
        // successful refresh swaps the table for the re-validated set and re-reads the field.
        // The one-shot bound + recovered table live on the SHARED attach-lifetime state when
        // supplied (so per-tick reader rebuilds never reset them); otherwise per-instance.
        // NOTE: since t_1165ba10 the liveness re-gate NEVER rejects (a constant struct is
        // expected to pass), so there is no frozen-reject path for the refresh to worry
        // about. A SANITY reject (misaligned/dead chain -> NaN / out-of-domain) is the sole
        // reason a refresh fires, and it swaps the offsets for the recovered set.
        var attempted = _shared?.Attempted ?? _refreshAttempted;
        if (_validateOffsets && !sane && !attempted)
        {
            // t_b97cc78a Phase 6: when the version-gated cache is present, the recovery re-scan
            // is NOT automatic on any NaN. It fires only when the gate permits it — a NEW
            // journal version observed AND the known offsets read NaN this tick — and it is
            // bounded to ONE per source lifetime. A same-version transient NaN or a point
            // release whose chain still reads live is BLOCKED here (returns no-signal, consumes
            // nothing, never an eager scan); the guard is "never garbage, never an eager scan".
            if (_versionGate is not null && !_versionGate.AllowRecoveryRescan(nanInFlight: true))
                return double.NaN;
            if (_shared is not null) _shared.Attempted = true; else _refreshAttempted = true;
            var validatedTable = _refreshOffsets(_view, _diagnosticLog);
            if (validatedTable is { Count: > 0 })
            {
                // Swap the table for the re-validated set and persist it on the shared
                // state so the next tick reads the RECOVERED offsets, not the stale chain.
                _table = validatedTable[0];
                if (_shared is not null) _shared.Table = _table;
                // Phase 6: re-key the recovered set under the observed version so matching-version
                // reads serve it directly (skip the scan) and stop flagging drift.
                _versionGate?.CacheRecovered(_table);
                field = ResolveField(canonical);
                if (field != null)
                {
                    resolvedAddr = ChainWalker.FloatAddress(field, _view);
                    raw = ChainWalker.Read(field, _view);
                    sane = _limits.Plausible(canonical, raw);
                    valid = sane && !liveReject;
                    // Post-refresh diagnostic: the recovered (or still-rejected) read after
                    // the swap, tagged refresh=FIRED so the two lines bracket the recovery.
                    EmitFieldDiag(canonical, field, resolvedAddr, raw, valid, refreshFired: true, rejectReason);
                }
            }
        }

        // t_16559c14: suppress an extreme-maneuver transient. When the final read of an
        // anchored channel is implausible (overflow NaN / +/-Inf, or a huge-but-finite value
        // past the sanity bound) but the channel has a recent sane baseline, the guard emits
        // a CLEAN HOLD of that last real value (bounded, never fabricated, never a NaN spike)
        // instead of the rejection-as-NaN. A dead chain, a never-sane channel, and a genuinely
        // persistent NaN state (legit supercruise / no-session) all still fall through to the
        // normal no-signal decision below — so the legitimate NaN states are preserved.
        if (_transient is not null)
        {
            double held;
            string greason;
            if (_transient.ForRead(canonical, resolvedAddr, sane, raw, out held, out greason))
                return held;
        }

        return valid ? raw : double.NaN;
    }

    /// <summary>Read the seven canonical channel bit-patterns for THIS tick and run the
    /// R3 whole-struct liveness re-check. Returns true when the import is live (or no
    /// re-gate is configured). Since t_1165ba10 the re-check NEVER flips a constant
    /// live-steady struct to false — whole-struct constancy is expected (docked / constant
    /// cruise) and must read gate=pass; genuinely dead reads are rejected by the SANITY gate
    /// upstream. Emits a liveness line through the R1 sink on every state transition
    /// (bounded, so it never floods bridge.log).</summary>
    private bool LiveCurrent()
    {
        if (_live is null) return true;
        var bits = ReadLiveBits();
        if (bits is null) return true;   // a field is missing — normal gating/refresh handles it
        var live = _live.Tick(bits);
        if (live != _prevLive)
        {
            _prevLive = live;
            var spd = ChainWalker.Read(ResolveField("Speed")!, _view);
            EmitLiveDiag($"live={(live ? "pass" : "reject")} frozen={_live.FrozenTicks} " +
                         $"speed={FmtRaw(spd)}");
        }
        return live;
    }

    private bool _prevLive = true;

    private void EmitLiveDiag(string line)
    {
        if (_diagnosticLog is not null) { try { _diagnosticLog(line); } catch { } }
        else OffsetLogger.LogFieldDiag(line);
    }

    /// <summary>Build the seven canonical channel bit-patterns as read THIS tick from the
    /// current table, or null when any canonical field fails to resolve. Bit-pattern equality
    /// (not value equality) is the liveness comparator so a frozen struct is frozen regardless
    /// of IEEE rounding.</summary>
    private int[]? ReadLiveBits()
    {
        var names = EdMoza.Memory.Models.MemorySample.Fields;
        var bits = new int[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var f = ResolveField(names[i]);
            if (f is null) return null;
            bits[i] = BitConverter.SingleToInt32Bits((float)ChainWalker.Read(f, _view));
        }
        return bits;
    }

    /// <summary>Emit one R1 per-field diagnostic line: chain walked, resolved final
    /// float address, RAW value before gating, gate decision + bound, refresh state.
    /// Routed to the injected sink (live harness -> bridge.log) or OffsetLogger.</summary>
    private void EmitFieldDiag(string canonical, OffsetField field, long addr, double raw,
        bool valid, bool refreshFired, string rejectReason)
    {
        var gateText = valid ? "pass" : ("reject(" + (rejectReason.Length == 0 ? "value" : rejectReason) + ")");
        var line = $"field={canonical} chain=[{fmtChain(field)}] " +
                   $"addr=0x{addr:X} raw={FmtRaw(raw)} " +
                   $"gate={gateText} bound={_limits.DescribeBound(canonical)} " +
                   $"refresh={(refreshFired ? "FIRED" : "not")}";
        if (_diagnosticLog is not null) { try { _diagnosticLog(line); } catch { /* never break the read */ } }
        else OffsetLogger.LogFieldDiag(line);
    }

    private static string fmtChain(OffsetField? f)
    {
        if (f is null || f.Offsets is null) return "";
        return string.Join(",", f.Offsets.Select(o => o.ToString("X")));
    }

    private static string FmtRaw(double v) => double.IsNaN(v) ? "NaN" : v.ToString("G6", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Capture one sample at the given monotonic timestamp (seconds).</summary>
    public MemorySample Sample(double emittedAtSec)
    {
        bool live = LiveCurrent();
        return new MemorySample(
            emittedAtSec,
            _mode,
            Field("Speed", live),
            Field("Surge", live),
            Field("Sway", live),
            Field("Heave", live),
            Field("Roll", live),
            Field("Pitch", live),
            Field("Yaw", live));
    }
}