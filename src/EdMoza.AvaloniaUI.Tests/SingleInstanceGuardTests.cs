// W12 single-instance guard (t_ea1c11b8): the operator's machine ran THREE
// EdMoza.AvaloniaUI processes at once during the 2026-12-20 live test — every
// weapon voice played three times ("not a single thump"). The app had no
// process-wide guard, so a second launch while the first was still initialising
// produced a second engine that replayed the same signals.
//
// These tests lock in the named-mutex contract:
//   - exactly ONE instance holds the guard (the rest are rejected);
//   - the second start exits 0 WITHOUT running the app callback — so it can never
//     allocate a second engine/device (the app body only runs on the first);
//   - the second launch signals the first to come to the front;
//   - the guard is fully released on dispose, so a later launch acquires again;
//   - the default name lives in the per-user-session ("Local\") namespace.

using System;
using System.Threading;
using EdMoza.AvaloniaUI;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class SingleInstanceGuardTests
{
    private static string UniqueName() => @"Local\EdMozaTest." + Guid.NewGuid().ToString("N");

    [Fact]
    public void First_Instance_Acquires_The_Guard()
    {
        using var guard = new SingleInstanceGuard(UniqueName());
        Assert.True(guard.IsFirstInstance);
    }

    [Fact]
    public void Second_Start_Path_Exits_Zero_Without_Running_The_App()
    {
        // EntryPoint is the exact seam Program.Main uses: the app body (the only
        // place an engine/device is allocated) is the callback. A second start
        // must return 0 WITHOUT invoking it.
        var name = UniqueName();
        var appRuns = 0;
        using var first = new SingleInstanceGuard(name);
        Assert.True(first.IsFirstInstance);
        Assert.Equal(7, Program.EntryPoint(first, () => { appRuns++; return 7; }));
        Assert.Equal(1, appRuns);

        // Injected reporter: the refusal surface is asserted in LaunchRefusalTests;
        // here it must simply never reach a real dialog or leave the app running.
        var shown = new System.Collections.Generic.List<string>();
        var logPath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edmoza-refusal-" + Guid.NewGuid().ToString("N") + ".log");
        using var second = new SingleInstanceGuard(name);
        Assert.False(second.IsFirstInstance, "a second launch must not hold the guard");
        Assert.Equal(0, Program.EntryPoint(second, () => { appRuns++; return 9; },
                                           new LaunchRefusalReporter(logPath, shown.Add)));
        Assert.Equal(1, appRuns);   // the second start never ran the app -> no second engine
    }

    [Fact]
    public void Second_Instance_Signals_First_To_Come_Forward()
    {
        var name = UniqueName();
        using var first = new SingleInstanceGuard(name);
        Assert.True(first.IsFirstInstance);
        using var raised = new ManualResetEventSlim();
        first.BringToFront = () => raised.Set();

        using (var second = new SingleInstanceGuard(name))
        {
            Assert.False(second.IsFirstInstance);
            second.Raise();
            Assert.True(raised.Wait(TimeSpan.FromSeconds(5)),
                "the first instance must observe the second launch's raise (bring-to-front)");
        }
    }

    [Fact]
    public void Raise_Sets_Pending_BringToFront_Even_Before_The_Window_Exists()
    {
        // The operator's failure mode is a second launch WHILE the first is still
        // initialising — the MainWindow may not exist yet when the raise lands, so
        // the guard must record a pending signal the App consumes after the window
        // is assigned (SingleInstanceGuard.ConsumePendingRaise).
        var name = UniqueName();
        using var first = new SingleInstanceGuard(name);
        Assert.True(first.IsFirstInstance);

        using (var second = new SingleInstanceGuard(name))
        {
            second.Raise();
        }
        Assert.True(SpinWait.SpinUntil(() => SingleInstanceGuard.ConsumePendingRaise(), 5000),
            "the raise must be recorded as pending so the App can bring the window forward");
        Assert.False(SingleInstanceGuard.ConsumePendingRaise(),
            "the pending raise is consumed exactly once");
    }

    [Fact]
    public void Guard_Is_Released_On_Dispose_So_A_Later_Launch_Acquires()
    {
        var name = UniqueName();
        using (var guard = new SingleInstanceGuard(name))
        {
            Assert.True(guard.IsFirstInstance);
        }
        using var again = new SingleInstanceGuard(name);
        Assert.True(again.IsFirstInstance,
            "after the owner disposes, a fresh launch must be able to acquire the guard");
    }

    [Fact]
    public void Default_Guard_Name_Is_Per_User_Session()
    {
        // "Local\" prefix = per logon session on Windows: a second console/RDP
        // session running its own copy does not fight this one.
        Assert.StartsWith(@"Local\", SingleInstanceGuard.DefaultName);
    }
}
