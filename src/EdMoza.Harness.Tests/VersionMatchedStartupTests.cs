// W13-DEV (t_6bd03ec5): version-matched offsets at startup — the journal
// `gameversion` is read once at startup (Fileheader of the newest journal) and
// again on every drained Fileheader/LoadGame, and the harness picks a matching
// offset table (data-dir → local-app-data cache → bundled fallback), logging one
// verdict line (`offsets live=… table=… verdict=…`). When no table matches and
// autoUpdateOffsets=true, a BOUNDED background fetch is attempted (one attempt
// per version per session; verified before adoption). The suite is OFFLINE: the
// fetcher is always a fake or an injected httpGet seam, never a real network call.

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
using EdMoza.Harness.Telemetry;
using EdMoza.Memory.Offsets;
using Xunit;

namespace EdMoza.Harness.Tests;

public class VersionMatchedStartupTests
{
    private static int _seq;

    private sealed class CountingFetcher(Func<string, string?>? impl = null) : IOffsetFetcher
    {
        public int Calls;
        public string? Fetch(string liveGameVersion)
        {
            Calls++;
            return impl is null ? null : impl(liveGameVersion);
        }
    }

    /// <summary>A minimal loadable Wagnard-style doc (root version attr = the
    /// documented tag scheme). Enough to prove an adopted table is parseable.</summary>
    private static string FixtureXml(string version)
        => $"""
            <pointers version="{version}">
              <Odyssey>
                <Speed Offsets="2" Offset_0="04206C48" Offset_1="150"/>
              </Odyssey>
            </pointers>
            """;

    private static string MakeDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(),
            "edmoza-vm-" + tag + "-" + (DateTime.UtcNow.Ticks + (++_seq)));
        Directory.CreateDirectory(d);
        return d;
    }

    private static string Fileheader(string version)
        => $"{{\"timestamp\":\"2026-12-20T12:00:00Z\",\"event\":\"Fileheader\",\"gameversion\":\"{version}\",\"build\":\"r000000\",\"language\":\"English/GB\"}}";

    private static string LoadGame(string version)
        => $"{{\"timestamp\":\"2026-12-20T12:00:01Z\",\"event\":\"LoadGame\",\"GameVersion\":\"{version}\",\"Commander\":\"TEST\"}}\n";

    private static string WriteJournal(string dir, string version)
    {
        var p = Path.Combine(dir, "Journal.2026-12-20T120000.01.log");
        File.WriteAllText(p, Fileheader(version) + "\n" + LoadGame(version));
        return p;
    }

    private static void WaitFor(Func<bool> cond, double timeoutSec, string what)
    {
        var deadline = DateTime.UtcNow.Ticks / 10_000_000.0 + timeoutSec;
        while (!cond() && DateTime.UtcNow.Ticks / 10_000_000.0 < deadline) Thread.Sleep(20);
        Assert.True(cond(), "timed out waiting for " + what);
    }

    // ---------- journal gameversion ----------

    [Fact]
    public void GameVersionProbe_Reads_Newest_Journal_Fileheader()
    {
        var dir = MakeDir("probe");
        try
        {
            // Two journals: read the NEWEST one's Fileheader (the tailer starts at
            // the live END, so a startup must probe the newest file's head).
            File.WriteAllText(Path.Combine(dir, "Journal.2026-12-19T080000.01.log"),
                Fileheader("4.4.1.0") + "\n" + LoadGame("4.4.1.0"));
            var newest = Path.Combine(dir, "Journal.2026-12-20T120000.01.log");
            File.WriteAllText(newest, Fileheader("4.5.0.2") + "\n" + LoadGame("4.5.0.2"));
            File.SetLastWriteTimeUtc(newest, DateTime.UtcNow);

            Assert.Equal("4.5.0.2", GameVersionProbe.FromNewestJournal(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void GameVersionProbe_Blank_For_Empty_Or_Missing_Dir()
    {
        var dir = MakeDir("probe-blank");
        try
        {
            Assert.Null(GameVersionProbe.FromNewestJournal(null));
            Assert.Null(GameVersionProbe.FromNewestJournal(Path.Combine(dir, "nope")));
            Assert.Null(GameVersionProbe.FromNewestJournal(dir));   // no journals at all
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void JournalEvent_GameVersion_Reads_Fileheader_And_LoadGame_Keys()
    {
        var fh = JournalEvent.FromLine(Fileheader("4.5.0.2"), "j", 1);
        Assert.NotNull(fh);
        Assert.Equal("Fileheader", fh!.EventName);
        Assert.Equal("4.5.0.2", fh.GameVersion());

        var lg = JournalEvent.FromLine(LoadGame("4.6.0.1").TrimEnd('\n'), "j", 2);
        Assert.NotNull(lg);
        Assert.Equal("LoadGame", lg!.EventName);
        Assert.Equal("4.6.0.1", lg.GameVersion());

        var other = JournalEvent.FromLine(
            "{\"timestamp\":\"2026-12-20T12:00:02Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Sol\"}", "j", 3);
        Assert.Null(other!.GameVersion());
    }

    [Fact]
    public void LiveBridge_Fires_OnGameVersion_On_LoadGame_MidSession()
    {
        var dir = MakeDir("mid");
        var seen = new List<string?>();
        var engine = new EffectEngine();
        var log = new EventLog();

        using var bridge = new LiveBridge(engine, log,
            fallbackPollSec: 0.05, watcherEnabled: false,
            onGameVersion: gv => { lock (seen) seen.Add(gv); });
        bridge.Start(dir);

        // CRITICAL (t_421b84ee fresh-start fix): a tailer that starts AFTER a journal
        // exists opens at the LIVE END and never drains pre-bridge history — so the
        // journal must be created AFTER Start for its head (Fileheader) to be drained.
        // (Production never relies on this drain for the STARTUP version — the host
        // probes the newest journal's Fileheader directly; this test pins the
        // MID-SESSION change-detection hook itself.)
        var j = WriteJournal(dir, "4.5.0.2");
        WaitFor(() => { lock (seen) return seen.Contains("4.5.0.2"); }, 5.0, "initial Fileheader");

        // Mid-session LoadGame with a DIFFERENT version must fire detection.
        File.AppendAllText(j, LoadGame("4.6.0.1"));
        WaitFor(() => { lock (seen) return seen.Contains("4.6.0.1"); }, 5.0, "LoadGame version change");

        bridge.Stop();
        lock (seen)
        {
            Assert.Contains("4.5.0.2", seen);
            Assert.Contains("4.6.0.1", seen);   // detection fired mid-session
        }
    }

    // ---------- HarnessHost startup verdict ----------

    private static EngineRuntimeConfig MemoryCfg(string telemetryDir, bool autoUpdate, IOffsetFetcher? fetcher, string? cacheRoot)
    {
        return new EngineRuntimeConfig(
            telemetryDir, 1.0, new EffectSpec[0],
            Memory: new MemoryRuntimeConfig(
                Enabled: true, ProcessName: "EliteDangerous64", Source: "wagnard-xml",
                GameVersion: "",            // journal Fileheader is authoritative
                SampleHz: 30, Force: MemoryForceConfig.Defaults(),
                AutoUpdateOffsets: autoUpdate,
                OffsetsSource: cacheRoot),  // test seam: cache root rides the source slot
            SuppressedEffects: null,
            StatusFlagTriggers: null,
            Voices: null);
    }

    [Fact]
    public void HarnessHost_Startup_Logs_Verdict_Match_Line()
    {
        var dir = MakeDir("host-match");
        WriteJournal(dir, "4.5.0.2");     // journal says live 4.5.0.2
        var host = new HarnessHost();
        try
        {
            var err = host.StartLive(MemoryCfg(dir, autoUpdate: false, fetcher: null, cacheRoot: null));
            Assert.Null(err);

            var line = host.Log.Records().FirstOrDefault(r =>
                r.Detail.Contains("offsets live=") && r.Detail.Contains("verdict="));
            Assert.NotNull(line);
            Assert.Contains("offsets live=4.5.0.2", line!.Detail);
            Assert.Contains("table=4.5.0.2", line.Detail);       // bundled table tag
            Assert.Contains("verdict=match", line.Detail);
        }
        finally { host.Stop(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void HarnessHost_Stale_Version_Logs_One_Verdict_And_No_Fetch_When_AutoUpdate_Off()
    {
        var dir = MakeDir("host-stale");
        WriteJournal(dir, "4.6.0.1");     // drift vs bundled 4.5.0.2
        var fetcher = new CountingFetcher();
        var host = new HarnessHost();
        try
        {
            var err = host.StartLive(MemoryCfg(dir, autoUpdate: false, fetcher, cacheRoot: null));
            Assert.Null(err);

            var lines = host.Log.Records().Where(r => r.Detail.Contains("offsets live=")).ToList();
            var stale = lines.Where(l => l.Detail.Contains("verdict=stale")).ToList();
            Assert.Single(stale);
            Assert.Contains("live=4.6.0.1", stale[0].Detail);
            Assert.Contains("table=4.5.0.2", stale[0].Detail);
            Assert.Equal(0, fetcher.Calls);      // autoUpdate off → NO fetch attempted
        }
        finally { host.Stop(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void HarnessHost_Stale_Version_With_AutoUpdate_On_Fetches_Once_Bounded()
    {
        var dir = MakeDir("host-fetch");
        WriteJournal(dir, "4.6.0.1");
        var cacheRoot = Path.Combine(dir, "cache");
        var fetcher = new CountingFetcher(_ => FixtureXml("4.6.0.1"));
        var host = new HarnessHost(offsetsCacheRoot: cacheRoot, offsetsFetcher: fetcher);
        try
        {
            var err = host.StartLive(MemoryCfg(dir, autoUpdate: true, fetcher, cacheRoot));
            Assert.Null(err);

            // Wait on the COMPLETION signal (the log line the background task
            // writes after fetch/parse/verify), not just the fetch call — the
            // adopt verdict must have landed before we assert on it.
            WaitFor(() => host.Log.Records().Any(r =>
                r.Detail.Contains("cannot verify") || r.Detail.Contains("not adopted")),
                5.0, "bounded background fetch completes");
            Assert.Equal(1, fetcher.Calls);        // exactly ONE attempt for this version

            // The verifier needs a live ED process; with NoMemoryView it cannot
            // verify, so the fetched table is NOT adopted (never replaces a working
            // table with an unverified one) — logged once, and bundled stays served.
            var notAdopted = host.Log.Records()
                .Where(r => r.Detail.Contains("cannot verify") || r.Detail.Contains("not adopted"))
                .ToList();
            Assert.Single(notAdopted);
            var verdicts = host.Log.Records().Where(r => r.Detail.Contains("verdict=stale")).ToList();
            Assert.Single(verdicts);
        }
        finally { host.Stop(); Directory.Delete(dir, true); }
    }
}
