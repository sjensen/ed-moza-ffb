// W18 (t_4e2c3eaa): the STOP ALL FORCES control at the UI seam (R2 §R2.5).
//
// Three things must hold:
//   * the Diagnostics weapons block renders the runtime's OWN stop-all record (and says
//     "not reported" when no runtime exists — never a healthy default);
//   * pressing the control with a live runtime releases through that runtime and reports what
//     actually happened (including "NOT sent" when no base control path is wired);
//   * the global button in the shipped MainWindow toolbar exists, is bound to the live state,
//     and its click path is safe with no runtime.

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;
using EdMoza.Weapons;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.AvaloniaUI.Tests;

public class StopAllForcesUiTests
{
    private static HarnessSnapshot Snap()
        => new HarnessSnapshot(
            Running: true,
            Mode: "live",
            TelemetryDir: null,
            TotalCauses: 0,
            TotalSignals: 0,
            DroppedNoEffect: 0,
            Latency: new LatencySummary(0, null, null, null, null, null),
            LiveLatencyMs: 0.0,
            Log: new List<LogRecord>());

    private static WeaponsDiagnosticsReport ReportWithStopAll(StopAllReadout? stopAll)
        => new WeaponsDiagnosticsReport(
            RuntimeReported: true,
            RuntimeNote: "weapons runtime running",
            Tap: TapStateReadout.Read(new TapStateFacts(ReportedState: TapStates.Running, TapLogPresent: true)),
            CueMap: CueMapBuildCheck.Compare("4.5.0.1", "4.5.0.1"),
            Fit: JournalFitVerdict.NotReported("no fit evaluated"))
        {
            StopAll = stopAll,
        };

    private const string CueMap = """
{
  "game_version": "test-stopall",
  "source": "derived",
  "captured_at": "2026-12-21T00:00:00Z",
  "cues": [
    { "event_id": 101, "family": "pulse", "size": "medium", "voice": "weapon_pulse_medium", "kind": "post", "magnitude": 0.5, "evidence": "test" }
  ],
  "ignored": []
}
""";

    private static string WeaponsSandbox()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-stopall-ui", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "cue-map.json"), CueMap);
        File.WriteAllText(Path.Combine(dir, "tap.log"), "");
        Directory.CreateDirectory(Path.Combine(dir, "journal"));
        return dir;
    }

    // ---- the Diagnostics block RENDERS the runtime's own record ----------------------------

    [Fact]
    public void Diagnostics_Renders_The_StopAll_Record_The_Runtime_Reported()
    {
        var vm = new DiagnosticsViewModel();
        // W18 review round 1: enablement follows WRITE-PATH availability (the host's seam), never
        // the presence of a weapons runtime.
        vm.StopAllControlPathAvailable = true;
        vm.UpdateFrom(Snap(), ReportWithStopAll(
            new StopAllReadout(2, DateTime.UtcNow, 3, LastControlSent: true)));

        Assert.True(vm.StopAllForcesEnabled);
        Assert.Contains("pressed 2x", vm.StopAllReadoutText);
        Assert.Contains("released 3 voice(s)", vm.StopAllReadoutText);
        Assert.Contains("FfbControl(StopAll) sent", vm.StopAllReadoutText);
    }

    [Fact]
    public void Diagnostics_Without_A_Write_Path_Disables_StopAll_Even_With_A_Weapons_Report()
    {
        // No FFB write path => nothing to send the base control on. The report still renders (the
        // runtime genuinely pressed), but the control is honestly disabled.
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), ReportWithStopAll(
            new StopAllReadout(1, DateTime.UtcNow, 0, LastControlSent: false)));

        Assert.False(vm.StopAllForcesEnabled);
        Assert.Contains("NOT sent", vm.StopAllReadoutText);
    }

    [Fact]
    public void Diagnostics_With_A_Write_Path_And_No_Runtime_Enables_StopAll_And_Says_Not_Reported()
    {
        // The stranded-force case: no weapons runtime, but the base is reachable, so the panic
        // control must be pressable. Nothing is invented about a press that has not happened.
        var vm = new DiagnosticsViewModel();
        vm.StopAllControlPathAvailable = true;
        vm.UpdateFrom(Snap(), weapons: null);

        Assert.True(vm.StopAllForcesEnabled);
        Assert.Contains("not reported", vm.StopAllReadoutText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Diagnostics_Without_A_Runtime_Reports_StopAll_As_Not_Reported_And_Disables_The_Control()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), weapons: null);

        Assert.False(vm.StopAllForcesEnabled);
        Assert.Contains("not reported", vm.StopAllReadoutText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Diagnostics_Renders_An_Unsent_Control_Press_Honestly()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), ReportWithStopAll(
            new StopAllReadout(1, DateTime.UtcNow, 0, LastControlSent: false)));

        Assert.Contains("NOT sent", vm.StopAllReadoutText);
    }

    // ---- the press path ---------------------------------------------------------------------

    [Fact]
    public void Press_Without_A_Runtime_Or_A_Write_Path_Is_An_Honest_NoOp()
    {
        var vm = new MainViewModel(new HarnessHost());

        Assert.False(vm.StopAllForcesEnabled);

        vm.StopAllForces(); // must not throw, must not claim a release or a send

        Assert.Contains("not running", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NOT sent", vm.StatusBarText);
    }

    [Fact]
    public void Press_With_Weapons_Disabled_But_A_Write_Path_Still_Emits_FfbControl_StopAll()
    {
        // W18 review round 1: weapons disabled is the NORMAL no-runtime case, and exactly the
        // stranded-force case the panic control exists for. The press must reach the base.
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake);
        PrepareStartableVm(vm, weapons: null);

        var cfgDir = NewTempDir();
        try
        {
            Assert.True(vm.Start(Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.Null(vm.LiveWeaponsRuntime);                    // weapons genuinely off
            Assert.True(vm.StopAllForcesEnabled, "write-path availability must enable the panic control");

            fake.SentCommandIds.Clear();
            fake.SentCommands.Clear();

            vm.StopAllForces();

            Assert.Contains("FfbControl(StopAll) sent", vm.StatusBarText);
            Assert.Contains(fake.SentCommands, c => IsStopAllControl(c.CommandId, c.Args));
        }
        finally
        {
            vm.Stop();
            TryDelete(cfgDir);
        }
    }

    [Fact]
    public void Press_On_An_Inert_Runtime_Is_Enabled_And_Still_Sends_FfbControl_StopAll()
    {
        // Inert (cue map unreadable) previously disabled the control. A stranded force still has
        // to be clearable, so enablement is the write path and the press must reach the base.
        var fake = new FakeWriteNativeMoza();
        var vm = new MainViewModel(new HarnessHost(), fake);
        var sandbox = WeaponsSandbox();
        PrepareStartableVm(vm, new WeaponsConfig(
            Enabled: true,
            TapLog: Path.Combine(sandbox, "tap.log"),
            JournalDir: Path.Combine(sandbox, "journal"),
            CueMap: Path.Combine(sandbox, "missing-cue-map.json")));

        var cfgDir = NewTempDir();
        try
        {
            Assert.True(vm.Start(Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.NotNull(vm.LiveWeaponsRuntime);
            Assert.True(vm.LiveWeaponsRuntime!.Inert, "the fixture must leave the runtime inert");
            Assert.True(vm.StopAllForcesEnabled);

            fake.SentCommandIds.Clear();
            fake.SentCommands.Clear();

            vm.StopAllForces();

            Assert.Contains("FfbControl(StopAll) sent", vm.StatusBarText);
            Assert.Contains(fake.SentCommands, c => IsStopAllControl(c.CommandId, c.Args));
            Assert.Equal(1, vm.LiveWeaponsRuntime!.Diagnostics().StopAll!.PressCount);
        }
        finally
        {
            vm.Stop();
            TryDelete(cfgDir);
        }
    }

    [Fact]
    public void Press_With_A_Live_Runtime_Releases_And_Reports_What_Happened()
    {
        var vm = new MainViewModel(new HarnessHost());
        var sandbox = WeaponsSandbox();
        vm.Config.Weapons = new WeaponsConfig(
            Enabled: true,
            TapLog: Path.Combine(sandbox, "tap.log"),
            JournalDir: Path.Combine(sandbox, "journal"),
            CueMap: Path.Combine(sandbox, "cue-map.json"));
        vm.StartWeaponsRuntime();

        try
        {
            Assert.NotNull(vm.LiveWeaponsRuntime);
            // No write path here: the control is honestly disabled, but the press still releases.
            Assert.False(vm.StopAllForcesEnabled);

            vm.StopAllForces();

            // No MOZA adapter is attached in this headless run, so the honest report is
            // "released 0 voice(s) ... FfbControl(StopAll) NOT sent".
            Assert.Contains("Stop all forces", vm.StatusBarText);
            Assert.Contains("NOT sent", vm.StatusBarText);
            Assert.Equal(1, vm.LiveWeaponsRuntime!.Diagnostics().StopAll!.PressCount);
            Assert.Contains("pressed 1x", vm.StopAllReadoutText);
        }
        finally
        {
            vm.LiveWeaponsRuntime?.Stop();
        }
    }

    // ---- end-to-end: the press really reaches the base through the bridge's write path -------

    [Fact]
    public void Press_With_The_Bridge_Write_Path_Sends_FfbControl_StopAll_On_The_Base()
    {
        var fake = new FakeWriteNativeMoza();
        var host = new HarnessHost();
        var vm = new MainViewModel(host, fake);
        var sandbox = WeaponsSandbox();
        PrepareStartableVm(vm, new WeaponsConfig(
            Enabled: true,
            TapLog: Path.Combine(sandbox, "tap.log"),
            JournalDir: Path.Combine(sandbox, "journal"),
            CueMap: Path.Combine(sandbox, "cue-map.json")));

        var cfgDir = NewTempDir();
        try
        {
            Assert.True(vm.Start(Path.Combine(cfgDir, "config.json")), vm.ErrorMessage);
            Assert.True(vm.StopAllForcesEnabled, "the write path must be live after Start");

            // Ignore the write path's own startup traffic (Reset/Start control ops).
            fake.SentCommandIds.Clear();
            fake.SentCommands.Clear();

            vm.StopAllForces();

            // The id alone (610) is shared by every control op — assert the ARGUMENT is StopAll(3).
            Assert.Contains(fake.SentCommands, c => IsStopAllControl(c.CommandId, c.Args));
            Assert.Contains("FfbControl(StopAll) sent", vm.StatusBarText);
            Assert.Equal(1, vm.LiveWeaponsRuntime!.Diagnostics().StopAll!.PressCount);
            Assert.True(vm.LiveWeaponsRuntime!.Diagnostics().StopAll!.LastControlSent);
        }
        finally
        {
            vm.Stop();
            TryDelete(cfgDir);
        }
    }

    /// <summary>
    /// W18 review round 1: is this recorded native send the STOP-ALL control — command 610 with
    /// exactly one argument equal to <see cref="EdMoza.Sdk.Models.FfbControlCode.StopAll"/> (3)?
    /// Asserting the id alone would also accept StopCalculation(0) / ResetFreeAll(2).
    /// </summary>
    private static bool IsStopAllControl(int commandId, IReadOnlyList<EdMoza.Sdk.Models.FfbArgument> args)
        => commandId == EdMoza.Sdk.Models.FfbCommandIds.Control
           && args.Count == 1
           && args[0].Value == EdMoza.Sdk.Models.FfbControlCode.StopAll;

    private static void PrepareStartableVm(MainViewModel vm, WeaponsConfig? weapons)
    {
        vm.Config.TelemetryDir = Path.GetTempPath();
        vm.Config.Logging = new LoggingConfig(
            Path.Combine(Path.GetTempPath(), "edmoza-stopall-" + Guid.NewGuid().ToString("N") + ".log"),
            "info", 1048576, 3);
        vm.Config.Weapons = weapons!;   // null = weapons disabled (the normal no-runtime case)
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-stopall-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { }
    }

    // ---- the always-visible toolbar control (rendered, not just bound) ----------------------

    [AvaloniaFact]
    public async Task MainWindow_Toolbar_Has_An_Always_Visible_StopAllForces_Button()
    {
        var vm = new MainViewModel(new HarnessHost());
        var window = await HeadlessUiHarness.MountMainWindowAsync(vm);

        var button = HeadlessUiHarness.FindByName<Button>(window, "StopAllForcesButtonGlobal");
        Assert.NotNull(button);
        Assert.True(button!.IsVisible);
        Assert.Contains("Stop All Forces", button.Content?.ToString());

        // No weapons runtime in a default config: the control is visible but disabled, so it can
        // never look like it did something it did not.
        Assert.False(button.IsEnabled);

        // The click path is safe even so.
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("not running", vm.StatusBarText, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Diagnostics_Weapons_Block_Renders_The_StopAll_Readout()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(), ReportWithStopAll(
            new StopAllReadout(1, DateTime.UtcNow, 2, LastControlSent: true)));
        var view = new DiagnosticsView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 900, Content = view };
        await HeadlessUiHarness.ShowAndSettleAsync(window);

        var readout = HeadlessUiHarness.FindByName<TextBlock>(view, "WeaponsStopAllText");
        Assert.NotNull(readout);
        Assert.Contains("FfbControl(StopAll) sent", readout!.Text);

        var button = HeadlessUiHarness.FindByName<Button>(view, "StopAllForcesButton");
        Assert.NotNull(button);
        Assert.Contains("STOP ALL FORCES", button!.Content?.ToString());
    }
}
