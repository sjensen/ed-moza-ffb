// Diagnostic logging for offset-related issues.

using System;

namespace EdMoza.Memory.Offsets;

/// <summary>Logging for memory offset issues and validation results.</summary>
public static class OffsetLogger
{
    private static readonly string Prefix = "[OffsetReader]";

    /// <summary>Log when offset validation fails due to version mismatch.</summary>
    public static void LogVersionMismatch(string bundledVersion, string liveVersion)
    {
        Console.WriteLine($"{Prefix} Version mismatch: bundled={bundledVersion}, live={liveVersion}");
        Console.WriteLine($"{Prefix} This may cause NaN values in surge readings.");
    }

    /// <summary>Log when offsets are being refreshed at runtime.</summary>
    public static void LogRefreshingOffsets(string reason)
    {
        Console.WriteLine($"{Prefix} Refreshing offsets due to: {reason}");
    }

    /// <summary>Log when offsets pass validation.</summary>
    public static void LogValidationSuccess(bool isInitial)
    {
        if (isInitial)
        {
            Console.WriteLine($"{Prefix} Initial offset validation successful.");
        }
        else
        {
            Console.WriteLine($"{Prefix} Runtime offset validation successful - no action needed.");
        }
    }

    /// <summary>Log when offsets fail validation.</summary>
    public static void LogValidationFailure(string reason)
    {
        Console.WriteLine($"{Prefix} Offset validation FAILED: {reason}");
    }

    /// <summary>Log sample values being read.</summary>
    public static void LogSampleValues(double speed, double surge, double roll, double pitch)
    {
        Console.WriteLine(
            $"{Prefix} Samples - Speed: {speed:F2} m/s, Surge: {surge:F2} G, " +
            $"Roll: {roll:F2} m/s, Pitch: {pitch:F2} m/s");
    }

    /// <summary>Log a NaN sample (offset misread).</summary>
    public static void LogNaNSample()
    {
        Console.WriteLine($"{Prefix} NaN detected in motion sample - offset misread or stale pointer");
    }

    /// <summary>Log the runtime-location track (R1): how many candidates the
    /// pointer-independent scan tried and whether/where it recovered the struct.
    /// Never logged as fabricated data — it records the scan's honest outcome.
    /// When a <paramref name="sink"/> is supplied (the R1 diagnostic sink that
    /// writes the per-field `mem` lines to bridge.log), EVERY candidate address
    /// tried + the value found at it (hit/miss) and the recovered winner are
    /// emitted through it, so the scan's full location track lands in the durable
    /// log — not just the Console one-liner the round-1 review flagged as missing.
    /// The Console summary is kept regardless.</summary>
    public static void LogScanTrace(ScanTrace? trace, Action<string>? sink = null)
    {
        if (trace is null) return;
        Console.WriteLine($"{Prefix} {trace}");
        if (sink is null) return;
        foreach (var c in trace.Candidates)
        {
            var value = double.IsNaN(c.Speed) ? "NaN" : c.Speed.ToString("G4", System.Globalization.CultureInfo.InvariantCulture);
            sink($"scan candidate @0x{c.Address:X} value={value} {(c.IsWinner ? "hit" : "miss")}");
        }
        sink(trace.Winner is null
            ? $"scan candidates={trace.CandidateCount} winner=none"
            : $"scan winner @0x{trace.Winner.Address:X} = Speed {trace.Winner.Speed:G4} (surge recovered at +0x270={trace.Winner.Address + 0x270:X})");
    }

    /// <summary>Log one per-field read diagnostic (R1): the chain walked, the
    /// resolved final float address, the RAW value read before sanity gating, the
    /// gate decision + bound, and refresh state. This is the diagnostic-first
    /// evidence the memory reader emits for every field on every sampled tick.</summary>
    public static void LogFieldDiag(string line)
    {
        Console.WriteLine($"{Prefix} {line}");
    }
}