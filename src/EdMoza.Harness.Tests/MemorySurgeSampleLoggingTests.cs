// DIAG memory-reader liveness (t_e64dfc4b, operator TS-BLOCKER 2026-09-24 20:27):
// Until this card, mem:Surge only logged on start/release ops — no line reported
// what the Surge SAMPLE actually reads while flying, so the operator could not
// tell whether the memory reader is alive (real-but-low below threshold, flat/
// zero, or NaN offset-misread sanity-gated). These tests pin the per-sample
// reporting added in MemoryBridge.Tick(): a rate-limited (~1/sec) line carrying
// the RAW MemorySample.Surge, emitted even when no force fires, routed through
// EventLog.LogLine so it reaches BOTH the durable FileLogSink and the live log.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Memory.Models;

namespace EdMoza.Harness.Tests;

public class MemorySurgeSampleLoggingTests
{
    private static MemoryRuntimeConfig Cfg()
        => new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", "", 30,
            MemoryForceConfig.Defaults());   // Surge channel, threshold 0.15 G

    private static MemoryBridge Bridge(EventLog log, IReadOnlyList<MemorySample> samples, StepClock clock)
    {
        var engine = new EffectEngine(() => 100.0);
        var src = new ReplayMotionSource(samples);
        return new MemoryBridge(engine, log, src, Cfg(), () => clock.Next());
    }

    /// <summary>Only the mem: source's raw sample lines (attach uses source "mem"
    /// too, so match on the "sample surge" detail prefix, not just the source).</summary>
    private static List<LogRecord> SampleSurgeLines(EventLog log)
        => log.Records().Where(r => r.Source == "mem"
            && r.Detail.StartsWith("sample surge", StringComparison.Ordinal)).ToList();

    [Fact]
    public void Below_Threshold_Read_Logs_Raw_Value_And_Category()
    {
        var log = new EventLog();
        var clock = new StepClock(0.016);   // SampleHz-style ~62.5 Hz ticks
        var bridge = Bridge(log, new[] { MemoryWireFixtures.Sample(0.0, 0.05) }, clock);
        try
        {
            bridge.Tick();
            var line = Assert.Single(SampleSurgeLines(log));
            Assert.Contains("sample surge=0.05", line.Detail);
            Assert.Contains("(below 0.15 threshold)", line.Detail);
        }
        finally { bridge.Dispose(); }
    }

    [Fact]
    public void Flat_Zero_Read_Logs_Clean_Zero_Category()
    {
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = Bridge(log, new[] { MemoryWireFixtures.Sample(0.0, 0.0) }, clock);
        try
        {
            bridge.Tick();
            var line = Assert.Single(SampleSurgeLines(log));
            Assert.Contains("sample surge=0.00", line.Detail);
            Assert.Contains("(flat/zero)", line.Detail);
        }
        finally { bridge.Dispose(); }
    }

    [Fact]
    public void NaN_Read_Logs_Sanity_Gated_Misread_Category()
    {
        // A vendor-offset misread surfaces as NaN; the sanity gate would swallow
        // it into silence. The sample line must expose it rather than hide it.
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = Bridge(log, new[] { MemoryWireFixtures.Sample(0.0, double.NaN) }, clock);
        try
        {
            bridge.Tick();
            var line = Assert.Single(SampleSurgeLines(log));
            Assert.Contains("sample surge=NaN", line.Detail);
            Assert.Contains("(misread -> sanity-gated)", line.Detail);
        }
        finally { bridge.Dispose(); }
    }

    // ---------------------------------------------------------------------
    // LIVE DIAG LIGHTENING (t_d06f1838): the raw sample line, even though
    // rate-limited to ~1/sec, still climbs when a misread persists — and a wall
    // of `sample surge=NaN` lines is a PERF SUSPECT for journal/UI lag (a ~20Hz
    // lifecycle flood can starve the render thread). Gate the line to
    // CHANGE-ONLY: emit when the reported value/category changes OR as a slow
    // heartbeat, so a persistent stale read is ONE adjacent line, never a flood.
    // The NaN line also now carries the SPEED read so the operator can tell a
    // Surge-only misread (struct fine, one field stale) from a whole-struct
    // misread (everything stale) in a single file grep.
    // ---------------------------------------------------------------------

    [Fact]
    public void Persistent_NaN_Misread_Flogs_Once_Not_One_Line_A_Second()
    {
        // The exact flood shape reported on the live box: a sustained NaN misread.
        // 130 ticks at 0.016s span just over two seconds. Change-only gating must
        // emit EXACTLY ONE adjacent line (the first), not one line per second of
        // the same stale read.
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var samples = new List<MemorySample>();
        for (int i = 0; i < 130; i++) samples.Add(MemoryWireFixtures.Sample(i, double.NaN));
        var bridge = Bridge(log, samples, clock);
        try
        {
            for (int i = 0; i < 130; i++) bridge.Tick();
            var lines = SampleSurgeLines(log);
            var only = Assert.Single(lines);
            Assert.Contains("sample surge=NaN", only.Detail);
        }
        finally { bridge.Dispose(); }
    }

    [Fact]
    public void Misread_To_Real_Transition_Logs_Both_Adjacent_Lines()
    {
        // A transition (NaN -> real) must be visible: two adjacent lines, not one.
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var samples = new List<MemorySample>
        {
            MemoryWireFixtures.Sample(0.00, double.NaN),
            MemoryWireFixtures.Sample(0.016, double.NaN),
            MemoryWireFixtures.Sample(0.032, 0.05),   // recovered
            MemoryWireFixtures.Sample(0.048, 0.05),
        };
        var bridge = Bridge(log, samples, clock);
        try
        {
            for (int i = 0; i < samples.Count; i++) bridge.Tick();
            var lines = SampleSurgeLines(log);
            Assert.Equal(2, lines.Count);
            Assert.Contains("sample surge=NaN", lines[0].Detail);
            Assert.Contains("sample surge=0.05", lines[1].Detail);
        }
        finally { bridge.Dispose(); }
    }

    [Fact]
    public void Unchanged_Value_Still_Lives_On_As_A_Heartbeat()
    {
        // Change-only must not go silent forever — a healthy-but-flat reader still
        // needs to breathe. A constant 0.05 G read over 6 seconds of ticks logs the
        // first line (change) plus ONE heartbeat (~5s), never one line per second.
        var log = new EventLog();
        var clock = new StepClock(0.1);
        var samples = new List<MemorySample>();
        for (int i = 0; i < 60; i++) samples.Add(MemoryWireFixtures.Sample(i * 0.1, 0.05));
        var bridge = Bridge(log, samples, clock);
        try
        {
            for (int i = 0; i < 60; i++) bridge.Tick();
            var lines = SampleSurgeLines(log);
            Assert.Equal(2, lines.Count);
        }
        finally { bridge.Dispose(); }
    }

    [Fact]
    public void NaN_Line_Carries_The_Speed_As_Surge_Only_Misread_Proof()
    {
        // The Surf-stale-vs-whole-struct diagnostic: the misread line must include
        // the Speed read so a grep answers "is only one field stale?" A Surge-only
        // misread keeps speed real; a whole-struct misread shows speed=NaN too.
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var bridge = Bridge(log, new[] { MemoryWireFixtures.Sample(0.0, double.NaN, /*speed*/ 120.0) }, clock);
        try
        {
            bridge.Tick();
            var line = Assert.Single(SampleSurgeLines(log));
            Assert.Contains("surge=NaN", line.Detail);
            Assert.Contains("speed=120", line.Detail);
        }
        finally { bridge.Dispose(); }
    }

    [Fact]
    public void Sample_Line_Is_Rate_Limited_To_About_Once_Per_Second()
    {
        // 64 ticks at 0.016s span just over one second (t=0..1.008). The throttle
        // must emit ~2 lines (t≈0 and t≈1.008), NOT one per 30Hz-style tick.
        var log = new EventLog();
        var clock = new StepClock(0.016);
        var samples = new List<MemorySample>();
        for (int i = 0; i < 130; i++) samples.Add(MemoryWireFixtures.Sample(i, 0.05));
        var bridge = Bridge(log, samples, clock);
        try
        {
            for (int i = 0; i < 64; i++) bridge.Tick();

            var lines = SampleSurgeLines(log);
            Assert.True(lines.Count >= 1 && lines.Count <= 3,
                $"expected ~2 sample lines over ~1s of ticks, got {lines.Count}");
            // Tight proof this is a throttle, not per-tick spam at 30Hz+.
            Assert.True(lines.Count < 10,
                "sample surge line must be rate-limited (~1/sec), not one per tick");
        }
        finally { bridge.Dispose(); }
    }

    [Fact]
    public void Sample_Line_Reaches_The_Durable_File_Sink()
    {
        // Routed through EventLog.LogLine => mirrored to the attached FileLogSink as
        // well as the in-memory log. The line is now DEBUG level (t_6c6bb70a), so it is
        // durable when the file level admits debug (the operator's "still durable to
        // bridge.log"); see MemoryVerboseLogDemotionTests for the info-gate suppression.
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-surge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "mem.log");
        try
        {
            var log = new EventLog();
            log.AttachLogFile(new FileLogSink(file, level: "debug"));   // admits debug detail
            var clock = new StepClock(0.016);
            var bridge = Bridge(log, new[] { MemoryWireFixtures.Sample(0.0, 0.05) }, clock);
            try { bridge.Tick(); }
            finally { bridge.Dispose(); }

            var text = File.ReadAllText(file);
            Assert.Contains("sample surge=0.05", text);
            Assert.Contains("(below 0.15 threshold)", text);
        }
        finally
        {
            try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { }
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}