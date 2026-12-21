// W12 cross-process single-instance contract (t_1613ac09).
//
// The six in-process guard tests cannot detect a platform where the named Mutex
// stops excluding ACROSS PROCESSES — they would all stay green while two bridges
// ran at once (the 2026-12-20 triple-voice incident class). These tests spawn the
// EdMoza.SingleInstanceProbe console exe (a real second process using the
// production SingleInstanceGuard / Program.EntryPoint) and assert the second
// process is NOT the first instance, and that its refusal is visible + logged.
//
// Windows-only by design: on this Linux dev host a second process reports
// isFirstInstance=True for the same mutex name (verified by the QA audit on
// t_268fd010), and production ships win-x64. [WindowsFact] therefore SKIPS with
// that reason off Windows rather than reporting a green it did not verify.
//
// Evidence — the exact probe invocations these tests use, executed on a Windows
// host (win-x64, dotnet 8 runtime) on 2026-12-21, in both directions:
//   holder  -> GUARD isFirstInstance=True  name=Local\EdMozaProbeW12  (held open)
//   second  -> GUARD isFirstInstance=False name=Local\EdMozaProbeW12
//   second --entrypoint --log <tmp>
//       -> NOTICE ... already running — its window was brought to the front ...
//          ENTRYPOINT exit=0        (no "APP RAN")
//       -> log: "single-instance refusal: ... (window raise delivered; exiting 0 ...)"
//   raw Mutex holder (no watcher pipe), then --entrypoint
//       -> NOTICE ... could NOT be signalled to come forward ...
//       -> log: "... (window raise NOT delivered; exiting 0 ...)"
// This dev host has the Windows .NET runtime but no SDK, so `dotnet test` cannot
// be invoked there; the suite itself is run by the Windows CI runner, where
// [WindowsFact] executes these five tests instead of skipping them.

using System;
using System.IO;
using System.Threading;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

[Trait("Category", "CrossProcess")]
public class SingleInstanceCrossProcessTests
{
    private static string UniqueName() => @"Local\EdMozaTest." + Guid.NewGuid().ToString("N");

    private static string TempLogPath() =>
        Path.Combine(Path.GetTempPath(), "edmoza-refusal-" + Guid.NewGuid().ToString("N") + ".log");

    /// <summary>The card's required direction: THIS process holds the guard, a real
    /// second PROCESS must report IsFirstInstance=false.</summary>
    [WindowsFact]
    public void Second_Process_Does_Not_Acquire_The_Guard()
    {
        var name = UniqueName();
        using var holder = new SingleInstanceGuard(name);
        Assert.True(holder.IsFirstInstance, "this process must hold the guard first");

        var (exitCode, stdout, stderr) = CrossProcessProbe.Run("--name", name);

        Assert.True(exitCode == 0, $"probe exited {exitCode}; stdout={stdout}; stderr={stderr}");
        Assert.Contains("GUARD isFirstInstance=False", stdout);
        Assert.Contains($"name={name}", stdout);
    }

    /// <summary>The mirror direction: a real second PROCESS holds the guard, so
    /// THIS process must be refused. Also proves the probe can ACHIEVE first
    /// instance (so the test above is not passing on a probe that always says
    /// False).</summary>
    [WindowsFact]
    public void Process_Is_Refused_While_A_Second_Process_Holds_The_Guard()
    {
        var name = UniqueName();
        using var probe = CrossProcessProbe.Start("--name", name, "--hold-ms", "15000");
        try
        {
            var handshake = probe.StandardOutput.ReadLine();
            Assert.True(handshake is not null, "the probe printed no handshake line");
            Assert.Contains("GUARD isFirstInstance=True", handshake!);

            using var second = new SingleInstanceGuard(name);
            Assert.False(second.IsFirstInstance,
                "while another PROCESS holds the guard, this process must not become the first instance");
        }
        finally
        {
            try
            {
                if (!probe.WaitForExit(20000)) probe.Kill(entireProcessTree: true);
            }
            catch (Exception) { /* teardown */ }
        }
    }

    /// <summary>A refused SECOND PROCESS must show the operator notice, write the
    /// durable log line, exit 0 and never run the app — proven across a process
    /// boundary, not just in-process.</summary>
    [WindowsFact]
    public void Refused_Second_Process_Is_Visible_And_Logged()
    {
        var name = UniqueName();
        var logPath = TempLogPath();
        using var holder = new SingleInstanceGuard(name);
        Assert.True(holder.IsFirstInstance);
        using var raised = new ManualResetEventSlim();
        holder.BringToFront = () => raised.Set();

        var (exitCode, stdout, stderr) =
            CrossProcessProbe.Run("--name", name, "--entrypoint", "--log", logPath);

        Assert.True(exitCode == 0, $"refused launch must exit 0; got {exitCode}. stdout={stdout} stderr={stderr}");
        Assert.Contains("GUARD isFirstInstance=False", stdout);
        Assert.Contains("ENTRYPOINT exit=0", stdout);
        Assert.DoesNotContain("APP RAN", stdout);          // no second engine/app
        Assert.Contains("NOTICE ", stdout);
        Assert.Contains("already running", stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("brought to the front", stdout, StringComparison.OrdinalIgnoreCase);
        Assert.True(raised.Wait(5000), "the running instance must have been raised");

        Assert.True(File.Exists(logPath), $"no refusal log at {logPath}");
        var log = File.ReadAllText(logPath);
        Assert.Contains("single-instance refusal", log);
        Assert.Contains("window raise delivered", log);
    }

    /// <summary>When the running instance cannot be signalled (mutex held but no
    /// watcher pipe — an instance whose raise channel is gone), the refusal must
    /// SAY SO rather than silently claiming the window was activated.</summary>
    [WindowsFact]
    public void Undeliverable_Raise_Is_Reported_Across_Processes()
    {
        var name = UniqueName();
        var logPath = TempLogPath();
        using var rawHolder = CrossProcessProbe.Start("--name", name, "--raw-hold-ms", "20000");
        try
        {
            var handshake = rawHolder.StandardOutput.ReadLine();
            Assert.NotNull(handshake);
            Assert.Contains("RAWMUTEX createdNew=True", handshake!);

            var (exitCode, stdout, stderr) =
                CrossProcessProbe.Run("--name", name, "--entrypoint", "--log", logPath);

            Assert.True(exitCode == 0, stdout + stderr);
            Assert.Contains("GUARD isFirstInstance=False", stdout);
            Assert.Contains("could NOT be signalled", stdout, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("APP RAN", stdout);

            var log = File.ReadAllText(logPath);
            Assert.Contains("window raise NOT delivered", log);
        }
        finally
        {
            try
            {
                if (!rawHolder.WaitForExit(25000)) rawHolder.Kill(entireProcessTree: true);
            }
            catch (Exception) { /* teardown */ }
        }
    }

    /// <summary>A single abandoned process must leave no stale lock (the guard
    /// self-heals when the owner exits) — asserted ACROSS processes.</summary>
    [WindowsFact]
    public void Probe_Creates_Then_Releases_The_Guard_For_The_Next_Launch()
    {
        var name = UniqueName();

        var first = CrossProcessProbe.Run("--name", name);   // probe is first, then exits
        Assert.True(first.ExitCode == 0, first.StdOut + first.StdErr);
        Assert.Contains("GUARD isFirstInstance=True", first.StdOut);

        using var now = new SingleInstanceGuard(name);       // this process becomes first
        Assert.True(now.IsFirstInstance,
            "the probe's exit must release the guard so the next launch can acquire it");
    }
}
