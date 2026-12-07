// Revert t_f37994a6: SRV deploy / retrieve (LaunchSRV / DockSRV journal events) are
// back to the flat single-effect constant 0.35/200ms/y recipe the code shipped with —
// the multi-phase bay gesture (t_dcb19c48) does not sync to the real SRV deploy/
// retract animation (operator's in-game VR verdict). These tests pin the flat
// single-effect behavior end to end: the EffectMap journal recipes resolve to a
// single constant 0.35/200ms/y spec with NO phase timeline, the named voice seeds
// (srv_deploy / srv_retrieve) are single-step 1-track voices of that same recipe,
// and the engine plays each journal event as ONE flat one-shot register/send/start
// on a single block. (The multi-phase recipes still exist in EffectTuning as
// preserved-but-UNWIRED documented constants for a possible future re-tune; nothing
// here asserts them.)

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

public class SrvDeployRetrieveVoiceTests : System.IDisposable
{
    public SrvDeployRetrieveVoiceTests() => EffectTuning.ClearRecordedDefaults();
    public void Dispose() => EffectTuning.ClearRecordedDefaults();

    // ---- (a) EffectMap resolves the journal events to the flat single effect ---

    [Fact]
    public void LaunchSRV_In_EffectMap_Resolves_To_Flat_Single_Constant_035_200_Y()
    {
        var spec = EffectMap.ForJournalEvent("LaunchSRV");
        Assert.NotNull(spec);
        Assert.Equal("constant", spec!.EffectType);
        Assert.Equal(0.35, spec.Magnitude, 3);
        Assert.Equal(200, spec.DurationMs);
        Assert.Equal("y", spec.Axis);
        // Flat single-effect — no multi-phase timeline.
        Assert.Null(spec.Phases);
    }

    [Fact]
    public void DockSRV_In_EffectMap_Resolves_To_Flat_Single_Constant_035_200_Y()
    {
        var spec = EffectMap.ForJournalEvent("DockSRV");
        Assert.NotNull(spec);
        Assert.Equal("constant", spec!.EffectType);
        Assert.Equal(0.35, spec.Magnitude, 3);
        Assert.Equal(200, spec.DurationMs);
        Assert.Equal("y", spec.Axis);
        Assert.Null(spec.Phases);
    }

    // ---- (b) the named voice seeds are single-step 1-track voices ------------

    [Fact]
    public void SrvDeploy_Voice_Is_A_Single_Step_Constant_035_200_Y()
    {
        var voice = VoiceLibrary.Seed()[VoiceLibrary.Ids.SrvDeploy];
        Assert.Single(voice.Tracks);
        Assert.Single(voice.Tracks[0].Seq);
        var s = voice.Tracks[0].Seq[0];
        Assert.Equal("constant", s.Type, ignoreCase: true);
        Assert.Equal(0.35, s.Mag, 3);
        Assert.Equal(200, s.DurMs);
        Assert.Equal("y", s.Axis, ignoreCase: true);
    }

    [Fact]
    public void SrvRetrieve_Voice_Is_A_Single_Step_Constant_035_200_Y()
    {
        var voice = VoiceLibrary.Seed()[VoiceLibrary.Ids.SrvRetrieve];
        Assert.Single(voice.Tracks);
        Assert.Single(voice.Tracks[0].Seq);
        var s = voice.Tracks[0].Seq[0];
        Assert.Equal("constant", s.Type, ignoreCase: true);
        Assert.Equal(0.35, s.Mag, 3);
        Assert.Equal(200, s.DurMs);
        Assert.Equal("y", s.Axis, ignoreCase: true);
    }

    // ---- (c) the engine plays each journal event as ONE flat one-shot ---------

    [Fact]
    public void LaunchSRV_Journal_Fires_One_Flat_OneShot_On_One_Block()
    {
        var clock = new MutableClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var first = engine.HandleJournalEvent("LaunchSRV", observedAt: 100.0);
        Assert.NotNull(first);

        // One flat one-shot: register + send + start, no per-phase sends.
        var ops = signals.Select(s => s.Operation).ToList();
        Assert.Equal(new[] { "register", "send", "start" }, ops);
        var send = signals.Single(s => s.Operation == "send");
        Assert.Equal("constant", send.EffectType);
        Assert.Equal(0.35, send.Magnitude, 3);
        Assert.Equal(200, send.DurationMs);
        Assert.Equal("y", send.Axis);
        // Everything on the same block — one contiguous emit, no re-open.
        Assert.All(signals, s => Assert.Equal(send.EffectBlock, s.EffectBlock));
    }

    [Fact]
    public void DockSRV_Journal_Fires_One_Flat_OneShot_On_One_Block()
    {
        var clock = new MutableClock();
        var engine = new EffectEngine(clock.Get(), scoopCadence: TimeSpan.Zero);
        var signals = new List<Signal>();
        engine.Subscribe(signals.Add);
        var first = engine.HandleJournalEvent("DockSRV", observedAt: 100.0);
        Assert.NotNull(first);

        var ops = signals.Select(s => s.Operation).ToList();
        Assert.Equal(new[] { "register", "send", "start" }, ops);
        var send = signals.Single(s => s.Operation == "send");
        Assert.Equal("constant", send.EffectType);
        Assert.Equal(0.35, send.Magnitude, 3);
        Assert.Equal(200, send.DurationMs);
        Assert.Equal("y", send.Axis);
        Assert.All(signals, s => Assert.Equal(send.EffectBlock, s.EffectBlock));
    }

    private sealed class MutableClock { public double Now = 100.0; public Func<double> Get() => () => Now; }
}