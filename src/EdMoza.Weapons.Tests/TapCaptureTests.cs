using System.Text.Json;
using System.Text.RegularExpressions;
using EdMoza.Harness.Weapons;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// W2 / PRD FR-W24: a <c>.tapcap</c> is a SESSION CONTAINER, not a copy of tap.log. The audit
/// (t_8dd1cec9) found the shipped fixtures were byte copies of the log - 9,796 lines all starting
/// with <c>ev</c>, no session id, no ship, no marks - so no cue-map row could be justified from
/// them. These tests pin the container: header, marks, no loss of events, and a replay path that
/// still reads every event.
/// </summary>
public class TapCaptureTests
{
    private const string SampleTapLog = """
        ev seq=1 tick=1000 id=1571344762 obj=1917453089152 kind=1 sem=0 d=1.8 az=89.7 fl=1
        garbage the tap never writes this
        ev seq=2 tick=1200 id=1571344765 obj=1917453097664 kind=1 sem=0 d=1.7 az=88.1 fl=1
        ev seq=3 tick=1400 id=1571344762 obj=1917453089152 kind=1 sem=0 d=1.6 az=87.4 fl=1
        """;

    private static string WriteLog(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content.ReplaceLineEndings("\n") + "\n");
        return path;
    }

    private static TapCaptureSession Session(string id = "s-1") => new(
        SessionId: id,
        StartedUtc: new DateTimeOffset(2026, 12, 20, 18, 30, 0, TimeSpan.Zero),
        GameBuild: "Elite Dangerous Odyssey 4.33",
        Ship: "anaconda",
        Fit: "anaconda|HugeHardpoint1=hpt_cannon_gimbal_huge;LargeHardpoint1=hpt_beam_laser_fixed_large",
        Source: "unit-test");

    [Fact]
    public void Import_WritesAHeaderWithSessionBuildShipFit_AndBothWindowMarks()
    {
        var dir = TestRepo.Sandbox("tapcap-import", cueMap: TestRepo.SyntheticCueMap);
        var source = WriteLog(dir, "tap.log", SampleTapLog);
        var outPath = Path.Combine(dir, "out.tapcap");

        var marks = TapCaptureImport.Run(source, outPath, Session(),
            new[] { new TapCaptureWindow(0, 400, "beam"), new TapCaptureWindow(400, 401, "cannon-end") });

        Assert.Equal(4, marks);                      // two windows = start+end each

        var cap = TapCaptureFile.Read(outPath);
        Assert.Equal("v1", cap.Version);
        Assert.Equal("s-1", cap.SessionId);
        Assert.Equal("Elite Dangerous Odyssey 4.33", cap.GameBuild);
        Assert.Equal("anaconda", cap.Ship);
        Assert.Contains("HugeHardpoint1=hpt_cannon_gimbal_huge", cap.Fit);
        Assert.Equal(3, cap.Events);                 // every ev line survived

        Assert.Equal(4, cap.Marks.Count);
        Assert.Equal(new[] { "burst-start", "burst-end", "burst-start", "burst-end" },
            cap.Marks.Select(m => m.Kind).ToArray());
        Assert.Equal("operator", cap.Marks[0].Source);   // imported marks are the operator's, declared
        Assert.Equal(0, cap.Marks[0].TickMs);            // ms since the first event, not absolute ticks
        Assert.Equal(400, cap.Marks[1].TickMs);
    }

    [Fact]
    public void Import_DropsNonEventNoise_AndKeepsEventLinesByteIdentical()
    {
        var dir = TestRepo.Sandbox("tapcap-noise", cueMap: TestRepo.SyntheticCueMap);
        var source = WriteLog(dir, "tap.log", SampleTapLog);
        var outPath = Path.Combine(dir, "out.tapcap");

        TapCaptureImport.Run(source, outPath, Session(), Array.Empty<TapCaptureWindow>());

        var lines = File.ReadAllLines(outPath);
        Assert.DoesNotContain("garbage", string.Join('\n', lines));
        var captured = lines.Where(l => l.StartsWith("ev ", StringComparison.Ordinal)).ToArray();
        var original = SampleTapLog.Split('\n')
            .Select(l => l.Trim()).Where(l => l.StartsWith("ev ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(original, captured);            // no rewriting, no field reordering
    }

    [Fact]
    public void Import_MarksAreInterleavedInEventOrder_NotAppendedAtTheEnd()
    {
        // A mark must sit next to the events it describes: a reader slices a burst by walking the
        // file. Appending marks at the end would make every window ambiguous.
        var dir = TestRepo.Sandbox("tapcap-order", cueMap: TestRepo.SyntheticCueMap);
        var source = WriteLog(dir, "tap.log", SampleTapLog);
        var outPath = Path.Combine(dir, "out.tapcap");

        TapCaptureImport.Run(source, outPath, Session(),
            new[] { new TapCaptureWindow(200, 300, "mid") });

        var lines = File.ReadAllLines(outPath);
        int firstMark = Array.FindIndex(lines, l => l.StartsWith("#mark", StringComparison.Ordinal));
        int evAfterMark = Array.FindIndex(lines, firstMark, l => l.StartsWith("ev ", StringComparison.Ordinal));
        Assert.True(firstMark > 0 && evAfterMark > firstMark,
            "the first mark must appear before the events that follow it");
        Assert.Contains("tick=200", lines[firstMark]);
    }

    [Fact]
    public void Parse_RawTapLogCopyIsNotACapture()
    {
        // The regression the audit caught: a raw log parses to version "" and zero marks. Tooling and
        // the fixture test below can therefore tell "captured session" from "copied log".
        var dir = TestRepo.Sandbox("tapcap-raw", cueMap: TestRepo.SyntheticCueMap);
        var source = WriteLog(dir, "tap.log", SampleTapLog);

        var cap = TapCaptureFile.Parse(File.ReadAllLines(source));

        Assert.Equal("", cap.Version);
        Assert.Empty(cap.Marks);
        Assert.Equal(3, cap.Events);
    }

    [Fact]
    public void Import_RefusesALogWithNoEvents()
    {
        var dir = TestRepo.Sandbox("tapcap-empty", cueMap: TestRepo.SyntheticCueMap);
        var source = WriteLog(dir, "tap.log", "not a tap log at all");

        var ex = Assert.Throws<InvalidDataException>(() =>
            TapCaptureImport.Run(source, Path.Combine(dir, "out.tapcap"), Session(),
                Array.Empty<TapCaptureWindow>()));
        Assert.Contains("no tap events", ex.Message);
    }

    [Theory]
    [InlineData("100-400", 100, 400, "burst")]
    [InlineData("100-400:beam", 100, 400, "beam")]
    [InlineData("0-1:x", 0, 1, "x")]
    public void TryParseWindow_AcceptsFromToAndOptionalLabel(string spec, long from, long to, string label)
    {
        Assert.True(TapCaptureImport.TryParseWindow(spec, out var w));
        Assert.Equal(new TapCaptureWindow(from, to, label), w);
    }

    [Theory]
    [InlineData("")]
    [InlineData("100")]
    [InlineData("100-")]
    [InlineData("-400")]
    [InlineData("400-100")]     // reversed window: a burst cannot end before it starts
    [InlineData("100-100")]     // empty window: nothing to mark
    [InlineData("a-b")]
    public void TryParseWindow_RejectsMalformedOrEmptyWindows(string spec)
    {
        Assert.False(TapCaptureImport.TryParseWindow(spec, out _));
    }

    [Fact]
    public void ShippedFixtures_AreRealCaptures_WithHeaderAndOperatorMarks()
    {
        // ACCEPTANCE (t_6da02fdb #1): the shipped fixture must open with a session/build/ship/fit
        // header and contain at least one operator mark. This test is what stops the fixtures from
        // silently regressing to `cp tap.log fixture.tapcap`.
        var dir = Path.Combine(TestRepo.RepoRoot(), "fixtures", "tap");
        var files = Directory.GetFiles(dir, "*.tapcap");
        Assert.NotEmpty(files);

        foreach (var file in files)
        {
            var cap = TapCaptureFile.Read(file);
            var name = Path.GetFileName(file);
            Assert.Equal("v1", cap.Version);
            Assert.False(string.IsNullOrWhiteSpace(cap.SessionId), $"{name}: session id");
            Assert.False(string.IsNullOrWhiteSpace(cap.Started), $"{name}: started clock");
            Assert.False(string.IsNullOrWhiteSpace(cap.GameBuild), $"{name}: game build");
            Assert.False(string.IsNullOrWhiteSpace(cap.Ship), $"{name}: ship");
            Assert.False(string.IsNullOrWhiteSpace(cap.Fit), $"{name}: journal fit");
            Assert.NotEmpty(cap.Marks);                 // operator marks, not inferred gaps
            Assert.True(cap.Events > 0, $"{name}: events");
        }
    }

    [Fact]
    public void ShippedFixture_MarksBracketTheLabelledFamily_NotUniformSyntheticWindows()
    {
        // Review finding (rework t_6da02fdb): the fixtures used to carry eight marks that were all
        // exactly 1,150 ms long and whose labels did not match the events inside them. This test
        // pins the fix: a derived window (source=derived) must contain at least one shot of the
        // family it names, and a fixture with several windows must not repeat one battery duration.
        var mapPath = Path.Combine(TestRepo.RepoRoot(), "data", "cue-map-20261219.json");
        var families = new Dictionary<long, string>();
        using (var doc = JsonDocument.Parse(File.ReadAllText(mapPath)))
        {
            foreach (var cue in doc.RootElement.GetProperty("cues").EnumerateArray())
                families[cue.GetProperty("event_id").GetInt64()] = cue.GetProperty("family").GetString()!;
        }

        var dir = Path.Combine(TestRepo.RepoRoot(), "fixtures", "tap");
        foreach (var file in Directory.GetFiles(dir, "*.tapcap"))
        {
            var name = Path.GetFileName(file);
            var cap = TapCaptureFile.Read(file);
            Assert.False(string.IsNullOrWhiteSpace(cap.Note), $"{name}: marks need a provenance #note");

            var events = new List<(long Tick, long Id)>();
            foreach (var line in File.ReadLines(file))
            {
                var m = Regex.Match(line, @"^ev .*?\btick=(\d+).*?\bid=(\d+)");
                if (m.Success)
                    events.Add((long.Parse(m.Groups[1].Value), long.Parse(m.Groups[2].Value)));
            }
            long firstTick = events[0].Tick;

            var windows = new List<(long From, long To, string Label, string Source)>();
            var open = new List<TapCaptureMark>();
            foreach (var mark in cap.Marks)
            {
                if (mark.Kind == "burst-start") open.Add(mark);
                else if (mark.Kind == "burst-end" && open.Count > 0)
                {
                    var start = open[^1];
                    open.RemoveAt(open.Count - 1);
                    windows.Add((start.TickMs, mark.TickMs, start.Label, start.Source));
                }
            }
            Assert.NotEmpty(windows);

            foreach (var w in windows)
            {
                if (w.Source != "derived") continue;   // the operator format example is exempt
                Assert.Contains(w.Label, families.Values);
                bool holdsFamily = events.Any(e =>
                    e.Tick - firstTick >= w.From && e.Tick - firstTick <= w.To &&
                    families.TryGetValue(e.Id, out var fam) && fam == w.Label);
                Assert.True(holdsFamily,
                    $"{name}: window {w.From}..{w.To} labelled '{w.Label}' contains no {w.Label} shot");
            }

            var derivedDurations = windows.Where(w => w.Source == "derived")
                .Select(w => w.To - w.From).Distinct().Count();
            if (windows.Count(w => w.Source == "derived") > 1)
                Assert.True(derivedDurations > 1,
                    $"{name}: every derived window is the same length - synthetic marks are back");
        }
    }

    [Fact]
    public void ShippedFixtures_KeepReplayingAsTapEvents()
    {
        // The header must not break the existing reader: weapons Replay still sees every event.
        var path = Path.Combine(TestRepo.RepoRoot(), "fixtures", "tap", "anaconda-operator-20261220-evidence.tapcap");
        Assert.True(File.Exists(path), $"missing fixture {path}");

        int parsed = 0;
        foreach (var line in File.ReadLines(path))
            if (Replay.TryParseLine(line, out _)) parsed++;

        var cap = TapCaptureFile.Read(path);
        Assert.Equal(cap.Events, parsed);
    }

    [Fact]
    public void Hotkeys_RefuseEveryEdDefaultBinding_AndAcceptTheHarnessKeys()
    {
        foreach (var key in new[] { 'W', 'A', 'S', 'D', 'Q', 'E', 'G', 'H', 'J', 'X', 'M', 'U', '0', '5' })
            Assert.False(TapCaptureHotkeys.IsBindable(key), $"'{key}' is an ED default binding");
        foreach (var key in new[] { 0x1B /*Esc*/, 0x09 /*Tab*/, 0x20 /*Space*/, 0x0D /*Enter*/, 0x08 })
            Assert.False(TapCaptureHotkeys.IsBindable(key), $"0x{key:X2} is an ED default binding");
        foreach (var key in new[] { 0x70, 0x71, 0x72, 0x73 })   // F1-F4 belong to capture overlays
            Assert.False(TapCaptureHotkeys.IsBindable(key), "F1-F4 are commonly claimed by overlays");

        Assert.True(TapCaptureHotkeys.IsBindable(TapCaptureHotkeys.DefaultMarkKey));
        Assert.True(TapCaptureHotkeys.IsBindable(TapCaptureHotkeys.DefaultEndKey));
        Assert.True(TapCaptureHotkeys.IsBindable(TapCaptureHotkeys.DefaultFinishKey));
        Assert.Equal("F9", TapCaptureHotkeys.Name(TapCaptureHotkeys.DefaultMarkKey));
        Assert.Equal("F12", TapCaptureHotkeys.Name(TapCaptureHotkeys.DefaultFinishKey));
    }

    [Fact]
    public void Countdown_AnnouncesThreeTwoOneAndGo_WithoutAudioOnThisHost()
    {
        // A capture that starts silently misses the first burst. The countdown is text-first so it
        // works on every host; the beep is a Windows-only extra.
        var output = new StringWriter();
        TapCaptureHotkeys.Countdown(output, beep: false);

        var text = output.ToString();
        Assert.Contains("3...", text);
        Assert.Contains("2...", text);
        Assert.Contains("1...", text);
        Assert.Contains("GO", text);
        Assert.Contains("mark key", text);
    }

    [Fact]
    public void JournalLoadout_SuppliesShipAndHardpoints_ForTheHeader()
    {
        // Ship and fit come from the game's own Loadout event, never from a flag the operator could
        // get wrong (the audit's complaint about unverifiable captures).
        var dir = TestRepo.Sandbox("tapcap-journal", cueMap: TestRepo.SyntheticCueMap);
        // Elite writes ONE EVENT PER LINE - a journal event is never pretty-printed across lines, so
        // the reader must be exercised with the real shape (a multi-line blob parses to nothing).
        var loadout =
            "{\"timestamp\":\"2026-12-20T18:30:05Z\",\"event\":\"Loadout\",\"Ship\":\"anaconda\",\"Modules\":[" +
            "{\"Slot\":\"HugeHardpoint1\",\"Item\":\"hpt_cannon_gimbal_huge\"}," +
            "{\"Slot\":\"LargeHardpoint1\",\"Item\":\"hpt_beam_laser_fixed_large\"}," +
            "{\"Slot\":\"Slot01_Size6\",\"Item\":\"int_fuelscoop_size6_class5\"}]}";
        File.WriteAllText(Path.Combine(dir, "Journal.2026-12-20T183000.01.log"),
            "{\"timestamp\":\"2026-12-20T18:30:00Z\",\"event\":\"LoadGame\",\"Commander\":\"x\"}\n" +
            loadout + "\n");

        var fit = TapCaptureJournal.LoadLatest(dir);

        Assert.NotNull(fit);
        Assert.Equal("anaconda", fit!.Ship);
        Assert.Contains("HugeHardpoint1=hpt_cannon_gimbal_huge", fit.Summary);
        Assert.Contains("LargeHardpoint1=hpt_beam_laser_fixed_large", fit.Summary);
        Assert.DoesNotContain("int_fuelscoop", fit.Summary);   // hardpoints only: this is a WEAPON capture
    }

    [Fact]
    public void JournalLoadout_MissingDirectory_ReturnsNull_RatherThanThrowing()
    {
        Assert.Null(TapCaptureJournal.LoadLatest("/nonexistent/journal/dir"));
    }
}
