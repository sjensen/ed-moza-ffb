// Command sink seam + the zero-hardware recorder.
//
// `CommandSink` is where FFB commands land. Two implementations:
//   • MozaSdkAdapter  (via SendSync) — the real hardware path (Windows).
//   • RecordingSink   — captures the ordered stream, enabling the zero-HW
//                       replay mode: the exact 603–610 sequence a scenario
//                       produces can be inspected, recorded, and replayed
//                       deterministically on any machine.

using System.Collections.Generic;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using EdMoza.Sdk.Models;

namespace EdMoza.Sdk.Write;

/// <summary>Destination for FFB commands.</summary>
public interface CommandSink
{
    void Send(FfbCommand command);
}

/// <summary>Captures commands in arrival order; the backbone of zero-HW replay.</summary>
public sealed class RecordingSink : CommandSink
{
    private readonly List<FfbCommand> _recorded = new();

    public void Send(FfbCommand command) => _recorded.Add(command);

    public IReadOnlyList<FfbCommand> Recorded() => new List<FfbCommand>(_recorded);

    public int Count => _recorded.Count;

    public void Clear() => _recorded.Clear();

    /// <summary>One-line stable record per command: "cmdId v1 v2 …" (tests/replay files).</summary>
    public IReadOnlyList<string> Lines()
    {
        var lines = new List<string>();
        foreach (var cmd in _recorded)
        {
            string line = $"{cmd.CommandId}";
            foreach (var v in cmd.Arguments) line += $" {v.Value}";
            lines.Add(line);
        }
        return lines;
    }
}

/// <summary>Subscribes to a harness EffectEngine and routes every Signal→FfbCommand to a sink.</summary>
public sealed class SignalRouter
{
    private readonly EffectEngine _engine;
    private readonly SignalToCommand _translate;
    private readonly CommandSink _sink;
    private bool _attached;

    public SignalRouter(EffectEngine engine, CommandSink sink, SignalToCommand? translate = null)
    {
        _engine = engine;
        _sink = sink;
        _translate = translate ?? new SignalToCommand();
    }

    /// <summary>Subscribe to the engine's signal stream (idempotent).</summary>
    public void Attach()
    {
        if (_attached) return;
        _engine.Subscribe(this.OnSignal);
        _attached = true;
    }

    /// <summary>
    /// Unsubscribe from the engine's signal stream (t_be6c148d). Must be called
    /// BEFORE the sink/adapter this router owns is released, so a recovered
    /// re-attach does not leave a stale router routing every signal to a dead
    /// adapter (send-failure churn + concurrent native access). Idempotent.
    /// </summary>
    public void Detach()
    {
        if (!_attached) return;
        _engine.Unsubscribe(this.OnSignal);
        _attached = false;
    }

    /// <summary>Translate a signal and forward to the sink. Exposed for direct tests.</summary>
    public void OnSignal(Signal signal)
    {
        var cmd = _translate.Translate(signal);
        Console.Error.WriteLine($"[ENGINE] signal op={signal.Operation} '{signal.EffectName}' ({signal.SourceKind}:{signal.SourceName}) -> cmd {cmd.CommandId}");
        _sink.Send(cmd);
    }
}