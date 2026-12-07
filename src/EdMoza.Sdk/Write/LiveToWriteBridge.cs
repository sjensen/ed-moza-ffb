// The live→write bridge (t_f255ee6e) — the missing M1→M2 link.
//
// Before this seam, the harness's live tail (M1) only produced `Signal`
// objects that a diagnostics observer could render, and the SDK write path
// (M2) only wrote to the base from a scenario file. NOTHING connected a live
// Elite Dangerous session to the stick. This class composes the two halves:
//
//   EffectEngine + LiveBridge   (M1: tail journal/Status → signals)
//              ↓
//   SignalRouter                (per-signal .Translate → FfbCommand)
//              ↓
//   CommandSink  (RecordingSink for zero-HW tests | AdapterSink → Moza base)
//
// It is deliberately hardware-agnostic: the CLI drives the real base by
// passing an `AdapterSink`, while the zero-HW test passes a `RecordingSink`
// and runs against a fixture journal, asserting the exact signal→command
// stream lands. SignalRouter.Attach() is exposed so every live signal is
// routed before LiveBridge.Start() begins draining — nothing emitted during
// the initial drain escapes.

using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;

namespace EdMoza.Sdk.Write;

/// <summary>
/// Composes a harness live tail (journal + Status.json) into an FFB
/// <see cref="CommandSink"/>: a live session's signals become ordered
/// 603–610 commands on the sink, in real time. Call <see cref="Attach"/>
/// then <see cref="Start"/>; call <see cref="Stop"/> (or dispose) to quiesce
/// the tail cleanly.
/// </summary>
public sealed class LiveToWriteBridge : IDisposable
{
    private readonly LiveBridge _bridge;
    private readonly SignalRouter _router;

    /// <param name="fallbackPollSec">
    /// The fixed internal reliability-net interval (see LiveBridge.FallbackPollSec);
    /// tests pass a small value so drains are prompt when the watcher cannot be used.
    /// NOT a user-facing poll knob — ingest is event-driven (t_277c3858).
    /// </param>
    public LiveToWriteBridge(EffectEngine engine, EventLog log, CommandSink sink,
        double fallbackPollSec = LiveBridge.FallbackPollSec,
        SignalToCommand? translate = null)
    {
        _router = new SignalRouter(engine, sink, translate);
        _bridge = new LiveBridge(engine, log, fallbackPollSec: fallbackPollSec);
    }

    /// <summary>Subscribe the router so every live signal is translated and sent (idempotent).</summary>
    public void Attach() => _router.Attach();

    /// <summary>Begin tailing ED telemetry. Throws if no directory resolves
    /// (pass an explicit dir or set EDMOZA_TELEMETRY_DIR).</summary>
    public void Start(string? telemetryDir) => _bridge.Start(telemetryDir);

    /// <summary>The telemetry directory the bridge resolved and is tailing.</summary>
    public string? TelemetryDir => _bridge.TelemetryDir;

    /// <summary>Quiesce the tail (awaits the journal loop so no signal leaks after).</summary>
    public void Stop() => _bridge.Stop();

    public void Dispose() => Stop();
}