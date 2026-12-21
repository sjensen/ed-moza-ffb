// M3-MEM-WIRE overlap gate: the memory-motion path samples a configured channel
// only when it is a recognized motion surface — the overlap map is the sampling
// authority. Unknown channels are refused (before any process attach), and the
// resolved profile exposes the channel's DCS force character for diagnostics.
// These run against the composition: HarnessHost.StartLive with the harness
// memory kill-switch on and a REAL process-memory provider.

using System;
using System.IO;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Memory.Mapping;
using EdMoza.Memory.Offsets;

namespace EdMoza.Harness.Tests;

/// <summary>Overlap-map resolution + the HarnessHost memory-gate wiring.</summary>
public class MemoryOverlapTests
{
    private static MemoryRuntimeConfig Mem(string channel, string? gameVersion = null)
    {
        var version = gameVersion ?? OffsetDataCatalog.BundledGameVersion();
        return new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml", version, 30,
            new MemoryForceConfig(true, channel, "both", 0.0, 0.5, 0.8, 1.0, 80, 120));
    }

    private static EngineRuntimeConfig Cfg(MemoryRuntimeConfig mem)
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-overlap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new EngineRuntimeConfig(dir, 1.0, new EffectSpec[0], mem);
    }

    // --- overlap-map resolution ----------------------------------------------

    [Fact]
    public void Known_Channel_Resolves_A_Profile_Through_The_Map()
    {
        var p = OverlapMap.ResolveChannel("Surge");
        Assert.NotNull(p);
        Assert.Equal("Surge", p!.Channel);
        Assert.True(p.Actions.Count > 0);
        Assert.True(p.Known);
    }

    [Fact]
    public void Case_And_Whitespace_Are_Normalized_To_Canonical()
    {
        Assert.Equal("Surge", OverlapMap.CanonicalChannel("  sUrGe "));
        Assert.Equal(OverlapMap.ForSignal("Surge").Count,
            OverlapMap.ResolveChannel("surge")!.Actions.Count);
    }

    [Fact]
    public void Unknown_Channel_Is_Rejected_By_The_Map()
    {
        Assert.Null(OverlapMap.ResolveChannel("SillyCow"));
        Assert.Null(OverlapMap.ResolveChannel(""));
        Assert.Null(OverlapMap.ResolveChannel(null));
    }

    // --- HarnessHost gate wiring ----------------------------------------------

    [Fact]
    public void StartMemory_Unknown_Channel_Reports_No_Overlap_Without_Attach()
    {
        var host = new HarnessHost();   // default NoMemoryView: gate fires before any attach
        try
        {
            var err = host.StartLive(Cfg(Mem("SillyCow")));
            Assert.Null(err);
            Assert.Equal("no-overlap", host.MemoryStatus.State);
            Assert.True(host.MemoryStatus.Enabled);
        }
        finally { host.Stop(); }
    }

    [Fact]
    public void Live_Provider_Reports_No_Process_When_Game_Absent()
    {
        // Real provider wired like the shipped composition root, but EliteDangerous64
        // is not running -> the read path reports no-process (never manufactures a force).
        var host = new HarnessHost(viewProvider: ProcessMemoryViewProvider.Instance());
        try
        {
            var err = host.StartLive(Cfg(Mem("Surge")));
            Assert.Null(err);
            Assert.Equal("no-process", host.MemoryStatus.State);
            var overlap = host.MemoryOverlap;
            Assert.NotNull(overlap);
            Assert.Equal("Surge", overlap!.Channel);
        }
        finally { host.Stop(); }
    }

    [Fact]
    public void Stale_GameVersion_Reports_No_Signal_Not_Garbage()
    {
        var host = new HarnessHost();
        try
        {
            var err = host.StartLive(Cfg(Mem("Surge", gameVersion: "9.9.9.9")));
            Assert.Null(err);
            Assert.Equal("stale", host.MemoryStatus.State);
        }
        finally { host.Stop(); }
    }

    [Fact]
    public void Stop_Resets_Memory_Overlap_And_Status()
    {
        var host = new HarnessHost(viewProvider: ProcessMemoryViewProvider.Instance());
        host.StartLive(Cfg(Mem("Surge")));
        Assert.Equal("no-process", host.MemoryStatus.State);
        host.Stop();
        Assert.Equal("off", host.MemoryStatus.State);
        Assert.Null(host.MemoryOverlap);
    }

    // --- W12 offsets-startup log (t_ea1c11b8) ----------------------------------

    [Fact]
    public void StartMemory_Logs_The_Loaded_Offsets_Version_At_Info()
    {
        // The bundled table was a silent-failure source: the 4.5.0.2 fix replaced
        // EdMoza.Memory.dll while the old XML stayed on disk beside the exe, so the
        // "fixed" build kept reading the dead table. Startup must NAME what was
        // actually loaded, at info level so the default-gated bridge.log carries it.
        var host = new HarnessHost();   // NoMemoryView: table loads; attach reports no-process
        try
        {
            var err = host.StartLive(Cfg(Mem("Surge")));
            Assert.Null(err);
            Assert.Equal("no-process", host.MemoryStatus.State);

            var line = host.Log.Records().FirstOrDefault(
                r => r.Source == "mem" && r.Detail.Contains("offsets", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(line);
            Assert.Equal("info", line!.Level);
            // The line must name the table the host ACTUALLY loaded — same seam
            // (LoadWagnard + SelectGameModeTable) the production route used.
            var loaded = OffsetDataCatalog.SelectGameModeTable(OffsetDataCatalog.LoadWagnard());
            Assert.NotNull(loaded);
            Assert.Contains(loaded!.GameVersion, line.Detail);
            Assert.Contains(loaded.Source, line.Detail);
        }
        finally { host.Stop(); }
    }
}