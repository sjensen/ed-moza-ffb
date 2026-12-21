// W13-DEV (t_6bd03ec5): the version-matched offset picker — the operator's
// requirement "whenever started check the ED ver and look for a matching offset".
// Selection order (first match wins): (a) a table whose version tag equals the
// live version, from the offsets dir beside the exe; (b) a table cached under the
// local-app-data offsets cache; (c) the bundled table (always present, always the
// fallback). The DOCUMENTED version-tag scheme (chosen here): external offset docs
// carry a root element attribute version="4.5.0.2"; the bundled file's tag lives in
// the catalog sidecar (BundledVersion). Every fetch path is simulated — the suite
// is offline by definition (a fake IOffsetFetcher, never a network call).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EdMoza.Memory.Offsets;
using Xunit;

namespace EdMoza.Memory.Tests;

public class VersionedOffsetPickerTests
{
    private static int _seq;

    private sealed class FakeFetcher(Func<string, string?> impl) : IOffsetFetcher
    {
        public int Calls;
        public string? Fetch(string liveGameVersion) { Calls++; return impl(liveGameVersion); }
    }

    /// <summary>A minimal but loadable Wagnard-style doc: root carries the version
    /// attr (the documented scheme), one section with a Speed chain.</summary>
    private static string Xml(string version)
    {
        return $"""
            <pointers version="{version}">
              <Odyssey>
                <Speed Offsets="2" Offset_0="04206C48" Offset_1="150"/>
              </Odyssey>
            </pointers>
            """;
    }

    private static string MakeDir(string tag)
    {
        return Path.Combine(Path.GetTempPath(), "edmoza-picker-" + tag + "-" +
            (DateTime.UtcNow.Ticks + (++_seq)));
    }

    private static string? Written(string dir, string version, string file)
    {
        var p = Path.Combine(dir, version, file);
        return File.Exists(p) ? p : null;
    }

    [Fact]
    public void Version_Match_Picks_Local_Matching_Table_Over_Bundled()
    {
        // Bundled is also 4.5.0.2 — a data-dir file with the SAME tag must still win
        // (a) over (c): selection order is (a) before (c), not version-exclusivity.
        var dir = MakeDir("match");
        Directory.CreateDirectory(Path.Combine(dir, "Offsets"));
        File.WriteAllText(Path.Combine(dir, "Offsets", "a.xml"), Xml("4.5.0.2"));
        try
        {
            var logs = new List<string>();
            var picker = new VersionedOffsetPicker(
                offsetsDir: Path.Combine(dir, "Offsets"),
                cacheRoot: Path.Combine(dir, "Cache"),
                fetcher: null,
                log: logs.Add);

            var pick = picker.Select("4.5.0.2");

            Assert.NotNull(pick);
            Assert.Equal(OffsetSourceKind.DataDir, pick.Source);
            Assert.Equal("4.5.0.2", pick.TableVersion);
            Assert.Equal("match", pick.Verdict);
            Assert.NotEmpty(pick.Tables);
            Assert.Contains(logs, l => l.Contains("verdict=match", StringComparison.Ordinal));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void No_Match_And_AutoUpdate_Off_Bundled_Used_One_Warning_Line_No_Fetch()
    {
        // autoUpdateOffsets=false => the picker has NO fetcher; a stale live version
        // must fall back to the bundled table and log ONE clear warning line. The
        // fetch path can never be consulted (fetcher null) — asserted below too.
        var dir = MakeDir("noautoupd");
        var cacheDir = Path.Combine(dir, "Cache");
        Directory.CreateDirectory(cacheDir);
        try
        {
            var logs = new List<string>();
            var picker = new VersionedOffsetPicker(
                offsetsDir: Path.Combine(dir, "Offsets"),   // absent dir => no local tables
                cacheRoot: cacheDir,
                fetcher: null,                               // autoUpdateOff=false
                log: logs.Add);

            var pick = picker.Select("4.6.0.1");

            Assert.NotNull(pick);
            Assert.Equal(OffsetSourceKind.Bundled, pick.Source);
            Assert.Equal("stale", pick.Verdict);
            var staleLines = logs.Where(l => l.Contains("stale")).ToList();
            Assert.Single(staleLines);                       // exactly ONE warning line
            Assert.Contains("verdict=stale", staleLines[0]);

            // Fetch with autoUpdate off: no throw, no hang, return null, one line.
            var fetched = picker.FetchAndAdopt("4.6.0.1", _ => true);
            Assert.Null(fetched);
            Assert.Contains(logs, l => l.Contains("no fetch") || l.Contains("disabled"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void No_Match_Fetched_Table_Reads_Sane_Adopted_Cached_Logged()
    {
        var dir = MakeDir("adopt");
        var cacheDir = Path.Combine(dir, "Cache");
        Directory.CreateDirectory(cacheDir);
        var fetcher = new FakeFetcher(_ => Xml("4.6.0.1"));
        try
        {
            var logs = new List<string>();
            var picker = new VersionedOffsetPicker(
                offsetsDir: Path.Combine(dir, "Offsets"),   // absent
                cacheRoot: cacheDir,
                fetcher: fetcher,
                log: logs.Add);

            var pick = picker.FetchAndAdopt("4.6.0.1", _ => true);   // chain walks sane

            Assert.NotNull(pick);
            Assert.Equal(OffsetSourceKind.Cache, pick.Source);
            Assert.Equal("4.6.0.1", pick.TableVersion);
            Assert.Equal("match", pick.Verdict);
            Assert.NotNull(Written(cacheDir, "4.6.0.1", "EliteDangerous64_Offsets.xml"));
            Assert.Contains(logs, l => l.Contains("cached", StringComparison.Ordinal));
            // W13 rework (t_eab859f7): the fetch caches a table — it must NOT claim it was
            // applied to a running source (the running reader keeps its table until reload).
            Assert.DoesNotContain(logs, l => l.Contains("applied to the live source", StringComparison.Ordinal));
            Assert.Equal(1, fetcher.Calls);                  // bounded: one attempt
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void No_Match_Fetched_Table_Reads_NaN_Discarded_Bundled_Failure_Logged_Once()
    {
        // A downloaded table that re-reads dead (Speed NaN) must be DISCARDED (not
        // kept), never replace the working bundled fallback, and log one failure line.
        var dir = MakeDir("discard");
        var cacheDir = Path.Combine(dir, "Cache");
        Directory.CreateDirectory(cacheDir);
        var fetcher = new FakeFetcher(_ => Xml("4.6.0.1"));
        try
        {
            var logs = new List<string>();
            var picker = new VersionedOffsetPicker(
                offsetsDir: Path.Combine(dir, "Offsets"),   // absent
                cacheRoot: cacheDir,
                fetcher: fetcher,
                log: logs.Add);

            var pick = picker.FetchAndAdopt("4.6.0.1", _ => false);   // walk reads NaN

            Assert.Null(pick);
            Assert.Null(Written(cacheDir, "4.6.0.1", "EliteDangerous64_Offsets.xml")); // not kept
            var failureLines = logs.Where(l => l.Contains("discard") || l.Contains("dead")).ToList();
            Assert.Single(failureLines);                    // logged once
            Assert.Contains("4.6.0.1", failureLines[0]);

            // The bundled table is still served unchanged afterwards.
            var fallback = picker.Select("4.6.0.1");
            Assert.Equal(OffsetSourceKind.Bundled, fallback.Source);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void No_Match_Fetcher_Timeout_Offline_Malformed_No_Throw_No_Hang_Bundled_One_Line()
    {
        var dir = MakeDir("flaky");
        var cacheDir = Path.Combine(dir, "Cache");
        Directory.CreateDirectory(cacheDir);
        try
        {
            // 1) offline/timeout: fetcher returns null.
            var logs1 = new List<string>();
            var offline = new VersionedOffsetPicker(
                offsetsDir: null, cacheRoot: cacheDir,
                fetcher: new FakeFetcher(_ => null), log: logs1.Add);
            var p1 = offline.FetchAndAdopt("4.6.0.1", _ => true);
            Assert.Null(p1);
            Assert.Single(logs1.Where(l => l.Contains("fetch") || l.Contains("fail")));

            // 2) timeout-throw: fetcher throws (hard timeout surfacing as exception).
            var logs2 = new List<string>();
            var throwing = new VersionedOffsetPicker(
                offsetsDir: null, cacheRoot: cacheDir,
                fetcher: new FakeFetcher(_ => throw new TimeoutException("simulated timeout")),
                log: logs2.Add);
            var p2 = throwing.FetchAndAdopt("4.6.0.1", _ => true);
            Assert.Null(p2);
            Assert.Single(logs2.Where(l => l.Contains("fetch") || l.Contains("fail")));

            // 3) malformed XML: fetcher returns garbage.
            var logs3 = new List<string>();
            var malformed = new VersionedOffsetPicker(
                offsetsDir: null, cacheRoot: cacheDir,
                fetcher: new FakeFetcher(_ => "<garbage not-xml"), log: logs3.Add);
            var p3 = malformed.FetchAndAdopt("4.6.0.1", _ => true);
            Assert.Null(p3);
            Assert.Single(logs3.Where(l => l.Contains("fetch") || l.Contains("fail")));

            // Bundled still served in all three states.
            foreach (var logs in new[] { logs1, logs2, logs3 })
            {
                var picker = new VersionedOffsetPicker(
                    offsetsDir: null, cacheRoot: cacheDir, fetcher: null, log: logs.Add);
                var fallback = picker.Select("4.6.0.1");
                Assert.Equal(OffsetSourceKind.Bundled, fallback.Source);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Blank_Live_GameVersion_Assumes_Latest_Bundled_No_Fetch()
    {
        var dir = MakeDir("blank");
        Directory.CreateDirectory(dir);
        try
        {
            var fetcher = new FakeFetcher(_ => Xml("9.9.9.9"));
            var logs = new List<string>();
            var picker = new VersionedOffsetPicker(
                offsetsDir: null, cacheRoot: Path.Combine(dir, "Cache"),
                fetcher: fetcher, log: logs.Add);

            var pick = picker.Select(null);
            Assert.Equal(OffsetSourceKind.Bundled, pick.Source);
            Assert.Equal("assume-latest", pick.Verdict);

            var pick2 = picker.Select("");
            Assert.Equal(OffsetSourceKind.Bundled, pick2.Source);
            Assert.Equal("assume-latest", pick2.Verdict);

            Assert.Equal(0, fetcher.Calls);                  // never fetched
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Fetch_Is_Bounded_One_Attempt_Per_Version_Per_Session()
    {
        var dir = MakeDir("bounded");
        var cacheDir = Path.Combine(dir, "Cache");
        Directory.CreateDirectory(cacheDir);
        var fetcher = new FakeFetcher(_ => Xml("4.6.0.1"));
        try
        {
            var picker = new VersionedOffsetPicker(
                offsetsDir: null, cacheRoot: cacheDir, fetcher: fetcher);

            var first = picker.FetchAndAdopt("4.6.0.1", _ => true);
            Assert.NotNull(first);
            var second = picker.FetchAndAdopt("4.6.0.1", _ => true);
            Assert.Null(second);                             // bounded: no re-attempt
            Assert.Equal(1, fetcher.Calls);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Cache_Under_Version_Beats_Bundled_When_Matching_Table_Cached()
    {
        var dir = MakeDir("cachewin");
        var cacheDir = Path.Combine(dir, "Cache");
        Directory.CreateDirectory(cacheDir);
        try
        {
            Directory.CreateDirectory(Path.Combine(cacheDir, "4.6.0.1"));
            File.WriteAllText(
                Path.Combine(cacheDir, "4.6.0.1", "EliteDangerous64_Offsets.xml"),
                Xml("4.6.0.1"));
            var picker = new VersionedOffsetPicker(
                offsetsDir: null, cacheRoot: cacheDir, fetcher: null);

            var pick = picker.Select("4.6.0.1");

            Assert.Equal(OffsetSourceKind.Cache, pick.Source);   // (b) wins over (c)
            Assert.Equal("4.6.0.1", pick.TableVersion);
            Assert.Equal("match", pick.Verdict);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Data_Dir_Reads_The_Root_Version_Attribute_Scheme()
    {
        Assert.Equal("4.5.0.2", WagnardXmlOffsets.ReadVersionAttribute(
            """<pointers version="4.5.0.2"><Odyssey/></pointers>"""));
        Assert.Null(WagnardXmlOffsets.ReadVersionAttribute(
            "<pointers><Odyssey/></pointers>"));            // no attr
        Assert.Null(WagnardXmlOffsets.ReadVersionAttribute(
            "<garbage"));                                   // unparseable
    }

    [Fact]
    public void Mutation_Check_Breaking_Version_Comparison_Fails_Test()
    {
        // The picker's whole job is comparing the live version to table tags. This
        // test pins BOTH results (equal AND unequal, plus trailing-zero tolerance):
        // a mutation that makes the comparison always-equal (or always-unequal, or
        // exact-string) breaks at least one assertion below and fails the suite.
        var ok = OffsetDataCatalog.VersionsEqual("4.5.0.2", "4.5.0.2");
        var diff = OffsetDataCatalog.VersionsEqual("4.5.0.2", "4.5.0.3");
        var trailing = OffsetDataCatalog.VersionsEqual("4.5.0.2", "4.5.0.2.0.0");

        Assert.True(ok, "equal-build compare must be true (got " + ok + ")");
        Assert.False(diff, "differing-build compare must be false (got " + diff + ")");
        Assert.True(trailing, "trailing zeros must compare equal (got " + trailing + ")");
    }
}
