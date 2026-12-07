// t_dd5ca805 (operator directive 2026-10-28 — "the log is saving WAY too much
// stuff right now"): the per-command adapter-trace was writing EVERY send
// (411K lines / ~28MB in one evening). The "-> OK" success line is now gated
// behind traceSuccesses (default OFF); the "-> FAIL" line is ALWAYS written so
// write failures stay durable. Trace path is injected (never touches the real
// %LOCALAPPDATA%\EDMozaBridge\adapter-trace.log in tests).

using System;
using System.IO;
using EdMoza.Sdk;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Native;

namespace EdMoza.Sdk.Tests;

public class AdapterSinkTraceTests
{
    /// <summary>A throwaway adapter-trace path under the temp dir.</summary>
    private static string TempTracePath(out string dir)
    {
        dir = Path.Combine(Path.GetTempPath(), "edmoza-adaptertrace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "adapter-trace.log");
    }

    private static string ReadTrace(string path)
        => File.Exists(path) ? File.ReadAllText(path) : "";

    private static FfbCommand PeriodicCmd()
        => new(FfbCommandIds.Periodic, new[] { FfbArgument.U(1), FfbArgument.U(2) });

    [Fact]
    public void Success_With_TraceSuccesses_False_Writes_No_Trace_Line()
    {
        var fake = new FakeNativeMoza();
        var trace = TempTracePath(out var dir);
        try
        {
            var sink = new AdapterSink(new MozaSdkAdapter(fake), traceSuccesses: false, adapterTracePath: trace);
            sink.Send(PeriodicCmd());

            Assert.Equal(1, sink.Sent);
            Assert.Equal("", ReadTrace(trace));   // success must stay OFF the trace at default
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void Failure_Writes_Fail_Line_Even_When_TraceSuccesses_False()
    {
        var fake = new FakeNativeMoza();
        fake.SendResult[FfbCommandIds.Periodic] = MozaErrno.DeviceNotFound;   // non-retryable -> throws
        var trace = TempTracePath(out var dir);
        try
        {
            var sink = new AdapterSink(new MozaSdkAdapter(fake), traceSuccesses: false, adapterTracePath: trace);
            Assert.Throws<IOException>(() => sink.Send(PeriodicCmd()));

            Assert.Contains("-> FAIL", ReadTrace(trace));   // failures stay durable at default
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void Success_With_TraceSuccesses_True_Writes_Ok_Line()
    {
        var fake = new FakeNativeMoza();
        var trace = TempTracePath(out var dir);
        try
        {
            var sink = new AdapterSink(new MozaSdkAdapter(fake), traceSuccesses: true, adapterTracePath: trace);
            sink.Send(PeriodicCmd());

            Assert.Contains("-> OK (#1)", ReadTrace(trace));   // diagnostics opt-in re-records sends
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void Failure_Writes_Fail_Line_Even_When_TraceSuccesses_True()
    {
        // t_97efa630: FAIL lines must stay UNCONDITIONAL — enabling the success
        // trace for an audit session must never gate a failure line away.
        var fake = new FakeNativeMoza();
        fake.SendResult[FfbCommandIds.Periodic] = MozaErrno.DeviceNotFound;   // non-retryable -> throws
        var trace = TempTracePath(out var dir);
        try
        {
            var sink = new AdapterSink(new MozaSdkAdapter(fake), traceSuccesses: true, adapterTracePath: trace);
            Assert.Throws<IOException>(() => sink.Send(PeriodicCmd()));

            Assert.Contains("-> FAIL", ReadTrace(trace));   // failures stay durable
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }
}
