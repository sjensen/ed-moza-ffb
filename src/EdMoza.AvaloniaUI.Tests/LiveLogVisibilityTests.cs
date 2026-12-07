// DIAG live-log visibility: the Live Log must render BOTH the cause/action-
// candidate records (the events a user could bind) and the fired signal records,
// with scannable prefixes ("evt:" for causes, "\u2192" for fires), plus a filter
// toggle (All / Events only / Fires only) and full-backlog drain. The error
// banner fix (HasError) is folded into the same diagnostics UI pass.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;

namespace EdMoza.AvaloniaUI.Tests;

public class LiveLogVisibilityTests
{
    private static MainViewModel FreshVm()
    {
        var host = new HarnessHost();
        host.Log.AddCause("FSDJump", "journal event");
        host.Log.AddSignal(new Signal(1.0, "block", "FSDJump", "sine", 0.5, 300, "x", 3, 605, "journal", "FSDJump", 2.5));
        return new MainViewModel(host);
    }

    [Fact]
    public void Cause_Line_Is_Rendered_With_Evt_Prefix()
    {
        var vm = FreshVm();
        vm.RefreshDiagnostics();
        Assert.True(vm.LogEntries.Any(e => e.Contains("evt:")),
            "cause/action-candidate lines must be rendered with an 'evt:' prefix");
    }

    [Fact]
    public void Fired_Signal_Line_Is_Rendered_With_Arrow_Prefix()
    {
        var vm = FreshVm();
        vm.RefreshDiagnostics();
        Assert.True(vm.LogEntries.Any(e => e.Contains("\u2192")),
            "fired signal lines must be rendered so they are scannable from causes");
    }

    [Fact]
    public void All_Shows_Both_Causes_And_Fires()
    {
        var vm = FreshVm();
        vm.RefreshDiagnostics();
        Assert.True(vm.LogEntries.Any(e => e.Contains("evt:")), "cause must show in All mode");
        Assert.True(vm.LogEntries.Any(e => e.Contains("\u2192")), "fire must show in All mode");
    }

    [Fact]
    public void EventsOnly_Hides_Fires_But_Shows_Causes()
    {
        var vm = FreshVm();
        vm.LogFilterIndex = 1; // Events only
        vm.RefreshDiagnostics();
        Assert.True(vm.LogEntries.Any(e => e.Contains("evt:")), "cause must show in Events-only mode");
        Assert.False(vm.LogEntries.Any(e => e.Contains("\u2192")), "fires must be hidden in Events-only mode");
    }

    [Fact]
    public void FiresOnly_Shows_Fires_But_Hides_Causes()
    {
        var vm = FreshVm();
        vm.LogFilterIndex = 2; // Fires only
        vm.RefreshDiagnostics();
        Assert.True(vm.LogEntries.Any(e => e.Contains("\u2192")), "fire must show in Fires-only mode");
        Assert.False(vm.LogEntries.Any(e => e.Contains("evt:")), "causes must be hidden in Fires-only mode");
    }

    [Fact]
    public void Filter_Change_Rerenders_Active_Lines()
    {
        var vm = FreshVm();
        vm.RefreshDiagnostics();
        Assert.Contains(vm.LogEntries, e => e.Contains("evt:"));
        Assert.Contains(vm.LogEntries, e => e.Contains("\u2192"));

        vm.LogFilterIndex = 2; // -> Fires only
        Assert.False(vm.LogEntries.Any(e => e.Contains("evt:")), "cause must disappear after switching to Fires");
        Assert.Contains(vm.LogEntries, e => e.Contains("\u2192"));

        vm.LogFilterIndex = 1; // -> Events only
        Assert.True(vm.LogEntries.Any(e => e.Contains("evt:")), "cause must reappear after switching to Events");
        Assert.False(vm.LogEntries.Any(e => e.Contains("\u2192")), "fire must disappear after switching to Events");
    }

    [Fact]
    public void ClearLog_Vanishes_Seeded_Lines_And_Adds_Note()
    {
        var vm = FreshVm();
        vm.RefreshDiagnostics();
        var had = vm.LogEntries.Count;
        Assert.True(had >= 2, "seed expected at least a cause and a signal");
        vm.ClearLog();
        Assert.Single(vm.LogEntries);
        Assert.True(vm.LogEntries[0].Contains("cleared"), "ClearLog should report the clear");
    }

    [Fact]
    public void Ui_Lines_Survive_Filter_Toggle()
    {
        var vm = new MainViewModel(new HarnessHost());
        vm.EmitLogLine("engine started manually");
        vm.LogFilterIndex = 2; // Fires only — ui lines are not log records and must stay
        Assert.True(vm.LogEntries.Any(e => e.Contains("engine started manually")),
            "non-log UI lines must survive a filter toggle");
    }

    [Fact]
    public void Whole_Backlog_Is_Drained_Into_The_View()
    {
        var host = new HarnessHost();
        for (int i = 0; i < 8; i++)
            host.Log.AddCause($"Evt{i}", "journal event");
        var vm = new MainViewModel(host);
        vm.RefreshDiagnostics();
        Assert.True(vm.LogEntries.Count >= 8, "the full drained backlog must be surfaced, not sliced");
        for (int i = 0; i < 8; i++)
            Assert.True(vm.LogEntries.Any(e => e.Contains($"Evt{i}")), $"drained record {i} missing from the view");
    }

    [Fact]
    public void Log_Keeps_Surfacing_New_Events_After_Backlog_Crosses_Capacity()
    {
        // The live-log freeze regression: once the EventLog sliding window is
        // full, a drain cursor that indexed by the retained record Count would
        // never see new records again. It must keep advancing past capacity.
        var host = new HarnessHost(log: new EventLog(64));
        for (int i = 0; i < 64; i++)
            host.Log.AddCause($"Evt{i}", "journal event");
        var vm = new MainViewModel(host);
        vm.RefreshDiagnostics();
        Assert.True(vm.LogEntries.Any(e => e.Contains("Evt63")),
            "the full pre-capacity backlog must drain");

        for (int i = 64; i < 69; i++)
            host.Log.AddCause($"Evt{i}", "journal event");
        vm.RefreshDiagnostics();
        for (int i = 64; i < 69; i++)
            Assert.True(vm.LogEntries.Any(e => e.Contains($"Evt{i}")),
                $"new event Evt{i} after the window crossed capacity must still surface (live-log freeze)");
    }

    [Fact]
    public void Display_Cache_Is_Bounded_To_The_EventLog_Window()
    {
        // A firehose run must not grow VM memory without bound: the rendered live
        // log trims to the same sliding window as the harness EventLog.
        var host = new HarnessHost(log: new EventLog(64));
        var vm = new MainViewModel(host);
        for (int batch = 0; batch < 4; batch++)
        {
            for (int i = 0; i < 40; i++)
                host.Log.AddCause($"B{batch}E{i}", "journal event");
            vm.RefreshDiagnostics();
        }
        Assert.True(vm.LogEntries.Count <= 64,
            $"the rendered live log must not exceed the EventLog window, got {vm.LogEntries.Count}");
    }
}

public class MainViewModelErrorBannerTests
{
    [Fact]
    public void HasError_Is_False_When_No_Error_Message()
    {
        var vm = new MainViewModel(new HarnessHost());
        Assert.False(vm.HasError, "banner must be hidden when ErrorMessage is empty");
    }

    [Fact]
    public void HasError_Is_True_When_Error_Message_Set()
    {
        var vm = new MainViewModel(new HarnessHost());
        vm.ErrorMessage = "boom";
        Assert.True(vm.HasError, "banner must show when an error is present");
        vm.ErrorMessage = "";
        Assert.False(vm.HasError, "banner must hide once the error clears");
    }

    [Fact]
    public void Setting_Error_Message_Notifies_HasError_Change()
    {
        var vm = new MainViewModel(new HarnessHost());
        var fired = new List<string>();
        vm.PropertyChanged += (s, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName)) return;
            fired.Add(e.PropertyName);
        };
        fired.Clear();
        vm.ErrorMessage = "boom";
        Assert.True(fired.Contains("HasError"), "setting ErrorMessage must notify HasError so the binding refreshes");
    }
}