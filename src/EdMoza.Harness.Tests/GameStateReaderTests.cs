// Game-state as discovery evidence (task t_09fec095).
//
// The discovery pass MUST read Status.json + journal tail AS PART OF the pass and
// score candidates against journal-verified ground-truth flight state, never guess
// it. These tests pin the reader's derivations:
//   - Status.json Flags bits -> regime (Docked/Landed/Flags:0 => AtRest, Supercruise
//     => Supercruise, otherwise flying => NormalSpace).
//   - Journal tail: the LAST regime-defining event is authoritative.
//   - Status.json is the live, preferred source; the journal is the fallback.
//   - An unreadable/absent source yields Unknown (no hard-reject) -- never a guess.

using System;
using System.IO;
using System.Text;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;

namespace EdMoza.Harness.Tests;

public class GameStateReaderTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "edmoza-gamestate-" + Guid.NewGuid().ToString("N"));

    public GameStateReaderTests()
    {
        Directory.CreateDirectory(_tmp);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { /* best effort */ }
    }

    private static long Bit(string flagName) => 1L << FlagBits.NameToBit(flagName);

    private void WriteStatus(string json) => File.WriteAllText(Path.Combine(_tmp, "Status.json"), json);

    private void WriteJournal(string filename, string content) =>
        File.WriteAllText(Path.Combine(_tmp, filename), content);

    // ------------------------------------------------------------- Flags derivations

    [Fact]
    public void FlagsZero_IsAtRest()   // Flags:0 -> expect Speed ~0 (requirement)
        => Assert.Equal(FlightRegime.AtRest, GameStateReader.RegimeFromStatusFlags(0));

    [Fact]
    public void DockedFlag_IsAtRest()
        => Assert.Equal(FlightRegime.AtRest, GameStateReader.RegimeFromStatusFlags(Bit("Docked")));

    [Fact]
    public void LandedFlag_IsAtRest()
        => Assert.Equal(FlightRegime.AtRest, GameStateReader.RegimeFromStatusFlags(Bit("Landed")));

    [Fact]
    public void SupercruiseFlag_IsSupercruise()
        => Assert.Equal(FlightRegime.Supercruise, GameStateReader.RegimeFromStatusFlags(Bit("Supercruise")));

    [Fact]
    public void FlyingWithOnlyShields_IsNormalSpace()
        => Assert.Equal(FlightRegime.NormalSpace,
            GameStateReader.RegimeFromStatusFlags(Bit("Shields")));

    [Fact]
    public void DockedFlag_WinsOverSupercruise_IsAtRest()
        => Assert.Equal(FlightRegime.AtRest,
            GameStateReader.RegimeFromStatusFlags(Bit("Docked") | Bit("Supercruise")));

    [Fact]
    public void LiveShipFlightFlags_IsNormalSpace()
        // The live operator Status.json observed 2026-09-26 read Flags=16777224 = 0x01000008:
        // bit3 Shields + bit24 InMainShip (ED's journal flag layout), neither Docked/Landed/
        // Supercruise => an ordinary in-ship flight -> NormalSpace. Pins the real-source shape.
        => Assert.Equal(FlightRegime.NormalSpace,
            GameStateReader.RegimeFromStatusFlags(16777224));

    // ------------------------------------------------------- Journal event derivations

    [Theory]
    [InlineData("Docked", FlightRegime.AtRest)]
    [InlineData("Touchdown", FlightRegime.AtRest)]
    [InlineData("ApproachingSettlement", FlightRegime.AtRest)]
    [InlineData("FSDJump", FlightRegime.Supercruise)]
    [InlineData("SupercruiseEntry", FlightRegime.Supercruise)]
    [InlineData("StartJump", FlightRegime.Supercruise)]
    [InlineData("SupercruiseExit", FlightRegime.NormalSpace)]
    [InlineData("Undocked", FlightRegime.NormalSpace)]
    [InlineData("Liftoff", FlightRegime.NormalSpace)]
    [InlineData("LoadGame", FlightRegime.Unknown)]
    [InlineData("Shutdown", FlightRegime.Unknown)]
    [InlineData("Fileheader", FlightRegime.Unknown)]
    [InlineData("", FlightRegime.Unknown)]
    public void RegimeFromJournalEvent_MapsNames(string eventName, FlightRegime expected)
    {
        Assert.Equal(expected, GameStateReader.RegimeFromJournalEvent(eventName));
    }

    // ---------------------------------------------------------- file-based Read() composition

    [Fact]
    public void Read_PrefersLiveStatusJson_WhenValid()
    {
        // Status says flying (shields only, not docked/supercruise); journal agrees.
        WriteStatus($"{{\"timestamp\":\"2026-09-22T21:00:00Z\",\"event\":\"Status\",\"Flags\":{Bit("Shields")}}}");
        WriteJournal("Journal.2026-09-25T233452.01.log",
            $"{{\"timestamp\":\"2026-09-25T23:40:00Z\",\"event\":\"Fileheader\",\"part\":1}}\n" +
            $"{{\"timestamp\":\"2026-09-25T23:41:00Z\",\"event\":\"SupercruiseExit\"}}\n");

        var ev = GameStateReader.Read(_tmp);
        Assert.Equal(FlightRegime.NormalSpace, ev.Regime);
        Assert.StartsWith("Status.json", ev.VerifiedBy, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_UsesJournalTail_WhenStatusJsonInvalid()
    {
        WriteStatus("{ this is not valid json ");
        WriteJournal("Journal.2026-09-25T233452.01.log",
            $"{{\"timestamp\":\"2026-09-25T23:40:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"Shinrarta\"}}\n");

        var ev = GameStateReader.Read(_tmp);
        Assert.Equal(FlightRegime.Supercruise, ev.Regime);
        Assert.Contains("FSDJump", ev.VerifiedBy, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_JournalTailLastEventIsAuthoritative()
    {
        // No Status.json; the journal's LAST regime-defining event (Docked) wins over an
        // earlier SupercruiseExit -- "last event is authoritative".
        WriteJournal("Journal.2026-09-25T233452.01.log",
            $"{{\"timestamp\":\"2026-09-25T23:40:00Z\",\"event\":\"SupercruiseExit\"}}\n" +
            $"{{\"timestamp\":\"2026-09-25T23:42:00Z\",\"event\":\"FSDJump\",\"StarSystem\":\"X\"}}\n");
        var a = GameStateReader.Read(_tmp);
        Assert.Equal(FlightRegime.Supercruise, a.Regime);

        // Append Docked AFTER FSDJump: it becomes the authoritative last event.
        File.AppendAllText(Path.Combine(_tmp, "Journal.2026-09-25T233452.01.log"),
            $"{{\"timestamp\":\"2026-09-25T23:45:00Z\",\"event\":\"Docked\",\"StationName\":\"Jameson Memorial\"}}\n");
        var b = GameStateReader.Read(_tmp);
        Assert.Equal(FlightRegime.AtRest, b.Regime);
        Assert.Contains("Docked", b.VerifiedBy, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_LocationEventDockedField_DerivesRegime()
    {
        WriteJournal("Journal.2026-09-24T010000.01.log",
            $"{{\"timestamp\":\"2026-09-24T01:00:00Z\",\"event\":\"Location\",\"Docked\":true}}\n");
        var ev = GameStateReader.Read(_tmp);
        Assert.Equal(FlightRegime.AtRest, ev.Regime);

        File.WriteAllText(Path.Combine(_tmp, "Journal.2026-09-24T010000.01.log"),
            $"{{\"timestamp\":\"2026-09-24T01:00:00Z\",\"event\":\"Location\",\"Docked\":false}}\n");
        Assert.Equal(FlightRegime.NormalSpace, GameStateReader.Read(_tmp).Regime);
    }

    [Fact]
    public void Read_EmptyTelemetryDir_IsUnknown()
        => Assert.Equal(FlightRegime.Unknown, GameStateReader.Read(_tmp).Regime);

    [Fact]
    public void Read_MissingTelemetryDir_IsUnknown()
    {
        var gone = Path.Combine(Path.GetTempPath(), "edmoza-gamestate-missing-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(FlightRegime.Unknown, GameStateReader.Read(gone).Regime);
    }

    [Fact]
    public void Read_JournalWithNoRegimeEvent_IsUnknown()
    {
        WriteJournal("Journal.2026-09-25T233452.01.log",
            $"{{\"timestamp\":\"2026-09-25T23:40:00Z\",\"event\":\"LoadGame\",\"Commander\":\"X\"}}\n" +
            $"{{\"timestamp\":\"2026-09-25T23:41:00Z\",\"event\":\"Materials\"}}\n");
        Assert.Equal(FlightRegime.Unknown, GameStateReader.Read(_tmp).Regime);
    }

    [Fact]
    public void Read_ObeysJournalGlob_PicksNewestFile()
    {
        // Multiple session files: the newest (by mtime) is authoritative.
        WriteJournal("Journal.2026-09-25T100000.01.log",
            $"{{\"timestamp\":\"2026-09-25T10:00:00Z\",\"event\":\"FSDJump\"}}\n");
        WriteJournal("Journal.2026-09-25T233452.01.log",
            $"{{\"timestamp\":\"2026-09-25T23:40:00Z\",\"event\":\"Docked\"}}\n");
        // Force the second file to be newer.
        File.SetLastWriteTimeUtc(Path.Combine(_tmp, "Journal.2026-09-25T233452.01.log"), DateTime.UtcNow);

        var ev = GameStateReader.Read(_tmp);
        Assert.Equal(FlightRegime.AtRest, ev.Regime);
    }

    [Fact]
    public void Read_IgnoresNonJournalFiles()
    {
        WriteJournal("Notes.txt", $"{{\"timestamp\":\"2026-09-25T23:40:00Z\",\"event\":\"Docked\"}}\n");
        Assert.Equal(FlightRegime.Unknown, GameStateReader.Read(_tmp).Regime);
    }

    // ------------------------------------------------------- Regression: fixtures/live

    [Fact]
    public void Read_FixturesLive_DockIsAtRest()
    {
        // fixtures/live holds a sanitized Status.json + Journal, both showing Docked.
        string? root = FindRepoRoot();
        var liveDir = root is null ? null : Path.Combine(root, "fixtures", "live");
        if (liveDir is null || !Directory.Exists(liveDir))
        {
            return; // fixtures not resolvable from this working dir -- skip, not fail
        }
        var ev = GameStateReader.Read(liveDir);
        Assert.Equal(FlightRegime.AtRest, ev.Regime);
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var fi = Path.Combine(dir.FullName, "fixtures", "live", "Status.json");
            if (File.Exists(fi)) return dir.FullName;
        }
        return null;
    }
}