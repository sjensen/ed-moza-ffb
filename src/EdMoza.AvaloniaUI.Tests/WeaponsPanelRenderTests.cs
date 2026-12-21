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
            var window = new Window { Width = 1200, Height = 800, Content = view };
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
            var auditionButtons = HeadlessUiHarness.Descendants(view)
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
            var window = new Window { Width = 1200, Height = 800, Content = view };
            await HeadlessUiHarness.ShowAndSettleAsync(window);

            vm.Refresh();
            await HeadlessUiHarness.SettleAsync();   // let the family buttons realize after Families fills

            var stoppedStatus = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsStatusText");
            Assert.NotNull(stoppedStatus);
            Assert.Equal("OFF", stoppedStatus.Text);
            Assert.False(vm.IsActive);
            Assert.False(vm.AuditionEnabled);
            Assert.Equal(3, vm.Families.Count);   // family set is still known after a stop

            var buttons = HeadlessUiHarness.Descendants(view)
                .OfType<Button>().Where(b => b.Tag is string { Length: > 0 }).ToList();
            Assert.Equal(3, buttons.Count);
            Assert.All(buttons, b => Assert.False(b.IsEnabled));   // disabled when the pipeline is off
            window.Close();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }
}