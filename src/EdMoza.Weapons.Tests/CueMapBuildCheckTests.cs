// t_43f966d9: cue map version vs game build, and the journal fit verdict the runtime already
// computes. Both are pure formatting/comparison seams so the Diagnostics UI can show the two
// values side by side and flag a mismatch — and can NEVER invent one.

using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Weapons.Tests;

public class CueMapBuildCheckTests
{
    [Fact]
    public void Equal_Numeric_Tags_Match()
    {
        var check = CueMapBuildCheck.Compare("4.5.0.1", "4.5.0.1");
        Assert.Equal(CueMapBuildVerdict.Match, check.Verdict);
        Assert.False(check.IsMismatch);
        Assert.True(check.IsReported);
    }

    [Fact]
    public void Trailing_Zero_Drift_Still_Matches()
    {
        Assert.Equal(CueMapBuildVerdict.Match, CueMapBuildCheck.Compare("4.5.0.2", "4.5.0.2.0.0").Verdict);
    }

    [Fact]
    public void Differing_Numeric_Tags_Are_Flagged_As_A_Mismatch()
    {
        var check = CueMapBuildCheck.Compare("4.4.1.0", "4.5.0.1");
        Assert.Equal(CueMapBuildVerdict.Mismatch, check.Verdict);
        Assert.True(check.IsMismatch);
        Assert.Contains("mismatch", check.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_Prose_Cue_Map_Tag_Is_Not_Guessed_Into_A_Mismatch()
    {
        // The shipped map carries "Elite Dangerous Odyssey 4.33 (captures 2026-12-19)" — not a
        // build number. Comparing it to a numeric live build would be a guess in either direction.
        var check = CueMapBuildCheck.Compare(
            "Elite Dangerous Odyssey 4.33 (captures 2026-12-19)", "4.0.0.1800");

        Assert.Equal(CueMapBuildVerdict.Incomparable, check.Verdict);
        Assert.False(check.IsMismatch);
        Assert.False(check.IsReported);
        Assert.Contains("cannot compare", check.Detail, StringComparison.OrdinalIgnoreCase);
        // both raw values are still shown side by side
        Assert.Contains("4.33", check.CueMapVersionText);
        Assert.Equal("4.0.0.1800", check.GameBuildText);
    }

    [Fact]
    public void The_Live_Build_Appearing_Inside_A_Prose_Tag_Counts_As_A_Match()
    {
        var check = CueMapBuildCheck.Compare("Odyssey 4.5.0.1 captures", "4.5.0.1");
        Assert.Equal(CueMapBuildVerdict.Match, check.Verdict);
    }

    [Theory]
    [InlineData(null, "4.5.0.1")]
    [InlineData("4.5.0.1", null)]
    [InlineData("", "")]
    public void An_Absent_Value_Is_Not_Reported_Never_A_Default(string? cueMap, string? build)
    {
        var check = CueMapBuildCheck.Compare(cueMap, build);
        Assert.Equal(CueMapBuildVerdict.NotReported, check.Verdict);
        Assert.False(check.IsMismatch);
        Assert.False(check.IsReported);
        Assert.Contains("not reported", check.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_Absent_Side_Renders_As_Not_Reported_Text()
    {
        var check = CueMapBuildCheck.Compare("4.5.0.1", null);
        Assert.Equal("not reported", check.GameBuildText);
        Assert.Equal("4.5.0.1", check.CueMapVersionText);
    }

    [Fact]
    public void The_SHIPPED_Cue_Map_Tag_Is_Never_Flagged_Against_A_Numeric_Build()
    {
        // The map actually shipped in data/ carries a prose tag. Against a numeric live build the
        // honest answer is "cannot compare" — not a red MISMATCH the operator would chase, and not
        // a silent "match".
        var path = TestRepo.CueMapPath();
        Assert.True(File.Exists(path), $"shipped cue map missing at {path}");

        var map = CueMap.Load(path);
        Assert.False(string.IsNullOrWhiteSpace(map.GameVersion));

        var check = CueMapBuildCheck.Compare(map.GameVersion, "4.0.0.1800");
        Assert.Equal(CueMapBuildVerdict.Incomparable, check.Verdict);
        Assert.False(check.IsMismatch);
        Assert.Equal(map.GameVersion, check.CueMapVersionText);
    }
}

public class JournalFitVerdictTests
{
    [Fact]
    public void Not_Reported_Carries_The_Reason_And_Is_Not_Healthy()
    {
        var verdict = JournalFitVerdict.NotReported("weapons runtime not started");

        Assert.Equal(JournalFitVerdictKind.NotReported, verdict.Kind);
        Assert.False(verdict.IsReported);
        Assert.False(verdict.IsHealthy);
        Assert.Contains("weapons runtime not started", verdict.Detail);
        Assert.Contains("not reported", verdict.VerdictText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ok_Reports_The_Fit_The_Runtime_Loaded()
    {
        var fit = new JournalFit
        {
            Ship = "anaconda",
            ShipName = "DAUNTLESS",
            ShipIdent = "AAA-111",
            JournalFile = "Journal.2026-12-19T120000.01.log",
            Weapons = new[]
            {
                new JournalFit.Weapon("LargeHardpoint1", "hpt_beamlaser_fixed_large", "beam", "large"),
                new JournalFit.Weapon("MediumHardpoint1", "hpt_pulselaser_fixed_medium", "pulse", "medium"),
            },
        };

        var verdict = JournalFitVerdict.FromFit(fit);

        Assert.Equal(JournalFitVerdictKind.Ok, verdict.Kind);
        Assert.True(verdict.IsReported);
        Assert.True(verdict.IsHealthy);
        Assert.Equal("anaconda", verdict.Ship);
        Assert.Equal(2, verdict.Hardpoints);
        Assert.Contains("2 hardpoints", verdict.Detail);
        Assert.Contains("anaconda", verdict.VerdictText);
    }

    [Fact]
    public void No_Loadout_Is_Reported_As_No_Fit_With_The_Cue_Map_Trusted()
    {
        var verdict = JournalFitVerdict.NoLoadout("no Loadout event under '/j' - cue map trusted as-is");
        Assert.Equal(JournalFitVerdictKind.NoLoadout, verdict.Kind);
        Assert.True(verdict.IsReported);
        Assert.False(verdict.IsHealthy);
        Assert.Contains("no fit", verdict.VerdictText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void No_Journal_Directory_Is_Its_Own_Verdict()
    {
        var verdict = JournalFitVerdict.NoJournalDirectory("'/j' not found");
        Assert.Equal(JournalFitVerdictKind.NoJournalDirectory, verdict.Kind);
        Assert.True(verdict.IsReported);
        Assert.False(verdict.IsHealthy);
        Assert.Contains("no journal", verdict.VerdictText, StringComparison.OrdinalIgnoreCase);
    }
}
