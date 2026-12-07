using System;
using System.Globalization;
using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests;
/// <summary>
/// t_logflood (2026-10-16) end-to-end regression: the change-gated thrust telemetry
/// line must reach the EventLog on the live bridge path, and the sway (X) channel must
/// be genuinely softer than the surge (Y) channel for the same constant input (0.8/0.8
/// diagonal) while Y keeps its full calibration (never weakened by the soft scale).
/// </summary>
public class ThrustTelemetryTests
{
    [Fact]
    public void ThrustTelemetryLine_Hits_EventLog_And_XIsSofter()
    {
        var log = new EventLog(2000);
        var engine = new EffectEngine(() => 100.0);
        var cfg = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            MemoryForceConfig.Defaults(), SurvivorBases: null,
            Atmosphere: AtmosphereForceConfig.Off(),
            Translation: MotionTranslationConfig.Defaults());
        var src = new ReplayMotionSource(Enumerable.Range(0, 400).Select(i =>
            TranslationFixtures.Sample(i * 0.05, surge: 0.8, sway: 0.8)).ToList());
        var clock = new StepClock(0.050);
        var bridge = new MemoryBridge(engine, log, src, cfg, () => clock.Next());
        for (int i = 0; i < 300; i++) bridge.Tick();
        var lines = log.Records().Where(r => r.Source == "thrust").Select(r => r.Detail).ToList();
        Assert.True(lines.Count > 0, "thrust telemetry line must reach the EventLog");
        var last = lines.Last();
        Assert.Contains("thrust: surge=", last);
        Assert.Contains("wire Y=", last);
        Assert.Contains("X=", last);
        var yS = last.Split("wire Y=")[1].Split(" X=")[0];
        var xS = last.Split("wire Y=")[1].Split(" X=")[1].Split(' ')[0];
        double y = double.Parse(yS, CultureInfo.InvariantCulture);
        double x = double.Parse(xS, CultureInfo.InvariantCulture);
        Assert.True(x < y, $"X={x} must be below Y={y} (sway softer via 0.6 soft-scale)");
        Assert.InRange(y, 0.30, 0.34);   // t_boostcurve Option B: 0.8/0.8 diag -> Y ~0.32 split share
        bridge.Dispose();
    }
}