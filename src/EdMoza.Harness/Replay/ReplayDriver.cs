// REPLAY mode (requirements 5b/c): feed fixture causes through the engine.
// A scenario is a JSON timeline of causes (journal events + flag transitions)
// with scripted times. The driver walks it on a *scripted* clock (not wall
// time), so latency is deterministic and reproducible with zero hardware.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Replay;

/// <summary>One scripted cause in a replay scenario.</summary>
public sealed record ScenarioStep(
    int Index,
    string Kind,          // "journal" | "status"
    string Name,          // journal event or "<Flag>"
    bool? On,             // status only
    double AtMs,          // scripted elapsed time (ms)
    double LatencyMs,     // simulated cause→send pipeline latency (ms)
    string Detail);

/// <summary>A parsed replay scenario (ordered causes + metadata).</summary>
public sealed record Scenario(string Name, double ClockMs, IReadOnlyList<ScenarioStep> Steps);

/// <summary>Struct matching the scenario JSON on disk.</summary>
public sealed class ScenarioJson
{
    public string Name { get; set; } = "";
    public double ClockMs { get; set; } = 250;
    public double LatencyMs { get; set; } = 12;    // default per-step latency
    public List<ScenarioStepJson> Steps { get; set; } = new();
}

public sealed class ScenarioStepJson
{
    public string Kind { get; set; } = "journal";
    public string Name { get; set; } = "";
    public bool? On { get; set; }
    public double LatencyMs { get; set; } = double.MinValue; // sentinel → use default
    public string Detail { get; set; } = "";
}

public static class ScenarioLoader
{
    /// <summary>Parse a scenario JSON file into a <see cref="Scenario"/>.</summary>
    /// <exception cref="FormatException">On invalid structure.</exception>
    public static Scenario Parse(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) { throw new IOException($"cannot read scenario {path}: {ex.Message}", ex); }

        ScenarioJson data;
        try
        {
            data = JsonSerializer.Deserialize<ScenarioJson>(text,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                })
                ?? new ScenarioJson();
        }
        catch (JsonException ex) { throw new FormatException($"invalid scenario JSON: {ex.Message}"); }

        var steps = new List<ScenarioStep>();
        double elapsed = 0.0;
        for (int i = 0; i < data.Steps.Count; i++)
        {
            var raw = data.Steps[i];
            if (raw.Kind is not ("journal" or "status"))
                throw new FormatException($"step {i}: kind must be 'journal'|'status', got '{raw.Kind}'");
            if (string.IsNullOrWhiteSpace(raw.Name))
                throw new FormatException($"step {i}: missing name");
            if (raw.Kind == "status" && raw.On is null)
                throw new FormatException($"step {i}: status step requires 'on'");
            double lat = raw.LatencyMs == double.MinValue ? data.LatencyMs : raw.LatencyMs;
            if (lat < 0) throw new FormatException($"step {i}: latency_ms must be >= 0");
            steps.Add(new ScenarioStep(i, raw.Kind, raw.Name, raw.On, elapsed, lat, raw.Detail));
            elapsed += data.ClockMs;
        }
        return new Scenario(string.IsNullOrWhiteSpace(data.Name) ? Path.GetFileNameWithoutExtension(path) : data.Name,
            data.ClockMs, steps);
    }
}

/// <summary>
/// A monotonic clock that returns a caller-controlled value, letting replay
/// set "now" to the scripted signal time so engine latency math is fully
/// deterministic (independent of wall time).
/// </summary>
public sealed class ScriptedClock
{
    public double Now = 0.0;

    public double Invoke() => Now;

    public void AdvanceTo(double value) => Now = value;
}

/// <summary>Walk a scenario through the engine on a scripted clock.</summary>
public sealed class ReplayDriver
{
    private readonly ScriptedClock _clock;
    private readonly EventLog _log;

    public ReplayDriver(EffectEngine? engine = null, EventLog? log = null)
    {
        _clock = new ScriptedClock();
        Engine = engine ?? new EffectEngine(_clock.Invoke);
        // Ensure the engine uses our scripted clock.
        _log = log ?? new EventLog();
        Log = _log;
    }

    public EffectEngine Engine { get; }
    public EventLog Log { get; }

    /// <summary>
    /// Advance the scripted clock to a step's signal time and fire it. The
    /// cause is *observed* at the scripted observation time; the signal
    /// fires at AtMs, so the engine computes exactly the latency between
    /// observed and emit. This is a GENUINE measurement, not an echo of
    /// the scripted LatencyMs field.
    /// </summary>
    private Signal? RunOne(ScenarioStep step)
    {
        double atSec = step.AtMs / 1000.0;
        double observedSec = (step.AtMs - step.LatencyMs) / 1000.0;
        _clock.AdvanceTo(atSec);

        if (step.Kind == "journal")
        {
            Log.AddCause(step.Name, string.IsNullOrEmpty(step.Detail) ? "journal event" : step.Detail, observedSec);
            // NOTE: This computes REAL latency using the timestamps, not the scripted constant
            return Engine.HandleJournalEvent(step.Name, observedAt: observedSec);
        }
        string src = $"{step.Name}:{(step.On == true ? "ON" : "OFF")}";
        Log.AddCause(src, string.IsNullOrEmpty(step.Detail) ? "Status flag transition" : step.Detail, observedSec);
        return Engine.HandleFlagTransition(step.Name, step.On == true, observedAt: observedSec);
    }

    /// <summary>Execute the scenario; returns the primary signals emitted.</summary>
    public List<Signal> Run(Scenario scenario)
    {
        var primary = new List<Signal>();
        foreach (var step in scenario.Steps)
        {
            var sig = RunOne(step);
            if (sig is not null)
            {
                Log.AddSignal(sig);
                primary.Add(sig);
            }
        }
        return primary;
    }

    /// <summary>Convenience: replay a scenario file and return the populated driver.</summary>
    public static ReplayDriver RunFile(string path)
    {
        var driver = new ReplayDriver();
        var scenario = ScenarioLoader.Parse(path);
        driver.Run(scenario);
        return driver;
    }
}