namespace EdMoza.Weapons;

/// <summary>
/// The only thing the weapon engine is allowed to know about the base. The real implementation lives
/// with the Moza bridge; keeping it an interface is what lets the timing be tested with no hardware.
/// </summary>
public interface IHapticSink
{
    void Play(in HapticCommand command);
    void Stop(string voice, long atMs, string reason);
}

/// <summary>Records what would have been sent. Used by tests and by the offline `plan` command.</summary>
public sealed class RecordingSink : IHapticSink
{
    public readonly record struct Entry(long AtMs, string Voice, string Action, double Gain, string Shape, int SustainMs, string Reason);

    private readonly List<Entry> _entries = new();
    public IReadOnlyList<Entry> Entries => _entries;

    public void Play(in HapticCommand c)
        => _entries.Add(new Entry(c.AtMs, c.Voice, "play", c.Gain, c.Shape, c.SustainMs, c.Note));

    public void Stop(string voice, long atMs, string reason)
        => _entries.Add(new Entry(atMs, voice, "stop", 0, "", 0, reason));
}

/// <summary>
/// Turns planned commands into play/stop traffic with the two rules the captures forced:
///  * a continuous voice (beam) is started once and never re-started by its 500 ms refresh;
///  * an impulse voice may overlap itself (plasma tails must not cut the previous shot).
/// The scheduler does not invent timing: everything it plays was measured, and a stop only happens on
/// silence or on an explicit release.
/// </summary>
public sealed class HapticScheduler
{
    private readonly IHapticSink _sink;
    private readonly Dictionary<string, long> _running = new(StringComparer.Ordinal);
    private readonly int _silenceMs;

    public int Started { get; private set; }
    public int RefreshedNotRestarted { get; private set; }
    public int Stopped { get; private set; }

    public HapticScheduler(IHapticSink sink, int silenceMs = 600)
    {
        _sink = sink;
        _silenceMs = silenceMs;
    }

    /// <summary>
    /// Submit a planned command. Returns TRUE when the command actually started/played a voice,
    /// FALSE when it was swallowed as a refresh because the (continuous) voice is already running
    /// — the caller uses that to know whether *this* call owns the voice, so an audition can only
    /// release a voice it actually started and never a live one.
    /// </summary>
    public bool Submit(in HapticCommand cmd)
    {
        if (cmd.Shape == "continuous")
        {
            if (_running.ContainsKey(cmd.Voice))
            {
                // The beam re-posts every ~500 ms. Re-striking the stick here is the bug this guards.
                RefreshedNotRestarted++;
                _running[cmd.Voice] = cmd.AtMs;
                return false;   // already running: this call did NOT start it — it refreshed it
            }
            _running[cmd.Voice] = cmd.AtMs;
            Started++;
            _sink.Play(cmd);
            return true;
        }

        Started++;
        _sink.Play(cmd);   // impulses overlap by design; the sink owns voice allocation
        return true;
    }

    /// <summary>
    /// Keep a running voice alive. The engine reports beam refreshes as their own disposition, not as
    /// new fires, so the caller must forward them here - otherwise the scheduler sees one Play and then
    /// releases the beam mid-hold when its silence timer expires.
    /// </summary>
    public void Refresh(string voice, long atMs)
    {
        if (_running.ContainsKey(voice))
        {
            _running[voice] = atMs;
            RefreshedNotRestarted++;
        }
    }

    /// <summary>
    /// Release ONE running voice (the W15 voice-audition path) without touching the others. Stops
    /// the beam through the sink and forgets it so a later real refresh re-strikes normally.
    /// </summary>
    public void Release(string voice, long atMs)
    {
        if (!_running.Remove(voice)) return;
        Stopped++;
        _sink.Stop(voice, atMs, "audition");
    }

    /// <summary>Release continuous voices whose refresh stopped arriving.</summary>
    public void Tick(long nowMs)
    {
        foreach (var kv in _running.ToList())
        {
            if (nowMs - kv.Value <= _silenceMs) continue;
            _running.Remove(kv.Key);
            Stopped++;
            _sink.Stop(kv.Key, nowMs, "silence");
        }
    }

    public void Flush(long nowMs)
    {
        foreach (var kv in _running.ToList())
        {
            _running.Remove(kv.Key);
            Stopped++;
            _sink.Stop(kv.Key, nowMs, "flush");
        }
    }

    public bool IsRunning(string voice) => _running.ContainsKey(voice);

    /// <summary>Zero the play/refresh/stop tallies (W15 UI "reset counters" button).</summary>
    public void ResetCounters()
    {
        Started = 0;
        RefreshedNotRestarted = 0;
        Stopped = 0;
    }
}
