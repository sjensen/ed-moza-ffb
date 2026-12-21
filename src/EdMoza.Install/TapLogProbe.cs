// W4 §6 (t_cf045e18): read the tap's own hook-resolution outcome out of tap.log.
//
// src/EdMoza.Tap/tap.c already writes, once per load:
//   edmoza-tap: <label> export NOT FOUND            (one line per export it could not find)
//   edmoza-tap: N/4 hooks installed (+M/2 name-based), publishing
// That is the machine-readable record of whether the six hooks resolved. The installer never
// guesses: no line => no claim (null), 0 of 6 => Bypassed with the missing exports named, and the
// LAST load in the append-only log wins.

using System.Text.RegularExpressions;

namespace EdMoza.Install;

/// <summary>One load's hook resolution, as the tap reported it.</summary>
public sealed record TapHookObservation(
    int Installed,
    int Named,
    int Expected,
    int NamedExpected,
    IReadOnlyList<string> MissingExports)
{
    /// <summary>The tap resolved none of its six hooks: it published nothing and changed nothing.</summary>
    public bool Bypassed => Installed + Named == 0;

    public bool FullyResolved => Installed == Expected && Named == NamedExpected;

    public string Reason =>
        $"{Installed}/{Expected} hooks installed (+{Named}/{NamedExpected} name-based); missing: " +
        (MissingExports.Count == 0 ? "none reported" : string.Join(", ", MissingExports));

    public string Evidence => $"tap log reports {Installed}/{Expected} hooks (+{Named}/{NamedExpected} name-based)";
}

/// <summary>Convenience factories for the hook-resolution observations (tests and the state machine).</summary>
public static class TapHookProbe
{
    public const int ExpectedHooks = 4;
    public const int ExpectedNamedHooks = 2;

    public static TapHookObservation FullyResolved() =>
        new(ExpectedHooks, ExpectedNamedHooks, ExpectedHooks, ExpectedNamedHooks, Array.Empty<string>());

    public static TapHookObservation NoneResolved(params string[] missingExports) =>
        new(0, 0, ExpectedHooks, ExpectedNamedHooks,
            missingExports.Length == 0 ? Array.Empty<string>() : missingExports);

    public static TapHookObservation PartiallyResolved(int installed, int named, params string[] missingExports) =>
        new(installed, named, ExpectedHooks, ExpectedNamedHooks,
            missingExports.Length == 0 ? Array.Empty<string>() : missingExports);
}

/// <summary>What the tap log established. <see cref="Hooks"/> null = no hook line was found.</summary>
public sealed record TapLogObservation(
    bool Present,
    DateTime? LastWriteUtc,
    int? Pid,
    TapHookObservation? Hooks,
    string? Reason,
    IReadOnlyList<string> Evidence)
{
    public bool Loaded => Hooks is not null;

    public int? HooksInstalled => Hooks?.Installed;

    public int? HooksNamed => Hooks?.Named;

    public IReadOnlyList<string> MissingExports => Hooks?.MissingExports ?? Array.Empty<string>();

    /// <summary>Null when the log does not say (absent log, no hook line, unreadable).</summary>
    public bool? Bypassed => Hooks is null ? null : Hooks.Bypassed;

    /// <summary>The observed reason for a bypass, or null when nothing was bypassed.</summary>
    public string? BypassReason => Hooks is { Bypassed: true } hooks ? hooks.Reason : null;
}

public static class TapLogProbe
{
    private static readonly Regex LoadedLine = new(@"edmoza-tap:\s*loaded,\s*pid=(\d+)", RegexOptions.Compiled);
    private static readonly Regex NotFoundLine = new(@"edmoza-tap:\s*(.+?)\s+export NOT FOUND", RegexOptions.Compiled);
    private static readonly Regex CountsLine =
        new(@"edmoza-tap:\s*(\d+)/(\d+) hooks installed \(\+(\d+)/(\d+) name-based\)", RegexOptions.Compiled);

    private const string NoHookLineEvidence = "tap log has no hook-resolution line - nothing claimed about bypass";

    /// <summary>Read the tap log without ever blocking the running tap (full sharing, read-only).</summary>
    public static TapLogObservation Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new TapLogObservation(false, null, null, null, "no tap log path", Array.Empty<string>());

        try
        {
            if (Directory.Exists(path))
                return new TapLogObservation(false, null, null, null,
                    $"tap log path '{path}' is a directory, not a file", Array.Empty<string>());
            if (!File.Exists(path))
                return new TapLogObservation(false, null, null, null,
                    $"no tap log at '{path}' (the tap has not run)", Array.Empty<string>());

            var lastWrite = File.GetLastWriteTimeUtc(path);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
            using var reader = new StreamReader(fs);
            var obs = Parse(ReadLines(reader));
            return obs with { Present = true, LastWriteUtc = lastWrite };
        }
        catch (Exception ex)
        {
            return new TapLogObservation(false, null, null, null,
                $"tap log '{path}' could not be read: {ex.Message}", Array.Empty<string>());
        }
    }

    /// <summary>Parse the log lines. Every per-load accumulator resets on a "loaded, pid=" line.</summary>
    public static TapLogObservation Parse(IEnumerable<string> lines)
    {
        var evidence = new List<string>();
        int? pid = null;
        int? installed = null, named = null, expected = null, namedExpected = null;
        var missing = new List<string>();

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            var loaded = LoadedLine.Match(line);
            if (loaded.Success && int.TryParse(loaded.Groups[1].Value, out var parsedPid))
            {
                // A new load: everything the previous load said about hooks is superseded.
                pid = parsedPid;
                installed = named = expected = namedExpected = null;
                missing.Clear();
                continue;
            }

            var counts = CountsLine.Match(line);
            if (counts.Success)
            {
                int i = ParseInt(counts.Groups[1].Value), e = ParseInt(counts.Groups[2].Value);
                int n = ParseInt(counts.Groups[3].Value), ne = ParseInt(counts.Groups[4].Value);

                // An impossible count is not evidence: ignore the line rather than report a fiction.
                if (i > e || n > ne || e == 0) continue;

                installed = i; expected = e; named = n; namedExpected = ne;
                continue;
            }

            var notFound = NotFoundLine.Match(line);
            if (notFound.Success)
            {
                var label = notFound.Groups[1].Value.Trim();
                if (label.Length > 0 && !missing.Contains(label)) missing.Add(label);
            }
        }

        TapHookObservation? hooks = installed is null || expected is null || named is null || namedExpected is null
            ? null
            : new TapHookObservation(installed.Value, named.Value, expected.Value, namedExpected.Value, missing.ToArray());

        if (hooks is null)
        {
            evidence.Add(NoHookLineEvidence);
            return new TapLogObservation(false, null, pid, null, null, evidence);
        }

        evidence.Add(hooks.Evidence);
        if (missing.Count > 0) evidence.Add("missing exports: " + string.Join(", ", missing));

        return new TapLogObservation(false, null, pid, hooks,
            hooks.Bypassed ? hooks.Reason : null, evidence);
    }

    private static int ParseInt(string value) => int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    private static IEnumerable<string> ReadLines(StreamReader reader)
    {
        string? line;
        while ((line = reader.ReadLine()) is not null) yield return line;
    }
}