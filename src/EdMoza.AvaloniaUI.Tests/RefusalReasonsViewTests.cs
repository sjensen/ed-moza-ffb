// t_db9ab802 (R2.1 / W18): the Diagnostics attribution-refusal reasons view. These tests pin
// the view model seam (live snapshot rows, counts enumerated from the RefusalCode type, clear
// without touching engine state, repopulate) and the headless render (the real
// RefusalReasonsView realizes every reason code and the refused-event rows).
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Engine;
using EdMoza.Weapons;
using System.IO;
using System.Linq;

namespace EdMoza.AvaloniaUI.Tests;

public class RefusalReasonsViewTests
{
    private static string TempDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-w18-" + tag + "-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static string WriteCueMap(string dir)
    {
        var p = Path.Combine(dir, "cue-map.json");
        File.WriteAllText(p, """
        {
          "cues": [
            {"event_id": 101, "family": "pulse",  "size": "medium", "voice": "weapon_pulse_medium",  "kind": "post", "magnitude": 0.5, "continuous": false, "timeout_ms": 0},
            {"event_id": 301, "family": "plasma", "size": "medium", "voice": "weapon_plasma_medium", "kind": "post", "magnitude": 0.8, "continuous": false, "timeout_ms": 0}
          ]
        }
        """);
        return p;
    }

    private static string Line(ulong seq, long tick, uint id, ulong obj, float d, uint fl)
        => $"ev seq={seq} tick={tick} id={id} obj={obj} kind=1 sem=1 d={d:0.00} az=0.00 fl={fl}";

    private static WeaponsRuntime StartRuntime(string dir, params string[] tapLines)
    {
        File.WriteAllLines(Path.Combine(dir, "tap.log"), tapLines);
        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = Path.Combine(dir, "tap.log"),
            JournalDir = Path.Combine(dir, "journal"), // absent = no fit, map trusted as-is
            CueMapPath = Path.Combine(dir, "cue-map.json"),
            StartAtTail = false,
            ManualStep = true,
        };
        var rt = WeaponsRuntime.TryStart(options, new EffectEngine(() => 1.0), new RecordingSink(), _ => { });
        Assert.NotNull(rt);
        return rt!;
    }

    private static Config SharedConfig() => new()
    {
        Weapons = new WeaponsConfig(true, "", "", "data/cue-map-20261219.json"),
    };

    private static readonly string[] SampleRefusalLines =
    {
        Line(1, 1000, 999, 1, 0f, 1),                               // NOT_IN_MAP
        Line(2, 2000, 101, 2, 0f, 1),                               // pulse fires
        Line(3, 2001, 101, 2, 0f, 1),                               // DUPLICATE
        Line(4, 3000, 301, 3, 45f, 1),                              // FAR (positioned, but predicate #2 fails)
        Line(5, 4000, 301, 4, 5f, 1 | AttributionGate.FlagStale),   // STALE
        Line(6, 5000, 301, 5, -1f, AttributionGate.FlagNoListener), // NO_SPATIAL (fl=2: no listener, NOT local-verified)
        Line(7, 6000, 301, 6, 0f, 1 | AttributionGate.FlagNpc),     // NPC
        Line(8, 7000, 301, 7, 55f, 0),                              // FAR with LocalVerified=false
    };

    // ---- view model seam -------------------------------------------------------------------

    [Fact]
    public void Refresh_Builds_Rows_And_Counts_For_Every_Reason_Code_From_The_Live_Buffer()
    {
        var dir = TempDir("vm");
        try
        {
            WriteCueMap(dir);
            using var runtime = StartRuntime(dir, SampleRefusalLines);
            runtime.Step();
            var vm = new WeaponsViewModel(() => runtime, SharedConfig, () => true, _ => { });
            vm.Refresh();

            Assert.True(vm.HasRefusals);
            Assert.Equal(7, vm.RefusalRows.Count);
            Assert.Contains("last 50", vm.RefusalSummaryText);

            var far = vm.RefusalRows.First(r => r.Code == "FAR");
            Assert.Equal("301", far.EventId);
            Assert.Equal("plasma", far.Family);
            Assert.Equal("45.0 m", far.Distance);
            Assert.Equal("3000 ms", far.Timestamp);
            // t_e279e9ee: a FAR event failed R2.1 predicate #2, so the row must say "no" - the
            // column can never contradict the reason code beside it.
            Assert.Equal("no", far.LocalVerified);

            var farUnverified = vm.RefusalRows.Last(r => r.Code == "FAR");
            Assert.Equal("55.0 m", farUnverified.Distance);
            Assert.Equal("no", farUnverified.LocalVerified);

            var stale = vm.RefusalRows.Single(r => r.Code == "STALE");
            Assert.Equal("301", stale.EventId);
            Assert.Equal("5.0 m", stale.Distance);
            Assert.Equal("no", stale.LocalVerified);

            var unmapped = vm.RefusalRows.Single(r => r.Code == "NOT_IN_MAP");
            Assert.Equal("(unknown)", unmapped.Family);
            // NOT_IN_MAP is a later gate: the event itself WAS locally verified.
            Assert.Equal("yes", unmapped.LocalVerified);

            var noSpatial = vm.RefusalRows.Single(r => r.Code == "NO_SPATIAL");
            Assert.Equal("no sample", noSpatial.Distance);
            // fl=2 is the tap's no-listener bit, not "verified" (the pre-t_e279e9ee bug).
            Assert.Equal("no", noSpatial.LocalVerified);

            // Counts are explicitly window-scoped, like the rows they summarize.
            Assert.Contains("last 50", vm.RefusalCountsCaption);

            // Counts enumerate the RefusalCode type: every code has exactly one row.
            var enumCodes = System.Enum.GetValues<RefusalCode>().Select(RefusalCodes.Code).ToArray();
            Assert.Equal(enumCodes.Length, vm.RefusalCounts.Count);
            Assert.Equal(enumCodes.OrderBy(c => c), vm.RefusalCounts.Select(r => r.Code).OrderBy(c => c));
            Assert.Equal(2, vm.RefusalCounts.Single(r => r.Code == "FAR").Count);
            Assert.Equal(1, vm.RefusalCounts.Single(r => r.Code == "NPC").Count);
            Assert.Equal(1, vm.RefusalCounts.Single(r => r.Code == "DUPLICATE").Count);
            Assert.Equal(0, vm.RefusalCounts.Single(r => r.Code == "RATE_CAPPED").Count);
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void ClearRefusals_Empties_The_View_Without_Touching_Engine_State_And_Repopulates()
    {
        var dir = TempDir("clear");
        try
        {
            WriteCueMap(dir);
            using var runtime = StartRuntime(dir, SampleRefusalLines);
            runtime.Step();
            var vm = new WeaponsViewModel(() => runtime, SharedConfig, () => true, _ => { });
            vm.Refresh();
            Assert.NotEmpty(vm.RefusalRows);
            var unmappedBefore = vm.Unmapped;

            vm.ClearRefusals();
            Assert.Empty(vm.RefusalRows);
            Assert.False(vm.HasRefusals);
            Assert.Equal("no refusals recorded", vm.RefusalSummaryText);
            Assert.Equal(unmappedBefore, vm.Unmapped);   // engine state untouched
            // Even with an empty buffer every reason code still renders a count row (all zero).
            Assert.Equal(System.Enum.GetValues<RefusalCode>().Length, vm.RefusalCounts.Count);
            Assert.All(vm.RefusalCounts, r => Assert.Equal(0, r.Count));

            // A later refusal repopulates the rows/counts from the live runtime.
            File.AppendAllText(Path.Combine(dir, "tap.log"), Line(8, 7000, 301, 9, 60f, 1) + "\n");
            runtime.Step();
            vm.Refresh();
            var row = Assert.Single(vm.RefusalRows);
            Assert.Equal("FAR", row.Code);
            Assert.Equal("301", row.EventId);
            Assert.Equal(1, vm.RefusalCounts.Single(r => r.Code == "FAR").Count);
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void Runtime_Less_View_Still_Enumerates_Every_Reason_Code_And_Shows_No_Guessed_Rows()
    {
        var cfg = SharedConfig();
        var vm = new WeaponsViewModel(() => null, () => cfg, () => false, _ => { });
        vm.Refresh();

        Assert.Empty(vm.RefusalRows);
        Assert.False(vm.HasRefusals);
        Assert.Equal(System.Enum.GetValues<RefusalCode>().Length, vm.RefusalCounts.Count);
        Assert.All(vm.RefusalCounts, r => Assert.Equal(0, r.Count));
    }

    // ---- headless render ---------------------------------------------------------------

    [AvaloniaFact]
    public async Task RefusalReasonsView_Realizes_Every_Reason_Code_And_The_Refused_Rows()
    {
        var dir = TempDir("render");
        try
        {
            WriteCueMap(dir);
            using var runtime = StartRuntime(dir, SampleRefusalLines);
            runtime.Step();
            var vm = new WeaponsViewModel(() => runtime, SharedConfig, () => true, _ => { });
            vm.Refresh();

            var view = new RefusalReasonsView { DataContext = vm };
            var window = new Window { Width = 1200, Height = 800, Content = view };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            Assert.NotNull(HeadlessUiHarness.FindByName<Border>(view, "AttributionReasonsPanel"));
            Assert.NotNull(HeadlessUiHarness.FindByName<Button>(view, "AttributionClearButton"));

            // Counts: EVERY RefusalCode enum value is realized on screen (so a new reason type
            // cannot silently disappear from the UI).
            var counts = HeadlessUiHarness.FindByName<ItemsControl>(view, "AttributionReasonCounts");
            Assert.NotNull(counts);
            var countTexts = HeadlessUiHarness.Descendants(counts!)
                .OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            foreach (var code in System.Enum.GetValues<RefusalCode>().Select(RefusalCodes.Code))
                Assert.Contains(code, countTexts);

            // The counts block says it is window-scoped, so a chip can never be read as a
            // lifetime total (t_e279e9ee).
            var countsCaption = HeadlessUiHarness.FindByName<TextBlock>(view, "AttributionReasonCountsCaption");
            Assert.NotNull(countsCaption);
            Assert.Contains($"last {RefusalLog.Capacity}", countsCaption!.Text);

            // Rows: realized columns carry the refused events' code / id / family / flag.
            var list = HeadlessUiHarness.FindByName<ItemsControl>(view, "AttributionReasonList");
            Assert.NotNull(list);
            var rowTexts = HeadlessUiHarness.Descendants(list!)
                .OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            Assert.Contains("FAR", rowTexts);
            Assert.Contains("STALE", rowTexts);
            Assert.Contains("NPC", rowTexts);
            Assert.Contains("DUPLICATE", rowTexts);
            Assert.Contains("NO_SPATIAL", rowTexts);
            Assert.Contains("NOT_IN_MAP", rowTexts);
            Assert.Contains("301", rowTexts);
            Assert.Contains("plasma", rowTexts);
            Assert.Contains("yes", rowTexts);
            Assert.Contains("no", rowTexts);

            // Clear action empties the rendered list and disables the button.
            vm.ClearRefusals();
            await HeadlessUiHarness.SettleAsync();
            Assert.False(vm.HasRefusals);
            var clear = HeadlessUiHarness.FindByName<Button>(view, "AttributionClearButton");
            Assert.NotNull(clear);
            Assert.False(clear!.IsEnabled);

            window.Close();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }
}
