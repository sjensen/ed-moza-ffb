// Zero-hardware replay for the M2 write path.
//
// Extends the harness `ReplayDriver` so that, in addition to proving the
// cause→effect pipeline deterministically, it now also produces the exact
// 603–610 command stream a real base would receive. No stick, no MOZA service:
// the whole write path (engine → signals → commands → sink) is driven on a
// scripted clock, so the stream is byte-for-byte reproducible.
//
// The same driver is reused for the hardware path: pass a sink that forwards
// to `MozaSdkAdapter.SendSync`, and the identical scenario drives the stick.

using EdMoza.Harness.Replay;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Write;

namespace EdMoza.Sdk;

/// <summary>Drives a replay scenario through the engine and routes commands to a sink.</summary>
public sealed class ZeroHardwareReplay
{
    private readonly ReplayDriver _driver;
    private readonly CommandSink _sink;

    /// <summary>Construct with a scripted-clock engine and a target command sink.</summary>
    public ZeroHardwareReplay(CommandSink? sink = null)
    {
        _driver = new ReplayDriver();        // scripted clock effect engine
        _sink = sink ?? new RecordingSink();
        new SignalRouter(_driver.Engine, _sink).Attach();
    }

    public CommandSink Sink => _sink;

    /// <summary>Run a parsed scenario through the write path; returns the sink.</summary>
    public CommandSink Run(Scenario scenario)
    {
        _driver.Run(scenario);
        return _sink;
    }

    /// <summary>Run a scenario file; returns the sink.</summary>
    public CommandSink RunFile(string scenarioPath) => Run(ScenarioLoader.Parse(scenarioPath));

    /// <summary>Convenience: run a file and render its command stream as stable lines.</summary>
    public static IReadOnlyList<string> RunToLines(string scenarioPath)
    {
        var recorder = new RecordingSink();
        var replay = new ZeroHardwareReplay(recorder);
        replay.RunFile(scenarioPath);
        return recorder.Lines();
    }
}