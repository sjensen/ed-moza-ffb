// Tests for the Weapons tab removal and the per-weapon settings surface:
//   * the app tab strip is EXACTLY three tabs and has no Weapons tab;
//   * the settings rows are one per family x size in the live table, with the resolved voice id;
//   * a Level edit applies hot through ApplyVoices AND persists to the table file;
//   * the hardpoint list mirrors the live fit and shows its empty state when there is none;
//   * every audition press reports "played" or an exact refusal (the "sometimes works" fix).
// All fixtures use temp directories; the real data/weapons-voices.json is never touched.
using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Engine;
using EdMoza.Weapons;

namespace EdMoza.AvaloniaUI.Tests;

public class WeaponsSettingsAndTabsTests
{
    private const string CueMap = """
    {
      "cues": [
        {"event_id": 101, "family": "pulse", "size": "small",  "voice": "weapon_pulse_small",  "kind": "post", "magnitude": 0.4, "continuous": false, "timeout_ms": 0},
        {"event_id": 102, "family": "pulse", "size": "medium", "voice": "weapon_pulse_medium", "kind": "post", "magnitude": 0.5, "continuous": false, "timeout_ms": 0},
        {"event_id": 201, "family": "cannon", "size": "huge",  "voice": "weapon_cannon_huge",  "kind": "post", "magnitude": 0.8, "continuous": false, "timeout_ms": 0}
      ]
    }
    """;

    private const string Loadout =
        """{"timestamp":"2026-12-19T12:00:00Z","event":"Loadout","Ship":"anaconda","ShipName":"DAUNTLESS","ShipIdent":"AAA-111","Modules":[{"Slot":"LargeHardpoint1","Item":"hpt_beamlaser_fixed_large"},{"Slot":"HugeHardpoint1","Item":"hpt_cannon_fixed_huge"}]}""";

    private static string TempDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(), "edmoza-settings-" + tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static VoiceProfileTable SampleTable() => VoiceProfileTable.FromProfiles(new[]
    {
        new VoiceProfile("pulse", "small", 0.30, "sine", 60, 0, null),
        new VoiceProfile("pulse", "medium", 0.50, "sine", 60, 0, null),
        new VoiceProfile("cannon", "huge", 0.80, "constant", 95, 18000, null),
    });

    /// <summary>Temp sandbox: cue map, voice table and (optionally) a journal Loadout.</summary>
    private static string WriteSandbox(string tag, bool withLoadout, out string voicesPath)
    {
        var dir = TempDir(tag);
        File.WriteAllText(Path.Combine(dir, "cue-map.json"), CueMap);
        voicesPath = Path.Combine(dir, "weapons-voices.json");
        File.WriteAllText(voicesPath, SampleTable().ToConfigJson());
        if (withLoadout)
        {
            var journal = Path.Combine(dir, "journal");
            Directory.CreateDirectory(journal);
            File.WriteAllText(Path.Combine(journal, "Journal.2026-12-19T120000.01.log"), Loadout);
        }
        return dir;
    }

    private static WeaponsRuntime StartRuntime(string dir, string voicesPath, out RecordingSink sink)
    {
        sink = new RecordingSink();
        var options = new WeaponsRuntimeOptions
        {
            Enabled = true,
            TapLogPath = Path.Combine(dir, "tap.log"),
            JournalDir = Path.Combine(dir, "journal"),
            CueMapPath = Path.Combine(dir, "cue-map.json"),
            TablePath = voicesPath,
            StartAtTail = false,
            ManualStep = true,
        };
        var runtime = WeaponsRuntime.TryStart(options, new EffectEngine(() => 1.0), sink, _ => { });
        Assert.NotNull(runtime);
        return runtime!;
    }

    private static Config SharedConfig() => new()
    {
        Weapons = new WeaponsConfig(true, "", "", "data/cue-map-20261219.json"),
    };

    private static WeaponsViewModel Vm(WeaponsRuntime runtime, Config cfg)
        => new(() => runtime, () => cfg, () => true, _ => { });

    // ---- one tab strip, three tabs, no Weapons tab -----------------------------------------

    [AvaloniaFact]
    public async Task App_HasExactlyThreeTabs_AndNoWeaponsTab()
    {
        var window = new MainWindow();
        await HeadlessUiHarness.ShowAndSettleAsync(window);
        try
        {
            var tabControl = HeadlessUiHarness.Descendants(window).OfType<TabControl>().Single();
            var tabs = tabControl.Items.OfType<TabItem>().ToList();

            Assert.Equal(3, tabs.Count);
            var headers = tabs.Select(t => t.Header?.ToString() ?? "").ToList();
            Assert.Equal(new[] { "Configure", "Voices & FFB", "Diagnostics" }, headers);
            Assert.DoesNotContain("Weapons", headers);
        }
        finally { window.Close(); }
    }

    // ---- settings rows are built from the live table ---------------------------------------

    [Fact]
    public void SettingsRows_AreOnePerFamilySize_WithTheResolvedVoiceId()
    {
        var dir = WriteSandbox("rows", withLoadout: false, out var voicesPath);
        try
        {
            using var runtime = StartRuntime(dir, voicesPath, out _);
            var vm = Vm(runtime, SharedConfig());
            vm.Refresh();

            Assert.Equal(3, vm.VoiceSettings.Count);
            Assert.True(vm.HasVoiceSettings);
            Assert.False(vm.HasNoVoiceSettings);

            // Exactly one row per family x size key in the table.
            var keys = vm.VoiceSettings.Select(r => (r.Family, r.Size)).ToList();
            Assert.Equal(keys.Count, keys.Distinct().Count());
            Assert.Contains(("pulse", "small"), keys);
            Assert.Contains(("pulse", "medium"), keys);
            Assert.Contains(("cannon", "huge"), keys);

            foreach (var row in vm.VoiceSettings)
            {
                Assert.False(string.IsNullOrWhiteSpace(row.Voice));
                Assert.Equal(runtime.VoiceIdFor(row.Family, row.Size), row.Voice);
            }

            // The voice id shown is the cue map's id for THAT size, not the family's first cue.
            Assert.Equal("weapon_pulse_small", vm.VoiceSettings.Single(r => r.Family == "pulse" && r.Size == "small").Voice);
            Assert.Equal("weapon_pulse_medium", vm.VoiceSettings.Single(r => r.Family == "pulse" && r.Size == "medium").Voice);
            Assert.Equal("weapon_cannon_huge", vm.VoiceSettings.Single(r => r.Family == "cannon").Voice);

            // Levels come from the file, not a guess.
            Assert.Equal(0.30, vm.VoiceSettings.Single(r => r.Family == "pulse" && r.Size == "small").Level, 3);
            Assert.Equal(0.80, vm.VoiceSettings.Single(r => r.Family == "cannon").Level, 3);
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    // ---- a Level edit applies hot and persists ---------------------------------------------

    [Fact]
    public void LevelEdit_AppliesThroughApplyVoices_AndPersistsToTheTableFile()
    {
        var dir = WriteSandbox("level", withLoadout: false, out var voicesPath);
        try
        {
            using var runtime = StartRuntime(dir, voicesPath, out _);
            Assert.Equal(voicesPath, runtime.TablePath);        // temp path, never data/weapons-voices.json
            var vm = Vm(runtime, SharedConfig());
            vm.Refresh();

            var row = vm.VoiceSettings.Single(r => r.Family == "pulse" && r.Size == "medium");
            Assert.Equal(0.50, row.Level, 3);
            row.Level = 0.75;                                   // the NumericUpDown's TwoWay write

            // 1) live table updated (ApplyVoices swapped it, so shots use the new force now)
            Assert.Equal(0.75, runtime.Table!.Resolve("pulse", "medium")!.Gain, 3);
            // untouched rows keep their values
            Assert.Equal(0.30, runtime.Table.Resolve("pulse", "small")!.Gain, 3);

            // 2) persisted through the table's own serializer; a restart reads the new gain
            var onDisk = VoiceProfileTable.FromConfig(File.ReadAllText(voicesPath));
            Assert.True(onDisk.IsValid, onDisk.Error);
            Assert.Equal(0.75, onDisk.Resolve("pulse", "medium")!.Gain, 3);
            Assert.Equal(3, onDisk.Entries.Count);

            // 3) no rebuild churn: the same row object survives the next refresh
            vm.Refresh();
            Assert.Same(row, vm.VoiceSettings.Single(r => r.Family == "pulse" && r.Size == "medium"));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    // ---- hardpoints mirror the live fit ----------------------------------------------------

    [Fact]
    public void Hardpoints_ReflectTheLiveFit_AndShowEmptyStateWithoutOne()
    {
        var dir = WriteSandbox("fit", withLoadout: true, out var voicesPath);
        var emptyDir = WriteSandbox("nofit", withLoadout: false, out var emptyVoices);
        try
        {
            using var withFit = StartRuntime(dir, voicesPath, out _);
            var vm = Vm(withFit, SharedConfig());
            vm.Refresh();

            Assert.True(vm.HasHardpoints);
            Assert.False(vm.HasNoHardpoints);
            Assert.Equal(2, vm.Hardpoints.Count);
            var cannon = vm.Hardpoints.Single(h => h.Slot == "HugeHardpoint1");
            Assert.Equal("HugeHardpoint1", cannon.Slot);
            Assert.Equal("hpt_cannon_fixed_huge", cannon.Item);
            Assert.Equal("cannon", cannon.Family);
            Assert.Equal("huge", cannon.Size);
            Assert.Contains(vm.Hardpoints, h => h.Slot == "LargeHardpoint1" && h.Family == "beam" && h.Size == "large");

            using var noFit = StartRuntime(emptyDir, emptyVoices, out _);
            var emptyVm = Vm(noFit, SharedConfig());
            emptyVm.Refresh();

            Assert.False(emptyVm.HasHardpoints);
            Assert.True(emptyVm.HasNoHardpoints);
            Assert.Empty(emptyVm.Hardpoints);
            Assert.Equal("no loadout detected", emptyVm.HardpointsEmptyText);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
            try { Directory.Delete(emptyDir, recursive: true); } catch { }
        }
    }

    // ---- the settings control renders the rows it is given --------------------------------

    [AvaloniaFact]
    public async Task SettingsView_RendersHardpointsAndOneEditableRowPerFamilySize()
    {
        var dir = WriteSandbox("render", withLoadout: true, out var voicesPath);
        try
        {
            using var runtime = StartRuntime(dir, voicesPath, out _);
            var vm = Vm(runtime, SharedConfig());
            var view = new WeaponsSettingsView { DataContext = vm };
            var window = new Window { Width = 1200, Height = 800, Content = view };
            await HeadlessUiHarness.ShowAndSettleAsync(window);
            vm.Refresh();
            await HeadlessUiHarness.SettleAsync();

            var hardpoints = HeadlessUiHarness.FindByName<ItemsControl>(view, "HardpointList");
            Assert.NotNull(hardpoints);
            Assert.Equal(2, hardpoints.Items.Count);

            var rows = HeadlessUiHarness.FindByName<ItemsControl>(view, "VoiceSettingsList");
            Assert.NotNull(rows);
            Assert.Equal(3, rows.Items.Count);

            // Each row has a NumericUpDown bound to that row's Level (0.30 / 0.50 / 0.80).
            var levels = HeadlessUiHarness.Descendants(view).OfType<NumericUpDown>().ToList();
            Assert.Equal(3, levels.Count);
            Assert.Contains(levels, n => Math.Abs((double)(n.Value ?? 0m) - 0.50) < 0.001);

            // The help line states the family x size sharing rule out loud.
            Assert.Contains("share one", vm.VoiceSettingsHelp);
            window.Close();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    // ---- every audition press is deterministic and observable -------------------------------

    [Fact]
    public void TestVoice_ReportsPlayedOrAnExactRefusal_AndPlaysThroughTheRealSink()
    {
        var dir = WriteSandbox("audition", withLoadout: false, out var voicesPath);
        try
        {
            var runtime = StartRuntime(dir, voicesPath, out var sink);
            var vm = Vm(runtime, SharedConfig());
            vm.Refresh();

            // Played: the status line names the voice, and the sink got that exact voice.
            vm.TestVoice("pulse", "medium");
            Assert.StartsWith("played weapon_pulse_medium", vm.AuditionStatus);
            Assert.Contains(sink.Entries, e => e.Action == "play" && e.Voice == "weapon_pulse_medium");

            // Refused: a stopped pipeline says so — never a silent no-op.
            runtime.Stop();
            var plays = sink.Entries.Count(e => e.Action == "play");
            vm.TestVoice("pulse", "medium");
            Assert.StartsWith("refused:", vm.AuditionStatus);
            Assert.Equal(plays, sink.Entries.Count(e => e.Action == "play"));   // nothing played

            // Runtime absent entirely: the refusal names the engine state.
            var noRuntime = new WeaponsViewModel(() => null, SharedConfig, () => false, _ => { });
            noRuntime.Audition("pulse");
            Assert.StartsWith("refused:", noRuntime.AuditionStatus);
            Assert.Contains("engine is not running", noRuntime.AuditionStatus);
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }
}
