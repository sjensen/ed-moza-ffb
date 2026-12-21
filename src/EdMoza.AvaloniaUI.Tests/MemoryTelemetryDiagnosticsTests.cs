// M3-MEM break-out: the memory telemetry readout must surface as its OWN
// diagnostics area — state rung (off/stale/no-process/no-overlap/on-live or
// on-replay) plus source and signals count — separate from System Status.
// Pure DiagnosticsViewModel routing: the underlying MemoryStatus data is
// unchanged, only its presentation/plumbing is being broken out.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class MemoryTelemetryDiagnosticsTests
{
    private static HarnessSnapshot Snap(EdMoza.Harness.Host.MemoryStatus? memory, bool running = false)
    {
        return new HarnessSnapshot(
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
    }

    [Fact]
    public void Snapshot_With_No_Memory_Defaults_To_Off_Rung()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(null));
        Assert.Equal("off", vm.MemoryStateRung);
        Assert.Equal("none", vm.MemorySource);
        Assert.Equal(0, vm.MemorySignals);
        Assert.False(vm.MemoryEnabled);
    }

    [Fact]
    public void Stale_Rung_And_Signals_Are_Routed_From_Snapshot()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "stale", "none", 7)));
        Assert.True(vm.MemoryEnabled);
        Assert.Equal("stale", vm.MemoryStateRung);
        Assert.Equal("none", vm.MemorySource);
        Assert.Equal(7, vm.MemorySignals);
    }

    [Fact]
    public void No_Process_And_No_Overlap_Rungs_Are_Routed()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "no-process", "none", 0)));
        Assert.Equal("no-process", vm.MemoryStateRung);
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "no-overlap", "none", 0)));
        Assert.Equal("no-overlap", vm.MemoryStateRung);
    }

    [Fact]
    public void On_Live_Rung_Shows_Live_Source_And_Signals()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "on", "live", 12)));
        Assert.Equal("on-live", vm.MemoryStateRung);
        Assert.Equal("live", vm.MemorySource);
        Assert.Equal(12, vm.MemorySignals);
        Assert.True(vm.MemoryEnabled);
    }

    [Fact]
    public void Replay_Attach_Reads_As_On_Replay()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "on", "replay", 3)));
        Assert.Equal("on-replay", vm.MemoryStateRung);
        Assert.Equal("replay", vm.MemorySource);
        Assert.Equal(3, vm.MemorySignals);
    }

    [Fact]
    public void Memory_Summary_Still_Carries_Signals_Count()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "on", "live", 9)));
        Assert.Contains("signals=9", vm.MemoryStatus);
    }

    [Fact]
    public void On_Live_Detail_Surfaces_Attached_Pid_Separately_From_Signals()
    {
        // t_e64dfc4b regression: the PID must show as its own "attached pid"
        // token, never collapse back into the 'signals=N' readout.
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "on", "live", 5, 4242)));
        Assert.Equal("on-live", vm.MemoryStateRung);
        Assert.Equal(5, vm.MemorySignals);
        Assert.Contains("attached pid=4242", vm.MemoryDetail);
        Assert.Contains("signals=5", vm.MemoryStatus);
        Assert.DoesNotContain("signals=4242", vm.MemoryStatus);
    }

    [Fact]
    public void LockedStruct_LiveReadout_Is_Routed_When_MemAddress_Is_Set()
    {
        // t_e1df8409: when a specific mem address is set with a readout, the VM surfaces
        // the live per-tick candidate table + game-state and gates the pane on.
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "on", "live", 7,
            null, 0x588EEE4B00L,
            "live tracked=2 base | speed | pitch | roll | yaw\nlive 588EEE4B00 speed=739.2 ...",
            "mode=ship")));
        Assert.True(vm.HasLockedCandidates);
        Assert.Contains("588EEE4B00", vm.LockedCandidateReadout);
        Assert.Contains("speed=739.2", vm.LockedCandidateReadout);
        Assert.Equal("mode=ship", vm.LockedGameState);
    }

    [Fact]
    public void LockedStruct_Readout_Cleared_On_Reset()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(true, "on", "live", 7,
            null, 0x1000L, "live tracked=1 ...", "state=on")));
        Assert.True(vm.HasLockedCandidates);

        vm.Reset();
        Assert.False(vm.HasLockedCandidates);
        Assert.Equal("", vm.LockedCandidateReadout);
    }

    [Fact]
    public void Reset_Restores_Offline_Memory_Readout()
    {
        var vm = new DiagnosticsViewModel();
        vm.Reset();
        Assert.Equal("off", vm.MemoryStateRung);
        Assert.Equal(0, vm.MemorySignals);
        Assert.False(vm.MemoryEnabled);
    }

    [Fact]
    public void Stale_Refusal_Detail_Is_Surfaced_Not_Just_The_Rung()
    {
        // W13 rework (t_eab859f7): a refused live version must be visible to the operator —
        // the rung says "stale", and the detail says WHY (no table for this build) instead
        // of the generic "pointer set may not match".
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(
            true, "stale", "none", 0,
            LiveGameVersion: "4.6.0.1",
            TableVersion: "4.5.0.2",
            OffsetsVerdict: "stale",
            OffsetsVerified: false,
            StatusDetail: "no offset table for live 4.6.0.1 (bundled 4.5.0.2) — memory service refused; restart after updating offsets")));

        Assert.Equal("stale", vm.MemoryStateRung);
        Assert.Contains("no offset table", vm.MemoryDetail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("4.6.0.1", vm.MemoryDetail);
        Assert.DoesNotContain("may not match this game build", vm.MemoryDetail);
    }

    [Fact]
    public void Unverified_Point_Drift_Is_Surfaced_As_Unverified()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(
            true, "no-process", "none", 0,
            LiveGameVersion: "4.5.0.3",
            TableVersion: "4.5.0.2",
            OffsetsVerdict: "point-drift",
            OffsetsVerified: false,
            StatusDetail: "offsets UNVERIFIED: point drift live=4.5.0.3 table=4.5.0.2 — runtime per-field validation only")));

        Assert.Contains("unverified", vm.MemoryDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Verified_Match_Keeps_The_Plain_Detail()
    {
        var vm = new DiagnosticsViewModel();
        vm.UpdateFrom(Snap(new EdMoza.Harness.Host.MemoryStatus(
            true, "on", "live", 5, 4242,
            LiveGameVersion: "4.5.0.2",
            TableVersion: "4.5.0.2",
            OffsetsVerdict: "match",
            OffsetsVerified: true)));

        Assert.Equal("on-live", vm.MemoryStateRung);
        Assert.Contains("attached", vm.MemoryDetail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unverified", vm.MemoryDetail, StringComparison.OrdinalIgnoreCase);
    }
}

public class MainViewModelMemoryRoutingTests
{
    [Fact]
    public void MainViewModel_Routes_Memory_Readout_After_Refresh()
    {
        var vm = new MainViewModel(new HarnessHost());
        vm.RefreshDiagnostics();
        Assert.Equal("off", vm.MemoryStateRung);
        Assert.Equal(0, vm.MemorySignals);
        Assert.False(vm.MemoryEnabled);
    }
}