namespace EdMoza.Weapons.Tests;

/// <summary>
/// W7 (t_e313bf76): CueMap.Load is the ONE loader shared by the CLI and the live runtime, so
/// the offline and live pipelines can never disagree about what a cue means.
/// </summary>
public class CueMapLoadTests
{
    [Fact]
    public void LoadsTheShippedMap()
    {
        var map = CueMap.Load(TestRepo.CueMapPath());

        Assert.False(string.IsNullOrWhiteSpace(map.GameVersion));
        Assert.True(map.Cues.Count > 0);
        Assert.All(map.Cues, c =>
        {
            Assert.True(c.EventId > 0);
            Assert.False(string.IsNullOrWhiteSpace(c.Family));
            Assert.False(string.IsNullOrWhiteSpace(c.Voice));
            Assert.False(string.IsNullOrWhiteSpace(c.Evidence));
        });
    }

    [Fact]
    public void MissingFile_Throws()
    {
        var missing = Path.Combine(TestRepo.TempDir("load-missing"), "no-such-map.json");
        Assert.ThrowsAny<Exception>(() => CueMap.Load(missing));
    }

    [Fact]
    public void EmptyCueList_ThrowsInvalidData()
    {
        var dir = TestRepo.TempDir("load-empty");
        var path = Path.Combine(dir, "empty.json");
        File.WriteAllText(path, """{ "game_version": "x", "cues": [], "ignored": [] }""");

        Assert.Throws<InvalidDataException>(() => CueMap.Load(path));
    }

    [Fact]
    public void SnakeCaseAndTrailingCommas_AreAccepted()
    {
        var dir = TestRepo.TempDir("load-snake");
        var path = Path.Combine(dir, "map.json");
        File.WriteAllText(path, """
            {
              "game_version": "x",
              "cues": [
                { "event_id": 7, "family": "pulse", "size": "medium", "voice": "weapon_pulse_medium", "kind": "post", "magnitude": 0.5, "evidence": "test" },
              ],
              "ignored": [],
            }
            """);

        var map = CueMap.Load(path);
        Assert.Single(map.Cues);
        Assert.Equal(7u, map.Cues[0].EventId);
    }
}
