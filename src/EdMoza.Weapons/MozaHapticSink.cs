using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Weapons;

/// <summary>
/// The bridge end: takes planned commands and drives the real EffectEngine. Nothing here decides
/// *whether* to fire - the engine and the session guard already did that - it only translates a
/// command into the engine's two paths:
///   impulses -> PlayVoice (the sequenced-timeline player) at the level band the cue's magnitude falls in
///   continuous -> UpdateContinuous (engage/release, the same path motion forces use)
///
/// A continuous voice is released by sending magnitude 0 through the same effect name, which is the
/// engine's own release contract; inventing a separate stop call would leave the block held.
/// </summary>
public sealed class MozaHapticSink : IHapticSink
{
    // Two buzz variants for the beam's two emitters: the tap cannot say which emitter is live, so each
    // refresh advances the variant. Both sit at the approved 30 ms pitch with a deliberately small
    // offset so the two emitters are distinguishable without either one reading as 'too low'
    // (operator 2026-12-22: 45 ms was too low, 30 ms alone had no difference to feel).
    private static readonly int[] BeamPeriods = { 24, 30 };
    private readonly Dictionary<string, int> _variant = new();
    private readonly Dictionary<string, double> _lastGain = new();

    private readonly EffectEngine _engine;
    private readonly string _axis;
    private readonly Action<string>? _log;

    public int Played { get; private set; }
    public int Released { get; private set; }
    public int Refused { get; private set; }

    public MozaHapticSink(EffectEngine engine, string axis = "y", Action<string>? log = null)
    {
        _engine = engine;
        _axis = axis;
        _log = log;
    }

    public void Play(in HapticCommand c)
    {
        // CRITICAL: the engine's clock is WINDOWS time in seconds (DateTime ticks / 1e7), not the game's
        // tick and not seconds since start. Passing the tap's game tick made LatencyMs() compute about
        // 63 333 000 000 000 ms of "compensation", and the device collapsed every multi-voice gesture.
        var at = EngineNow();

        if (c.Shape == "stop")
        {
            Stop(c.Voice, c.AtMs, c.Note);
            return;
        }

        if (c.Shape == "continuous")
        {
            var period = WeaponVoiceCatalog.ContinuousPeriod(c.Voice);
            if (WeaponVoiceCatalog.IsAlternating(c.Voice))
                period = BeamPeriods[NextVariant(c.Voice)];
            _lastGain[c.Voice] = c.Gain;
            var spec = new EffectSpec(c.Voice, "sine", 0.0, 0, _axis, Continuous: true, PeriodMs: period);
            var signal = _engine.UpdateContinuous(spec, c.Gain, "weapon", c.Voice, at);
            if (signal is null) { Refused++; _log?.Invoke($"refused continuous {c.Voice}"); return; }
            Played++;
            return;
        }

        // W16 (t_037b47fe): a profile table registers each cue voice id LITERALLY at the operator's
        // gain, so the sink plays the id itself — 0.35 stays 0.35. When the id wasn't installed
        // literally (banded-only offline tools), fall back to the banded compat voice. Either path
        // increments Played exactly once, so the counters are identical whichever id served the cue.
        var played = _engine.PlayVoice(c.Voice, "weapon", c.Voice, at);
        if (played is null)
        {
            var banded = WeaponVoiceCatalog.BandedId(c.Voice, WeaponVoiceCatalog.BandOf(c.Gain));
            played = _engine.PlayVoice(banded, "weapon", c.Voice, at);
        }
        if (played is null)
        {
            Refused++;
            Trail($"{c.Voice} REFUSED (not registered) at={c.AtMs}");
            _log?.Invoke($"refused {c.Voice}: not registered with the engine");
            return;
        }
        Played++;
        Trail($"{c.Voice} played gain={c.Gain:0.00} at={c.AtMs}");
    }

    /// <summary>
    /// Sink-level trail: what the engine was actually asked to play, and whether it accepted it. The
    /// fires trail records hits the ENGINE decided to fire; this records whether the SINK could play
    /// them, which is the difference between "we mapped it" and "the stick was driven".
    /// </summary>
    private static void Trail(string line)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EDMozaTap");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "haptic-played.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}\n");
        }
        catch (Exception) { }
    }

    /// <summary>
    /// A held voice was refreshed. For the beam this advances to the other emitter's buzz, so the two
    /// alternate instead of sounding identical for as long as the trigger is down.
    /// </summary>
    public void RefreshContinuous(string voice, long atMs)
    {
        if (!WeaponVoiceCatalog.IsAlternating(voice)) return;
        if (!_lastGain.TryGetValue(voice, out var gain)) return;
        var period = BeamPeriods[NextVariant(voice)];
        var spec = new EffectSpec(voice, "sine", 0.0, 0, _axis, Continuous: true, PeriodMs: period);
        _engine.UpdateContinuous(spec, gain, "weapon", voice, atMs / 1000.0);
        Played++;
    }

    private int NextVariant(string voice)
    {
        var next = _variant.TryGetValue(voice, out var v) ? (v + 1) % BeamPeriods.Length : 0;
        _variant[voice] = next;
        return next;
    }

    /// <summary>
    /// Push zero force through every weapon voice we know about. A bridge killed while a held voice was
    /// engaged leaves the block holding force in the base, and that survives a restart - this is the
    /// sweep that guarantees the stick starts silent.
    /// </summary>
    public void SilenceAll(IEnumerable<string> voices, long atMs)
    {
        foreach (var voice in voices.Distinct(StringComparer.Ordinal))
        {
            var spec = new EffectSpec(voice, "sine", 0.0, 0, _axis, Continuous: true,
                PeriodMs: WeaponVoiceCatalog.ContinuousPeriod(voice));
            _engine.UpdateContinuous(spec, 0.0, "weapon", voice, EngineNow());
        }
    }

    /// <summary>
    /// The engine's own now, in ITS clock domain: UTC DateTime ticks / 10^7 seconds (local time is 18 000 000 ms off in EST). Any other value makes
    /// the engine compensate for a phantom delay (measured: 63933317024731 ms when fed a game tick).
    /// </summary>
    private static double EngineNow() => DateTime.UtcNow.Ticks / 10_000_000.0;

    public void Stop(string voice, long atMs, string reason)
    {
        // The scheduler names the logical voice, but an impulse is PLAYED on its banded id
        // (weapon_multicannon_large_g2). Releasing only the bare voice therefore released a block that
        // was never running, and the real one kept its last force - felt on the stick as a constant
        // forward push that never ended. Release every band plus the base id.
        Released++;
        for (var band = 1; band <= WeaponVoiceCatalog.BandCount; band++)
        {
            var banded = WeaponVoiceCatalog.BandedId(voice, band);
            var bandedSpec = new EffectSpec(banded, "sine", 0.0, 0, _axis, Continuous: true,
                PeriodMs: WeaponVoiceCatalog.ContinuousPeriod(banded));
            _engine.UpdateContinuous(bandedSpec, 0.0, "weapon", banded, EngineNow());
        }

        var spec = new EffectSpec(voice, "sine", 0.0, 0, _axis, Continuous: true,
            PeriodMs: WeaponVoiceCatalog.ContinuousPeriod(voice));
        _engine.UpdateContinuous(spec, 0.0, "weapon", voice, atMs / 1000.0);
    }
}
