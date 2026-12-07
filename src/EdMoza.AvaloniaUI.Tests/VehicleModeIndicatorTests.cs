// t_5122906f (Ship/SRV MODE INDICATOR, Diagnostics):
//  - The Diagnostics pane surfaces which vehicle the live reader is bound to
//    (SHIP vs SRV) via VehicleModeReadout, fed from the SAME VehicleMode that
//    drives MemoryMotionSource chain selection (MemorySample.Mode ==
//    MemoryMotionSource._mode == VehicleModeTracker.Current). Single source of
//    truth — no separate copy that could disagree with the reader.
//  - The indicator stays SRV the entire time the operator is in an SRV, even
//    when their ship is DISMISSED and a ship-class Liftoff/Touchdown is emitted
//    while they remain in the SRV (chief 2026-09-28 empirical evidence). Only
//    explicit journal vehicle evidence (LaunchSRV->SRV; Docked/LoadGame/
//    Loadout/StartUp->Ship) flips it.

using System;
using System.IO;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Models;
using EdMoza.Memory.Models;
using EdMoza.Memory.Offsets;

namespace EdMoza.AvaloniaUI.Tests;

public class VehicleModeIndicatorTests
{
    private static HarnessSnapshot Snap(EdMoza.Harness.Host.MemoryStatus? memory,
        bool running = false)
        => new HarnessSnapshot(
            Running: running,
            Mode: running ? "live" : "idle",
            TelemetryDir: null,
            TotalCauses: 0,
            TotalSignals: 0,
            DroppedNoEffect: 0,
            Latency: new LatencySummary(0, null, null, null, null, null),
            LiveLatencyMs: 0.0,
            Log: new List<LogRecord>(),
            Memory: memory);

    private static EdMoza.Memory.Models.MemorySample SampleWith(
        EdMoza.Memory.Models.VehicleMode mode, double speed = 85.0)
        => new EdMoza.Memory.Models.MemorySample(0.0, mode,
            speed, 0.05, -0.02, 0.01, 1.5, -3.2, 12.4);

    private static EdMoza.Harness.Host.MemoryStatus StatusWith(
        EdMoza.Memory.Models.MemorySample? sample)
        => sample is null
            ? new EdMoza.Harness.Host.MemoryStatus(true, "on", "live", 3, 4242,
                null, null, null, null)
            : new EdMoza.Harness.Host.MemoryStatus(true, "on", "live", 3, 4242,
                null, null, null, sample);

    // --- SHIP default ------------------------------------------------

    [Fact]
    public void Default_Display_Is_Ship_When_No_Sample_Yet()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(StatusWith(null)));
        Assert.False(vm.HasLiveValues);
        // Ship is the honest default: the tracker starts at Ship and the reader
        // binds Ship until explicit SRV evidence (PRD conservative default).
        Assert.Equal("SHIP", vm.VehicleModeReadout);
    }

    [Fact]
    public void Ship_Sample_Reads_SHIP()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(StatusWith(SampleWith(EdMoza.Memory.Models.VehicleMode.Ship))));
        Assert.Equal("SHIP", vm.VehicleModeReadout);
    }

    // --- SRV ----------------------------------------------------------

    [Fact]
    public void Srv_Sample_Reads_SRV()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(StatusWith(SampleWith(EdMoza.Memory.Models.VehicleMode.Srv))));
        Assert.Equal("SRV", vm.VehicleModeReadout);
    }

    // --- Docked-null honesty: mode survives the AtRest null --------------

    [Fact]
    public void DockedNull_Still_Reports_The_Bound_Vehicle()
    {
        // t_f8ea1ddd: the AtRest gate nulls OUTPUT to 0 but the sample KEEPS its
        // Mode (MemorySample.Nulled preserves Mode). The indicator must still show
        // the correct bound vehicle, not flicker to a wrong default.
        var sample = SampleWith(EdMoza.Memory.Models.VehicleMode.Srv, 0.0).Nulled();
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(StatusWith(sample)));
        Assert.Equal("SRV", vm.VehicleModeReadout);
    }

    // --- Reset clears back to the Ship default ---------------------------

    [Fact]
    public void Reset_Returns_To_Ship_Default()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(StatusWith(SampleWith(EdMoza.Memory.Models.VehicleMode.Srv))));
        Assert.Equal("SRV", vm.VehicleModeReadout);
        vm.Reset();
        Assert.Equal("SHIP", vm.VehicleModeReadout);
    }

    // --- Live update on vehicle change (single source of truth) -----------

    [Fact]
    public void Mode_Updates_Live_With_The_Journal_Binding()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(StatusWith(SampleWith(EdMoza.Memory.Models.VehicleMode.Ship))));
        Assert.Equal("SHIP", vm.VehicleModeReadout);
        // LaunchSRV -> reader binds SRV -> the live sample now carries Srv.
        vm.UpdateFrom(Snap(StatusWith(SampleWith(EdMoza.Memory.Models.VehicleMode.Srv))));
        Assert.Equal("SRV", vm.VehicleModeReadout);
        // DockSRV / reboard -> back to Ship.
        vm.UpdateFrom(Snap(StatusWith(SampleWith(EdMoza.Memory.Models.VehicleMode.Ship))));
        Assert.Equal("SHIP", vm.VehicleModeReadout);
    }

    // --- t_1a72c0e9 regression: the MODE indicator's VIEW binding is orphaned -----
    //
    // The Diagnostics pane's "Mode" TextBlock binds {Binding VehicleModeReadout}
    // to the WINDOW's data context (MainViewModel), because the DiagnosticsView is
    // hosted inside MainWindow with DataContext = MainViewModel. That property is a
    // get-only passthrough to DiagnosticsViewModel's single mode value. The single
    // source is correct (it flips to SRV), but Avalonia only re-reads a binding when
    // the DATA-CONTEXT object raises PropertyChanged for that property name. So
    // MainViewModel.RefreshDiagnostics() MUST raise PropertyChanged("VehicleModeReadout")
    // (the same name the XAML binds), or the on-screen indicator freezes at its initial
    // "SHIP" default even while the reader is provably on SRV chains. The tests above
    // only assert against DiagnosticsViewModel directly, so they all pass while the
    // real binding stays orphaned — this test drives the full MainViewModel path.

    [Fact]
    public void Refresh_Diagnostics_Raises_PropertyChanged_For_VehicleModeReadout()
    {
        var sample = new MemorySample(0.0, VehicleMode.Srv, 90.0, 0.2, -0.1, 0.05,
            2.0, -4.0, 8.0);
        var host = new HarnessHost(memorySourceOverride: new ConstantSrvSource(sample));
        var vm = new MainViewModel(host);
        try
        {
            Assert.Null(host.StartLive(LiveValuesCfg()));
            WaitForSrvSample(host);

            // Start()'s initial refresh ran on the no-sample default, so the passthrough
            // is still "SHIP" here. Now surface the real SRV sample through the exact
            // method the UI refresh tick calls and capture the change notifications it
            // fires against the DATA CONTEXT the banner binds to.
            var fired = new List<string?>();
            // Avalonia's observable property uses += / -=, not .Subscribe.
            vm.PropertyChanged += (_, e) => fired.Add(e.PropertyName);
            vm.RefreshDiagnostics();

            // The single-source value must reach the passthrough...
            Assert.Equal("SRV", vm.VehicleModeReadout);
            // ...AND the binding must be told it changed, or the view never re-renders.
            // Literal string: this is the exact property name DiagnosticsView.axaml binds.
            Assert.Contains("VehicleModeReadout", fired);
        }
        finally { host.Stop(); }
    }

    /// <summary>A memory source that always returns the same sample — keeps the
    /// harness bridge loop live so RefreshDiagnostics observes the SRV mode.</summary>
    private sealed class ConstantSrvSource : MemorySampleSource
    {
        private readonly MemorySample _sample;
        public ConstantSrvSource(MemorySample sample) => _sample = sample;
        public MemorySample? Sample(double nowSec) => _sample;
    }

    private static EngineRuntimeConfig LiveValuesCfg()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-mode-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var mem = new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml",
            OffsetDataCatalog.BundledGameVersion(), 30,
            new EdMoza.Harness.Engine.MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120));
        return new EngineRuntimeConfig(dir, 1.0, new EffectSpec[0], mem);
    }

    private static void WaitForSrvSample(HarnessHost host, int timeoutMs = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var s = host.MemoryStatus.LiveSample;
            if (s is not null && s.Mode == VehicleMode.Srv) return;
            Thread.Sleep(10);
        }
        throw new Xunit.Sdk.XunitException(
            "SRV sample never surfaced from the harness memory bridge in the test window");
    }
}