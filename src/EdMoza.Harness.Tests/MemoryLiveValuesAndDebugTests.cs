// t_6c6bb70a (Live Values panel + verbose-log demotion):
//  - MemoryBridge retains the last read MemorySample so the Diagnostics "Live Values"
//    panel shows the CURRENT values the engine reads, fed from the constant monitor.
//  - The verbose per-field/sample log lines are DEMOTED to debug level: they carry
//    Level="debug" (hidden from the UI Live Log by default) but remain durable to the
//    file when the configured file level admits debug.

using System;
using System.IO;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;

namespace EdMoza.Harness.Tests;

public class MemoryLiveValuesTests
{
    private static MemoryRuntimeConfig Cfg()
        => new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            MemoryForceConfig.Defaults());

    private static MemoryBridge Bridge(EventLog log, IReadOnlyList<MemorySample> samples, StepClock clock)
    {
        var engine = new EffectEngine(() => 100.0);
        var src = new ReplayMotionSource(samples);
        return new MemoryBridge(engine, log, src, Cfg(), () => clock.Next());
    }

    [Fact]
    public void LastSample_Is_Null_Until_A_Sample_Is_Read()
    {
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = Bridge(log, System.Array.Empty<MemorySample>(), clock);
        try { Assert.Null(bridge.LastSample); }
        finally { bridge.Dispose(); }
    }

    [Fact]
    public void LastSample_Reflects_The_Last_Read_Sample()
    {
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var sample = new MemorySample(0.0, VehicleMode.Ship, 85.0, 0.05, -0.02, 0.01, 1.5, -3.2, 12.4);
        var bridge = Bridge(log, new[] { sample }, clock);
        try
        {
            bridge.Tick();
            var last = bridge.LastSample;
            Assert.NotNull(last);
            Assert.Equal(85.0, last!.Speed);
            Assert.Equal(12.4, last!.Yaw);
            Assert.Equal(-3.2, last!.Pitch);
        }
        finally { bridge.Dispose(); }
    }
}

public class MemoryVerboseLogDemotionTests
{
    private static MemoryRuntimeConfig Cfg()
        => new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            MemoryForceConfig.Defaults());

    private static MemoryBridge Bridge(EventLog log, IReadOnlyList<MemorySample> samples, StepClock clock)
    {
        var engine = new EffectEngine(() => 100.0);
        var src = new ReplayMotionSource(samples);
        return new MemoryBridge(engine, log, src, Cfg(), () => clock.Next());
    }

    [Fact]
    public void Sample_Log_Line_Is_Debug_Level()
    {
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = Bridge(log, new[] { MemoryWireFixtures.Sample(0.0, 0.05) }, clock);
        try
        {
            bridge.Tick();
            var line = log.Records()
                .Where(r => r.Source == "mem" && r.Detail.StartsWith("sample surge")).Single();
            Assert.Equal("debug", line.Level);
            Assert.True(line.IsDebug);
        }
        finally { bridge.Dispose(); }
    }

    [Fact]
    public void Sample_Debug_Line_Is_Durable_At_A_Debug_Gated_File()
    {
        // The demotion must NOT lose the evidence: a debug-gated durable file still
        // captures the raw sample line (the operator's "still durable to bridge.log").
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-debug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "mem.log");
        try
        {
            var log = new EventLog();
            log.AttachLogFile(new FileLogSink(file, level: "debug"));
            var clock = new StepClock(0.016);
            var bridge = Bridge(log, new[] { MemoryWireFixtures.Sample(0.0, 0.05) }, clock);
            try { bridge.Tick(); }
            finally { bridge.Dispose(); }
            Assert.Contains("sample surge=0.05", File.ReadAllText(file));
        }
        finally
        {
            try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { }
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Sample_Debug_Line_Is_Suppressed_From_An_Info_Gated_File()
    {
        // The demotion is real at the durable layer too: at a default "info"-gated
        // file the debug sample/field noise does NOT land (the operator's fix), while
        // a debug-gated file keeps it (diagnosability preserved).
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-info-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "mem.log");
        try
        {
            var log = new EventLog();
            log.AttachLogFile(new FileLogSink(file));   // default level "info"
            var clock = new StepClock(0.016);
            var bridge = Bridge(log, new[] { MemoryWireFixtures.Sample(0.0, 0.05) }, clock);
            try { bridge.Tick(); }
            finally { bridge.Dispose(); }
            var text = File.Exists(file) ? File.ReadAllText(file) : "";
            Assert.DoesNotContain("sample surge", text);
        }
        finally
        {
            try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { }
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}

public class HarnessLiveValuesSurfacingTests
{
    /// <summary>A source that always returns the same sample — keeps the background
    /// bridge loop live so the snapshot can observe a deterministic current value.</summary>
    private sealed class ConstantSource : MemorySampleSource
    {
        private readonly MemorySample _sample;
        public ConstantSource(MemorySample sample) => _sample = sample;
        public MemorySample? Sample(double nowSec) => _sample;
    }

    [Fact]
    public void HarnessHost_Surfaces_The_Live_Sample_Through_MemoryStatus()
    {
        // The always-on Live Values panel is fed from the constant monitor: the memory
        // bridge's last sample must reach HarnessSnapshot.Memory.LiveSample.
        var sample = new MemorySample(0.0, VehicleMode.Ship, 90.0, 0.2, -0.1, 0.05, 2.0, -4.0, 8.0);
        var host = new HarnessHost(memorySourceOverride: new ConstantSource(sample));
        try
        {
            Assert.Null(host.StartLive(LiveValuesCfg()));
            var live = WaitForLiveSample(host);
            Assert.NotNull(live);
            Assert.Equal(90.0, live!.Speed);
            Assert.Equal(8.0, live!.Yaw);
            Assert.Equal(-4.0, live!.Pitch);
        }
        finally { host.Stop(); }
    }

    private static EngineRuntimeConfig LiveValuesCfg()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var mem = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml",
            OffsetDataCatalog.BundledGameVersion(), 30,
            new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120));
        return new EngineRuntimeConfig(dir, 1.0, new EffectSpec[0], mem);
    }

    private static MemorySample? WaitForLiveSample(HarnessHost host, int timeoutMs = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var s = host.MemoryStatus.LiveSample;
            if (s is not null) return s;
            Thread.Sleep(10);
        }
        return null;
    }
}