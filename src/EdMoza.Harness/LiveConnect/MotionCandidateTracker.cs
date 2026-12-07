// Multi-tick discriminator for the runtime motion-struct scan (t_eb9164be).
//
// The signature scanner cannot decide the winner with a one-shot liveness blip:
// a frozen "Speed 1" wall flickers once, passes the probe, and the scan returns
// before the real struct is reached. Instead of committing to a single winner, we
// keep EVERY structurally-matching Speed-base (MotionPatternScanner.ScanSignalCandidates)
// and let the OPERATOR discriminate with real flight inputs while the reader tracks
// the whole set. Only SPEED and the user-INDUCED DIRECTIONAL channels are folded on
// every observed tick — Surge/Sway/Heave are nondeterministic (rolling induces
// incidental G-forces) so they are not used as discriminators. The full-predicate
// sweep across Speed/Pitch/Roll/Yaw is what collapses ~216 candidates to 1 with
// certainty:
//     straight-line cruise -> real struct holds Speed  (Speed  +0x000)
//     bring to stop        -> real Speed falls to ~0  (Speed)
//     pull up              -> real Pitch moves        (Pitch  +0x288)
//     roll                 -> real Roll moves         (Roll   +0x290)
//     (optional) yaw       -> real Yaw moves          (Yaw    +0x28C)
// A frozen wall stays bit-identical every tick and fails every field; the real struct
// responds on the channel the operator actually steers.
//
// Decimation: at a 20 Hz capture every candidate is read up to `observeEvery` ticks
// apart, so 200+ candidates tracked for a full window never outrun the wall-clock
// timeout. The operator's maneuvers last whole seconds, so even a 4-5 Hz effective
// tracker sample resolves them cleanly. When a candidate IS read, all four tracked
// channels come from that one bulk ReadBytes (never just the maneuvered one).

using System;
using System.Text;

namespace EdMoza.Harness.LiveConnect;

/// <summary>Tracks every signature-match candidate across ticks and reports which one
/// responds physically to operator inputs. All reads go through the SAME bulk view the
/// scanner used, so the WSL Interop cost is one ReadBytes per candidate per OBSERVED
/// tick (not per float), and `observeEvery` decimation bounds the total read volume.</summary>
public sealed class MotionCandidateTracker
{
    /// <summary>Read this candidate's whole constellation at every observed tick, batching
    /// into a SINGLE contiguous span read per tick when the candidates cluster tightly: the
    /// 200+ structural matches live in a ~tens-of-KB window, so one bulk ReadBytes over that
    /// span replaces 200+ individual WSL P/Invoke calls and keeps the pass inside the wall-clock
    /// budget (the same batching that fixed the original scan hang). Falls back to per-base reads
    /// when the set is too sparse.</summary>
    private const long MaxBatchSpanBytes = 2 * 1024 * 1024;

// ---- t_09fec095: journal-verified game-state hard-reject thresholds -----------------
    // A candidate whose Speed CONTRADICTS the journal-verified regime is never accepted as a
    // winner. The exact ceilings are tunable constants (single-sourced here so a calibration
    // change is one edit, and tests pin the behavior):
    //
    //   AtRest      -> a stationary/docked ship's Speed must sit ~0; a candidate that never
    //                  gets near rest (SpeedMin stays above the ceiling — e.g. a frozen
    //                  "Speed 1" wall or a constant cruise that never decays in a stop window)
    //                  is rejected for cause. 1.0 must stay > this ceiling for the "Speed 1"
    //                  false-positive to be caught, and a real docked pad reads ~0.
    //   NormalSpace -> an occupied flying ship reaches cruise-class speed; a candidate that
    //                  never clears NormalCruiseFloor contradicts "flying" and is rejected.
    //   Supercruise -> FSD; the motion-struct Speed "may not show cruise" -- no rejection.
    //   Unknown     -> no telemetry read: never reject (honest, no guess).
    public const double RestSpeedCeil = 0.5;
    public const double NormalCruiseFloor = 50.0;

    /// <summary>The real-time readout (t_e1df8409) only streams once the survivor set has
    /// narrowed to this many candidates or fewer — the operator can then WATCH each one's
    /// Speed/Pitch/Roll/Yaw follow the stick every tick, and the struct whose fields track
    /// the stick is the true one. Above this count the per-tick table is not emitted (it
    /// would be an unreadable 200-line wall); the caller keeps it off until narrowing lands.</summary>
    public const int LiveReadoutMaxCandidates = 10;

    /// <summary>Per-candidate running response stats over the observed window.</summary>
    public sealed class CandidateStat
    {
        public long Base;
        public double SpeedMin = double.PositiveInfinity;
        public double SpeedMax = double.NegativeInfinity;
        public double PitchAbsMax = 0.0;
        public double YawAbsMax = 0.0;
        public double RollAbsMax = 0.0;
        /// <summary>True once a read of this candidate changed ANY tracked channel.</summary>
        public bool Changed;
        /// <summary>Whether the MOST RECENT observed read changed any tracked channel. This
        /// is the live marker the operator watches each tick: the true struct is the one
        /// whose fields FOLLOW the stick, so its row flips to "changed" on the needle move
        /// while frozen decoys stay "frozen". The first observed read only seeds the baseline
        /// and is never a change.</summary>
        public bool ChangedThisTick;
        /// <summary>Consecutive observed ticks on which none of the tracked channels changed.</summary>
        public int FrozenTicks;
        private int _frozenRun;
        private float _lastSpeed = float.NaN;
        private float _lastPitch = float.NaN;
        private float _lastYaw = float.NaN;
        private float _lastRoll = float.NaN;
        private bool _hasPrior;

        /// <summary>The most recently READ values of this candidate's tracked channels — the
        /// live per-tick readout surface (t_e1df8409): Speed/Pitch/Roll/Yaw as of the last
        /// observed tick, so the operator can move the stick and watch which candidate's
        /// fields track it in real time.</summary>
        public float SpeedNow = float.NaN;
        public float PitchNow = float.NaN;
        public float YawNow = float.NaN;
        public float RollNow = float.NaN;

        /// <summary>Fold one observed read at this base into the running stats, extending
        /// the frozen run when nothing changed (base instability => decoy). The FIRST
        /// observed read only seeds a baseline — it never counts as a change (a frozen
        /// decoy would otherwise look "live" one read in against an unset NaN baseline).</summary>
        internal void Fold(float speed, float pitch, float yaw, float roll)
        {
            if (!double.IsNaN(speed)) { SpeedMin = Math.Min(SpeedMin, speed); SpeedMax = Math.Max(SpeedMax, speed); }
            if (!double.IsNaN(pitch)) PitchAbsMax = Math.Max(PitchAbsMax, Math.Abs((double)pitch));
            if (!double.IsNaN(yaw)) YawAbsMax = Math.Max(YawAbsMax, Math.Abs((double)yaw));
            if (!double.IsNaN(roll)) RollAbsMax = Math.Max(RollAbsMax, Math.Abs((double)roll));

            if (_hasPrior)
            {
                bool changed = !(BitEquals(speed, _lastSpeed) && BitEquals(pitch, _lastPitch)
                    && BitEquals(yaw, _lastYaw) && BitEquals(roll, _lastRoll));
                ChangedThisTick = changed;
                if (changed) { Changed = true; _frozenRun = 0; }
                else _frozenRun++;
                FrozenTicks = _frozenRun;
            }
            _hasPrior = true;
            _lastSpeed = speed; _lastPitch = pitch; _lastYaw = yaw; _lastRoll = roll;
            SpeedNow = speed; PitchNow = pitch; YawNow = yaw; RollNow = roll;
        }

        private static bool BitEquals(float a, float b)
        {
            if (a == b) return true;                    // handles both finite-equal and num==num
            if (double.IsNaN(a) && double.IsNaN(b)) return true;
            return false;
        }
    }

    private readonly EdMoza.Memory.Offsets.MemoryView _view;
    private readonly List<CandidateStat> _stats = new List<CandidateStat>();
    private readonly int _observeEvery;
    private int _tick;
    private FlightRegime _regime = FlightRegime.Unknown;
    // Mode-aware constellation layout (t_96bd1749): pitch/roll/yaw channel deltas from the
    // Speed float and the byte span needed to read the whole struct. Derived from the same
    // layout the scanner used (config.ChannelDeltas when the scan config carried one, else the
    // bundled Horizons set) so the tracker reads the SAME channel positions the scanner matched.
    private readonly long _pitchDelta;
    private readonly long _rollDelta;
    private readonly long _yawDelta;
    private readonly int _constellationBytes;

    /// <summary>Compute the mode-aware constellation span: the largest channel delta + one float.</summary>
    internal static int ConstellationBytesFor(long[] deltas)
    {
        int max = 0;
        for (int i = 0; i < deltas.Length; i++) max = Math.Max(max, (int)deltas[i]);
        return max + 4;
    }

    private static long ChannelDelta(long[] deltas, int index, long fallback)
        => deltas.Length > index ? deltas[index] : fallback;

    /// <summary>Scan for all signature matches and begin tracking each. <paramref name="view"/>
    /// must be the bulk-capable live view; <paramref name="config"/> must carry the readable
    /// writable regions. <paramref name="observeEvery"/> &gt; 1 decimates per-candidate reads
    /// (reads on every Nth tick) to bound total read volume when hundreds of candidates are
    /// tracked for a full capture window.</summary>
    public MotionCandidateTracker(EdMoza.Memory.Offsets.MemoryView view,
        EdMoza.Memory.Offsets.ScanConfig config, int observeEvery = 1)
    {
        _view = view;
        _observeEvery = Math.Max(1, observeEvery);
        var layout = EdMoza.Memory.Offsets.MotionPatternScanner.EffectiveDeltasFor(config);
        _pitchDelta = ChannelDelta(layout, 3, 0x288);
        _rollDelta = ChannelDelta(layout, 4, 0x290);
        _yawDelta = ChannelDelta(layout, 5, 0x28C);
        _constellationBytes = ConstellationBytesFor(layout);
        var found = EdMoza.Memory.Offsets.MotionPatternScanner.ScanSignalCandidates(view, config);
        for (int i = 0; i < found.Count; i++)
        {
            var s = new CandidateStat();
            s.Base = found[i];
            _stats.Add(s);
        }
    }

    /// <summary>Track an EXPLICIT survivor set (from a prior narrowing pass) instead of
    /// re-walking memory. Used for multi-pass discrimination: after a maneuver we keep
    /// only the bases that responded and feed them back in, so each pass gets cheaper
    /// and the set collapses to the real struct quickly (t_eb9164be). An optional
    /// <paramref name="layoutDeltas"/> supplies the mode-aware channel positions when the
    /// caller knows them; null falls back to the bundled Horizons layout (back-compat).</summary>
    public MotionCandidateTracker(EdMoza.Memory.Offsets.MemoryView view,
        IReadOnlyList<long> bases, int observeEvery = 1, long[]? layoutDeltas = null)
    {
        _view = view;
        _observeEvery = Math.Max(1, observeEvery);
        var layout = layoutDeltas is { } ld && ld.Length > 0 ? layoutDeltas
            : EdMoza.Memory.Offsets.MotionPatternScanner.MotionChannelDeltas;
        _pitchDelta = ChannelDelta(layout, 3, 0x288);
        _rollDelta = ChannelDelta(layout, 4, 0x290);
        _yawDelta = ChannelDelta(layout, 5, 0x28C);
        _constellationBytes = ConstellationBytesFor(layout);
        for (int i = 0; i < bases.Count; i++)
        {
            var s = new CandidateStat();
            s.Base = bases[i];
            _stats.Add(s);
        }
    }

    /// <summary>The number of structural candidates being tracked (diagnostics).</summary>
    public int CandidateCount => _stats.Count;

    /// <summary>The journal-verified flight regime candidates are scored against. Defaults to
    /// <see cref="FlightRegime.Unknown"/> (no hard-reject) until the scan pass feeds the
    /// game-state evidence in.</summary>
    public FlightRegime GameState => _regime;

    /// <summary>Feed journal-verified game-state into this pass (t_09fec095). The caller reads
    /// Status.json + journal tail via <see cref="GameStateReader.Read"/> and hands the resulting
    /// regime in; candidates whose Speed contradicts it are then hard-rejected by the scorer.</summary>
    public void SetGameState(FlightRegime regime) => _regime = regime;

    /// <summary>True when a candidate's observed Speed provably CONTRADICTS the given regime
    /// (t_09fec095) — such a candidate is never accepted as a winner. AtRest demands Speed
    /// reach ~0 (a frozen "Speed 1" wall, or a constant cruise that never decays in a stop
    /// window, contradicts it); NormalSpace demands cruise-class Speed; Supercruise and
    /// Unknown never reject on Speed.</summary>
    public bool IsSpeedContradicted(FlightRegime regime, CandidateStat s)
    {
        switch (regime)
        {
            case FlightRegime.AtRest:
                // Stationary ship: Speed must REACH ~0. A candidate that never got near rest
                // (SpeedMin stays above the ceiling) contradicts the docked state. The frozen
                // 1.0 wall and the constant-cruise decoy both land here; a real struct that
                // decays to ~0 (or sits at rest the whole window) stays eligible.
                return s.SpeedMin > RestSpeedCeil;
            case FlightRegime.NormalSpace:
                // Occupied flying ship reaches cruise; a candidate that never cleared the floor
                // (e.g. the "Speed 1" signature) was never cruising.
                return s.SpeedMax < NormalCruiseFloor;
            case FlightRegime.Supercruise:
            case FlightRegime.Unknown:
            default:
                // FSD / no evidence: never reject on Speed.
                return false;
        }
    }

    /// <summary>A candidate may be picked only if it did not contradict the game state.</summary>
    private bool Eligible(CandidateStat s) => !IsSpeedContradicted(_regime, s);

    /// <summary>Ask whether THIS harness tick should read candidates (decimation gate).
    /// Call once per bridge tick; returns true every Nth tick. Reads no memory itself.</summary>
    public bool ShouldObserveThisTick()
    {
        _tick++;
        return (_tick % _observeEvery) == 0;
    }

    /// <summary>Read this candidate's whole constellation once (bulk) or field-by-field
    /// (fallback) and fold it into its running stats.</summary>
    public void ObserveTick()
    {
        if (_stats.Count == 0) return;
        if (!(_view is EdMoza.Memory.Offsets.IBulkReadableMemoryView bulk)) { ObserveTickFallback(); return; }

        // Compute the span covering all candidate bases (plus one constellation each).
        long minBase = long.MaxValue, maxBase = long.MinValue;
        foreach (var s in _stats)
        {
            if (s.Base < minBase) minBase = s.Base;
            if (s.Base > maxBase) maxBase = s.Base;
        }
        long spanLen = (maxBase - minBase) + _constellationBytes;
        // t_4538c22b: batch ONLY a cluster that spans STRICTLY more than one constellation.
        // A single pinned base (maxBase == minBase) spans exactly one — under the old
        // `spanLen <= MaxBatchSpanBytes` guard it was read, then the `buf.Length <=
        // _constellationBytes` inner check skipped the fold, so every channel stayed NaN
        // ("speed=-") even at CE's live address. Single/vertex bases fall through to the
        // per-address read below, which actually reads them.
        if (spanLen > _constellationBytes && spanLen <= MaxBatchSpanBytes)
        {
            // One bulk read covers every candidate: decode each from the single buffer.
            var buf = bulk.ReadBytes(minBase, (int)spanLen);
            if (buf is null || buf.Length <= _constellationBytes)
            {
                foreach (var s in _stats) s.Changed = true;   // unreadable => live-by-default
                return;
            }
            foreach (var s in _stats)
            {
                long rel = s.Base - minBase;
                if (rel < 0 || rel + _constellationBytes > buf.Length) { s.Changed = true; continue; }
                s.Fold(EdMoza.Memory.Offsets.Float32.DecodeLe(buf, (int)rel),
                    EdMoza.Memory.Offsets.Float32.DecodeLe(buf, (int)(rel + _pitchDelta)),
                    EdMoza.Memory.Offsets.Float32.DecodeLe(buf, (int)(rel + _yawDelta)),
                    EdMoza.Memory.Offsets.Float32.DecodeLe(buf, (int)(rel + _rollDelta)));
            }
            return;
        }

        // Sparse or huge span: per-base reads.
        ObserveTickFallback();
    }

    private void ObserveTickFallback()
    {
        foreach (var s in _stats)
        {
            // Read each tracked channel at its EXACT address. The old path required one
            // contiguous constellation-sized buffer per base; a channel pinned near a region
            // boundary returns a short buffer and the WHOLE read was skipped (t_4538c22b
            // forced-target probe read '-' at CE's live base for exactly this reason). Reading
            // each channel independently guarantees the pinned base's float is actually read.
            s.Fold(ReadChannel(s.Base),
                ReadChannel(s.Base + _pitchDelta),
                ReadChannel(s.Base + _yawDelta),
                ReadChannel(s.Base + _rollDelta));
        }
    }

    private float ReadChannel(long address)
    {
        if (_view is EdMoza.Memory.Offsets.IBulkReadableMemoryView bulk)
        {
            var b = bulk.ReadBytes(address, 4);
            if (b is not null && b.Length >= 4) return EdMoza.Memory.Offsets.Float32.DecodeLe(b, 0);
        }
        return _view.ReadFloat(address);
    }

    /// <summary>The running stats, in scan order.</summary>
    public IReadOnlyList<CandidateStat> Stats() => _stats;

    /// <summary>A space-separated list of base addresses (hex, no 0x) that RESPONDED on
    /// the given channel during this pass — the survivors to feed back via --bases for the
    /// next maneuver. "responded" = the candidate actually changed (not frozen) and the
    /// channel's max excursion crossed the threshold, so an isolated maneuver (just pitch,
    /// just roll, just yaw) collapses the set to the bases that carry that real channel.
    /// This is the t_eb9164be narrowing step: each maneuver's survivors feed the next pass.</summary>
    public string SurvivorsAfter(string channel, double threshold = 0.5)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var s in _stats)
        {
            if (!s.Changed) continue;
            if (!Eligible(s)) continue;   // t_09fec095: hard-reject speed contradicting game state
            double v = channel switch
            {
                "pitch" => s.PitchAbsMax,
                "roll" => s.RollAbsMax,
                "yaw" => s.YawAbsMax,
                "speed" => Math.Max(0.0, s.SpeedMax - s.SpeedMin),
                _ => s.PitchAbsMax,
            };
            if (v >= threshold)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(s.Base.ToString("X"));
            }
        }
        return sb.ToString();
    }

    /// <summary>Pick the best candidate: the one that responded across the coherent phase
    /// set. Speed crossing BOTH a genuine stop (&lt;=1) and a cruise/boost (&gt;=100) is the
    /// strongest signal; a Pitch excursion (pull-up) or Roll excursion (roll) breaks ties;
    /// a Yaw excursion adds a point. Frozen-only candidates (no change) are excluded outright.</summary>
    public CandidateStat? PickWinner()
    {
        CandidateStat? best = null;
        double bestScore = -1.0;
        foreach (var s in _stats)
        {
            if (!s.Changed) continue;                     // frozen wall: never responds
            if (!Eligible(s)) continue;   // t_09fec095: hard-reject speed contradicting game state
            double score = 0.0;
            if (s.SpeedMin <= 1.0 && s.SpeedMax >= 100.0) score += 4.0;   // stop + cruise
            else if (s.SpeedMax >= 100.0) score += 1.0;                   // went fast but never stopped
            else if (s.SpeedMin <= 1.0) score += 1.0;                     // went to ~0 but never fast
            if (s.PitchAbsMax >= 5.0) score += 2.0;        // pull-up
            else if (s.PitchAbsMax >= 0.5) score += 0.5;
            if (s.RollAbsMax >= 5.0) score += 2.0;         // roll
            else if (s.RollAbsMax >= 0.5) score += 0.5;
            if (s.YawAbsMax >= 5.0) score += 1.0;          // yaw
            else if (s.YawAbsMax >= 0.5) score += 0.3;
            if (score > bestScore) { bestScore = score; best = s; }
        }
        return best;
    }

    /// <summary>The REAL-TIME per-tick readout (t_e1df8409). Once the survivor set has
    /// narrowed to <see cref="LiveReadoutMaxCandidates"/> candidates it streams a live
    /// table every observed tick: each survivor's CURRENT Speed/Pitch/Roll/Yaw plus a
    /// changed/frozen marker, so the operator can move the stick and WATCH which candidate's
    /// fields follow it (the true struct), alongside the <paramref name="gameState"/> — the
    /// caller-supplied game-state, which SHALL be the journal-driven state (e.g.
    /// VehicleModeTracker Ship/SRV) so the operator can correlate per game-state-as-discovery;
    /// where a caller has no journal feed it MUST scope-mark the value as a placeholder rather
    /// than label connection telemetry as a game-state (Review CRITICAL 2). Returns "" while
    /// there are more than <see cref="LiveReadoutMaxCandidates"/> candidates — the caller keeps
    /// the table on until narrowing lands, then calls it on every observed tick (no prompts, continuous).</summary>
    public string LiveReadoutTick(string gameState)
    {
        if (_stats.Count == 0 || _stats.Count > LiveReadoutMaxCandidates) return "";
        var sb = new StringBuilder();
        sb.Append($"live tracked={_stats.Count} game-state: \"{gameState}\"  \"base | speed | pitch | roll | yaw | state\"");
        foreach (var s in _stats)
        {
            var state = s.ChangedThisTick ? "changed" : "frozen";
            sb.Append(Environment.NewLine);
            sb.Append($"live {s.Base:X} speed={Fmt((double)s.SpeedNow)} pitch={Fmt((double)s.PitchNow)} roll={Fmt((double)s.RollNow)} yaw={Fmt((double)s.YawNow)} [{state}]");
        }
        return sb.ToString();
    }

    /// <summary>A human-readable per-candidate response table for the operator log — the
    /// direct answer to "stop (Speed->0), pull up (Pitch), roll (Roll)?"</summary>
    public string Report()
    {
        var sb = new StringBuilder();
        sb.Append($"candidate-trace tracked={_stats.Count} regime={_regime} \"base | speedMin..speedMax | |pitch|max | |roll|max | |yaw|max | froze\"");
        foreach (var s in _stats)
        {
            var froze = s.Changed ? $"{s.FrozenTicks}" : "frozen";
            // t_09fec095: surface which candidates were hard-rejected for contradicting the
            // journal-verified game-state, so the verdict is evidence in the operator log.
            string reject = (!Eligible(s)) ? $" reject[{_regime}]" : "";
            sb.Append(Environment.NewLine);
            sb.Append($"candidate {s.Base:X} speed={Fmt(s.SpeedMin)}..{Fmt(s.SpeedMax)} pitchMax={Fmt(s.PitchAbsMax)} rollMax={Fmt(s.RollAbsMax)} yawMax={Fmt(s.YawAbsMax)} [tickState={froze}]{reject}");
        }
        var w = PickWinner();
        if (w != null)
            sb.Append(Environment.NewLine).Append($"winner {w.Base:X} speed={Fmt(w.SpeedMin)}..{Fmt(w.SpeedMax)} pitchMax={Fmt(w.PitchAbsMax)} rollMax={Fmt(w.RollAbsMax)} yawMax={Fmt(w.YawAbsMax)}");
        else
            sb.Append(Environment.NewLine).Append("winner NONE (no candidate responded)");
        return sb.ToString();
    }

    private static string Fmt(double v)
    {
        if (!double.IsFinite(v)) return "-";
        return v.ToString("G4", System.Globalization.CultureInfo.InvariantCulture);
    }
}