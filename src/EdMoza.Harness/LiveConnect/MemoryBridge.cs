// M3-MEM-WIRE: the runtime wire from the memory-motion source into the harness
// engine. Samples the configured MemorySampleSource on a ticker, conditions the
// raw sample through the haptic stage, and feeds the bounded force into the
// EffectEngine as continuous FFB — alongside (not replacing) the journal/status
// path. Single-threaded owner of the conditioner (whichever thread ticks runs).
//
// The bridge is source-agnostic: inject MotionMemSource for a live process (the
// Windows attach implements MemoryView), ReplayMotionSource for zero-HW captured
// samples. Start() spins the background loop; Tick() drives one step for tests.

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.LiveConnect;

/// <summary>
/// Feeds continuous conditioned motion into the engine. "Live" state (active
/// motion vs idle) and "no signal" are surfaced for the diagnostics snapshot.
/// </summary>
public sealed class MemoryBridge : IDisposable
{
    private readonly object _lock = new();
    private readonly EffectEngine _engine;
    private readonly EventLog _log;
    private readonly MemorySampleSource _source;
    private readonly MemoryRuntimeConfig _config;
    private readonly HapticConditioner _conditioner;
    private readonly AtmosphereConditioner? _atmosphere;      // t_37863d97 (null = off)
    private readonly MotionTranslator? _translation;          // t_c58e1c60 (null = off)
    private readonly GlideSwayGenerator? _glideSway;          // t_a5017a23 (null = off)
    private readonly Func<AtmosphereState>? _planetState;
    private readonly Func<GlideState>? _glideState;           // t_a5017a23 glide gate
    private readonly Func<double> _clock;
    private readonly Func<FlightRegime>? _gameState; // t_f8ea1ddd: docked-null game-state gate
    private CancellationTokenSource? _cts;
    private string _state = "no-signal";
    private ConditionedForce _lastTick = ConditionedForce.Silent();
    private MotionTranslation _lastTranslation = MotionTranslation.Empty(); // t_c58e1c60
    private MemorySample? _lastSample;

    // Raw-sample reporting, gated to CHANGE-ONLY + a slow heartbeat (t_d06f1838):
    // the sampling loop runs at SampleHz (default ~30), so an unconditional per-tick
    // line would flood the live log / file; but even the historic ~1/sec throttle
    // still climbs while a misread persists — a wall of `sample surge=NaN` lines is
    // a PERF SUSPECT for journal/UI lag (a ~20Hz lifecycle flood can starve the
    // render thread). So a line is emitted only when the reported value/category
    // CHANGES (a persistent stale/NaN read is ONE adjacent line, never a flood) or
    // as a slow liveness heartbeat so a healthy-but-flat reader still breathes.
    internal const double SampleLogHeartbeatSec = 5.0;
    private double _lastSampleLogAt = double.NegativeInfinity;
    private string _lastSampleLogKey = "";

    // Condition/spring (607) trace gating (t_logflood 2026-10-16): the atmosphere
    // drag spring is a continuous block the base re-sends as the 400ms keep-alive,
    // so an UNCHANGED value is re-logged every keep-alive even though the payload is
    // identical — a wall of identical `atmo-drag send` lines that buries the useful
    // thrust X/Y data. Unlike the motion/thrust channels (whose magnitudes genuinely
    // move per frame), the spring often sits flat, so we gate its TRACE line to
    // CHANGE-ONLY (magnitude/axis/regime must move) plus a slow heartbeat. The FFB
    // block itself is untouched — this only stops repeating IDENTICAL log lines.
    internal const double AtmoLogHeartbeatSec = 10.0;
    private double _lastAtmoLogAt = double.NegativeInfinity;
    private string _lastAtmoLogKey = "";

    // t_startgate (2026-10-16, operator engine-start wiggle): the FIRST engine start
    // must not fire ANY motion/thrust force until the memory source has delivered a
    // short run of VALID samples. A fresh process-memory attach can return a
    // stale/garbage first read (observed surge ramping 0.65→1.00 in ~200ms on a
    // stationary stick); conditioning that engages a spurious thrust force and kicks
    // off the self-sustaining wiggle that only a Stop→Start clears. The gate runs
    // ONCE per Start() and counts only NON-NULL samples (a not-yet-attached / drained
    // source must not consume it, so a genuine attach is what lifts the latch). While
    // warmup remains, the motion/thrust path is held SILENT and the translator stays
    // on its fresh-zero baseline; the atmosphere channel and the diagnostics
    // LastSample/raw-log still receive the live raw sample. ~0.33s at the 30Hz default
    // comfortably covers the ~200ms attach transient.
    internal const int StartupWarmupSamples = 10;
    // Unarmed until the background loop is started (see Start / ArmFirstFrameGate):
    // a manually-Tick'd bridge (tests simulating an already-running session) is not a
    // fresh first-start and must not be gated.
    private int _startupRemaining;

    public MemoryBridge(EffectEngine engine, EventLog log, MemorySampleSource source,
        MemoryRuntimeConfig config, Func<double>? clock = null,
        Func<AtmosphereState>? planetState = null,      // t_37863d97 journal planet-state
        Func<FlightRegime>? gameState = null,           // t_f8ea1ddd docked-null gate
        Func<GlideState>? glideState = null)            // t_a5017a23 glide-sway gate
    {
        _engine = engine;
        _log = log;
        _source = source;
        _config = config;
        _conditioner = new HapticConditioner(config.Force);
        _clock = clock ?? (() => DateTime.UtcNow.Ticks / 10_000_000.0);
        // t_37863d97: the atmosphere channel is armed only when its config is present
        // (null = OFF, backward compatible); its own Enabled flag gates too.
        _atmosphere = config.Atmosphere is null ? null : new AtmosphereConditioner(config.Atmosphere);
        // t_c58e1c60: the MOZA FFB translation layer is armed only when its config is
        // present (null = OFF, backward compatible with all existing callers/tests);
        // its own Enabled flag gates the per-voice mapping in Step.
        _translation = config.Translation is null ? null : new MotionTranslator(config.Translation, config.SwayFigure8);
        // t_logflood: route the change-gated thrust X/Y telemetry line to the SAME log
        // the GUI mirrors to disk (durable file) and drains into the Live Log — the
        // operator's live view of what magnitude is sent per frame ('surge/sway -> Y/X').
        if (_translation is not null && log is not null)
        {
            var logger = log;
            _translation.SetThrustTelemetry(line => logger.LogLine(line, source: "thrust", kind: "translation", level: "info"));
        }
        // t_a5017a23: the glide-sway generator is armed only when its config is present
        // (null = OFF, backward compatible); its own Enabled flag gates too.
        _glideSway = config.GlideSway is null ? null : new GlideSwayGenerator(config.GlideSway);
        _planetState = planetState;
        _glideState = glideState;
        // t_f8ea1ddd: optional game-state gate. When the ship is AtRest (Docked/Landed),
        // the motion sample is nulled to 0 so a stale frozen leaf can never drive a constant
        // FFB force. Null/Unknown => no gating (honest); only a provable AtRest verdict nulls.
        _gameState = gameState;
    }

    /// <summary>"active" while a force is engaged, "idle" running-but-silent,
    /// "no-signal" when the source answered null (not attached / ran dry), "off".</summary>
    public string State { get { lock (_lock) return _state; } }

    /// <summary>Signals the engine emitted for the memory path (engage/send/release).</summary>
    public int Signals { get { lock (_lock) return _signals; } }

    private int _signals;

    /// <summary>Last conditioned force produced (diagnostics).
    /// When the translation layer is armed, this is the SURGE voice (dominant G-pull).</summary>
    public ConditionedForce LastForce { get { lock (_lock) return _lastTick; } }

    /// <summary>Last full per-voice translation output (t_c58e1c60), for the
    /// multi-axis readout. Empty when the layer is not armed.</summary>
    public MotionTranslation LastTranslation { get { lock (_lock) return _lastTranslation; } }

    /// <summary>The most recent RAW sample read by the source, retained for the
    /// always-on Diagnostics "Live Values" panel (t_6c6bb70a). Null until the first
    /// successful read; null again between a source drain and the next read. This is
    /// the constant-monitor read showing CURRENT values, independent of the change-gated
    /// log line. Never mutated once published (MemorySample is immutable).</summary>
    public MemorySample? LastSample { get { lock (_lock) return _lastSample; } }

    public bool Running { get { lock (_lock) return _cts is not null; } }

    /// <summary>
    /// Optional per-tick observer invoked at the END of <see cref="Tick"/> (on the ticker
    /// thread, in the background loop or the manual test drive). A caller may register a
    /// listener here to run side work at the memory sample cadence WITHOUT coupling this
    /// class to it — t_e1df8409: the GUI host registers one to advance the locked-struct
    /// candidate tracker (then surfaces the narrowed live readout). Any exception it throws
    /// is swallowed so a bad observer can never break the sampling loop. Defaults to null.
    /// </summary>
    public Action<MemoryBridge>? OnTick { get; set; }

    /// <summary>Begin the background sampling loop at config.SampleHz.</summary>
    public void Start()
    {
        ArmFirstFrameGate();
        int hz = Math.Clamp(_config.SampleHz, 1, 200);
        lock (_lock) { _cts = new CancellationTokenSource(); }
        var cts = _cts;
        _ = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { Tick(); }
                catch (Exception) { /* a bad tick must not kill the memory path */ }
                lock (_lock) { if (cts.IsCancellationRequested) break; }
                cts.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(1.0 / hz));
            }
        });
    }

    /// <summary>
    /// Arm the first-frame warmup gate + clear smoothing state — the "fresh Start"
    /// zero-on-attach contract (t_startgate). Reset the conditioner/translator to
    /// their zero baseline and re-arm the first-frame gate. On a fresh process (or a
    /// Stop→Start restart) this guarantees a clean ZeroHardware state: no stale
    /// envelope/low-pass/high-pass residue can shape the first frames, and no force
    /// fires until the source has proven a run of valid samples. Public via Start();
    /// also an internal seam so a deterministic manual-Tick test can stand in for the
    /// background loop without spawning a thread.
    /// </summary>
    internal void ArmFirstFrameGate()
    {
        _translation?.Reset();
        _conditioner.Reset();
        _startupRemaining = StartupWarmupSamples;
        _lastTranslation = MotionTranslation.Empty();
        lock (_lock) _lastSample = null;
    }

    /// <summary>
    /// Advance one sample: source -> condition -> engine -> log. Deterministic so
    /// tests drive the whole pipeline manually with a scripted clock.
    /// </summary>
    public ConditionedForce Tick()
    {
        double t = _clock();
        ConditionedForce force;
        MotionTranslation translation = MotionTranslation.Empty();
        MemorySample? sample = null;
        try
        {
            sample = _source.Sample(t);
            if (sample is null)
            {
                force = ConditionedForce.Silent(_config.Force.Axis);
                SetState("no-signal");
            }
            else
            {
                // t_f8ea1ddd: genuine game-state AtRest (Docked/Landed/Flags:0) means the
                // ship is stationary, so any motion leaf value -- including one the game stopped
                // updating and froze non-zero -- is stale. Null it to 0 BEFORE conditioning so
                // the engine sees silence (never a constant FFB force while docked). An
                // Unknown/Null verdict is left alone (honest: we have no evidence of a stop).
                var nowSample = MaybeNullForDocked(sample);
                // t_startgate first-frame gate: while the source is warming up after
                // Start (a fresh attach's first reads can be stale/garbage), hold the
                // MOTION/THRUST path SILENT. The gate latching counts only non-null
                // samples, so a genuine attach (not an absent/drained source) is what
                // lifts it. Atmosphere + the diagnostics LastSample/raw-log still see
                // the live raw sample below — only the engine-facing motion force is
                // deferred until the source has proven stable.
                bool deferMotion = _startupRemaining > 0;
                if (sample is not null && deferMotion)
                {
                    _startupRemaining--;
                    deferMotion = _startupRemaining > 0;
                }
                var motionSample = deferMotion ? (MemorySample?)null : nowSample;

                if (_translation is not null)
                {
                    if (deferMotion)
                    {
                        // Startup gate: emit nothing on the motion path; leave the
                        // translator on its clean zero baseline (Start() Reset) so a
                        // later trusted sample attacks smoothly from silence.
                        translation = MotionTranslation.Empty();
                        force = ConditionedForce.Silent(_config.Force.Axis);
                        SetState("idle");
                    }
                    else
                    {
                        // t_c58e1c60 + t_360thrust: the MOZA FFB translation layer supersedes the
                        // single-channel surge->damper placeholder: the unified thrust voice
                        // renders as TWO independent axis forces (Y=surge, X=sway) the base
                        // composites. LastForce reports the Y (surge) axis force.
                        translation = _translation.Step(motionSample!, t,
                            RegimeScopedSurgeGain(motionSample!), RegimeScopedSwayGain(motionSample!));
                        // The 360 thrust voice renders as two axis forces; report the
                        // Y (surge / longitudinal) as the dominant G-pull for LastForce.
                        var surge = translation.Voices.FirstOrDefault(v => v.EffectName == "__mem_thrust_y");
                        force = surge is null
                            ? ConditionedForce.Silent(_config.Force.Axis)
                            : new ConditionedForce(surge.Magnitude, surge.Axis, surge.Engaged);
                        SetState(translation.IsSilent ? "idle" : "active");
                    }
                }
                else
                {
                    force = _conditioner.Step(motionSample, t);
                    SetState(force.Engaged ? "active" : "idle");
                }
            }
        }
        catch (Exception)
        {
            // A failed read (e.g. attach raced) => no signal, never garbage.
            force = ConditionedForce.Silent(_config.Force.Axis);
            SetState("no-signal");
        }

        lock (_lock) _lastTick = force;
        if (translation.Voices.Count > 0) lock (_lock) _lastTranslation = translation;

        if (sample is not null)
        {
            // t_0b1a25e5 (REPRO: "Live Values show 0 after engine restart"): the retained
            // LastSample feeds the always-on Diagnostics "Live Values" panel, whose contract
            // (see LastSample doc) is to show the RAW values the reader read — what the engine
            // is actually seeing. Storing the docked-null (zeroed) sample here meant that
            // whenever the ship was AtRest (parked/docked — the operator's state immediately
            // after a Stop→Start on a running engine, e.g. parked at a station), the panel
            // rendered an all-zero snapshot ("Yaw: 0.0 .. Pitch: 0.0 .. Speed: 0.0") even
            // though live telemetry kept flowing. The t_f8ea1ddd FFB-safety contract is about
            // the CONDITIONED FORCE the engine receives — that is already handled above by
            // conditioning `nowSample = MaybeNullForDocked(sample)`. This diagnostic readout
            // is deliberately distinct: retain the RAW sample so the panel reflects the live
            // read, never an artificial zeroed snapshot.
            lock (_lock) _lastSample = sample;
        }

        MaybeLogRawSample(t, sample);

        // t_c58e1c60: emit each conditioned translation voice on its own engine block
        // (constant G-pull for Surge; sine texture for Sway/Heave). When the layer is not
        // armed, fall back to the single-channel motion damper the placeholder path used.
        if (_translation is not null)
        {
            foreach (var voice in translation.Voices)
            {
                var sig = _engine.HandleTranslationForce(
                    voice.EffectName, voice.EffectType, voice.Magnitude, voice.Axis,
                    voice.EffectName, t, voice.DirectionX, voice.DirectionY);   // source context = the voice's logical effect id
                if (sig is not null)
                {
                    lock (_lock) _signals++;
                    _log.AddSignal(sig);
                    if (sig.Operation is "start" or "release")
                        _log.AddCause($"transl:{voice.EffectName}", $"translation {sig.Operation}", t);
                }
            }
        }
        else
        {
            var sig = _engine.HandleMotionForce(
                force.Magnitude, _config.Force.Axis, _config.Force.Channel, t);
            if (sig is not null)
            {
                lock (_lock) _signals++;
                _log.AddSignal(sig);
                if (sig.Operation is "start" or "release")
                    _log.AddCause($"mem:{_config.Force.Channel}", $"memory force {sig.Operation}", t);
            }
        }

        // t_37863d97: the atmosphere / glide air-resistance channel, ALONGSIDE the
        // core motion force on its own block (neither blocks the other). Null config
        // -> channel off (no emission at all). Speed is the memory Speed read; the
        // planet-state comes from the journal tracker (never inferred from values).
        if (_atmosphere is not null)
        {
            var state = _planetState?.Invoke() ?? AtmosphereState.Unknown;
            double speed = sample is null ? 0.0 : sample.Speed;
            var atmo = _atmosphere.Step(state, speed, t);
            var atmoSig = _engine.HandleAtmosphereForce(
                atmo.Magnitude, atmo.Axis, state, t);
            if (atmoSig is not null)
            {
                lock (_lock) _signals++;
                // t_logflood: gate the spring's TRACE line to CHANGE-ONLY + heartbeat
                // (the continuous keep-alive re-sends an identical payload ~every
                // 400ms; logging each was a wall of identical 607 lines). The FFB
                // block is untouched — only the duplicate LOG lines are dropped.
                if (ShouldLogAtmo(atmoSig, t))
                    _log.AddSignal(atmoSig);
                if (atmoSig.Operation is "start" or "release")
                    _log.AddCause("atmo", $"atmosphere force {atmoSig.Operation}", t);
            }
        }
        // t_a5017a23: the GLIDE SWAY channel — its own FFB block, INDEPENDENT of the
        // surge/sway/heave voices, the atmosphere spring and the motion damper. Gated
        // by the authoritative GlideMode Status flag (via the journal-driven tracker):
        // exactly silent outside the glide. The generator yields a signed, low-freq
        // directional sway (constant effect, signed magnitude => directional push).
        if (_glideSway is not null)
        {
            var glideState = _glideState?.Invoke() ?? GlideState.NotGliding;
            double swayMag = _glideSway.Step(glideState, t);
            var glideSig = _engine.HandleTranslationForce(
                _glideSway.Config.EffectName, "constant", swayMag, _glideSway.Config.Axis,
                _glideSway.Config.EffectName, t);   // signed directional sway
            if (glideSig is not null)
            {
                lock (_lock) _signals++;
                _log.AddSignal(glideSig);
                if (glideSig.Operation is "start" or "release")
                    _log.AddCause(_glideSway.Config.EffectName, $"glide sway {glideSig.Operation}", t);
            }
        }

        // End-of-tick observer (side work at the sample cadence, e.g. the locked-struct
        // tracker). Fault-isolated: a throwing observer must never break the loop.
        try { OnTick?.Invoke(this); }
        catch (Exception) { /* a bad observer must not kill the sampling loop */ }
        return force;
    }

    /// <summary>
    /// Rate-independent report of the RAW sample value so the operator can tell
    /// whether the memory reader is alive during flight — a real-but-low read, a
    /// clean flat/zero read, or a NaN offset-misread the sanity gate swallows.
    /// Change-gated (t_d06f1838): a line is emitted when the reported value or
    /// category CHANGES (so a persistent stale/NaN read is ONE adjacent line, not a
    /// log/UI flood) or as a slow heartbeat. It is emitted even when no force fires
    /// (that is the whole point: silence can mean "reader dead" or "reader alive,
    /// nothing to report"). The raw <see cref="MemorySample.Surge"/> is reported,
    /// NOT the conditioned force (so a low or garbage source value is not hidden by
    /// conditioning), and the Speed read rides along so a Surge-only misread (one
    /// stale field) is distinguishable from a whole-struct misread in one grep.
    /// Routed through <see cref="EventLog.LogLine"/> so it reaches BOTH the durable
    /// FileLogSink and the in-memory log the Live Log drains.
    /// </summary>
    private void MaybeLogRawSample(double t, MemorySample? sample)
    {
        var key = SampleLogKey(sample);
        bool emit;
        lock (_lock)
        {
            bool changed = key.Length > 0 && key != _lastSampleLogKey;
            bool heartbeat = t >= _lastSampleLogAt + SampleLogHeartbeatSec;
            emit = changed || heartbeat;
            if (emit) { _lastSampleLogKey = key; _lastSampleLogAt = t; }
        }
        if (!emit) return;

        string detail = sample is null
            ? "sample (no-source / ran dry)"
            : DescribeRawSurge(sample);
        // Fire-and-forget: a logging fault must never break the sampling loop.
        // Demoted to DEBUG (t_6c6bb70a): hidden from the UI Live Log by default
        // (the operator's field/sample flood), yet still captured by a debug-gated
        // durable file (diagnosability preserved).
        try { _log.LogLine(detail, source: "mem", level: "debug"); }
        catch (Exception) { /* ignore */ }
    }

    /// <summary>
    /// CHANGE-ONLY trace gate for the atmosphere spring (t_logflood 2026-10-16).
    /// The spring is a continuous 607 block re-sent as the 400ms keep-alive with an
    /// IDENTICAL payload, so an unconditional AddSignal produced a wall of identical
    /// lines that buried the thrust X/Y telemetry. Emits the signal line only when the
    /// logged payload meaningfully changes (magnitude quantized, axis, regime) or a
    /// slow heartbeat elapses (so a healthy-but-flat spring still breathes in the log).
    /// The FFB block is untouched — only duplicate LOG lines are suppressed.
    /// Non-send ops (register/start/release) always log (they are lifecycle, not noise).
    /// </summary>
    private bool ShouldLogAtmo(Signal sig, double t)
    {
        if (!string.Equals(sig.Operation, "send", StringComparison.OrdinalIgnoreCase))
        {
            // Lifecycle transitions always log; also prime the key so the first
            // steady-state send after a (re)engage is a real event, not a phantom.
            _lastAtmoLogKey = AtmoKey(sig);
            return true;
        }
        var key = AtmoKey(sig);
        lock (_lock)
        {
            bool changed = key != _lastAtmoLogKey;
            bool heartbeat = t >= _lastAtmoLogAt + AtmoLogHeartbeatSec;
            bool emit = changed || heartbeat;
            if (emit) { _lastAtmoLogKey = key; _lastAtmoLogAt = t; }
            return emit;
        }
    }

    /// <summary>A compact payload identity for an atmosphere signal: the parts that,
    /// if unchanged, mean the line is pure repeat noise.</summary>
    private static string AtmoKey(Signal sig)
        => $"{sig.Operation}|{Quantic(sig.Magnitude):F3}|{sig.Axis}|{sig.SourceKind}:{sig.SourceName}";

    private static double Quantic(double v) => Math.Round(v, 3);

    /// <summary>A compact identity of what the last raw line reported, so an
    /// unchanged read is suppressed (change-only). Encodes source-liveness + the
    /// rounded Surge + rounded Speed: any of those changing is a new line.</summary>
    private string SampleLogKey(MemorySample? sample)
    {
        if (sample is null) return "no-source";
        double threshold = _config.Force.Threshold;
        return SurgeCategory(sample.Surge, threshold) + "|" + FormatG3(sample.Surge)
             + "|" + FormatG3(sample.Speed);
    }

    private static string FormatG3(double value)
        => double.IsNaN(value) ? "NaN"
        : value == 0.0 ? "0.00"
        : value.ToString("G3", CultureInfo.InvariantCulture);

    private static string SurgeCategory(double surge, double threshold)
    {
        if (!double.IsFinite(surge)) return "misread";
        if (surge == 0.0) return "flat";
        return Math.Abs(surge) < threshold ? "below" : "at";
    }

    private string DescribeRawSurge(MemorySample sample)
    {
        double surge = sample.Surge;
        double threshold = _config.Force.Threshold;
        string value = FormatG3(surge);
        string thresholdText = threshold.ToString("0.##", CultureInfo.InvariantCulture);
        string speed = "speed=" + FormatG3(sample.Speed);

        if (!double.IsFinite(surge))
            return $"sample surge={value} (misread -> sanity-gated) {speed}";
        if (surge == 0.0)
            return $"sample surge={value} (flat/zero) {speed}";
        return Math.Abs(surge) < threshold
            ? $"sample surge={value} (below {thresholdText} threshold) {speed}"
            : $"sample surge={value} (at/over {thresholdText} threshold) {speed}";
    }

    private void SetState(string s)
    {
        lock (_lock) _state = s;
    }

    /// <summary>
    /// t_f8ea1ddd: null a motion sample to 0 when the game-state gate reports the ship is
    /// AtRest (Docked/Landed/Flags:0 — a provable stationary verdict). When a leaf is frozen
    /// non-zero by the game, only the game-state says the ship is stopped; nulling here keeps
    /// a stale value from ever becoming a constant FFB force. Unknown/Null verdicts pass the
    /// sample through unchanged (honest: no evidence of a stop, and we must not fabricate one).
    /// </summary>
    private MemorySample MaybeNullForDocked(MemorySample sample)
    {
        if (_gameState is null) return sample;
        // The docked-null gate is SHIP-CENTRIC (t_6c263c07): only a Ship sample sits still
        // when the game-state reports AtRest. Driving an SRV keeps the parent ship Landed, so
        // AtRest describes the parked ship, not the SRV — an SRV settles to its own memory
        // floor (its HUD reads 0 on stop), never the parked ship's flag. Nulling SRV motion
        // here would silence SRV FFB the whole time the ship is parked, so only null Ship samples.
        if (sample.Mode != VehicleMode.Ship) return sample;
        FlightRegime regime;
        try { regime = _gameState(); }
        catch (Exception) { return sample; }   // a failing gate must never break the read
        return regime == FlightRegime.AtRest ? sample.Nulled() : sample;
    }

    /// <summary>
    /// t_sc_thrust (2026-10-16): in-system Supercruise (low-wake cruise) gets a
    /// GENTLER surge/thrust pull — the base surge gain scaled by the tunable
    /// SupercruiseThrustScale (~0.6x). Hyperspace FSDJump and NormalSpace stay FULL
    /// (this only ever downsizes the Y/surge gain; it is neutral there). Null/un-
    /// knowable regime (no gate) => full. Retunable via ffb-save --sc-thrust, no rebuild.
    ///
    /// v3.4 (t_srv_surge): the SRV surge/pitch path is additionally scaled by the
    /// tunable SrvThrustSurgeScale (~0.25x) WHEN the sample is VehicleMode.Srv —
    /// a MODE distinction, not a FlightRegime. Raw SRV surge (11+ on hard maneuvers)
    /// slammed the 0.85 Y/surge ceiling; this downsizes only the surge->Y gain. The
    /// sway->X path is UNTOUCHED (the caller routes only the surge gain to the Y/surge
    /// axis; SwayGain is independent). SRV and Supercruise are disjoint (an SRV is
    /// never in Supercruise), so the two scales compose multiplicatively without
    /// conflict; a failing/null mode/regime gate falls back to full gain (never break
    /// the read). Retunable in-game via ffb-save --srv-thrust, no rebuild.
    /// </summary>
    private double RegimeScopedSurgeGain(MemorySample sample)
    {
        double baseGain = _translation is not null
            ? _translation.Config.SurgeGain
            : 1.0;
        double gain = baseGain;
        // v3.4: SRV surge/pitch scale gate (VehicleMode.Srv only). A MODE
        // distinction on the sample itself, so it applies to every SRV sample
        // regardless of the game-state regime gate. Downsizes ONLY the surge->Y
        // gain (this scalar feeds the Y/surge axis; the X/sway axis rides its own
        // SwayGain and is untouched). v3.4.2 compiled default = 0.6 (dampens the
        // SRV Y/surge out of the box; still fully tuneable). Read from the harness
        // thrust config so the GUI "SRV Surge Scale" knob is the single authoritative
        // source; a null/un-configured translator or a missing/invalid value falls
        // back to the compiled default 0.6 (never break the read).
        if (sample.Mode == VehicleMode.Srv)
        {
            double srvScale = _translation is not null
                ? _translation.Config.SrvSurgeScale
                : 0.6;
            if (srvScale <= 0.0 || double.IsNaN(srvScale)) srvScale = 0.6;
            gain *= srvScale;
        }
        // t_sc_thrust: in-system Supercruise (regime-gated). A null/un-knowable
        // regime gate falls back to full (no supercruise scaling) — never break
        // the read. Ship NormalSpace/hyperspace stays untouched.
        if (_gameState is null) return gain;
        FlightRegime regime;
        try { regime = _gameState(); }
        catch (Exception) { return gain; }
        if (regime == FlightRegime.Supercruise)
        {
            // v3.6 (operator): the FSD/supercruise thrust GAIN is now the GUI-authoritative
            // value. Read from the harness thrust config (the "FSD Thrust Scale" knob) — the
            // single source of truth Shown == Run == Tuned; a null/un-configured translator
            // falls back to the overlay/compiled ResolveSupercruiseThrustScale (0.6). 0.0 is
            // a VALID knob value (silences the supercruise pull); only NaN/negative fall back.
            double scScale = _translation is not null
                ? _translation.Config.FsdThrustScale
                : EffectTuning.ResolveSupercruiseThrustScale();
            if (double.IsNaN(scScale) || scScale < 0.0) scScale = EffectTuning.SupercruiseThrustScale;
            gain *= scScale;
        }
        return gain;
    }

    /// <summary>
    /// v3.4.1 (t_srv_sway): the lateral mirror of <see cref="RegimeScopedSurgeGain"/>.
    /// An SRV-ONLY dampening scale applied to the sway->X gain WHEN the sample is
    /// VehicleMode.Srv — a MODE distinction, not a FlightRegime. Raw SRV lateral (sway)
    /// bumps can overwhelm the stick; this downsizes only the sway->X gain so the
    /// two SRV axes are independently controllable (surge->Y by SrvSurgeScale, sway->X
    /// by SrvSwayScale). The Y/surge path is untouched by this scalar, and Ship/super-
    /// cruise X is untouched (only an SRV sample scales X). v3.4.2 compiled default =
    /// 0.6 (dampens the SRV X/sway out of the box; still fully tuneable). Read from the
    /// harness thrust config so the GUI "SRV Sway Scale (X)" knob is the single
    /// authoritative source; a null/un-configured translator or a missing/invalid value
    /// falls back to the compiled default 0.6 (never break the read). Supercruise
    /// never touches X/sway (an SRV is never in Supercruise and the regime surge scale
    /// is Y-only by design), so no regime gate is needed here.
    /// </summary>
    private double RegimeScopedSwayGain(MemorySample sample)
    {
        double baseGain = _translation is not null
            ? _translation.Config.SwayGain
            : 1.0;
        double gain = baseGain;
        if (sample.Mode == VehicleMode.Srv)
        {
            double srvScale = _translation is not null
                ? _translation.Config.SrvSwayScale
                : 0.6;
            if (srvScale <= 0.0 || double.IsNaN(srvScale)) srvScale = 0.6;
            gain *= srvScale;
        }
        return gain;
    }

    public void Stop()
    {
        var cts = _cts;
        _cts = null;
        Task.Run(() => { cts?.Cancel(); cts?.Dispose(); });
        SetState("off");
    }

    public void Dispose() => Stop();
}