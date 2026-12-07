// V4 LIVE TEST FIRER (epic t_20e2567c): fires a WHOLE NAMED VOICE on the rig —
// the composed-voice equivalent of ffb-fire. It routes through the real engine's
// PlayVoice into an AdapterSink on a dedicated base session, so V1's cadence
// sequencer and V2's parallel player are exercised EXACTLY as in live play (same
// MasterGain, same shared emit primitive) — the operator feels the actual gesture
// the engine fires. No Elite Dangerous needed.
//
// One instance = one self-contained base session: open → fire → hold → release →
// close. Callers (the voice-test CLI, the Configure UI's Test buttons) create a
// fresh instance per press, mirroring ffb-fire. Hardware-agnostic: inject a
// NativeMoza for headless wire tests (the same seam the write-path tests use);
// null binds the real MOZA SDK.

using System;
using System.Collections.Generic;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Native;

namespace EdMoza.Sdk.Write;

/// <summary>
/// One live voice-test session. <see cref="Open"/> the base, <see cref="Fire"/> a
/// named voice, wait via <see cref="WaitAndRelease"/> (or Ctrl+C + <see cref="Release"/>),
/// then <see cref="Dispose"/> to close. Reusing one instance across presses is not
/// supported — make a fresh one, exactly like ffb-fire opens a fresh base session.
/// </summary>
public sealed class VoiceTestFirer : IDisposable
{
    private readonly MozaSdkAdapter _adapter;
    private readonly EffectEngine _engine;
    private readonly SignalRouter _router;
    private bool _attached;
    private bool _disposed;

    public VoiceTestFirer(NativeMoza? native = null, bool traceSuccesses = false)
    {
        _adapter = new MozaSdkAdapter(native);
        _engine = new EffectEngine();
        _router = new SignalRouter(_engine, new AdapterSink(_adapter, traceSuccesses));
    }

    /// <summary>The engine the voice plays on (callers may pre-seed overrides or read latency).</summary>
    public EffectEngine Engine => _engine;

    /// <summary>The adapter this session owns (diagnostics/tests).</summary>
    public MozaSdkAdapter Adapter => _adapter;

    /// <summary>Open the flight base and attach the router so every engine signal
    /// reaches the device. Throws IOException when no base is available.</summary>
    public void Open()
    {
        _adapter.Initialize();
        _adapter.OpenFirstFlightBase();
        try { _adapter.ReadFfbEnable(); }
        catch (Exception) { /* non-fatal, mirrors the CLI's FfbEnable read */ }
        _adapter.ResetAndStartFfb();
        _router.Attach();
        _attached = true;
    }

    /// <summary>
    /// Play a named voice on the opened base. Refuses voices the engine would refuse
    /// (unknown id, sweep seam, no tracks, over the block cap) and reports why. The
    /// returned <see cref="VoiceFireResult"/> carries the timing a caller should hold.
    /// </summary>
    public VoiceFireResult Fire(IReadOnlyDictionary<string, Voice> voices, string voiceId,
        string? kind = null, string? sourceName = null, double? observedAt = null)
    {
        _engine.SetVoices(voices);
        string? refusal = NamedVoiceCommands.RefusalFor(voices, voiceId);
        if (refusal is not null)
            return new VoiceFireResult(false, voiceId, refusal, null, 0, false, null);

        var primary = _engine.PlayVoice(voiceId, kind ?? "voice-test", sourceName ?? voiceId, observedAt);
        if (primary is null)
            return new VoiceFireResult(false, voiceId,
                $"'{voiceId}' was refused by the engine (no primary signal)", null, 0, false, null);

        var (totalMs, continuous) = NamedVoiceCommands.VoiceTiming(voices[voiceId]);
        return new VoiceFireResult(true, voiceId, null, primary, totalMs, continuous, voices[voiceId]);
    }

    /// <summary>Cancel any held voice and StopAll so no force is left stuck. Safe
    /// to call any number of times (engine Reset + control StopAll are idempotent).</summary>
    public void Release()
    {
        try { _engine.Reset(); } catch (Exception) { /* never throw from teardown */ }
        try { _adapter.Control(FfbControlCode.StopAll); } catch (Exception) { }
    }

    /// <summary>
    /// Block for a fired voice's natural duration, then release. For a CONTINUOUS
    /// voice this waits <paramref name="holdMs"/> (default 3s) — the V2 held track
    /// never auto-releases, so the session MUST cancel it (this does). For a FINITE
    /// voice it waits the timeline + a margin so the engine's own terminal release
    /// lands, then StopAll as a belt-and-braces cleanup.
    /// </summary>
    public void WaitAndRelease(VoiceFireResult result, int? holdMs = null)
    {
        if (result is null || !result.Played) return;
        int waitMs = result.Continuous
            ? holdMs ?? NamedVoiceCommands.DefaultContinuousHoldMs
            : result.TotalMs + NamedVoiceCommands.FiniteMarginMs;
        if (waitMs > 0) System.Threading.Thread.Sleep(waitMs);
        Release();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
        if (_attached)
        {
            try { _router.Detach(); } catch (Exception) { }
        }
        try { _adapter.Shutdown(); } catch (Exception) { }
    }
}

/// <summary>Outcome of a <see cref="VoiceTestFirer.Fire"/> call.</summary>
public sealed record VoiceFireResult(
    bool Played,
    string VoiceId,
    string? Refusal,
    Signal? Primary,
    int TotalMs,
    bool Continuous,
    Voice? Voice);
