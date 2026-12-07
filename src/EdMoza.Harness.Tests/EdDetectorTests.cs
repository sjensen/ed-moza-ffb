// v3.5 ED auto-detect: headless unit tests for the EdDetector predicates.
// Each predicate is stateless, never-throwing, and wraps an existing seam
// (ProcessMemory.ResolvePid for the process half, LiveBridge.ResolveTelemetryDir
// for the journal half). These tests drive BOTH seams with fakes so they never
// depend on the host's real config/env or a running game:
//   * IsEliteDangerousRunning(fakePidResolver) — the process predicate;
//   * LiveJournalPathUnder(dir) — the journal predicate against a concrete temp
//     dir (the internal overload deliberately sidesteps the static dir resolution).

using System;
using System.IO;
using System.Threading;
using EdMoza.Harness.LiveConnect;

namespace EdMoza.Harness.Tests;

public class EdDetectorTests
{
    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-eddetect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteJournal(string dir, string name, string content)
    {
        File.WriteAllText(Path.Combine(dir, name), content);
    }

    // ---- process predicate ------------------------------------------------

    [Fact]
    public void Process_Running_Is_True_When_Fake_Resolver_Returns_Positive()
    {
        Assert.True(EdDetector.IsEliteDangerousRunning(() => 12345L));
    }

    [Fact]
    public void Process_Running_Is_False_When_Resolver_Returns_Zero()
    {
        Assert.False(EdDetector.IsEliteDangerousRunning(() => 0L));
    }

    [Fact]
    public void Process_Running_Is_False_When_Resolver_Returns_Negative()
    {
        Assert.False(EdDetector.IsEliteDangerousRunning(() => -1L));
    }

    [Fact]
    public void Process_Running_Never_Throws_When_Resolver_Throws()
    {
        // A broken probe must read "not running", never escape into a timer callback.
        Func<long> boom = () => throw new InvalidOperationException("probe failed");
        Assert.False(EdDetector.IsEliteDangerousRunning(boom));
    }

    // ---- journal predicate (internal overload, concrete dir) ----------------

    [Fact]
    public void Journal_Under_Null_Or_Blank_Dir_Is_None()
    {
        Assert.Null(EdDetector.LiveJournalPathUnder(null));
        Assert.Null(EdDetector.LiveJournalPathUnder("   "));
    }

    [Fact]
    public void Journal_Under_Missing_Dir_Is_None()
    {
        var missing = Path.Combine(Path.GetTempPath(), "edmoza-does-not-exist-" + Guid.NewGuid().ToString("N"));
        Assert.Null(EdDetector.LiveJournalPathUnder(missing));
    }

    [Fact]
    public void Journal_Under_Dir_With_No_Journal_Is_None()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "not-a-journal.txt"), "x");
            Assert.Null(EdDetector.LiveJournalPathUnder(dir));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Journal_Under_Empty_Journal_File_Is_None()
    {
        // A present-but-empty journal is "not live" (the game has not written to it).
        var dir = NewTempDir();
        try
        {
            WriteJournal(dir, "Journal.2026-10-17T120000.01.log", "");
            Assert.Null(EdDetector.LiveJournalPathUnder(dir));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Journal_Under_NonEmpty_Journal_Resolves()
    {
        var dir = NewTempDir();
        try
        {
            WriteJournal(dir, "Journal.2026-10-17T120000.01.log", "{\"event\":\"Fileheader\"}\n");
            var hit = EdDetector.LiveJournalPathUnder(dir);
            Assert.NotNull(hit);
            Assert.EndsWith("Journal.2026-10-17T120000.01.log", hit, StringComparison.Ordinal);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Journal_Picks_Newest_NonEmpty()
    {
        var dir = NewTempDir();
        try
        {
            WriteJournal(dir, "Journal.old-a.log", "older content");
            WriteJournal(dir, "Journal.newest-b.log", "newer content");
            // Force a distinct, newer LastWriteTime on the "newest" file.
            var newest = Path.Combine(dir, "Journal.newest-b.log");
            File.SetLastWriteTimeUtc(newest, DateTime.UtcNow.AddMinutes(5));

            var hit = EdDetector.LiveJournalPathUnder(dir);
            Assert.NotNull(hit);
            Assert.Equal(newest, hit);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ---- end-to-end convenience (public seam, fake dir override) -----------

    [Fact]
    public void LiveJournalPresent_Is_False_When_None_And_True_When_Present()
    {
        var dir = NewTempDir();
        try
        {
            Assert.False(EdDetector.LiveJournalPresent(dir));   // empty dir
            WriteJournal(dir, "Journal.2026-10-17T130000.01.log", "{\"event\":\"Fileheader\"}\n");
            Assert.True(EdDetector.LiveJournalPresent(dir));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}