// t_1613ac09: harness for the cross-process single-instance tests. Locates the
// EdMoza.SingleInstanceProbe build output and runs it as a REAL second process.
//
// The probe is a ProjectReference of this test project, so building the tests
// builds the probe. Its output is looked for beside the test binaries first and
// then in the probe's own bin/<config>/net8.0 folder, so the tests work both
// under `dotnet test src/EdMoza.AvaloniaUI.Tests` and from the solution build.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace EdMoza.AvaloniaUI.Tests;

internal static class CrossProcessProbe
{
    internal const string DllName = "EdMoza.SingleInstanceProbe.dll";

    /// <summary>Start the probe with the given arguments (see ProbeProgram.cs).
    /// Reading its first stdout line is the handshake: the guard exists by then.</summary>
    internal static Process Start(params string[] probeArgs)
    {
        var (host, prefixArgs) = ResolveEntryPoint();
        var psi = new ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in prefixArgs) psi.ArgumentList.Add(a);
        foreach (var a in probeArgs) psi.ArgumentList.Add(a);
        return Process.Start(psi)
               ?? throw new InvalidOperationException($"could not start the probe process ({host})");
    }

    /// <summary>Run the probe to completion and return its exit code + output.</summary>
    internal static (int ExitCode, string StdOut, string StdErr) Run(params string[] probeArgs)
        => Run(30000, probeArgs);

    internal static (int ExitCode, string StdOut, string StdErr) Run(int timeoutMs, params string[] probeArgs)
    {
        using var p = Start(probeArgs);
        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderrTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception) { /* teardown */ }
            throw new TimeoutException($"the probe process did not exit within {timeoutMs}ms");
        }
        return (p.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    /// <summary>The probe entry point: its apphost when present, else the managed
    /// dll through a dotnet host.</summary>
    private static (string Host, IReadOnlyList<string> PrefixArgs) ResolveEntryPoint()
    {
        var dll = LocateDll();
        var dir = Path.GetDirectoryName(dll)!;
        var apphost = Path.Combine(dir,
            "EdMoza.SingleInstanceProbe" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
        if (File.Exists(apphost)) return (apphost, Array.Empty<string>());
        return (DotnetHost(), new[] { dll });
    }

    /// <summary>Find the probe's managed dll (beside the tests, else in its own
    /// bin/<config>/net8.0). Throws a message that names every path it tried.</summary>
    internal static string LocateDll()
    {
        var tried = new List<string>();

        var beside = Path.Combine(AppContext.BaseDirectory, DllName);
        tried.Add(beside);
        if (File.Exists(beside)) return beside;

        // <repo>/src/EdMoza.AvaloniaUI.Tests/bin/<config>/net8.0/ -> <repo>
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var config = baseDir.Parent?.Name ?? "Debug";
        for (var dir = baseDir; dir is not null; dir = dir.Parent)
        {
            var probeProject = Path.Combine(dir.FullName, "src", "EdMoza.SingleInstanceProbe");
            if (!Directory.Exists(probeProject)) continue;
            var candidate = Path.Combine(probeProject, "bin", config, "net8.0", DllName);
            tried.Add(candidate);
            if (File.Exists(candidate)) return candidate;
        }

        throw new FileNotFoundException(
            "the cross-process probe was not built. Tried:\n  " + string.Join("\n  ", tried) +
            "\nBuild it with: dotnet build src/EdMoza.SingleInstanceProbe");
    }

    private static string DotnetHost()
    {
        foreach (var env in new[] { "DOTNET_HOST_PATH", "DOTNET_ROOT" })
        {
            var v = Environment.GetEnvironmentVariable(env);
            if (string.IsNullOrWhiteSpace(v)) continue;
            var exe = Directory.Exists(v)
                ? Path.Combine(v, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet")
                : v;
            if (File.Exists(exe)) return exe;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Path.Combine(home, ".dotnet", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        if (File.Exists(local)) return local;
        return "dotnet";   // PATH
    }
}
