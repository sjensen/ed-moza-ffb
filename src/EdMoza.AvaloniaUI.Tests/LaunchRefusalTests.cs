// W12 visible refusal (t_1613ac09). The guard refused a second launch correctly,
// but SILENTLY: no log line, no message — if the bring-to-front raise failed the
// operator just saw nothing open. These tests pin the refusal surface:
//   - a durable log line in the app log,
//   - a user-facing message that says another instance is running,
//   - an EXPLICIT "could not be signalled" message when the raise fails,
//   - exit 0 and no app/engine construction in every case.

using System;
using System.IO;
using System.Threading;
using EdMoza.AvaloniaUI;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class LaunchRefusalTests
{
    private static string UniqueName() => @"Local\EdMozaTest." + Guid.NewGuid().ToString("N");

    private static string TempLogPath() =>
        Path.Combine(Path.GetTempPath(), "edmoza-refusal-" + Guid.NewGuid().ToString("N") + ".log");

    [Fact]
    public void Message_For_A_Delivered_Raise_Says_Another_Instance_Is_Running_And_Was_Brought_Forward()
    {
        var msg = LaunchRefusalReporter.MessageFor(windowRaised: true);
        Assert.Contains("already running", msg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("brought to the front", msg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("could NOT be signalled", msg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Message_For_A_Failed_Raise_Says_Explicitly_It_Could_Not_Be_Signalled()
    {
        var msg = LaunchRefusalReporter.MessageFor(windowRaised: false);
        Assert.Contains("already running", msg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("could NOT be signalled", msg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("was brought to the front", msg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Second_Launch_Logs_And_Shows_A_Refusal_And_Still_Exits_Zero()
    {
        var name = UniqueName();
        var logPath = TempLogPath();
        var shown = new System.Collections.Generic.List<string>();
        var reporter = new LaunchRefusalReporter(logPath, shown.Add);

        var appRuns = 0;
        using var first = new SingleInstanceGuard(name);
        Assert.True(first.IsFirstInstance);
        var raised = 0;
        first.BringToFront = () => Interlocked.Exchange(ref raised, 1);

        using var second = new SingleInstanceGuard(name);
        Assert.False(second.IsFirstInstance);
        Assert.Equal(0, Program.EntryPoint(second, () => { appRuns++; return 9; }, reporter));

        // never a second engine
        Assert.Equal(0, appRuns);

        // the raise really landed on the running instance
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref raised) == 1, 5000),
            "the running instance must have been raised");

        // a user-facing message was shown, naming the situation
        Assert.Single(shown);
        Assert.Contains("already running", shown[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("brought to the front", shown[0], StringComparison.OrdinalIgnoreCase);

        // and a durable log line was written
        Assert.True(File.Exists(logPath), $"no log file at {logPath}");
        var log = File.ReadAllText(logPath);
        Assert.Contains("single-instance refusal", log);
        Assert.Contains("already running", log, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("window raise delivered", log);
        Assert.Contains("exiting 0", log);
    }

    [Fact]
    public void Refusal_With_An_Undeliverable_Raise_Reports_That_Explicitly()
    {
        // A holder that owns the mutex but serves NO pipe (a raw Mutex, e.g. an
        // instance whose watcher is gone) — the raise cannot be delivered, and the
        // operator must be told so rather than getting a silent exit.
        var name = UniqueName();
        using var rawHolder = new Mutex(true, name, out var createdNew);
        Assert.True(createdNew);

        var logPath = TempLogPath();
        var shown = new System.Collections.Generic.List<string>();
        var reporter = new LaunchRefusalReporter(logPath, shown.Add);

        using var second = new SingleInstanceGuard(name);
        Assert.False(second.IsFirstInstance);
        Assert.False(second.Raise(), "no watcher is listening, so the raise must report failure");

        var appRuns = 0;
        Assert.Equal(0, Program.EntryPoint(second, () => { appRuns++; return 9; }, reporter));
        Assert.Equal(0, appRuns);

        Assert.Single(shown);
        Assert.Contains("could NOT be signalled", shown[0], StringComparison.OrdinalIgnoreCase);

        var log = File.ReadAllText(logPath);
        Assert.Contains("window raise NOT delivered", log);
    }

    [Fact]
    public void Reporter_Never_Throws_On_An_Unwritable_Log_Path()
    {
        // A directory used as the log file: FileLogSink swallows the IO failure, so
        // a broken log path must not turn a refusal into a crash.
        var bad = Path.Combine(Path.GetTempPath(), "edmoza-refusal-dir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(bad);
        try
        {
            var shown = new System.Collections.Generic.List<string>();
            var reporter = new LaunchRefusalReporter(bad, shown.Add);
            var msg = reporter.Report(windowRaised: true);
            Assert.Equal(LaunchRefusalReporter.AlreadyRunningMessage, msg);
            Assert.Single(shown);
        }
        finally
        {
            try { Directory.Delete(bad, recursive: true); } catch (Exception) { }
        }
    }

    [Fact]
    public void Refusal_Dialog_Can_Be_Suppressed_For_Headless_Runs()
    {
        var previous = Environment.GetEnvironmentVariable(LaunchRefusalReporter.SuppressDialogEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(LaunchRefusalReporter.SuppressDialogEnvVar, "1");
            // Must return without opening a message box (which would hang CI).
            LaunchRefusalReporter.ShowUserMessage("headless suppression probe");
        }
        finally
        {
            Environment.SetEnvironmentVariable(LaunchRefusalReporter.SuppressDialogEnvVar, previous);
        }
    }
}
