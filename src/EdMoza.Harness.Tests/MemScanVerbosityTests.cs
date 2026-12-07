// memscan durable-log verbosity (t_9428733f, operator directive 2026-09-29): the
// default FileLogSink verbosity was far too high (~30K per-flight lines of the
// per-field `lifecycle mem field=... chain=... raw=...` dump). These tests pin the
// quiet default:
//   - Program.MemScanLogLevel resolves the durable bridge.log level: "info" (QUIET)
//     by default; "debug" (deep telemetry) only under --verbose / --log-level debug.
//   - The memscan per-field sink (RateLimitedFieldSink) emits field lines at DEBUG so
//     they are OFF at the quiet default but flow when the level is raised.
//   - The bounded one-shot ScanTrace candidate/winner evidence stays at INFO so it is
//     durable at every level (the diagnostic path must keep working with lower verbosity).

using System.Linq;
using EdMoza.Harness.Diagnostics;

namespace EdMoza.Harness.Tests;

public class MemScanLogLevelTests
{
    [Fact]
    public void Default_Is_Quiet_Info()
    {
        Assert.Equal("info", Program.MemScanLogLevel(new string[0]));
        Assert.Equal("info", Program.MemScanLogLevel(new[] { "--dir", "capture", "--seconds", "12", "--hz", "20", "--telemetry", "T" }));
    }

    [Fact]
    public void Verbose_Flag_Raises_To_Debug()
    {
        Assert.Equal("debug", Program.MemScanLogLevel(new[] { "--dir", "capture", "--verbose" }));
        Assert.Equal("debug", Program.MemScanLogLevel(new[] { "--verbose" }));
    }

    [Fact]
    public void LogLevel_Debug_And_Trace_Raise_To_Debug()
    {
        Assert.Equal("debug", Program.MemScanLogLevel(new[] { "--log-level", "debug" }));
        Assert.Equal("debug", Program.MemScanLogLevel(new[] { "--log-level", "trace" }));
        Assert.Equal("debug", Program.MemScanLogLevel(new[] { "--log-level", "DEBUG" }));
    }

    [Fact]
    public void LogLevel_Passes_Explicit_Ranks()
    {
        Assert.Equal("info", Program.MemScanLogLevel(new[] { "--log-level", "info" }));
        Assert.Equal("warn", Program.MemScanLogLevel(new[] { "--log-level", "warn" }));
        Assert.Equal("warn", Program.MemScanLogLevel(new[] { "--log-level", "warning" }));
        Assert.Equal("error", Program.MemScanLogLevel(new[] { "--log-level", "error" }));
    }

    [Fact]
    public void Unknown_Log_Level_Falls_Back_To_Quiet()
    {
        Assert.Equal("info", Program.MemScanLogLevel(new[] { "--log-level", "bogus" }));
    }
}

public class MemScanPerFieldDebugGatingTests
{
    [Fact]
    public void PerField_Field_Lines_Are_Demoted_To_Debug()
    {
        // Each field line uses a DISTINCT field name so the shared static per-field
        // throttle can never suppress the single call in this test (cross-test safety).
        var log = new EventLog();
        var sink = Program.RateLimitedFieldSink(log);
        sink("field=Speed chain=[5FAA950,10,10,20,418,920] addr=0x420 raw=739 gate=pass bound=0..1180 refresh=not");

        var rec = Assert.Single(log.Records());
        Assert.Equal("debug", rec.Level);
        Assert.True(rec.IsDebug, "field lines must be marked debug (hidden at the quiet default)");
        Assert.StartsWith("field field=Speed", rec.Detail);
    }

    [Fact]
    public void Field_Debug_Line_Is_Suppressed_From_An_Info_Gated_File()
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "edmoza-mfld-" + System.Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        var file = System.IO.Path.Combine(dir, "mem.log");
        try
        {
            var log = new EventLog();
            log.AttachLogFile(new FileLogSink(file));   // default quiet level "info"
            var sink = Program.RateLimitedFieldSink(log);
            sink("field=Surge chain=[5FAA950,10,10,20,418,960] addr=0x440 raw=0.05 gate=pass bound=0..30 refresh=not");
            var text = System.IO.File.Exists(file) ? System.IO.File.ReadAllText(file) : "";
            Assert.DoesNotContain("field=Surge", text);
        }
        finally
        {
            try { if (System.IO.File.Exists(file)) System.IO.File.Delete(file); } catch (System.IO.IOException) { }
            try { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true); } catch (System.IO.IOException) { }
        }
    }

    [Fact]
    public void Field_Debug_Line_Is_Durable_At_A_Debug_Gated_File()
    {
        // The demotion must NOT lose the evidence: a debug-gated durable file (memscan
        // run with --verbose) still captures the per-field field=/chain=/raw= lines.
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "edmoza-mfldd-" + System.Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        var file = System.IO.Path.Combine(dir, "mem.log");
        try
        {
            var log = new EventLog();
            log.AttachLogFile(new FileLogSink(file, level: "debug"));
            var sink = Program.RateLimitedFieldSink(log);
            sink("field=Pitch chain=[5FAA950,10,10,20,9F8,3AC] addr=0x3A0 raw=-3.2 gate=pass bound=0..1180 refresh=not");
            var text = System.IO.File.ReadAllText(file);
            Assert.Contains("field=Pitch", text);
            Assert.Contains("chain=[5FAA950", text);
            Assert.Contains("raw=-3.2", text);
        }
        finally
        {
            try { if (System.IO.File.Exists(file)) System.IO.File.Delete(file); } catch (System.IO.IOException) { }
            try { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true); } catch (System.IO.IOException) { }
        }
    }

    [Fact]
    public void ScanTrace_Evidence_Stays_At_Info_Every_Level()
    {
        // The bounded one-shot candidate+winner burst is keystone R1 evidence and must
        // remain durable at the QUIET default (not gated behind --verbose).
        var log = new EventLog();
        var sink = Program.RateLimitedFieldSink(log);
        sink("scan candidate count=2: 0x1000,0x2000");
        sink("scan winner base=0x2000 fields=7");

        var recs = log.Records();
        Assert.Equal(2, recs.Count);
        Assert.All(recs, r => Assert.Equal("info", r.Level));
    }
}