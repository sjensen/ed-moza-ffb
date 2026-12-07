// M3-MEM-WIRE: a retrying memory source. Real case: Elite Dangerous can boot
// AFTER the engine. A one-shot attach at StartMemory would park memory on
// "no-process" forever (the MemoryBridge.Tick loop never even starts because
// the source was null). This source keeps the bridge alive and re-attempts the
// live attach on a backoff until it succeeds, transitioning to on/live the
// instant the process appears — no app restart required.
//
// Logging doubles as the attach diagnostic (matches the durable-file wording
// "mem: attach FAILED ... / mem: attached pid=NNNN"): each failed attempt and
// the final successful attach are recorded through the supplied EventLog, so
// they land in every destination the log is wired to (in-memory + file sink).

using System;
using EdMoza.Harness.Diagnostics;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using EdMoza.Memory.Reading;

namespace EdMoza.Harness.LiveConnect;

/// <summary>
/// A <see cref="MemorySampleSource"/> that lazily attaches a live process with
/// exponential backoff. Returns no-signal (null) until the first successful
/// attach, then delegates to the real motion source. Logs each failed attempt
/// and the eventual success so attach outcomes are durable and diagnosable.
/// Single-threaded ownership (the MemoryBridge ticker runs it); all attach
/// bookkeeping is guarded by the tick thread, ReadOnly for snapshots.
/// </summary>
public sealed class RetryingMemorySource : MemorySampleSource
{
    private readonly object _lock = new();
    private readonly MemoryViewProvider _provider;
    private readonly string _processName;
    private readonly OffsetTable _table;
    private readonly Func<VehicleMode> _modeProvider;
    private readonly Func<double> _clock;
    private readonly double _retryIntervalSec;
    private MotionMemSource? _inner;
    private long? _pid;
    private double _nextAttemptAt;
    private bool _loggedFailure;
    private readonly bool _validateOffsets;
    private readonly Func<MemoryView, Action<string>?, List<OffsetTable>> _refreshOffsets;
    private readonly Action<string>? _diagnosticLog; // R1 per-field sink forwarded to bridge.log
    private readonly LiveReGate? _liveRegate;        // R3 per-tick whole-struct liveness re-gate
    // t_4538c22b: resolves the live process's static module base so the bundled chain can
    // be anchored to it at attach. Injectable for deterministic tests; production resolves
    // the real module (EliteDangerous64.exe) via ProcessModules.
    private readonly Func<long, string, ModuleImage?> _moduleResolver;
    // t_b97cc78a Phase 6 version-gated cache: the authoritative journal game-version and
    // whether the live router should gate the recovery re-scan behind a VersionGatedCache.
    private readonly string? _gameVersion;
    private readonly bool _versionGated;

    public RetryingMemorySource(MemoryViewProvider provider, string processName,
        OffsetTable table, Func<VehicleMode> modeProvider, EventLog log,
        Func<double>? clock = null, double retryIntervalSec = 3.0,
        bool validateOffsets = false,
        Func<MemoryView, Action<string>?, List<OffsetTable>>? refreshOffsets = null,
        Action<string>? diagnosticLog = null,
        LiveReGate? liveRegate = null,
        Func<long, string, ModuleImage?>? moduleResolver = null,
        string? gameVersion = null,
        bool versionGated = false)
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        if (table is null) throw new ArgumentNullException(nameof(table));
        _provider = provider;
        _processName = processName;
        _table = table;
        _modeProvider = modeProvider ?? (() => VehicleMode.Ship);
        _clock = clock ?? (() => DateTime.UtcNow.Ticks / 10_000_000.0);
        _retryIntervalSec = Math.Max(1.0, retryIntervalSec);
        _validateOffsets = validateOffsets;
        // Offset-refresh seam forwarded to the motion source so a deterministic test can
        // inject a counting loader; production uses the smart loader (default). The loader
        // receives the R1 scan-trace sink so its per-candidate location track lands in
        // bridge.log too (round-2 review: ScanTrace was Console-only before).
        _refreshOffsets = refreshOffsets
            ?? ((v, sink) => EdMoza.Memory.Offsets.SmartOffsetLoader.LoadWithValidation(v, null, sink));
        // R1 per-field diagnostic sink forwarded to the motion source so bridge.log
        // carries the field-level evidence (chain / resolved addr / raw / gate / refresh).
        _diagnosticLog = diagnosticLog;
        // R3 whole-struct liveness re-gate, forwarded to the motion source so it is applied
        // on EVERY sampling tick against the locked struct (freeze-after-lock => reject).
        _liveRegate = liveRegate;
        // t_4538c22b: resolve the live module base via ProcessModules by default (the
        // injectable resolver is for deterministic tests).
        _moduleResolver = moduleResolver ?? ((pid, name) => ProcessModules.Find(pid, name));
        // t_b97cc78a Phase 6: the authoritative version cache key and whether the recovery
        // re-scan is gated behind VersionGatedCache. The gate is built at attach (it seeds from
        // the module-anchored chain) — see EnsureAttached.
        _gameVersion = gameVersion;
        _versionGated = versionGated;
        Log = log ?? new EventLog();
    }

    public EventLog Log { get; }

    /// <summary>True once the live attach has succeeded (memory on/live).</summary>
    public bool Attached { get { lock (_lock) return _inner is not null; } }

    /// <summary>The OS pid of the attached process, once attached (diagnostics).</summary>
    public long? Pid { get { lock (_lock) return _pid; } }

    public MemorySample? Sample(double nowSec)
    {
        var inner = EnsureAttached(nowSec);
        return inner is null ? null : inner.Sample(nowSec);
    }

    /// <summary>Attempts the attach (or returns the already-attached source),
    /// honouring the backoff gate. Public so tests can drive attach deterministically.</summary>
    public MotionMemSource? EnsureAttached(double nowSec)
    {
        lock (_lock)
        {
            if (_inner is not null) return _inner;
            if (nowSec < _nextAttemptAt) return null;   // backoff not elapsed
        }

        var pid = _provider.ResolvePid(_processName);
        MotionMemSource? built = null;
        if (pid is not null)
        {
            var view = _provider.Attach(_processName);
            // The live motion source honours the journal-driven Ship/SRV mode lock
            // (_modeProvider) and, per the offset-validation wiring, runs runtime
            // validation of the pointer table so a moved field (e.g. the 4.4.1.1 Surge
            // base) is caught and refreshed in-flight rather than silently NaN-passed.
            if (view is not null)
            {
                // t_4538c22b: anchor the bundled chain to the LIVE module base — the engine's
                // single source of the anchor for BOTH the production StartMemory route and the
                // memscan route. The bundled XML stores each chain's first offset relative to
                // EliteDangerous64.exe with Base defaulting to 0, so an un-anchored table walks
                // low absolute addresses and reads NaN (-> sanity reject -> re-scan loop). Anchoring
                // here makes the DIRECT chain read (the phase-6 primary path, no scanner) resolve
                // the live struct. Reads that still fail sanity are caught by the SANITY gate +
                // the ONE-bounded recovery re-scan (the NaN / version-drift backstop).
                var module = _moduleResolver(pid.Value, _processName);
                OffsetTable anchored = module is not null ? _table.WithBase(module.Value.BaseAddress) : _table;
                // t_b97cc78a Phase 6: the version-gated cache is built once at attach, seeded
                // with the module-anchored (known/primary) chain keyed to the authoritative
                // journal game-version. The live router then serves the known chain as the
                // PRIMARY path and gates the recovery re-scan behind the gate (enabled only on
                // the production StartMemory route; memscan/pointerscan discovery tools don't
                // pass versionGated so they keep the explicit/legacy recovery).
                VersionGatedCache? versionGate = null;
                if (_versionGated)
                {
                    versionGate = new VersionGatedCache(anchored, _gameVersion);
                    Log.AddCause("mem", $"version-gated cache key={(_gameVersion is { Length: > 0 } ? _gameVersion : "(blank/latest)")}");
                }
                built = new MotionMemSource(view, anchored, _modeProvider,
                    validateOffsets: _validateOffsets, refreshOffsets: _refreshOffsets,
                    diagnosticLog: _diagnosticLog, liveRegate: _liveRegate,
                    versionGate: versionGate);
                if (module is not null)
                    Log.AddCause("mem", $"module-base name={module.Value.Name} base=0x{module.Value.BaseAddress:X} size=0x{module.Value.Size:X} anchored");
            }
        }

        lock (_lock)
        {
            if (built is not null)
            {
                _inner = built;
                _pid = pid;
                Log.AddCause("mem", $"attached pid={pid}");
                return _inner;
            }
            _nextAttemptAt = nowSec + _retryIntervalSec;
            if (!_loggedFailure)
            {
                Log.AddCause("mem",
                    $"attach FAILED (retry in {(long)_retryIntervalSec}s) — process {_processName} not found (pid resolve null)");
                _loggedFailure = true;
            }
            return null;
        }
    }
}