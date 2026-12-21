// EdMoza.SingleInstanceProbe (t_1613ac09) — the second PROCESS for the guard's
// cross-process tests, and a Windows-runnable proof of the refusal surface.
//
// It uses the production types from EdMoza.AvaloniaUI (ProjectReference), never
// initialises Avalonia and never constructs the app, engine or a device.
//
// Modes
//   (default)          construct the guard, report whether this process is first,
//                      optionally hold it open, exit 0
//       --name <mutex-name>   guard name (default SingleInstanceGuard.DefaultName)
//       --hold-ms <N>         keep holding after reporting (lets a parent probe)
//
//   --raw-hold-ms <N>  create a RAW Mutex on the name (no raise pipe) and hold it —
//                      simulates an instance whose watcher is gone so the raise
//                      cannot be delivered
//
//   --entrypoint       run the REAL decision seam Program.EntryPoint: a refused
//                      launch must print the operator notice, write the log line,
//                      exit 0 and NEVER run the app callback
//       --log <path>          reporter log path (default: a temp file, printed)
//
// Machine-readable stdout lines:
//   GUARD isFirstInstance=True|False name=<name>
//   RAWMUTEX createdNew=True|False name=<name>
//   NOTICE <user-facing message>
//   APP RAN                      (only if the app callback wrongly ran)
//   ENTRYPOINT exit=<code> log=<path>

using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Threading;
using EdMoza.AvaloniaUI;

namespace EdMoza.SingleInstanceProbe
{
    internal static class ProbeProgram
    {
        [SuppressMessage("Design", "CA1031:Do not catch general exception types",
            Justification = "probe: any failure must surface as a non-zero exit, never a hang")]
        private static int Main(string[] args)
        {
            var name = SingleInstanceGuard.DefaultName;
            var holdMs = 0;
            var rawHoldMs = 0;
            var entrypoint = false;
            string? logPath = null;

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--name" when i + 1 < args.Length:
                        name = args[++i];
                        break;
                    case "--hold-ms" when i + 1 < args.Length:
                        holdMs = int.Parse(args[++i], CultureInfo.InvariantCulture);
                        break;
                    case "--raw-hold-ms" when i + 1 < args.Length:
                        rawHoldMs = int.Parse(args[++i], CultureInfo.InvariantCulture);
                        break;
                    case "--log" when i + 1 < args.Length:
                        logPath = args[++i];
                        break;
                    case "--entrypoint":
                        entrypoint = true;
                        break;
                    default:
                        Console.Error.WriteLine($"unknown argument: {args[i]}");
                        return 2;
                }
            }

            if (rawHoldMs > 0) return RawHold(name, rawHoldMs);
            if (entrypoint) return RunEntryPoint(name, logPath);
            return GuardProbe(name, holdMs);
        }

        /// <summary>Report (and optionally hold) the guard — the cross-process probe.</summary>
        private static int GuardProbe(string name, int holdMs)
        {
            using var guard = new SingleInstanceGuard(name);
            Console.Out.WriteLine(
                $"GUARD isFirstInstance={(guard.IsFirstInstance ? "True" : "False")} name={name}");
            Console.Out.Flush();
            if (holdMs > 0) Thread.Sleep(holdMs);
            return 0;
        }

        /// <summary>A mutex owner with NO raise pipe: the refusal cannot be delivered.</summary>
        private static int RawHold(string name, int holdMs)
        {
            using var mutex = new Mutex(true, name, out var createdNew);
            Console.Out.WriteLine($"RAWMUTEX createdNew={(createdNew ? "True" : "False")} name={name}");
            Console.Out.Flush();
            Thread.Sleep(holdMs);
            try { if (createdNew) mutex.ReleaseMutex(); } catch (Exception) { /* teardown */ }
            return 0;
        }

        /// <summary>Drive the real Program.EntryPoint seam: the app callback must
        /// never run on a refused launch, and the notice must be shown + logged.</summary>
        private static int RunEntryPoint(string name, string? logPath)
        {
            var log = logPath ?? Path.Combine(
                Path.GetTempPath(), "edmoza-refusal-" + Guid.NewGuid().ToString("N") + ".log");

            using var guard = new SingleInstanceGuard(name);
            Console.Out.WriteLine(
                $"GUARD isFirstInstance={(guard.IsFirstInstance ? "True" : "False")} name={name}");
            Console.Out.Flush();

            var reporter = new LaunchRefusalReporter(log, msg =>
            {
                Console.Out.WriteLine("NOTICE " + msg);
                Console.Out.Flush();
            });

            var code = Program.EntryPoint(guard, () =>
            {
                Console.Out.WriteLine("APP RAN");
                Console.Out.Flush();
                return 42;
            }, reporter);

            Console.Out.WriteLine($"ENTRYPOINT exit={code} log={log}");
            Console.Out.Flush();
            return code;
        }
    }
}
