// DIAG decoupling (t_277c3858): the Live Log must stay HARD-DECOUPLED from the
// FFB ingest channel. Ingest is event-driven (FileSystemWatcher, sub-poll) and
// fast; the UI renders on its OWN independent drain cadence (the Diagnostics
// tab DispatcherTimer calls RefreshDiagnostics). This test fires a burst of
// journal events through the REAL LiveBridge reactor and proves ONE independent
// UI drain surfaces the whole burst accurately — every event, in ingest order —
// even though the event-driven ingest ran far ahead of the UI. Accuracy must
// not depend on the UI draining exactly-in-step with the engine.

using System.IO;
using System.Threading;
using EdMoza.AvaloniaUI;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class LiveLogDecouplingTests
{
    private static void AppendJournal(string dir, string line)
    {
        var p = Path.Combine(dir, "Journal.2026-09-27T120000.01.log");
        using var sw = File.AppendText(p);
        sw.Write(line);
        sw.Flush();
    }

    [Fact]
    public void One_Independent_UI_Drain_Renders_The_Whole_Event_Burst_In_Order()
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-decoup-" + DateTime.UtcNow.Ticks);
        Directory.CreateDirectory(dir);
        try
        {
            // Default editor config (effects enabled) + a real telemetry dir and a
            // real log file path so ConfigureViewModel.Save() validation passes and
            // HarnessHost.StartLive binds the event-driven LiveBridge to this dir.
            var host = new HarnessHost();
            var vm = new MainViewModel(host);
            vm.Config.TelemetryDir = dir;
            vm.Config.Logging = new LoggingConfig(Path.Combine(dir, "bridge.log"), "info", 1048576, 3);
            // Scope Start()'s config.json write to THIS temp dir (the default resolves
            // to the writable test CWD and would otherwise leak a config.json that the
            // unrelated ConfigPaths/profile tests then read). Cleaned up below.
            ConfigPaths.OverrideForTest(writableProbe: _ => true, userRoot: dir, cwd: dir);
            Assert.True(vm.Start(),
                "Start must bind the live bridge to the temp telemetry dir and validate the editor config");

            // Burst of distinct journal events E0..E{N-1}, appended rapidly.
            int n = 15;
            for (int i = 0; i < n; i++)
                AppendJournal(dir, "{\"event\":\"E" + i + "\"}\n");

            // The event-driven reactor absorbs the whole burst quickly (and the
            // fixed 0.2s fallback poll is a second net), so the engine has ingested
            // all of it before the UI drains even once.
            WaitFor(() => host.Engine.TotalCauses >= n, 5.0, "the engine to ingest all journal events");

            // The UI drains LATER, on its own cadence, exactly once. It must
            // surface the full ingested burst with no drops and no reordering.
            vm.RefreshDiagnostics();

            for (int i = 0; i < n; i++)
            {
                Assert.True(vm.LogEntries.Any(e => e.Contains("evt: E" + i + " ")),
                    "event E" + i + " must be rendered by a single independent UI drain");
            }

            // Ordering: the rendered cause lines, in render order, must read
            // E0, E1, ..., E{N-1}. (Trailing space after the index disambiguates
            // E1 from E10; parse leading digits after the "evt: E" marker.)
            var seen = new List<int>();
            foreach (var line in vm.LogEntries)
            {
                const string marker = "evt: E";
                int k = line.IndexOf(marker);
                if (k < 0) continue;
                var rest = line.Substring(k + marker.Length);
                int sp = rest.IndexOf(' ');
                var num = rest.Substring(0, sp < 0 ? rest.Length : sp);
                try { seen.Add(int.Parse(num)); } catch (Exception) { /* not an event index */ }
            }
            Assert.True(seen.Count == n,
                "the drain must surface exactly the shipped events, no extras");
            for (int i = 0; i < n; i++)
                Assert.True(seen[i] == i, "events must render in ingest order E0..E{N-1}");

            vm.Stop();
        }
        finally
        {
            ConfigPaths.ResetOverrides();
            try { Directory.Delete(dir, recursive: true); } catch (Exception) { /* already gone */ }
        }
    }

    private static void WaitFor(Func<bool> ok, double timeoutSec, string what)
    {
        double deadline = DateTime.UtcNow.Ticks / 10_000_000.0 + timeoutSec;
        while (!ok())
        {
            if (DateTime.UtcNow.Ticks / 10_000_000.0 > deadline)
                throw new TimeoutException("timed out waiting for " + what);
            Thread.Sleep(10);
        }
    }
}