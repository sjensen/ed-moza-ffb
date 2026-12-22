// W15 (t_e07ce1c5): the Weapons panel. These are HEADLESS RENDER tests that mount the REAL
// WeaponsView with a REAL WeaponsViewModel backed by a REAL WeaponsRuntime (synthetic cue map,
// RecordingSink, ManualStep — the EdMoza.Weapons.Tests construction pattern, reproduced here
// because EdMoza.AvaloniaUI.Tests does not reference EdMoza.Weapons.Tests). They verify the
// view is rendered from the LIVE snapshot: ACTIVE/OFF/waiting-for-engine, the family button
// set, and that audition/controls route through the runtime + shared config.
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Engine;
using EdMoza.Weapons;
using System.IO;
using System.Linq;

namespace EdMoza.AvaloniaUI.Tests;

public class WeaponsPanelRenderTests
{
    // ---- shared fixture building (same notebook as EdMoza.Weapons.Tests.TestRepo) --------
    private static string WriteCueMap(string dir)
    {
        var p = Path.Combine(dir, "cue-map.json");
        File.WriteAllText(p, """
        {
          "cues": [
            {"event_id": 101, "family": "pulse",  "size": "medium", "voice": "weapon_pulse_medium",  "kind": "post",  "magnitude": 0.5, "continuous": false, "timeout_ms": 0},
            {"event_id": 201, "family": "beam",   "size": "medium", "voice": "weapon_beam_medium",   "kind": "start", "magnitude": 0.4, "continuous": true,  "timeout_ms": 700},
            {"event_id": 301, "family": "plasma", "size": "medium", "voice": "weapon_plasma_medium", "kind": "post",  "magnitude": 0.8, "continuous": false, "timeout_ms": 0}
          ]
        }
        """);
        return p;
    }

    private static WeaponsRuntime StartRuntime(string dir, out RecordingSink sink)
    {
        sink = new RecordingSink();
        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = Path.Combine(dir, "tap.log"),
            JournalDir = Path.Combine(dir, "journal"),
            CueMapPath = Path.Combine(dir, "cue-map.json"),
            StartAtTail = false,
            ManualStep = true,
        };
        var runtime = WeaponsRuntime.TryStart(options, new EffectEngine(() => 1.0), sink, _ => { });
        Assert.NotNull(runtime);
        return runtime!;
    }

    private static Config SharedConfig(bool enabled) => new()
    {
        // new Config() already defaults MasterGain=1.0 and Weapons = new WeaponsConfig();
        // we just override the offset the panel's OFF reason reads.
        Weapons = new WeaponsConfig(enabled, "", "", "data/cue-map-20261219.json"),
    };

    private static string TempDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-w15-" + tag + "-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    // waiting-for-engine: runtime not yet loaded, engine not running — MUST NOT crash.
    [AvaloniaFact]
    public async Task WeaponsView_ShowsWaitingForEngine_WhenRuntimeNotLoaded()
    {
        var cfg = SharedConfig(true);
        var vm = new WeaponsViewModel(() => null, () => cfg, () => false, _ => { });
        var view = new WeaponsView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 800, Content = view };
        await HeadlessUiHarness.ShowAndSettleAsync(window);

        vm.Refresh();

        var status = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsStatusText");
        Assert.NotNull(status);
        Assert.Equal("waiting for engine", status.Text);
        Assert.True(vm.IsWaitingForEngine);
        Assert.False(vm.IsActive);
        Assert.False(vm.IsOff);
        Assert.Empty(vm.Families);   // no runtime has provided any families yet
        window.Close();
    }

    // OFF + disabled-in-config reason when the runtime is absent but the engine IS running.
    [AvaloniaFact]
    public async Task WeaponsView_ShowsOffWithDisabledReason_WhenEngineRunningButRuntimeNull()
    {
        var cfg = SharedConfig(enabled: false);
        var vm = new WeaponsViewModel(() => null, () => cfg, () => true, _ => { });
        var view = new WeaponsView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 800, Content = view };
        await HeadlessUiHarness.ShowAndSettleAsync(window);

        vm.Refresh();

        var status = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsStatusText");
        var reason = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsOffReason");
        Assert.NotNull(status);
        Assert.Equal("OFF", status.Text);
        Assert.False(vm.IsActive);
        Assert.True(vm.IsOff);
        Assert.Contains("disabled in config", vm.OffReason);
        Assert.NotNull(reason);              // CI builds with -warnaserror: null-check before the deref
        Assert.True(reason.IsVisible);
        window.Close();
    }

    // ACTIVE: real runtime -> badge ACTIVE, live fields, audition through real force path.
    [AvaloniaFact]
    public async Task WeaponsView_ShowsActive_And_AuditionsThroughRealSink_WhenRuntimeUp()
    {
        var dir = TempDir("a");
        try
        {
            WriteCueMap(dir);
            var runtime = StartRuntime(dir, out _);
            var cfg = SharedConfig(true);
            var vm = new WeaponsViewModel(() => runtime, () => cfg, () => true, _ => { });
            var view = new WeaponsView { DataContext = vm };
            // The family audition buttons moved to the Voices & FFB surface; the status block
            // stayed on Diagnostics. Mount both, as the two tabs now do.
            var settings = new WeaponsSettingsView { DataContext = vm };
            var host = new StackPanel();
            host.Children.Add(view);
            host.Children.Add(settings);
            var window = new Window { Width = 1200, Height = 800, Content = host };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            vm.Refresh();
            await HeadlessUiHarness.SettleAsync();   // let the family buttons realize after Families fills

            var status = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsStatusText");
            var cueMap = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsCueMap");
            Assert.NotNull(status);
            Assert.Equal("ACTIVE", status.Text);
            Assert.True(vm.IsActive);
            Assert.True(vm.AuditionEnabled);
            Assert.NotNull(cueMap);
            var cueMapText = cueMap.Text ?? "";   // TextBlock.Text is nullable; CI builds with -warnaserror
            Assert.True(cueMapText.Contains("voices"),
                $"cue map text missing 'voices': '{cueMapText}'");
            Assert.Contains("pulse", vm.Families);            // live family button set
            Assert.Equal(3, vm.Families.Count);

            // When ACTIVE the realized audition buttons are rendered AND enabled (finding #3).
            var auditionButtons = HeadlessUiHarness.Descendants(settings)
                .OfType<Button>().Where(b => b.Tag is string { Length: > 0 }).ToList();
            Assert.Equal(3, auditionButtons.Count);
            Assert.All(auditionButtons, b => Assert.True(b.IsEnabled));

            // Audition of a pulse family goes through the runtime's real scheduler/sink. It is a
            // manual play: counts as an audition, never as a live command (finding #4).
            vm.Audition("pulse");
            Assert.Equal(1, vm.Started);                      // HapticScheduler.Started
            Assert.Equal(1, vm.Auditions);
            Assert.Equal(0, vm.CommandsEmitted);

            // Audition of the continuous (beam) family engages then auto-releases. We assert the
            // play engaged immediately; the 700 ms release is exercised by the Weapons suite.
            vm.Audition("beam");
            Assert.Equal(2, vm.Auditions);
            Assert.Equal(0, vm.CommandsEmitted);

            // Controls apply hot to the shared config object the panel reads.
            vm.MasterGain = 2.0;
            Assert.Equal(2.0, cfg.MasterGain, 3);
            vm.WeaponsEnabled = false;
            Assert.False(cfg.Weapons.Enabled);

            window.Close();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    // OFF + "cue map unreadable" when the runtime is inert (missing cue map) and engine running.
    [AvaloniaFact]
    public async Task WeaponsView_ShowsOffWithCueMapUnreadable_WhenRuntimeInert()
    {
        var dir = TempDir("i");
        try
        {
            // Build a runtime against a cue map path that does not exist -> inert.
            var options = new WeaponsRuntimeOptions
            {
                Enabled = true,
                TapLogPath = Path.Combine(dir, "tap.log"),
                JournalDir = Path.Combine(dir, "journal"),
                CueMapPath = Path.Combine(dir, "no-such-map.json"),
                StartAtTail = false,
                ManualStep = true,
            };
            var inert = WeaponsRuntime.TryStart(options, new EffectEngine(() => 1.0), new RecordingSink(), _ => { });
            Assert.NotNull(inert);
            Assert.True(inert!.Inert);

            var vm = new WeaponsViewModel(() => inert, () => SharedConfig(true), () => true, _ => { });
            var view = new WeaponsView { DataContext = vm };
            var window = new Window { Width = 1200, Height = 800, Content = view };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            vm.Refresh();

            var offStatus = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsStatusText");
            Assert.NotNull(offStatus);
            Assert.Equal("OFF", offStatus.Text);
            Assert.False(vm.IsActive);
            Assert.Contains("cue map unreadable", vm.OffReason);
            window.Close();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    // OFF + "runtime stopped": the family set still renders (the cue map is loaded) but the audit
    // buttons are DISABLED via the IsEnabled binding — the caption "if the pipeline is off, the
    // buttons are disabled" is now TRUE (finding #3).
    [AvaloniaFact]
    public async Task WeaponsView_DisablesAuditionButtons_WhenPipelineIsOff()
    {
        var dir = TempDir("stopped");
        try
        {
            WriteCueMap(dir);
            var runtime = StartRuntime(dir, out _);
            runtime.Stop();   // shut the pipeline down; the cue map stays cached so families remain

            var vm = new WeaponsViewModel(() => runtime, () => SharedConfig(true), () => true, _ => { });
            var view = new WeaponsView { DataContext = vm };
            var settings = new WeaponsSettingsView { DataContext = vm };
            var host = new StackPanel();
            host.Children.Add(view);
            host.Children.Add(settings);
            var window = new Window { Width = 1200, Height = 800, Content = host };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            vm.Refresh();
            await HeadlessUiHarness.SettleAsync();   // let the family buttons realize after Families fills

            var stoppedStatus = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsStatusText");
            Assert.NotNull(stoppedStatus);
            Assert.Equal("OFF", stoppedStatus.Text);
            Assert.False(vm.IsActive);
            Assert.False(vm.AuditionEnabled);
            Assert.Equal(3, vm.Families.Count);   // family set is still known after a stop

            var buttons = HeadlessUiHarness.Descendants(settings)
                .OfType<Button>().Where(b => b.Tag is string { Length: > 0 }).ToList();
            Assert.Equal(3, buttons.Count);
            Assert.All(buttons, b => Assert.False(b.IsEnabled));   // disabled when the pipeline is off
            window.Close();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    // ---- t_3ea650e5: the unmapped-event report must RENDER, not just count ---------------

    /// <summary>A tap log line in the v2 format EdMoza.Tap writes (kind 1 = post/shot).</summary>
    private static string TapLine(ulong seq, long tick, uint id, ulong obj)
        => $"ev seq={seq} tick={tick} id={id} obj={obj} kind=1 sem=1 d=0.00 az=0.00 fl=1";

    /// <summary>
    /// The report block renders ONE ROW PER DISTINCT unmapped id, and each row shows the id, the
    /// first-seen clock, the folded occurrence count, and the EXACT raw tap line of the FIRST
    /// sighting (never the repeat's). A count-only panel was the defect this card exists to fix,
    /// so the probe asserts the rendered text, not the view-model shape.
    /// </summary>
    [AvaloniaFact]
    public async Task WeaponsView_RendersUnmappedReport_OneRowPerDistinctId_WithFirstSightingRawLine()
    {
        var dir = TempDir("unmapped");
        try
        {
            WriteCueMap(dir);
            var first999 = TapLine(1, 1000, 999, 100);
            var repeat999 = TapLine(2, 1010, 999, 200);
            var first1000 = TapLine(3, 1020, 1000, 300);
            var mapped = TapLine(4, 1030, 101, 400);   // 101 is in the cue map: never in the report
            File.WriteAllText(Path.Combine(dir, "tap.log"),
                string.Join("\n", first999, repeat999, first1000, mapped) + "\n");

            var runtime = StartRuntime(dir, out _);
            runtime.Step();

            var vm = new WeaponsViewModel(() => runtime, () => SharedConfig(true), () => true, _ => { });
            var view = new WeaponsView { DataContext = vm };
            var window = new Window { Width = 1200, Height = 800, Content = view };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            vm.Refresh();
            await HeadlessUiHarness.SettleAsync();

            // One row per DISTINCT id (999 twice + 1000 once => two rows), the mapped id absent.
            Assert.Equal(2, vm.UnmappedReport.Count);
            Assert.Equal(3, vm.Unmapped);   // the aggregate counts all three occurrences, repeats included

            var texts = HeadlessUiHarness.Descendants(view)
                .OfType<TextBlock>()
                .Select(t => t.Text ?? "")
                .ToList();

            // Each row's summary carries id=, first= and the folded xN count.
            Assert.Contains(texts, t => t.Contains("id=999") && t.Contains("first=") && t.Contains("x2"));
            Assert.Contains(texts, t => t.Contains("id=1000") && t.Contains("first=") && t.Contains("x1"));

            // The raw tap line rendered is the FIRST sighting's line — not the repeat's.
            Assert.Contains(first999, texts);
            Assert.Contains(first1000, texts);
            Assert.DoesNotContain(repeat999, texts);

            // The report is self-describing: it says how many distinct ids it is showing and that
            // the counters-grid row above is the occurrence total (no competing second total).
            var header = HeadlessUiHarness.FindByName<TextBlock>(view, "UnmappedReportHeader");
            Assert.NotNull(header);
            Assert.True(header!.IsVisible);
            Assert.Contains("last 2 of 2 distinct unmapped ids", header.Text);
            Assert.DoesNotContain("older ids evicted", header.Text);   // nothing dropped yet
            Assert.Contains("Unmapped", header.Text);        // points at the existing counter row

            window.Close();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    /// <summary>
    /// When the report is truncated the panel SAYS SO: the header reports the evicted count and the
    /// rendered rows are exactly the cap (oldest first-seen dropped), while the counters-grid row
    /// still shows every occurrence. No id disappears without the operator being told.
    /// </summary>
    [AvaloniaFact]
    public async Task WeaponsView_ReportsTruncation_WhenMoreDistinctIdsThanTheCap()
    {
        var dir = TempDir("truncated");
        try
        {
            WriteCueMap(dir);
            const int cap = UnmappedReportLog.Capacity;
            const int extra = 2;
            var lines = Enumerable.Range(0, cap + extra)
                .Select(i => TapLine((ulong)(i + 1), 1000 + i * 10, (uint)(7000 + i), 100))
                .ToArray();
            File.WriteAllText(Path.Combine(dir, "tap.log"), string.Join("\n", lines) + "\n");

            var runtime = StartRuntime(dir, out _);
            runtime.Step();

            var vm = new WeaponsViewModel(() => runtime, () => SharedConfig(true), () => true, _ => { });
            var view = new WeaponsView { DataContext = vm };
            var window = new Window { Width = 1200, Height = 800, Content = view };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            vm.Refresh();
            await HeadlessUiHarness.SettleAsync();

            Assert.Equal(cap, vm.UnmappedReport.Count);          // bounded
            Assert.Equal(cap + extra, vm.Unmapped);              // every occurrence still counted
            Assert.Equal(extra, vm.UnmappedEvicted);

            var header = HeadlessUiHarness.FindByName<TextBlock>(view, "UnmappedReportHeader");
            Assert.NotNull(header);
            Assert.True(header!.IsVisible);
            Assert.Contains($"last {cap} of {cap + extra} distinct unmapped ids", header.Text);
            Assert.Contains($"{extra} older ids evicted", header.Text);
            Assert.Contains("truncated", header.Text);

            // The two oldest first-seen ids are the ones that were dropped.
            var texts = HeadlessUiHarness.Descendants(view).OfType<TextBlock>()
                .Select(t => t.Text ?? "").ToList();
            Assert.DoesNotContain(texts, t => t.Contains("id=7000"));
            Assert.DoesNotContain(texts, t => t.Contains("id=7001"));
            Assert.Contains(texts, t => t.Contains($"id={7000 + cap + extra - 1}"));

            window.Close();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    /// <summary>
    /// Nothing unmapped => the report block renders NOTHING (no header, no empty list frame).
    /// </summary>
    [AvaloniaFact]
    public async Task WeaponsView_RendersNoUnmappedReport_WhenNothingIsUnmapped()
    {
        var dir = TempDir("nounmapped");
        try
        {
            WriteCueMap(dir);
            File.WriteAllText(Path.Combine(dir, "tap.log"),
                TapLine(1, 1000, 101, 100) + "\n");   // mapped pulse only

            var runtime = StartRuntime(dir, out _);
            runtime.Step();

            var vm = new WeaponsViewModel(() => runtime, () => SharedConfig(true), () => true, _ => { });
            var view = new WeaponsView { DataContext = vm };
            var window = new Window { Width = 1200, Height = 800, Content = view };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            vm.Refresh();
            await HeadlessUiHarness.SettleAsync();

            Assert.False(vm.HasUnmappedReport);
            Assert.Empty(vm.UnmappedReport);

            var header = HeadlessUiHarness.FindByName<TextBlock>(view, "UnmappedReportHeader");
            Assert.NotNull(header);
            Assert.False(header!.IsVisible);

            var list = HeadlessUiHarness.FindByName<ItemsControl>(view, "UnmappedReportList");
            Assert.NotNull(list);
            Assert.False(list!.IsVisible);

            // No row text leaked into the rendered tree.
            Assert.DoesNotContain(HeadlessUiHarness.Descendants(view).OfType<TextBlock>(),
                t => (t.Text ?? "").Contains("id=") && (t.Text ?? "").Contains("first="));

            window.Close();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }
}
