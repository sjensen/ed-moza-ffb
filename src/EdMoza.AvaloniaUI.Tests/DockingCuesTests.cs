// Docking-request outcome cues (operator request 2027-01-01).
//
// The station's answer to a docking request gets its own voice pair:
//   DockingGranted -> docking_confirmed : ONE warm buzz  ("good buzz")
//   DockingDenied  -> docking_rejected  : TWO buzzes     ("double buzz")
//
// Contract locked here:
//   - the two voices exist in the seed library with the right SHAPE (step counts,
//     the pause between the two rejection buzzes, the single confirmation pulse);
//   - they are centred on Y (a confirmation must not shove the stick sideways);
//   - a FRESH config binds both outcomes to their voice, so the cue works out of
//     the box — and weapon haptics default ON (both are "product, not opt-in"
//     decisions from the same operator directive).

using System.Linq;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Engine;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class DockingCuesTests
{
    [Fact]
    public void Seed_Has_A_Single_Buzz_For_Confirmed()
    {
        var voice = VoiceLibrary.Seed()[VoiceLibrary.Ids.DockingConfirmed];
        var seq = Assert.Single(voice.Tracks).Seq;
        var step = Assert.Single(seq);

        Assert.Equal("sine", step.Type);                    // a smooth buzz, not a rattle
        Assert.True(step.Mag is > 0 and <= 0.2, "a confirmation cue must stay under the approach workload");
        Assert.Equal(280, step.DurMs);
        Assert.Equal(55, step.PeriodMs);                     // ~18 Hz: reads as a buzz, not a rock
        Assert.Equal("y", step.Axis);                        // centred; never a lateral shove
    }

    [Fact]
    public void Seed_Has_A_Double_Buzz_For_Rejected()
    {
        var voice = VoiceLibrary.Seed()[VoiceLibrary.Ids.DockingRejected];
        var seq = Assert.Single(voice.Tracks).Seq;

        Assert.Equal(3, seq.Count);                          // buzz / pause / buzz
        Assert.Equal("square", seq[0].Type);
        Assert.Equal("square", seq[2].Type);
        Assert.Equal(0.0, seq[1].Mag, 6);                    // the gap between the two buzzes
        Assert.True(seq[1].DurMs > 0, "the pause must be a real timed step, not zero-width");
        Assert.Equal(seq[0].Mag, seq[2].Mag, 6);             // two identical buzzes = a rhythm
        Assert.All(seq, s => Assert.Equal("y", s.Axis));
    }

    [Fact]
    public void Rejected_Is_A_Different_Rhythm_Than_Confirmed()
    {
        var lib = VoiceLibrary.Seed();
        var confirmed = lib[VoiceLibrary.Ids.DockingConfirmed].Tracks[0].Seq;
        var rejected = lib[VoiceLibrary.Ids.DockingRejected].Tracks[0].Seq;

        // The two cues must be distinguishable by PATTERN alone (1 pulse vs 2), so a
        // pilot can tell grant from refusal without reading the HUD.
        Assert.NotEqual(confirmed.Count, rejected.Count);
        Assert.Equal("sine", confirmed[0].Type);
        Assert.Equal("square", rejected[0].Type);
    }

    [Fact]
    public void Fresh_Config_Binds_Both_Docking_Outcomes()
    {
        var cfg = new Config();

        Assert.Equal(VoiceLibrary.Ids.DockingConfirmed, cfg.VoiceBindings["DockingGranted"]);
        Assert.Equal(VoiceLibrary.Ids.DockingRejected, cfg.VoiceBindings["DockingDenied"]);

        // The bound voices must actually exist in the same fresh config, or the binding
        // resolves to nothing (the classic silent-binding defect).
        Assert.True(cfg.Voices.ContainsKey(cfg.VoiceBindings["DockingGranted"]));
        Assert.True(cfg.Voices.ContainsKey(cfg.VoiceBindings["DockingDenied"]));
    }

    [Fact]
    public void Weapons_Default_To_On()
    {
        var cfg = new Config();
        Assert.True(cfg.Weapons.Enabled,
            "operator directive 2027-01-01: weapon haptics ship ON, not as an opt-in");
        Assert.Equal(cfg.ConfigSchemaVersion, ConfigSchemaMigrator.CurrentSchemaVersion);
    }
}
