// The LIVE process-memory attach provider. This is what the shipped composition
// root wires in (MainViewModel default) so the UI memory toggle reads the game's
// REAL process memory rather than NoMemoryView's "no process present". It simply
// resolves the process name to a pid and opens a bounded, read-only view onto it;
// any failure (process absent / not readable - EAC tolerance) yields null, which
// the harness reports as "no-process" - a signal the memory motion gate uses to
// drop to no-signal instead of manufacturing a force.

using System;
using EdMoza.Memory.Offsets;

namespace EdMoza.Harness.LiveConnect;

/// <summary>
/// <see cref="MemoryViewProvider"/> that attaches a real OS process by name via
/// <see cref="ProcessMemory"/>. Deliberately stateless and shareable.
/// </summary>
public sealed class ProcessMemoryViewProvider : MemoryViewProvider
{
    private ProcessMemoryViewProvider()
    {
    }

    private static readonly MemoryViewProvider _instance = new ProcessMemoryViewProvider();

    /// <summary>Process name (e.g. "EliteDangerous64") to a live view, or null
    /// when no matching process can be attached (never throws).</summary>
    public static MemoryViewProvider Instance() => _instance;

    public MemoryView? Attach(string processName)
    {
        var pid = ProcessMemory.ResolvePid(processName);
        if (pid <= 0) return null;
        return ProcessMemory.Open(pid);
    }

    public long? ResolvePid(string processName)
    {
        var pid = ProcessMemory.ResolvePid(processName);
        return pid <= 0 ? null : pid;
    }
}