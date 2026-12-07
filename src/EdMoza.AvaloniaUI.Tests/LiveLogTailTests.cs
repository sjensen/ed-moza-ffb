// DIAG live-log tailing (auto-scroll): a live log is useless if it pins at the
// TOP and new events sit out of view. The fix is two pieces:
//   1. FollowLiveLog — the user-facing "Follow" toggle, DEFAULTED ON, owned by
//      the view model so it is testable without launching the GUI.
//   2. LogTailRevision — a monotonic "content just changed" signal, bumped (and
//      change-notified) every time a line is appended to the RENDERED log. The
//      Diagnostics view polls it and pins the ScrollViewer to the bottom while
//      FollowLiveLog is on and the user is at the bottom.
// These tests lock in the view-model contract the tailing relies on.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;

namespace EdMoza.AvaloniaUI.Tests;

public class LiveLogTailTests
{
    [Fact]
    public void FollowLiveLog_Defaults_To_On()
    {
        var vm = new MainViewModel(new HarnessHost());
        Assert.True(vm.FollowLiveLog,
            "a live log must tail by default (follow ON) or new events stay out of view");
    }

    [Fact]
    public void FollowLiveLog_Toggle_Can_Be_Turned_Off()
    {
        var vm = new MainViewModel(new HarnessHost());
        vm.FollowLiveLog = false;
        Assert.False(vm.FollowLiveLog, "the user must be able to disable tailing");
    }

    [Fact]
    public void Setting_FollowLiveLog_Notifies_Change()
    {
        var vm = new MainViewModel(new HarnessHost());
        var fired = new List<string>();
        vm.PropertyChanged += (s, e) =>
        {
            if (!string.IsNullOrEmpty(e.PropertyName)) fired.Add(e.PropertyName);
        };
        fired.Clear();
        vm.FollowLiveLog = true; // no-op when already true
        Assert.False(fired.Contains("FollowLiveLog"), "no-op must not notify");

        fired.Clear();
        vm.FollowLiveLog = false;
        Assert.True(fired.Contains("FollowLiveLog"),
            "turning follow off must notify so the view/toggle can react");
    }

    [Fact]
    public void Emitting_A_Visible_Line_Bumps_LogTailRevision()
    {
        var vm = new MainViewModel(new HarnessHost());
        var rev0 = vm.LogTailRevision;
        vm.EmitLogLine("engine started manually");
        Assert.True(vm.LogTailRevision > rev0,
            "a new rendered line must advance the tail revision so the view knows to pin");
    }

    [Fact]
    public void LogTailRevision_Advances_With_Each_Visible_Line()
    {
        var vm = new MainViewModel(new HarnessHost());
        Assert.Equal(0, vm.LogTailRevision);
        vm.EmitLogLine("one");
        vm.EmitLogLine("two");
        vm.EmitLogLine("three");
        Assert.True(vm.LogTailRevision == 3,
            "each appended rendered line must be one revision step (monotonic)");
    }

    [Fact]
    public void Filter_Hidden_Line_Does_Not_Bump_Revision()
    {
        var host = new HarnessHost();
        host.Log.AddCause("FSDJump", "journal event");
        host.Log.AddSignal(new Signal(1.0, "block", "FSDJump", "sine", 0.5, 300, "x", 3, 605, "journal", "FSDJump", 2.5));
        var vm = new MainViewModel(host);
        vm.RefreshDiagnostics(); // seed a cause + signal so the filter has content
        var rev = vm.LogTailRevision;
        Assert.True(rev >= 2, "expected both seeded lines to render");

        vm.LogFilterIndex = 2; // Fires only — hides the cause
        var revAfterFilter = vm.LogTailRevision;
        Assert.True(revAfterFilter > rev, "a filter re-render is a visible change (re-pin)");

        // A cause line appended while the filter hides causes must not advance
        // the revision: nothing was added to the rendered list.
        var revBeforeHidden = vm.LogTailRevision;
        host.Log.AddCause("HiddenCause", "journal event");
        vm.RefreshDiagnostics();
        Assert.True(revBeforeHidden == vm.LogTailRevision,
            "a line filtered out of the rendered log is not a visible change");
    }

    [Fact]
    public void Clearing_The_Log_Advances_Revision()
    {
        var vm = new MainViewModel(new HarnessHost());
        vm.EmitLogLine("pre-clear");
        var revBefore = vm.LogTailRevision;
        vm.ClearLog(); // clears + appends the 'cleared...' marker line
        Assert.True(vm.LogTailRevision > revBefore,
            "clearing + the marker line are visible changes to the rendered log");
    }

    [Fact]
    public void Appending_Notifies_LogTailRevision_Change()
    {
        var vm = new MainViewModel(new HarnessHost());
        var fired = new List<string>();
        vm.PropertyChanged += (s, e) =>
        {
            if (!string.IsNullOrEmpty(e.PropertyName)) fired.Add(e.PropertyName);
        };
        fired.Clear();
        vm.EmitLogLine("stream event");
        Assert.True(fired.Contains("LogTailRevision"),
            "the tail revision must notify on append — the signal the view reacts to");
    }

    [Fact]
    public void Backlog_Drain_Surfaces_Tail_Revision_For_Streaming_Feed()
    {
        // Live streaming feed: the harness log receives new records, RefreshDiagnostics
        // drains them, and each new rendered line advances the tail revision so the
        // view stays pinned to the newest entry.
        var harness = new HarnessHost();
        harness.Log.AddCause("FSDJump", "journal event");
        var vm = new MainViewModel(harness);
        vm.RefreshDiagnostics();
        var revBefore = vm.LogTailRevision;

        harness.Log.AddSignal(new Signal(1.0, "block", "FSDJump", "sine", 0.5, 300, "x", 3, 605, "journal", "FSDJump", 2.5));
        vm.RefreshDiagnostics();
        Assert.True(vm.LogTailRevision > revBefore,
            "a streamed record draining into the rendered log must advance the tail revision");

        // The newest entry is the last rendered line (the view pins to the bottom).
        Assert.True(vm.LogEntries[vm.LogEntries.Count - 1].Contains("\u2192"),
            "the newest streamed line must be the last rendered entry so tailing shows it");
    }
}