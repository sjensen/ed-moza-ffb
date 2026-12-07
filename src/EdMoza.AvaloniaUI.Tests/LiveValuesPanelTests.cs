// t_6c6bb70a (Live Values panel + verbose-log demotion, UI seam):
//  - DiagnosticsViewModel.UpdateFrom(HarnessSnapshot) routes the CURRENT values the
//    engine reads into an always-on "Live Values" panel (Yaw/Pitch/Roll/Surge/Sway/
//    Heave/Speed), fed from the memory bridge's last sample.
//  - The verbose per-field/sample log lines are debug-level and therefore hidden from
//    the Live Log by default, while actionable cause/signal lines stay surfaced.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;
using EdMoza.Memory.Models;

namespace EdMoza.AvaloniaUI.Tests;

public class LiveValuesPanelTests
{
    private static HarnessSnapshot Snap(EdMoza.Harness.Host.MemoryStatus? memory, bool running = false)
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

    private static EdMoza.Harness.Host.MemoryStatus LiveStatus()
        => new EdMoza.Harness.Host.MemoryStatus(true, "on", "live", 3, 4242,
            null, null, null,
            new EdMoza.Memory.Models.MemorySample(0.0, EdMoza.Memory.Models.VehicleMode.Ship,
                85.0, 0.05, -0.02, 0.01, 1.5, -3.2, 12.4));

    [Fact]
    public void LiveValues_Are_Routed_From_The_Snapshot_Sample()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(LiveStatus()));
        Assert.True(vm.HasLiveValues);
        var text = vm.LiveValuesReadout;
        Assert.Contains("Yaw", text);
        Assert.Contains("12.4", text);
        Assert.Contains("Pitch", text);
        Assert.Contains("-3.2", text);
        Assert.Contains("Roll", text);
        Assert.Contains("Surge", text);
        Assert.Contains("Sway", text);
        Assert.Contains("Heave", text);
        Assert.Contains("Speed", text);
        Assert.Contains("85.0", text);
    }

    [Fact]
    public void LiveValues_Show_Placeholder_When_No_Sample_Yet()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "no-process", "none", 0)));
        Assert.False(vm.HasLiveValues);
        Assert.Contains("no live sample", vm.LiveValuesReadout);
    }

    [Fact]
    public void LiveValues_Reset_To_Placeholder()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(LiveStatus()));
        Assert.True(vm.HasLiveValues);
        vm.Reset();
        Assert.False(vm.HasLiveValues);
        Assert.Contains("no live sample", vm.LiveValuesReadout);
    }
}

public class LiveLogDebugFilterTests
{
    [Fact]
    public void Debug_Log_Lines_Are_Hidden_From_The_Live_Log_By_Default()
    {
        var host = new HarnessHost();
        host.Log.AddCause("FSDJump", "journal event");
        host.Log.LogLine("field Surge chain=[0x1000,0x4] addr=0x1F408 raw=NaN gate=reject bound=±30G refresh=not",
            source: "mem", level: "debug");
        host.Log.LogLine("sample surge=0.05 (below 0.15 threshold) speed=0.00",
            source: "mem", level: "debug");
        var vm = new MainViewModel(host);
        vm.RefreshDiagnostics();
        // Actionable cause/signal lines stay surfaced; verbose field/sample noise is hidden.
        Assert.True(vm.LogEntries.Any(e => e.Contains("evt:")),
            "actionable cause lines must stay visible by default");
        Assert.False(vm.LogEntries.Any(e => e.Contains("field Surge")),
            "per-field debug lines must be hidden from the Live Log by default");
        Assert.False(vm.LogEntries.Any(e => e.Contains("sample surge")),
            "sample debug lines must be hidden from the Live Log by default");
    }
}