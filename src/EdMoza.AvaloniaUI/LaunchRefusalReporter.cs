// W12 single-instance refusal surface (t_1613ac09). The guard already REFUSED a
// second launch (exit 0, no second engine), but the refusal was SILENT: if the
// bring-to-front raise failed — first instance busy, already gone, pipe error —
// the operator saw a process exit with nothing opening and no explanation.
//
// This makes the refusal visible on TWO channels so it cannot be missed:
//   1. the durable app log (the same bridge.log the running instance writes), and
//   2. a user-facing message (a Windows message box; stderr on non-Windows dev
//      hosts where no message box exists).
//
// The message states WHICH outcome happened: the running window was brought
// forward, or (explicitly) it could NOT be signalled. Nothing here constructs the
// app, the engine or a device — the second instance must stay inert.

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using EdMoza.Harness.Diagnostics;

namespace EdMoza.AvaloniaUI
{
    /// <summary>Reports a refused second launch to the operator: one durable log
    /// line plus one user-facing message. Never throws — a refusal report must
    /// not change the exit code or crash the process it is trying to inform.</summary>
    public sealed class LaunchRefusalReporter
    {
        /// <summary>Shown when the running instance acknowledged the raise.</summary>
        public const string AlreadyRunningMessage =
            "ED-MOZA is already running — its window was brought to the front. " +
            "This second launch has closed itself so a second engine cannot duplicate the haptics.";

        /// <summary>Shown when the raise could not be delivered. Explicitly says so
        /// instead of implying the window was activated.</summary>
        public const string RaiseFailedMessage =
            "ED-MOZA is already running, but it could NOT be signalled to come forward. " +
            "Switch to the existing ED-MOZA window from the task bar (Alt-Tab) — do not launch it again. " +
            "This second launch has closed itself.";

        /// <summary>Set to "1" to suppress the dialog (headless/automated runs). The
        /// log line and stderr still carry the refusal.</summary>
        public const string SuppressDialogEnvVar = "EDMOZA_SUPPRESS_REFUSAL_DIALOG";

        private readonly string _logPath;
        private readonly Action<string> _showMessage;

        // MB_OK | MB_ICONINFORMATION | MB_SETFOREGROUND | MB_TOPMOST
        private const uint MB_OK = 0x00000000;
        private const uint MB_ICONINFORMATION = 0x00000040;
        private const uint MB_SETFOREGROUND = 0x00010000;
        private const uint MB_TOPMOST = 0x00040000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        public LaunchRefusalReporter(string logPath, Action<string> showMessage)
        {
            _logPath = string.IsNullOrWhiteSpace(logPath) ? DefaultLogPath() : logPath;
            _showMessage = showMessage ?? (static _ => { });
        }

        /// <summary>The production reporter: the operator's durable log file and a
        /// real user-facing message.</summary>
        public static LaunchRefusalReporter CreateDefault()
            => new(DefaultLogPath(), ShowUserMessage);

        /// <summary>The message for a given raise outcome — one place, so the log
        /// and the dialog can never disagree.</summary>
        public static string MessageFor(bool windowRaised) =>
            windowRaised ? AlreadyRunningMessage : RaiseFailedMessage;

        /// <summary>Log AND show the refusal. Returns the message that was emitted
        /// (handy for callers/tests that want to surface it again).</summary>
        public string Report(bool windowRaised)
        {
            var message = MessageFor(windowRaised);
            WriteLog(message, windowRaised);
            try { _showMessage(message); } catch (Exception) { /* a dialog failure must not crash */ }
            return message;
        }

        /// <summary>Append the refusal to the durable log at error level (so it
        /// survives an info/warn log configuration). Uses the app's own
        /// FileLogSink: %VAR% expansion, rotation, shared-write append, never throws.</summary>
        public void WriteLog(string message, bool windowRaised)
        {
            var raise = windowRaised ? "delivered" : "NOT delivered";
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] single-instance refusal: {message} " +
                       $"(window raise {raise}; exiting 0 without starting the app)";
            try
            {
                using var sink = new FileLogSink(_logPath, "info");
                sink.Write(line, "error");
            }
            catch (Exception)
            {
                // Logging is best effort; the user-facing message still carries it.
            }
        }

        /// <summary>The resolved durable log path. Prefers the operator's configured
        /// <c>logging.file</c> so the refusal lands in the SAME bridge.log the running
        /// instance writes; falls back to the per-user default
        /// (%LOCALAPPDATA%\EDMozaBridge\bridge.log). Never throws.</summary>
        public static string DefaultLogPath()
        {
            try
            {
                var cfgPath = ConfigPaths.ConfigFilePath();
                if (File.Exists(cfgPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("logging", out var logging)
                        && logging.ValueKind == JsonValueKind.Object
                        && logging.TryGetProperty("file", out var file)
                        && file.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(file.GetString()))
                    {
                        return FileLogSink.Expand(file.GetString()!);
                    }
                }
            }
            catch (Exception)
            {
                // A malformed/absent config must never hide the refusal.
            }
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                ConfigPaths.AppDataDirName,
                "bridge.log");
        }

        /// <summary>Show the message to a human. On Windows that is a top-most
        /// message box (works without Avalonia/UI initialisation, so the second
        /// instance stays inert); elsewhere stderr, since a headless dev host has no
        /// dialog surface. Suppressed by <see cref="SuppressDialogEnvVar"/>.</summary>
        [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility",
            Justification = "guarded by OperatingSystem.IsWindows()")]
        internal static void ShowUserMessage(string message)
        {
            if (string.Equals(Environment.GetEnvironmentVariable(SuppressDialogEnvVar), "1",
                              StringComparison.Ordinal))
                return;   // automation asked for no modal dialog; log/stderr still carry it

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    MessageBoxW(IntPtr.Zero, message, "ED-MOZA", MB_OK | MB_ICONINFORMATION
                                                               | MB_SETFOREGROUND | MB_TOPMOST);
                    return;
                }
                catch (Exception)
                {
                    // Fall through to stderr below rather than go silent.
                }
            }
            try { Console.Error.WriteLine("ED-MOZA: " + message); } catch (Exception) { }
        }
    }
}
