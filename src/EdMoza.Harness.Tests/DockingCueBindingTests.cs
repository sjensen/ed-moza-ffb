// Docking-request outcome cues — ENGINE level (operator request 2027-01-01).
//
// The config seeds two bindings: DockingGranted -> docking_confirmed (one buzz),
// DockingDenied -> docking_rejected (two buzzes). This proves the resolution seam
// actually plays the named voice for those two journal events, and that the
// refusal really is a DOUBLE buzz on the wire (two non-zero square sends with a
// silence between them), not a single louder one.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class DockingCueBindingTests : IDisposable
{
    private readonly List<Signal> _signals = new();
    private readonly EffectEngine _engine;

    public DockingCueBindingTests()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine = new EffectEngine();
        _engine.Subscribe(s => { lock (_signals) _signals.Add(s); });
        _engine.SetVoices(VoiceLibrary.Seed());
        _engine.SetVoiceBindings(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DockingGranted"] = VoiceLibrary.Ids.DockingConfirmed,
            ["DockingDenied"] = VoiceLibrary.Ids.DockingRejected,
        });
    }

    public void Dispose()
    {
        EffectTuning.ClearRecordedDefaults();
        _engine.Reset();
    }

    private List<Signal> Sends()
    {
        lock (_signals) return _signals.Where(s => s.Operation == "send").ToList();
    }

    private List<Signal> SendsNamed(string name)
    {
        lock (_signals) return _signals.Where(s => s.Operation == "send" && s.EffectName == name).ToList();
    }

    private static double Now() => DateTime.UtcNow.Ticks / 10_000_000.0;

    [Fact]
    public void DockingGranted_Plays_The_Confirmed_Buzz()
    {
        _engine.HandleJournalEvent("DockingGranted", observedAt: Now());

        var sends = SendsNamed(VoiceLibrary.Ids.DockingConfirmed);
        Assert.NotEmpty(sends);
        Assert.Single(sends);                                   // ONE buzz, never a double
        Assert.Equal("sine", sends[0].EffectType);
        Assert.Equal("y", sends[0].Axis);
        // The flat DockingGranted recipe must NOT also fire — the binding replaces it.
        Assert.DoesNotContain(Sends(), s => s.EffectName == "DockingGranted");
    }

    [Fact]
    public void DockingDenied_Plays_A_Double_Buzz()
    {
        _engine.HandleJournalEvent("DockingDenied", observedAt: Now());

        // Phase 0 fires synchronously; the pause and the second buzz arrive on the
        // cadence timer, so wait on REAL elapsed time for the second audible pulse.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline &&
               SendsNamed(VoiceLibrary.Ids.DockingRejected).Count(s => s.Magnitude > 0) < 2)
            Thread.Sleep(25);

        var sends = SendsNamed(VoiceLibrary.Ids.DockingRejected);
        Assert.True(sends.Count >= 2,
            $"a refusal must read as TWO buzzes on the wire; saw {sends.Count} send(s)");

        var buzzing = sends.Where(s => s.Magnitude > 0).ToList();
        Assert.Equal(2, buzzing.Count);                          // two audible pulses...
        Assert.All(buzzing, s => Assert.Equal("square", s.EffectType));
        Assert.All(buzzing, s => Assert.Equal("y", s.Axis));

        Assert.DoesNotContain(Sends(), s => s.EffectName == "DockingDenied");  // flat recipe replaced
    }
}
