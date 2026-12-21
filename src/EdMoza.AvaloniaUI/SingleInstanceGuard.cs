// W12 single-instance guard (t_ea1c11b8): the operator's machine ran THREE
// EdMoza.AvaloniaUI processes at once during the 2026-12-20 live test — every
// weapon voice played three times ("not a single thump"). A second launch while
// the first is still initialising produced a second engine. This named-mutex
// guard makes the SECOND launch exit 0 before the app (and therefore any
// engine/device allocation) is ever constructed, and signals the running
// instance to bring its window forward.
//
// Ownership model: `new Mutex(true, name, out createdNew)` — createdNew is true
// only for the process that CREATES the kernel object, so exactly one live
// instance ever reports IsFirstInstance. A second instance gets createdNew=false
// and never holds the mutex. When the owner exits (cleanly or by crash) the
// kernel object is destroyed with its last handle, so a later launch creates it
// again and is first — an abandoned guard self-heals, no stale-lock trap.
//
// Raise channel: a named pipe. Named EventWaitHandle/Semaphore are NOT
// implemented on Unix (PlatformNotSupportedException — verified on this host),
// so they cannot carry the raise on ubuntu CI; named pipes work on both
// platforms (AF_UNIX socket / Windows pipe). The second instance merely
// CONNECTS — the connection is the signal, no bytes are exchanged.
//
// Scope: the "Local\" prefix puts the mutex in the per-LOGON-SESSION namespace,
// so a second console/RDP session never fights this one. Headless test suites
// never construct the default name, so they are unaffected by construction.

using System;
using System.IO.Pipes;
using System.Threading;

namespace EdMoza.AvaloniaUI
{
    /// <summary>Process-wide single-instance guard for the GUI bridge. Exactly one
    /// instance owns the named mutex; every other launch is rejected (exit 0) and
    /// raises the running instance's watcher to bring its window to the front.</summary>
    public sealed class SingleInstanceGuard : IDisposable
    {
        /// <summary>Per-user-session ("Local\") named mutex shared by every GUI
        /// instance. The watcher's named pipe is derived from it.</summary>
        public const string DefaultName = @"Local\EdMoza.AvaloniaUI.single-instance.v1";

        private const string PipePrefix = "edmoza-si-";

        private readonly Mutex _mutex;
        private readonly bool _ownsMutex;
        private readonly bool _firstInstance;
        private readonly string _pipeName;
        private NamedPipeServerStream? _pipeServer;  // first instance only
        private Thread? _watcher;                    // first instance only
        private Action? _bringToFront;
        private static int _pendingRaise;            // raised before the window exists

        public SingleInstanceGuard(string name = DefaultName)
        {
            _mutex = new Mutex(true, name, out bool createdNew);
            _ownsMutex = createdNew;
            _firstInstance = createdNew;
            _pipeName = PipeName(name);
            if (_firstInstance) StartWatcher();
        }

        /// <summary>True only for the one live instance that may run the app.</summary>
        public bool IsFirstInstance => _firstInstance;

        /// <summary>Invoked on the watcher thread whenever a second launch raises,
        /// so the app can hop to the UI thread and activate its window.</summary>
        public Action? BringToFront { set { _bringToFront = value; } }

        /// <summary>Second launch: connect to the running instance's watcher pipe.
        /// Returns TRUE when the running instance accepted the connection (the raise
        /// was delivered — its window is being brought forward), FALSE when it could
        /// not be signalled (first instance busy/gone, pipe error). The caller must
        /// TELL THE OPERATOR which happened (t_1613ac09) instead of exiting silently.
        /// 2 s is generous enough to cover a just-started first instance whose
        /// watcher thread is still spinning up, so a fast double launch still lands.</summary>
        public bool Raise()
        {
            try
            {
                using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
                client.Connect(RaiseTimeoutMs);
                return client.IsConnected;
            }
            catch (Exception) { return false; /* first instance already gone — nothing to raise */ }
        }

        /// <summary>How long a second launch waits for the running instance to
        /// accept the raise before reporting it as undeliverable.</summary>
        public const int RaiseTimeoutMs = 2000;

        /// <summary>True exactly once if a raise landed before the MainWindow was
        /// assigned (the operator's race: second launch DURING first startup). The
        /// App consumes this after creating its window to bring it forward.</summary>
        public static bool ConsumePendingRaise() => Interlocked.Exchange(ref _pendingRaise, 0) == 1;

        public void Dispose()
        {
            if (_watcher is not null)
            {
                try { _pipeServer?.Dispose(); } catch (Exception) { /* teardown */ }
                _watcher.Join(TimeSpan.FromSeconds(1));
            }
            if (_ownsMutex)
            {
                try { _mutex.ReleaseMutex(); } catch (Exception) { /* never mask teardown */ }
            }
            _mutex.Dispose();
        }

        private void StartWatcher()
        {
            // InOut + Byte: the only direction/mode combination the Unix named-pipe
            // implementation accepts. The client sends nothing — connecting IS the
            // signal, and Disconnect arms the server for the next raise.
            _pipeServer = new NamedPipeServerStream(
                _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            _watcher = new Thread(() =>
            {
                var server = _pipeServer;
                while (server is not null)
                {
                    try { server.WaitForConnection(); }
                    catch (Exception) { return; }      // disposed under the wait → exit quietly
                    Interlocked.Exchange(ref _pendingRaise, 1);
                    _bringToFront?.Invoke();
                    try { server.Disconnect(); }
                    catch (Exception) { return; }       // client gone / teardown
                }
            })
            {
                IsBackground = true,
                Name = "edmoza-single-instance-watcher"
            };
            _watcher.Start();
        }

        /// <summary>Deterministic, path-safe pipe name derived from the mutex name.
        /// On Unix the pipe is a domain socket at {TMPDIR}/CoreFxPipe_{name}, so the
        /// name must be SHORT ("Local\" would also be an invalid socket path) —
        /// a hash keeps it stable across processes and well under the 108-char
        /// AF_UNIX limit even for long temp dirs (seen: ~/.hermes/.../scratch).</summary>
        private static string PipeName(string mutexName)
        {
            var hash = System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(mutexName));
            return PipePrefix + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
        }
    }
}
