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
        var at = c.AtMs / 1000.0;   // the engine's clock is seconds; captures are milliseconds

        if (c.Shape == "continuous")
        {
            var spec = new EffectSpec(c.Voice, "sine", 0.0, 0, _axis, Continuous: true, PeriodMs: 50);
            var signal = _engine.UpdateContinuous(spec, c.Gain, "weapon", c.Voice, at);
            if (signal is null) { Refused++; _log?.Invoke($"refused continuous {c.Voice}"); return; }
            Played++;
            return;
        }

        // W16 (t_037b47fe): a profile table registers each cue voice id LITERALLY at the operator's
        // gain, so the sink plays the id itself — 0.35 stays 0.35. When the id wasn't installed
        // literally (banded-only offline tools), fall back to the banded compat voice; Played and
        // Refused counts are identical either way because a play increments exactly once.
        if (_engine.PlayVoice(c.Voice, "weapon", c.Voice, at) is not null)
        {
            Played++;
            return;
        }
        var voiceId = WeaponVoiceCatalog.BandedId(c.Voice, WeaponVoiceCatalog.BandOf(c.Gain));
        if (_engine.PlayVoice(voiceId, "weapon", c.Voice, at) is not null)
        {
            Played++;
            return;
        }
        Refused++;
        _log?.Invoke($"refused {c.Voice}: not registered with the engine");
    }

    public void Stop(string voice, long atMs, string reason)
    {
        var spec = new EffectSpec(voice, "sine", 0.0, 0, _axis, Continuous: true, PeriodMs: 50);
        _engine.UpdateContinuous(spec, 0.0, "weapon", voice, atMs / 1000.0);
        Released++;
    }
}
