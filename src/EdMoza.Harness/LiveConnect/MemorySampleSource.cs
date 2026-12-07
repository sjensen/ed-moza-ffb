// M3-MEM-WIRE: the sample-source seam the MemoryBridge consumes and the two
// concrete sources: a live MemoryView-backed source (Windows attach implements
// MemoryView; here it is testable with ByteArrayMemoryView) and a captured/
// replayed source for zero-hardware verification (PRD §5, §6 "tests run on
// captured samples cross-platform").

using System;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using EdMoza.Memory.Reading;

namespace EdMoza.Harness.LiveConnect;

/// <summary>
/// Platform seam for the live process attach: returns a MemoryView onto the
/// named process, or null when no attach is available (non-Windows, process not
/// found, attach refused — EAC tolerance, bounded read-only). The Windows box
/// supplies an implementation; the harness degrades to "no signal" otherwise.
/// </summary>
public interface MemoryViewProvider
{
    MemoryView? Attach(string processName);
    /// <summary>Resolve the OS pid for the named process, or null when absent.
    /// Used by the retrying source to log 'mem: attached pid=NNNN' / the
    /// 'pid resolve null' failure precisely.</summary>
    long? ResolvePid(string processName);
}

/// <summary>Deferred / unavailable attach → always "no signal".</summary>
public sealed class NoMemoryView : MemoryViewProvider
{
    private NoMemoryView() { }
    private static readonly MemoryViewProvider _instance = new NoMemoryView();
    public static MemoryViewProvider Instance() => _instance;
    public MemoryView? Attach(string processName) => null;
    public long? ResolvePid(string processName) => null;
}

/// <summary>
/// Produces one motion sample per tick. Returns null for "no signal" (source not
/// attached / ran dry). A sample whose channels are all NaN is also "no signal"
/// once conditioned (sanity-gated silence), never fabricated motion.
/// </summary>
public interface MemorySampleSource
{
    MemorySample? Sample(double nowSec);
}

/// <summary>
/// Live source: samples a <see cref="MemoryMotionSource"/> over a provided
/// <see cref="MemoryView"/> using the mode the journal-tracker reports. The view
/// is supplied per construction so a Windows process-attach (which implements
/// MemoryView) plugs straight in; tests use ByteArrayMemoryView.
///
/// This object is attach-LIFETIME: the retrying source builds exactly one instance
/// when the process appears and reuses it for every sampling tick. That persistence
/// matters for offset validation — the one-shot refresh bound and any recovered table
/// are hoisted onto a <see cref="MotionRefreshState"/> owned HERE (not on the per-tick
/// <see cref="MemoryMotionSource"/>), so a reader rebuilt each tick shares the same
/// state and never resets it. A successful recovery therefore converges and the
/// process-memory re-scan is bounded to one attempt per attach, not one per tick.
/// </summary>
public sealed class MotionMemSource : MemorySampleSource
{
    private readonly MemoryView _view;
    private readonly Func<VehicleMode> _modeProvider;
    private readonly SanityLimits? _limits;
    private readonly bool _validateOffsets;
    private readonly Func<MemoryView, Action<string>?, List<OffsetTable>> _refreshOffsets;
    private readonly MotionRefreshState _refreshState;
    private readonly Action<string>? _diagnosticLog; // R1 per-field sink (forwarded to bridge.log)
    private readonly LiveReGate? _liveRegate;        // R3 per-tick whole-struct liveness re-gate
    private readonly VersionGatedCache? _versionGate; // t_b97cc78a Phase 6 attach-lifetime version cache
    // t_16559c14 extreme-maneuver transient-NaN suppressor, owned attach-lifetime so its
    // last-sane baseline survives the per-tick reader rebuild below.
    private readonly TransientOverflowGuard _transient = new();

    public MotionMemSource(MemoryView view, OffsetTable table,
        Func<VehicleMode> modeProvider, SanityLimits? limits = null,
        bool validateOffsets = false,
        Func<MemoryView, Action<string>?, List<OffsetTable>>? refreshOffsets = null,
        Action<string>? diagnosticLog = null,
        LiveReGate? liveRegate = null,
        VersionGatedCache? versionGate = null)
    {
        if (view is null) throw new ArgumentNullException(nameof(view));
        if (table is null) throw new ArgumentNullException(nameof(table));
        _view = view;
        _modeProvider = modeProvider ?? (() => VehicleMode.Ship);
        _limits = limits;   // null => source uses its own (gating ON) defaults
        _validateOffsets = validateOffsets;
        // Refresh seam: injectable for deterministic tests; production uses the smart loader.
        _refreshOffsets = refreshOffsets
            ?? ((v, sink) => EdMoza.Memory.Offsets.SmartOffsetLoader.LoadWithValidation(v, null, sink));
        // R1: the per-field diagnostic sink the live reader emits through; the harness
        // forwards it to the durable file so bridge.log carries the field-level evidence.
        _diagnosticLog = diagnosticLog;
        // R3: whole-struct liveness re-gate, re-applied on EVERY sampling tick against the
        // locked struct (a struct that freezes after lock must read gate=reject). Attach-
        // lifetime so the frozen-run counter survives per-tick reader rebuilds below.
        _liveRegate = liveRegate;
        // t_b97cc78a Phase 6 attach-lifetime version-gated cache (built at the retrying source's
        // attach). Forwarded to every per-tick reader so the Phase-6 decision (primary known
        // chain, one bounded version-drift+NaN re-scan) survives the per-tick reader rebuilds.
        _versionGate = versionGate;
        // Attach-lifetime refesh state: the one-shot bound and any recovered table survive
        // across every sampling tick, even though a fresh reader is built per tick below.
        _refreshState = new MotionRefreshState { Table = table };
    }

    public MemorySample? Sample(double nowSec)
    {
        // t_b97cc78a Phase 6: when the version-gated cache is present, its Current table (the
        // known/primary chain, or a recovered set re-keyed under the observed version) is the
        // table a fresh tick's reader starts from — matching-version reads serve it directly
        // and skip the scan.
        var startTable = _versionGate?.Current ?? _refreshState.Table!;
        var source = new MemoryMotionSource(_view, startTable,
            _modeProvider(), _limits, _validateOffsets, _refreshOffsets, _refreshState, _diagnosticLog,
            _liveRegate, _versionGate, _transient);
        return source.Sample(nowSec);
    }
}

/// <summary>
/// Zero-hardware source: replays a captured/scripted list of samples in order.
/// Returns null once exhausted (no signal). This is the PRD §6 captured-sample
/// harness — it lets the whole memory->condition->engine pipeline be verified
/// deterministically with no game and no stick.
/// </summary>
public sealed class ReplayMotionSource : MemorySampleSource
{
    private readonly EdMoza.Memory.Models.MemorySample[] _samples;
    private int _index;

    public ReplayMotionSource(System.Collections.Generic.IReadOnlyList<EdMoza.Memory.Models.MemorySample> samples)
        => _samples = samples?.ToArray() ?? System.Array.Empty<EdMoza.Memory.Models.MemorySample>();

    public int Emitted { get; private set; }

    public MemorySample? Sample(double nowSec)
    {
        if (_index >= _samples.Length) return null;
        Emitted++;
        return _samples[_index++];
    }
}