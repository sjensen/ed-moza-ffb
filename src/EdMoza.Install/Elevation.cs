// W4 §2 (t_cf045e18): "Elevate only when the write demands it."
//
// The installer NEVER asks for elevation up front. It attempts the write; only an
// UnauthorizedAccessException from the file surface triggers <see cref="IElevationProvider"/>.
// A declined or unavailable elevation is reported as AccessDenied — never as a generic failure,
// because the operator's action differs ("relaunch as administrator" vs "retry").

using System.Diagnostics;

namespace EdMoza.Install;

public enum ElevationOutcome
{
    /// <summary>The elevated helper ran and its work is on disk (the caller re-reads what landed).</summary>
    Elevated = 0,

    /// <summary>The operator refused the UAC prompt.</summary>
    Declined = 1,

    /// <summary>No elevation path exists on this machine (or it could not be started).</summary>
    Unavailable = 2,
}

/// <summary>Elevation seam. The real implementation re-runs the install elevated; tests inject a fake.</summary>
public interface IElevationProvider
{
    /// <summary>
    /// Ask for elevation and wait for the elevated work to finish.
    /// <paramref name="arguments"/> is the command line the elevated copy must run.
    /// </summary>
    ElevationOutcome Elevate(string reason, IReadOnlyList<string> arguments);
}

/// <summary>
/// Windows elevation via a UAC "Run as administrator" relaunch of an installer command, waiting for
/// it to exit. Only constructed on Windows; on any other platform <see cref="Elevate"/> answers
/// <see cref="ElevationOutcome.Unavailable"/> rather than pretending.
/// </summary>
public sealed class WindowsElevationProvider : IElevationProvider
{
    private readonly string _selfPath;
    private readonly TimeSpan _timeout;

    public WindowsElevationProvider(string selfPath, TimeSpan? timeout = null)
    {
        _selfPath = selfPath;
        _timeout = timeout ?? TimeSpan.FromMinutes(2);
    }

    public ElevationOutcome Elevate(string reason, IReadOnlyList<string> arguments)
    {
        if (!OperatingSystem.IsWindows()) return ElevationOutcome.Unavailable;

        // Start-Process -Verb RunAs is the only supported UAC relaunch from a console app.
        // -Wait lets the unprivileged side re-read what actually landed on disk.
        var quoted = string.Join(",", arguments.Select(a => "'" + a.Replace("'", "''") + "'"));
        var script =
            "try { $p = Start-Process -FilePath '" + _selfPath.Replace("'", "''") + "' " +
            "-ArgumentList " + quoted + " -Verb RunAs -Wait -PassThru; exit $p.ExitCode } " +
            "catch { exit 1223 }"; // 1223 = ERROR_CANCELLED (the UAC prompt was refused)

        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);

        try
        {
            using var process = Process.Start(psi);
            if (process is null) return ElevationOutcome.Unavailable;
            if (!process.WaitForExit((int)_timeout.TotalMilliseconds))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
                return ElevationOutcome.Unavailable;
            }
            return process.ExitCode switch
            {
                0 => ElevationOutcome.Elevated,
                1223 => ElevationOutcome.Declined,
                _ => ElevationOutcome.Unavailable,
            };
        }
        catch (Exception)
        {
            return ElevationOutcome.Unavailable;
        }
    }
}