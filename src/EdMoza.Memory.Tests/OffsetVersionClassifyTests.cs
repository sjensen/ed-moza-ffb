// W13 rework (t_eab859f7) — CRITICAL: a live ED version with NO known offset table
// must never be served a stale bundled table. The audit proved the host only LOGGED
// verdict=stale (and gated on the config string), then constructed the live memory
// source with the stale table anyway.
//
// The service policy is one classification of (live version, table version):
//   Match      — same build tag (trailing zeros tolerated) → serve.
//   PointDrift — same major.minor.patch, only trailing segments differ (4.5.0.3 vs
//                4.5.0.2 / 4.4.1.1 vs 4.4.1.0) → serve WITH runtime per-field
//                validation, and tell the operator it is UNVERIFIED.
//   Unknown    — no live version evidence (blank/unparseable) → serve bundled
//                ("assume latest", never guess a refusal).
//   NoTable    — the live version differs in major/minor/patch → REFUSE service.
// These tests pin that classification and the picker's verdict strings, so the host
// gate and the picker can never drift apart.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EdMoza.Memory.Offsets;
using Xunit;

namespace EdMoza.Memory.Tests;

public class OffsetVersionClassifyTests
{
    private static string MakeDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(),
            "edmoza-classify-" + tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    // ---------- classification ----------

    [Fact]
    public void Same_Version_Classifies_Match()
    {
        Assert.Equal(OffsetVersionMatch.Match,
            OffsetDataCatalog.Classify("4.5.0.2", "4.5.0.2"));
    }

    [Fact]
    public void Trailing_Zero_Segments_Still_Classify_Match()
    {
        Assert.Equal(OffsetVersionMatch.Match,
            OffsetDataCatalog.Classify("4.5.0.2.0.0", "4.5.0.2"));
    }

    [Theory]
    [InlineData("4.5.0.3", "4.5.0.2")]   // the audit's A2 case
    [InlineData("4.4.1.1", "4.4.1.0")]   // the historical Surge move
    [InlineData("4.5.0.2", "4.5.0.2.7")]
    public void Trailing_Segment_Drift_Is_A_Point_Drift(string live, string table)
    {
        Assert.Equal(OffsetVersionMatch.PointDrift,
            OffsetDataCatalog.Classify(live, table));
    }

    [Theory]
    [InlineData("4.6.0.1", "4.5.0.2")]   // the audit's A1 case (minor drift)
    [InlineData("5.0.0.0", "4.5.0.2")]   // the audit's A3 case (major drift)
    [InlineData("4.5.1.0", "4.5.0.2")]   // patch drift
    [InlineData("9.9.9.9", "4.5.0.2")]
    public void Any_Major_Minor_Or_Patch_Drift_Has_No_Known_Table(string live, string table)
    {
        Assert.Equal(OffsetVersionMatch.NoTable,
            OffsetDataCatalog.Classify(live, table));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("beta-3")]   // unparseable → never guess, never refuse
    public void No_Usable_Live_Version_Is_Unknown(string? live)
    {
        Assert.Equal(OffsetVersionMatch.Unknown,
            OffsetDataCatalog.Classify(live, "4.5.0.2"));
    }

    [Fact]
    public void Blank_Table_Version_Is_NoTable_When_Live_Is_Known()
    {
        Assert.Equal(OffsetVersionMatch.NoTable,
            OffsetDataCatalog.Classify("4.5.0.3", ""));
        Assert.Equal(OffsetVersionMatch.NoTable,
            OffsetDataCatalog.Classify("4.5.0.3", null));
    }

    [Fact]
    public void Only_Match_And_PointDrift_May_Serve()
    {
        // The gate the host keys on: Unknown serves (never-guess, assume latest) but is
        // NOT verified; PointDrift serves unverified; NoTable never serves.
        Assert.True(OffsetDataCatalog.WillServe(OffsetVersionMatch.Match));
        Assert.True(OffsetDataCatalog.WillServe(OffsetVersionMatch.PointDrift));
        Assert.True(OffsetDataCatalog.WillServe(OffsetVersionMatch.Unknown));
        Assert.False(OffsetDataCatalog.WillServe(OffsetVersionMatch.NoTable));

        Assert.True(OffsetDataCatalog.IsVerified(OffsetVersionMatch.Match));
        Assert.False(OffsetDataCatalog.IsVerified(OffsetVersionMatch.PointDrift));
        Assert.False(OffsetDataCatalog.IsVerified(OffsetVersionMatch.Unknown));
        Assert.False(OffsetDataCatalog.IsVerified(OffsetVersionMatch.NoTable));
    }

    // ---------- picker verdict strings (the host consults these) ----------

    [Fact]
    public void Picker_Reports_PointDrift_Verdict_For_A_Point_Release()
    {
        var dir = MakeDir("picker-drift");
        var logs = new List<string>();
        try
        {
            var picker = new VersionedOffsetPicker(
                offsetsDir: Path.Combine(dir, "Offsets"),   // absent → no local tables
                cacheRoot: Path.Combine(dir, "Cache"),
                fetcher: null,
                log: logs.Add);

            var pick = picker.Select("4.5.0.3");   // bundled tag is 4.5.0.2

            Assert.Equal(OffsetSourceKind.Bundled, pick.Source);
            Assert.Equal("4.5.0.2", pick.TableVersion);
            Assert.Equal("point-drift", pick.Verdict);
            Assert.Contains(logs, l => l.Contains("verdict=point-drift", StringComparison.Ordinal));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Picker_Still_Reports_Stale_For_A_Version_With_No_Table()
    {
        var dir = MakeDir("picker-stale");
        var logs = new List<string>();
        try
        {
            var picker = new VersionedOffsetPicker(
                offsetsDir: Path.Combine(dir, "Offsets"),
                cacheRoot: Path.Combine(dir, "Cache"),
                fetcher: null,
                log: logs.Add);

            foreach (var live in new[] { "4.6.0.1", "5.0.0.0" })
            {
                var pick = picker.Select(live);
                Assert.Equal("stale", pick.Verdict);
            }
            Assert.Equal(2, logs.Count(l => l.Contains("verdict=stale", StringComparison.Ordinal)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Picker_Verdict_Agrees_With_The_Classification()
    {
        var dir = MakeDir("picker-agree");
        try
        {
            var picker = new VersionedOffsetPicker(
                offsetsDir: Path.Combine(dir, "Offsets"),
                cacheRoot: Path.Combine(dir, "Cache"),
                fetcher: null);

            foreach (var live in new[] { "4.5.0.2", "4.5.0.3", "4.6.0.1", "5.0.0.0" })
            {
                var pick = picker.Select(live);
                var cls = OffsetDataCatalog.Classify(live, pick.TableVersion);
                var expected = cls switch
                {
                    OffsetVersionMatch.Match => "match",
                    OffsetVersionMatch.PointDrift => "point-drift",
                    OffsetVersionMatch.NoTable => "stale",
                    _ => "assume-latest",
                };
                Assert.Equal(expected, pick.Verdict);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}
