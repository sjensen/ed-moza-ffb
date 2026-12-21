// W13 rework (t_eab859f7) — CRITICAL regression: gate memory service on the LIVE
// version + the picker verdict.
//
// Audit evidence (judge probe, journal `Fileheader gameversion` controlled):
//   live 4.6.0.1 / 4.5.0.3 / 5.0.0.0, config.GameVersion='' with autoUpdateOffsets=false
//   -> only a warn line, then the stale bundled 4.5.0.2 table was served and the live
//      memory source was CONSTRUCTED (status.enabled=True state=no-process).
//   Only the config text box gated; the live journal version never did.
//
// These tests drive the SAME path host-level, journal-controlled: the newest journal's
// Fileheader IS the live version. They attach a provider that WOULD succeed, so a
// constructed source is observable (state would go on/live) — the refusal must be a
// real refusal, not the usual "no process".
//
// MAJOR: a mid-session version change must either re-apply the new table to the LIVE
// source (proved by a read) or plainly say a restart is required — never log "adopted"
// while the running source keeps the old table.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;
using Xunit;

namespace EdMoza.Harness.Tests;

public class MemoryVersionGateTests
{
    private static int _seq;

    // ---- live view: a synthetic memory map (pointer slot + float cells) ----
    // Chains use the real community shape (deref a 64-bit pointer at every offset but the
    // last, add the last offset, read a float32), so a Base-0 table with TWO offsets walks
    // slot 0x40 → 0x1000 and then floats at 0x1000+<last offset>.

    private const long PointerSlot = 0x40;
    private const long StructBase = 0x1000;

    private sealed class SyntheticMemory : MemoryView
    {
        private readonly Dictionary<long, long> _ptrs;
        private readonly Dictionary<long, float> _floats;
        public SyntheticMemory(Dictionary<long, long> ptrs, Dictionary<long, float> floats)
        { _ptrs = ptrs; _floats = floats; }
        public long ReadPointer(long address) => _ptrs.TryGetValue(address, out var v) ? v : 0L;
        public float ReadFloat(long address) => _floats.TryGetValue(address, out var v) ? v : float.NaN;
    }

    /// <summary>A provider that ALWAYS attaches. If the gate lets a memory source be
    /// constructed, the status flips to on/live — so "no attachable source" is provable.</summary>
    private sealed class AlwaysAttachProvider(MemoryView view) : MemoryViewProvider
    {
        public MemoryView? Attach(string processName) => view;
        public long? ResolvePid(string processName) => 4242;
    }

    private const long SpeedAOffset = 0x100;   // table A's last offset
    private const long SpeedBOffset = 0x200;   // table B's last offset

    private static float SpeedAt(long lastOffset) => lastOffset == SpeedBOffset ? 642.0f : 111.0f;

    private static SyntheticMemory LiveView()
    {
        var floats = new Dictionary<long, float>();
        foreach (var last in new[] { SpeedAOffset, SpeedBOffset })
        {
            floats[StructBase + last] = SpeedAt(last);          // Speed
            floats[StructBase + last + 0x10] = 0.1f;            // Surge
            floats[StructBase + last + 0x14] = 0.1f;            // Sway
            floats[StructBase + last + 0x18] = 0.1f;            // Heave
            floats[StructBase + last + 0x1C] = 0.1f;            // Roll
            floats[StructBase + last + 0x20] = 0.1f;            // Pitch
            floats[StructBase + last + 0x24] = 0.1f;            // Yaw
        }
        return new SyntheticMemory(new Dictionary<long, long> { [PointerSlot] = StructBase }, floats);
    }

    // ---- journal + cache fixtures ----

    private static string MakeDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(),
            "edmoza-vgate-" + tag + "-" + (DateTime.UtcNow.Ticks + (++_seq)));
        Directory.CreateDirectory(d);
        return d;
    }

    private static string Fileheader(string version)
        => $"{{\"timestamp\":\"2026-12-20T12:00:00Z\",\"event\":\"Fileheader\",\"gameversion\":\"{version}\",\"build\":\"r000000\",\"language\":\"English/GB\"}}\n";

    private static string LoadGame(string version)
        => $"{{\"timestamp\":\"2026-12-20T12:00:01Z\",\"event\":\"LoadGame\",\"GameVersion\":\"{version}\",\"Commander\":\"TEST\"}}\n";

    private static string JournalPath(string dir)
        => Path.Combine(dir, "Journal.2026-12-20T120000.01.log");

    private static string WriteJournal(string dir, string version)
    {
        var p = JournalPath(dir);
        File.WriteAllText(p, Fileheader(version));
        return p;
    }

    /// <summary>A selectable offsets doc (data-dir/cache shape: root version attribute) whose
    /// chains walk pointer slot 0x40 → the struct at 0x1000 and read each field at
    /// <paramref name="lastOffset"/> (+ field delta).</summary>
    private static string TableXml(string version, long lastOffset)
        => $"""
            <pointers version="{version}">
              <Odyssey>
                <Speed Offsets="2" Offset_0="{PointerSlot:X}" Offset_1="{lastOffset:X}"/>
                <Surge Offsets="2" Offset_0="{PointerSlot:X}" Offset_1="{lastOffset + 0x10:X}"/>
                <Sway Offsets="2" Offset_0="{PointerSlot:X}" Offset_1="{lastOffset + 0x14:X}"/>
                <Heave Offsets="2" Offset_0="{PointerSlot:X}" Offset_1="{lastOffset + 0x18:X}"/>
                <Roll Offsets="2" Offset_0="{PointerSlot:X}" Offset_1="{lastOffset + 0x1C:X}"/>
                <Pitch Offsets="2" Offset_0="{PointerSlot:X}" Offset_1="{lastOffset + 0x20:X}"/>
                <Yaw Offsets="2" Offset_0="{PointerSlot:X}" Offset_1="{lastOffset + 0x24:X}"/>
              </Odyssey>
            </pointers>
            """;

    private static void WriteCacheTable(string cacheRoot, string version, long lastOffset)
    {
        var dir = Path.Combine(cacheRoot, version);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "EliteDangerous64_Offsets.xml"),
            TableXml(version, lastOffset));
    }

    private static EngineRuntimeConfig Cfg(string telemetryDir, string configVersion = "",
        bool autoUpdate = false)
        => new EngineRuntimeConfig(
            telemetryDir, 1.0, new EffectSpec[0],
            Memory: new MemoryRuntimeConfig(
                Enabled: true, ProcessName: "EliteDangerous64", Source: "wagnard-xml",
                GameVersion: configVersion,      // blank: the journal is authoritative
                SampleHz: 30, Force: MemoryForceConfig.Defaults(),
                AutoUpdateOffsets: autoUpdate));

    private static void WaitFor(Func<bool> cond, double timeoutSec, string what)
    {
        var deadline = DateTime.UtcNow.Ticks / 10_000_000.0 + timeoutSec;
        while (!cond() && DateTime.UtcNow.Ticks / 10_000_000.0 < deadline) Thread.Sleep(20);
        Assert.True(cond(), "timed out waiting for " + what);
    }

    // ---------- CRITICAL: no table → no memory source, visible status ----------

    [Theory]
    [InlineData("4.6.0.1")]   // audit A1 — minor drift
    [InlineData("4.5.1.0")]   // patch drift
    [InlineData("5.0.0.0")]   // audit A3 — major drift
    [InlineData("9.9.9.9")]
    public void Live_Version_With_No_Table_Never_Produces_An_Attachable_Source(string live)
    {
        var dir = MakeDir("refuse");
        WriteJournal(dir, live);
        var host = new HarnessHost(viewProvider: new AlwaysAttachProvider(LiveView()));
        try
        {
            var err = host.StartLive(Cfg(dir));
            Assert.Null(err);

            var st = host.MemoryStatus;
            Assert.Equal("stale", st.State);            // REFUSED, not served
            Assert.Equal("none", st.Source);
            Assert.Equal(0, st.Signals);
            Assert.Null(st.AttachedPid);
            Assert.False(st.OffsetsVerified);
            Assert.Equal("stale", st.OffsetsVerdict);
            Assert.Equal(live, st.LiveGameVersion);
            Assert.NotNull(st.StatusDetail);
            Assert.Contains("no offset table", st.StatusDetail!, StringComparison.OrdinalIgnoreCase);

            // The provider WOULD attach; a constructed source proves itself in the log.
            Assert.DoesNotContain(host.Log.Records(),
                r => r.Detail.Contains("mem: attached", StringComparison.Ordinal));
        }
        finally { host.Stop(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void Refused_Live_Version_Is_Visible_In_MemoryStatus_Not_Just_A_Log_Line()
    {
        var dir = MakeDir("visible");
        WriteJournal(dir, "4.6.0.1");
        var host = new HarnessHost(viewProvider: new AlwaysAttachProvider(LiveView()));
        try
        {
            host.StartLive(Cfg(dir));

            var st = host.MemoryStatus;
            // The operator-facing readout must carry the live version, the table it
            // refused, and the reason — a warn line in bridge.log is not enough.
            Assert.Equal("4.6.0.1", st.LiveGameVersion);
            Assert.Equal(OffsetDataCatalog.BundledGameVersion(), st.TableVersion);
            Assert.Contains("4.6.0.1", st.StatusDetail!);
            Assert.Contains(OffsetDataCatalog.BundledGameVersion(), st.StatusDetail!);
        }
        finally { host.Stop(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void Config_Version_No_Longer_Gates_Alone_The_Live_Version_Does()
    {
        // Audit A4: config said 5.0.0.0 and the host refused. The inverse is the bug —
        // config matches the bundled table while the LIVE journal version has no table:
        // that must refuse too (it used to serve).
        var dir = MakeDir("config-vs-live");
        WriteJournal(dir, "4.6.0.1");
        var host = new HarnessHost(viewProvider: new AlwaysAttachProvider(LiveView()));
        try
        {
            host.StartLive(Cfg(dir, configVersion: OffsetDataCatalog.BundledGameVersion()));

            Assert.Equal("stale", host.MemoryStatus.State);
            Assert.Equal("4.6.0.1", host.MemoryStatus.LiveGameVersion);
        }
        finally { host.Stop(); Directory.Delete(dir, true); }
    }

    // ---------- requirement 2: point drift may serve, but is UNVERIFIED ----------

    [Fact]
    public void Point_Drift_Is_Served_With_Validation_And_Marked_Unverified()
    {
        var dir = MakeDir("point");
        WriteJournal(dir, "4.5.0.3");   // bundled tag is 4.5.0.2 — same 4.5.0
        var host = new HarnessHost(viewProvider: new AlwaysAttachProvider(LiveView()));
        try
        {
            var err = host.StartLive(Cfg(dir));
            Assert.Null(err);

            var st = host.MemoryStatus;
            Assert.NotEqual("stale", st.State);
            Assert.Equal("point-drift", st.OffsetsVerdict);
            Assert.False(st.OffsetsVerified);
            Assert.Contains("unverified", st.StatusDetail!, StringComparison.OrdinalIgnoreCase);
            // The operator is warned that what is served is not a verified match.
            Assert.Contains(host.Log.Records(), r => r.Detail.Contains("verdict=point-drift"));
        }
        finally { host.Stop(); Directory.Delete(dir, true); }
    }

    // ---------- MAJOR: mid-session change either applies or says restart ----------

    [Fact]
    public void MidSession_Version_Change_With_A_Table_ReApplies_It_Proved_By_A_Read()
    {
        var dir = MakeDir("midadopt");
        var cacheRoot = Path.Combine(dir, "cache");
        WriteJournal(dir, "4.5.0.2");
        WriteCacheTable(cacheRoot, "4.5.0.2", SpeedAOffset);   // startup table reads 111
        WriteCacheTable(cacheRoot, "4.5.0.3", SpeedBOffset);   // mid-session table reads 642

        var host = new HarnessHost(viewProvider: new AlwaysAttachProvider(LiveView()),
            offsetsCacheRoot: cacheRoot, offsetsFetcher: null);
        try
        {
            Assert.Null(host.StartLive(Cfg(dir)));

            WaitFor(() => host.MemoryStatus.State == "on"
                && host.MemoryStatus.LiveSample?.Speed is double s0 && Math.Abs(s0 - 111.0) < 0.01,
                5.0, "live attach reading the startup table (Speed 111)");

            // In-session ED update: the journal's LoadGame carries the new build.
            File.AppendAllText(JournalPath(dir), LoadGame("4.5.0.3"));

            WaitFor(() => host.MemoryStatus.TableVersion == "4.5.0.3", 5.0,
                "mid-session table adoption");

            // THE proof: the running source now reads through the NEW table.
            WaitFor(() => host.MemoryStatus.LiveSample?.Speed is double s1 && Math.Abs(s1 - 642.0) < 0.01,
                5.0, "post-adoption live read through the new table (Speed 642)");

            Assert.True(host.MemoryStatus.OffsetsVerified,
                "a same-build-table match is a verified adoption");
            Assert.Contains(host.Log.Records(),
                r => r.Detail.Contains("applied to the live source", StringComparison.Ordinal));
            Assert.DoesNotContain(host.Log.Records(),
                r => r.Detail.Contains("RESTART required", StringComparison.Ordinal));
        }
        finally { host.Stop(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void MidSession_Version_With_No_Table_Refuses_Service_And_Says_Restart()
    {
        var dir = MakeDir("midrefuse");
        var cacheRoot = Path.Combine(dir, "cache");
        WriteJournal(dir, "4.5.0.2");
        WriteCacheTable(cacheRoot, "4.5.0.2", SpeedAOffset);

        var host = new HarnessHost(viewProvider: new AlwaysAttachProvider(LiveView()),
            offsetsCacheRoot: cacheRoot, offsetsFetcher: null);
        try
        {
            Assert.Null(host.StartLive(Cfg(dir)));
            WaitFor(() => host.MemoryStatus.State == "on", 5.0, "live attach on the startup table");

            File.AppendAllText(JournalPath(dir), LoadGame("4.7.0.0"));   // no table for this build

            WaitFor(() => host.MemoryStatus.State == "stale", 5.0, "mid-session service refusal");
            Assert.Equal("none", host.MemoryStatus.Source);
            Assert.Equal("4.7.0.0", host.MemoryStatus.LiveGameVersion);
            Assert.Null(host.MemoryStatus.AttachedPid);

            // Honest wording: the source was NOT re-applied; a restart is required.
            var restart = host.Log.Records()
                .Where(r => r.Detail.Contains("restart", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.NotEmpty(restart);
            Assert.Contains(restart, r => r.Detail.Contains("4.7.0.0", StringComparison.Ordinal));
            // ...and no line claims an adoption for the unknown version.
            Assert.DoesNotContain(host.Log.Records(),
                r => r.Detail.Contains("4.7.0.0") &&
                     r.Detail.Contains("applied to the live source", StringComparison.Ordinal));
        }
        finally { host.Stop(); Directory.Delete(dir, true); }
    }
}

/// <summary>
/// W13 rework (t_eab859f7) requirement 3: the memscan route must read the REAL live version
/// (the newest journal's Fileheader), never a hardcoded constant — that hardcoded
/// "4.4.1.1" is why the CLI route could never report a stale/unknown build.
/// </summary>
public class GameVersionProbeTests
{
    private static string MakeJournalDir(string version)
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-gvprobe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Journal.2026-12-20T120000.01.log"),
            $"{{\"timestamp\":\"2026-12-20T12:00:00Z\",\"event\":\"Fileheader\",\"gameversion\":\"{version}\",\"build\":\"r1\",\"language\":\"English/GB\"}}\n");
        return dir;
    }

    [Fact]
    public void Probe_Reads_The_Real_Journal_Version()
    {
        var dir = MakeJournalDir("4.6.0.1");
        try
        {
            Assert.Equal("4.6.0.1",
                EdMoza.Harness.Telemetry.GameVersionProbe.FromNewestJournal(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Probe_Is_Null_For_A_Missing_Dir_Or_No_Journal()
    {
        Assert.Null(EdMoza.Harness.Telemetry.GameVersionProbe.FromNewestJournal(null));
        Assert.Null(EdMoza.Harness.Telemetry.GameVersionProbe.FromNewestJournal(
            Path.Combine(Path.GetTempPath(), "edmoza-gvprobe-absent-" + Guid.NewGuid().ToString("N"))));
        var empty = Path.Combine(Path.GetTempPath(), "edmoza-gvprobe-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(empty);
        try
        {
            Assert.Null(EdMoza.Harness.Telemetry.GameVersionProbe.FromNewestJournal(empty));
            // Blank live version classifies as Unknown → the bundled set serves, UNVERIFIED
            // (never-guess); it is not a refusal.
            Assert.True(OffsetDataCatalog.WillServe(
                OffsetDataCatalog.Classify(null, OffsetDataCatalog.BundledGameVersion())));
        }
        finally { Directory.Delete(empty, true); }
    }
}
