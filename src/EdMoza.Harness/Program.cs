// ED-MOZA FFB diagnostics harness CLI (M1-HARNESS).
//
// Modes:
//   replay <scenario.json>   feed fixture causes through the engine (zero hardware).
//   live  [--dir <telemetry>] [--config <file>]  connect to ED while it runs and
//           show real parsing; with weapons.enabled:true in the bridge config it
//           also starts the weapon-haptics runtime (W10, t_79621b29).
//   memscan [--dir <out>] [--seconds N] [--hz H]  self-verify runtime memory location.
//   list                       list the bundled replay scenarios.
//
// Flags:
//   --json      emit newline-delimited JSON of signals + causes (scripts/tests).
//   --config    live: bridge config.json path (default: EDMOZA_CONFIG_ROOT, else a
//               writable CWD, else %LOCALAPPDATA%\EDMozaBridge — the GUI's file).
//   --once      replay: run to completion and exit (default).
//   --send      request hardware send (M2). Currently a documented no-op: the
//               harness proves the pipeline without writing to the stick.
//   --verbose   memscan: RAISE the durable bridge.log level to debug so the verbose
//               per-field "field=... chain=... raw=..." dump is emitted (deep telemetry;
//               a.k.a. --log-level debug). OFF by default — the quiet "info" level logs
//               lifecycle + attach + FFB sends + errors only (t_9428733f).
//
// Hardware send is OPTIONAL and flagged; the core diagnostics never need a
// stick attached (see README).

using System;
using System.IO;
using System.Linq;
using System.Threading;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Harness.Replay;
using EdMoza.Harness.Viewer;
using EdMoza.Memory.Offsets;
using EdMoza.Memory.Reading;

internal static class Program
{
    private static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Length == 0) { PrintUsage(); return 2; }

        string cmd = args[0];
        var rest = args.Skip(1).ToArray();

        switch (cmd)
        {
            case "replay": return RunReplay(rest);
            case "live": return RunLive(rest);
            case "memscan": return RunMemScan(rest);
            case "pointerscan": return RunPointerScan(rest);
            case "memlive": return RunMemLive(rest);
            // W2 / FR-W24: record raw event streams with operator markers into a replayable fixture.
            case "tapcapture": return EdMoza.Harness.Weapons.TapCaptureCommand.Run(rest, Console.Out, Console.Error);
            case "list": return ListScenarios();
            case "help" or "-h" or "--help": PrintUsage(); return 0;
            default:
                Console.Error.WriteLine($"unknown command '{cmd}'");
                PrintUsage();
                return 2;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
"ED-MOZA FFB diagnostics harness (M1)\n"
+ "\nUSAGE:\n"
+ "  edmoza-harness replay <scenario.json> [--json] [--once]\n"
+ "  edmoza-harness live [--dir <telemetry>] [--config <file>] [--json]\n"
+ "  edmoza-harness memscan [--dir <out>] [--seconds N] [--hz H] [--telemetry <ed-saved-games>]\n"
+ "                                 [--verbose] [--log-level debug|info|warn|error]\n"
+ "  edmoza-harness pointerscan --target <hex-addr> [--process <name>] [--module <name>]\n"
+ "                                 [--pid <pid>] [--dir <out>] [--out <file>] [--count N]\n"
+ "  edmoza-harness tapcapture --out <file.tapcap> [--source <tap.log> | --tap-dir <dir>]\n"
+ "                                 [--journal <dir|file>] [--game-build <v>] [--ship <s>]\n"
+ "                                 [--seconds N] [--mark <from-to[:label]>]... [--no-beep]\n"
+ "                                 [--inspect <file.tapcap>]\n"
+ "  edmoza-harness list\n"
+ "\nMODES:\n"
+ "  replay   Feed fixture causes through the engine. ZERO hardware needed —\n"
+ "           proves cause->effect->latency deterministically.\n"
+ "  live     Connect to ED while it runs (event-watch Journal*.log + Status.json)\n"
+ "           and show real parsing + signal generation.\n"
+ "  memscan  SELF-VERIFY the version-agnostic runtime memory location: attach the\n"
+ "           production composition to the live EliteDangerous64, sample it, and\n"
+ "           write per-field diagnostics + R3 live-gate trace to bridge.log.\n"
+ "  pointerscan  READ-ONLY reverse pointer-chain scan: find restart-persistent\n"
+ "           calling chains (module base + offsets) resolving to --target.\n"
+ "  tapcapture  Record raw event streams with operator marks into a .tapcap\n"
+ "           (PRD FR-W24). Live: F9/F10 mark burst windows, F12 finishes. Import:\n"
+ "           --source <tap.log> --mark from-to[:label] converts a recorded session.\n"
+ "  list     List scenarios bundled under fixtures/scenarios/.\n"
+ "\nFLAGS:\n"
+ "  --json   emit newline-delimited JSON of signals + causes (scripts/tests).\n"
+ "  --once   replay: run to completion and exit (default).\n"
+ "  --send   request hardware send (M2). Documented no-op: the harness proves\n"
+ "           the pipeline without writing to the stick.\n"
+ "  --config live: bridge config.json path (default: EDMOZA_CONFIG_ROOT, else a\n"
+ "           writable CWD, else %LOCALAPPDATA%\\EDMozaBridge — the GUI's file).\n"
+ "           With weapons.enabled:true the live bridge also starts the weapon\n"
+ "           haptics runtime (W10).\n"
+ "  --dir    telemetry directory override for live (FR-8), or bridge.log output\n"
+ "           dir for memscan.\n"
+ "  --telemetry memscan: ED Saved Games dir to read Status.json + journal tail from for\n"
+ "           journal-verified game-state scoring (default: platform telemetry dir).\n"
+ "           Candidates whose Speed contradicts that state are hard-rejected.\n"
+ "  --seconds memscan: capture duration in seconds (default 12).\n"
+ "  --hz     memscan: sample rate in Hz (default 20).\n"
+ "  --verbose memscan: RAISE the durable bridge.log level to debug so the verbose\n"
+ "           per-field field=/chain=/raw= dump is emitted (deep telemetry). OFF by\n"
+ "           default — the quiet level logs lifecycle, attach, FFB sends + errors.\n"
+ "  --log-level memscan: set the durable bridge.log level explicitly\n"
+ "           (debug|info|warn|error; default info). Same as --verbose for debug.\n");
    }

    // ---------------------------------------------------------------- replay

    private static int RunReplay(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith("--"))
        {
            Console.Error.WriteLine("replay requires a scenario path (try: edmoza-harness list)");
            return 2;
        }
        string scenarioPath = args[0];
        bool jsonOut = args.Contains("--json");

        var scenario = ScenarioLoader.Parse(scenarioPath);
        var driver = ReplayDriver.RunFile(scenarioPath);

        if (jsonOut)
        {
            Console.Write(EventLog.ExportJson(driver.Log.Records()));
            Console.Error.WriteLine(
                $"# replayed {scenario.Steps.Count} causes, "
                + $"{driver.Engine.Latency.Count} latency samples");
            return 0;
        }

        var recent = driver.Engine.Latency.Recent();
        double live = recent.Length == 0 ? 0.0 : recent[^1];
        Console.WriteLine(Dashboard.RenderFrame("replay", driver.Engine.Latency.Summary(),
            live, recent, driver.Log.Records()));
        Console.WriteLine();
        Console.WriteLine($"[{scenario.Steps.Count} causes replayed · no hardware]");
        return 0;
    }

    // ------------------------------------------------------------------ live

    private static int RunLive(string[] args)
    {
        bool jsonOut = args.Contains("--json");
        string? dir = null;
        string? configPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dir" && i + 1 < args.Length) dir = args[i + 1];
            if ((args[i] == "--config" || args[i] == "-c") && i + 1 < args.Length) configPath = args[i + 1];
        }

        var engine = new EffectEngine();
        var log = new EventLog();
        var bridge = new LiveBridge(engine, log);
        try { bridge.Start(dir); }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 2;
        }

        // W10 (t_79621b29): the bridge's weapons section — the SAME config.json the
        // GUI reads. A missing file is the silent today-behavior; a malformed file
        // logs one line and keeps weapons off. Never crashes the bridge.
        var weaponsSection = EdMoza.Harness.Weapons.BridgeConfigFile.Load(configPath,
            line => log.LogLine(line, source: "live"));

        var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

        // W10 (t_79621b29): start the weapon-haptics runtime through the seam AFTER
        // the engine/bridge are live. Null (disabled or a bad path) is a normal,
        // silent-at-info outcome — exactly as today's startup behaves. Never throws.
        var weapons = EdMoza.Harness.Weapons.WeaponsBridge.TryStart(weaponsSection, engine,
            line => log.LogLine(line, source: "weapons"));

        try
        {
            if (jsonOut)
            {
                StreamJson(log, stop.Token, bridge);
            }
            else
            {
                Console.WriteLine($"connected to telemetry at {bridge.TelemetryDir}");
                Console.WriteLine("(press Ctrl-C to stop; harness does NOT send to hardware)");
                while (!stop.IsCancellationRequested)
                {
                    var recent = engine.Latency.Recent();
                    double live = recent.Length == 0 ? 0.0 : recent[^1];
                    Console.Write("\x1b[2J\x1b[H");
                    Console.WriteLine(Dashboard.RenderFrame("live",
                        engine.Latency.Summary(), live, recent, log.Records()));
                    Console.WriteLine($"\ntelem dir: {bridge.TelemetryDir}   (Ctrl-C to stop)");
                    Thread.Sleep(500);
                }
            }
        }
        finally
        {
            // W10 (t_79621b29): end the weapons tail thread + file handles BEFORE
            // the bridge stops (Ctrl-C, loop exit, or an exception — the single
            // shutdown point). No orphaned handles, no exception on shutdown.
            try { weapons?.Runtime?.Dispose(); }
            catch (Exception) { /* shutdown must never throw */ }
            bridge.Stop();
        }
        return 0;
    }

    private static void StreamJson(EventLog log, CancellationToken token, LiveBridge bridge)
    {
        _ = bridge; // already started
        var last = 0;
        while (!token.IsCancellationRequested)
        {
            var recs = log.Records();
            if (recs.Count > last)
            {
                foreach (var r in recs.Skip(last))
                    Console.WriteLine(EventLog.ExportJson(new[] { r }).TrimEnd('\n'));
                Console.Out.Flush();
            }
            last = recs.Count;
            if (token.WaitHandle.WaitOne(250)) break;
        }
    }

    // -------------------------------------------------------------- pointerscan

    /// <summary>
    /// READ-ONLY reverse pointer-chain scan of a live process (t_c5414e0c). Given a
    /// target address, enumerates the process's readable regions + the static module
    /// range, then runs the pure PointerChainScanner to find restart-persistent
    /// calling chains (module base + offsets) that resolve to the target. The scan
    /// is strictly read-only (VirtualQueryEx-style region enumeration + ReadProcessMemory
    /// via the ProcessMemoryView bulk seam); it never writes to the target process.
    /// Writes the ranked chains to &lt;--dir&gt;/&lt;--out&gt; and prints them.
    /// </summary>
    private static int RunPointerScan(string[] args)
    {
        string processName = "EliteDangerous64";
        string? moduleName = null;
        long target = 0L;
        long explicitPid = 0L;
        string? dir = null;
        string outFile = "pointerscan.txt";
        int maxResults = 20;
        for (int i = 0; i < args.Length; i++)
        {
            void Arg(string flag, Action<string> set) { if (args[i] == flag && i + 1 < args.Length) set(args[i + 1]); }
            Arg("--process", v => processName = v);
            Arg("--module", v => moduleName = v);
            Arg("--dir", v => dir = v);
            Arg("--out", v => outFile = v);
            if (args[i] == "--pid" && i + 1 < args.Length
                && long.TryParse(args[i + 1], out long pidVal) && pidVal > 0)
                explicitPid = pidVal;
            if (args[i] == "--count" && i + 1 < args.Length
                && int.TryParse(args[i + 1], out int n) && n >= 1)
                maxResults = n;
            if (args[i] == "--target" && i + 1 < args.Length)
            {
                if (!TryParseHexAddress(args[i + 1], out target))
                {
                    Console.Error.WriteLine($"error: invalid --target address '{args[i + 1]}'");
                    return 2;
                }
            }
        }

        if (target <= 0L)
        {
            Console.Error.WriteLine("error: pointerscan requires --target <hex-address>");
            return 2;
        }

        // Resolve the live process and open a read-only view (never writes).
        var pid = explicitPid > 0 ? explicitPid : ProcessMemory.ResolvePid(processName);
        Console.WriteLine($"pointerscan process={processName} pid={(pid <= 0 ? "(none)" : pid.ToString())} target=0x{target:X}");
        if (pid <= 0)
        {
            Console.Error.WriteLine("error: target process not running — cannot scan");
            return 3;
        }

        using var view = ProcessMemory.Open(pid);
        if (view is null)
        {
            Console.Error.WriteLine("error: cannot open read-only view onto the process");
            return 3;
        }

        // Static module range anchors the restart-persistent chain.
        var modName = moduleName ?? processName;
        ModuleImage? module = ProcessModules.Find(pid, modName);
        if (module is null)
        {
            Console.Error.WriteLine($"error: module '{modName}' not resolvable for pid {pid}");
            return 3;
        }
        Console.WriteLine($"module {module.Value.Name} base=0x{module.Value.BaseAddress:X} size=0x{module.Value.Size:X}");

        var regions = ProcessRegions.ReadableOf(pid);
        if (regions.Count == 0)
        {
            Console.Error.WriteLine("error: no readable regions enumerated");
            return 3;
        }
        Console.WriteLine($"regions={regions.Count}");

        var trace = new PointerScanTrace();
        var chains = PointerChainScanner.Scan(module.Value, view, regions, target,
            new PointerScanConfig { MaxDepth = 5, MaxSitesPerLevel = 64, MaxTotalSites = 512 }, trace);

        var outDir = dir ?? Directory.GetCurrentDirectory();
        var outPath = Path.Combine(outDir, outFile);
        Directory.CreateDirectory(outDir);
        var sb = new System.Text.StringBuilder();
        sb.Append($"# pointerscan {DateTime.UtcNow:O}\n");
        sb.Append($"# target=0x{target:X} module={module.Value.Name} base=0x{module.Value.BaseAddress:X} size=0x{module.Value.Size:X}\n");
        sb.Append($"# scan trace: {trace}\n");
        if (chains.Count == 0) sb.Append("# NO restart-persistent chain found within bounds (address unreachable from a static module pointer)\n");
        for (int i = 0; i < Math.Min(maxResults, chains.Count); i++)
        {
            var c = chains[i];
            sb.Append($"{i + 1,3}. {c}\n");
        }
        File.WriteAllText(outPath, sb.ToString());
        Console.WriteLine($"=== ranked calling chains resolving to 0x{target:X} ===");
        if (chains.Count == 0) Console.WriteLine("(none found)");
        for (int i = 0; i < Math.Min(maxResults, chains.Count); i++)
            Console.WriteLine($"{i + 1,3}. {chains[i]}");
        Console.WriteLine($"chains={chains.Count} written={outPath}");
        return 0;
    }

    private static bool TryParseHexAddress(string s, out long value)
        => long.TryParse(s.Trim().TrimStart('0', 'x'), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out value)
           || long.TryParse(s.Trim(), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out value);

    // ---------------------------------------------------------------- memscan

    /// <summary>
    /// Headless SELF-VERIFICATION of the version-agnostic runtime memory location
    /// (t_3ff243e9 / SCOTT-DIRECTIVE): attach the SAME production composition the
    /// GUI memory toggle uses — ProcessMemoryViewProvider -> RetryingMemorySource
    /// -> MemoryBridge — to the live EliteDangerous64 process, sample it for a
    /// bounded capture, and dump every per-field diagnostic + the pointer-independent
    /// scan trace to a durable bridge.log next to the telemetry, then print it.
    /// Never guesses: it reports the actual attach outcome and the actual values
    /// read (or honest no-signal), so the shipped artifact is verified, not assumed.
    /// </summary>
    private static int RunMemScan(string[] args)
    {
        string? dir = null;
        int seconds = 12;
        double hz = 20.0;
        string? narrowBases = null;
        string channel = "all";
        string? telemetryDirOverride = null;
        string? mode = null; // "odyssey" | "horizons" | null => auto (defaults to Odyssey when table present)
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dir" && i + 1 < args.Length) dir = args[i + 1];
            if (args[i] == "--seconds" && i + 1 < args.Length)
                seconds = Math.Clamp(int.Parse(args[i + 1]), 1, 120);
            if (args[i] == "--hz" && i + 1 < args.Length)
                hz = Math.Clamp(double.Parse(args[i + 1]), 1.0, 100.0);
            if (args[i] == "--bases" && i + 1 < args.Length) narrowBases = args[i + 1];
            if (args[i] == "--channel" && i + 1 < args.Length) channel = args[i + 1];
            if (args[i] == "--telemetry" && i + 1 < args.Length) telemetryDirOverride = args[i + 1];
            if (args[i] == "--mode" && i + 1 < args.Length) mode = args[i + 1];
        }
        int ticks = (int)(seconds * hz);

        // t_eb9164be narrowing: an explicit survivor set (hex bases, comma-separated)
        // skips the full-memory re-walk on later passes and tracks ONLY those bases.
        var survivorBases = new List<long>();
        if (narrowBases is not null)
        {
            foreach (var tok in narrowBases.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (long.TryParse(tok.Trim(), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out long b))
                    survivorBases.Add(b);
            }
        }

        // W13 rework (t_eab859f7): this route used to hardcode GameVersion "4.4.1.1" and load
        // the bundled tables directly, so it could NEVER report a stale/unknown build. Read the
        // REAL live version (newest journal Fileheader) and serve through the SAME
        // version-matched picker as the GUI host.
        var liveVersion = EdMoza.Harness.Telemetry.GameVersionProbe.FromNewestJournal(dir)
            ?? EdMoza.Harness.Telemetry.GameVersionProbe.FromNewestJournal(
                EdMoza.Harness.LiveConnect.GameStateReader.ResolveTelemetryDir(null))
            ?? "";

        var mem = new MemoryRuntimeConfig(
            Enabled: true,
            ProcessName: "EliteDangerous64",
            Source: "wagnard-xml",
            GameVersion: liveVersion,   // the live journal build, never a hardcoded constant
            SampleHz: (int)hz,
            Force: MemoryForceConfig.Defaults());

        var log = new EventLog();
        var bridgeSinkFile = dir is not null
            ? Path.Combine(dir, "bridge.log")
            : Path.Combine(Directory.GetCurrentDirectory(), "bridge.log");
        // Durable log level is QUIET by default ("info"): engine start/stop, attach
        // metadata, FFB effect sends, errors and build identity land; the verbose
        // per-field sample dump is DEBUG-gated and therefore OFF unless raised with
        // --verbose / --log-level debug (operator directive 2026-09-29; card t_9428733f).
        log.AttachLogFile(new FileLogSink(bridgeSinkFile, level: MemScanLogLevel(args)));

        // W13 rework (t_eab859f7): the version-matched picker (data-dir → cache → bundled),
        // the SAME selection the GUI host performs, is run BEFORE the process attach so this
        // route can never scan a build it has no table for. The old code loaded the bundled
        // tables directly with a hardcoded GameVersion "4.4.1.1", so a stale/unknown live
        // build was undetectable here. A live build with no table is FATAL (exit 3), not
        // "run anyway with the stale set".
        var picker = new EdMoza.Memory.Offsets.VersionedOffsetPicker(
            log: m => log.LogLine(m, source: "offsets"));
        var pick = picker.Select(liveVersion.Length == 0 ? null : liveVersion);
        var match = EdMoza.Memory.Offsets.OffsetDataCatalog.Classify(liveVersion, pick.TableVersion);
        log.LogLine($"memscan live-version={(liveVersion.Length == 0 ? "(unknown)" : liveVersion)} " +
                    $"table={pick.TableVersion} source={pick.Source} verdict={pick.Verdict}",
            source: "memscan");
        if (!EdMoza.Memory.Offsets.OffsetDataCatalog.WillServe(match))
        {
            log.LogLine(
                $"memscan FATAL: no offset table for live {liveVersion} (best available {pick.TableVersion}) — " +
                "refusing to scan with a stale table (it would produce wrong forces); update offsets and retry",
                source: "memscan", level: "warn");
            Console.WriteLine($"memscan FATAL: no offset table for live {liveVersion} " +
                              $"(best available {pick.TableVersion})");
            Console.WriteLine($"bridge.log written: {bridgeSinkFile}");
            return 3;
        }

        var engine = new EffectEngine();
        var provider = EdMoza.Harness.LiveConnect.ProcessMemoryViewProvider.Instance();
        var pid = provider.ResolvePid(mem.ProcessName);
        var pidText = pid is null ? "(not-resolved)" : pid.ToString();
        log.LogLine($"memscan start process={mem.ProcessName} pid={pidText} ticks={ticks} hz={hz:F0}",
            source: "memscan");
        if (pid is null)
        {
            log.LogLine("memscan FATAL: EliteDangerous64 not running — cannot self-verify against live ED",
                source: "memscan");
            Console.WriteLine("memscan FATAL: EliteDangerous64 not running");
            Console.WriteLine($"bridge.log written: {bridgeSinkFile}");
            _ = engine;
            return 3;
        }

        // The exact production offset table (bundled Wagnard set) — SELECT the
        // correct game-mode section. t_96bd1749: the old code pinned tables[0]
        // (always the Horizons root), so Odyssey builds 4.4.1.x read the HORIZONS
        // chain and every read went dead. Odyssey is the current live mode here.
        // Select by section name; --mode overrides; auto prefers Odyssey.
        var tables = pick.Tables.ToList();
        if (tables.Count == 0) { log.LogLine("memscan FATAL: no bundled offset table", source: "memscan"); return 3; }
        // t_4538c22b: ENGINE single-sourced section selection — the SAME seam the GUI host
        // (HarnessHost.PlanOffsets) uses, so the memscan route and the production route can
        // never diverge on game mode. Auto-prefers Odyssey; --mode overrides; tables[0] only when
        // no matching section exists.
        var table = EdMoza.Memory.Offsets.OffsetDataCatalog.SelectGameModeTable(tables, mode);
        // t_4538c22b fix (judge round-1 CS8602): tables.Count is verified nonzero above, and
        // SelectGameModeTable only returns null for a null/empty list, so table is non-null here.
        log.LogLine("memscan offset-table section=" + table!.Section + " (available: " + string.Join(",", tables.Select(t => t.Section)) + ") mode-override=" + (mode ?? "auto"), source: "memscan");
        // W12 (t_ea1c11b8): same startup line as the GUI route — names the table
        // version ACTUALLY loaded (info level, greppable "mem: offsets ...").
        log.LogLine($"mem: offsets {table.GameVersion} ({table.Source})", source: "mem");

        // t_c58e1c60 / t_96bd1749 round-2 (judge FAIL): the bundled XML stores each chain's
        // FIRST offset relative to the game module base, but Base defaults to 0 — so the
        // walk read 0x5FAA950 as an absolute low address and every field went dead
        // (addr=0x0 raw=NaN). Resolve the live module base and anchor the table to it.
        var modBase = EdMoza.Memory.Offsets.ProcessModules.Find(pid.Value, mem.ProcessName);
        if (modBase is null)
        {
            log.LogLine("memscan FATAL: cannot resolve module base for '" + mem.ProcessName + "' pid=" + pid, source: "memscan");
            Console.WriteLine("memscan FATAL: cannot resolve module base for " + mem.ProcessName + " pid=" + pid);
            return 3;
        }
        table = table.WithBase(modBase.Value.BaseAddress);
        log.LogLine($"memscan module-base name={modBase.Value.Name} base=0x{modBase.Value.BaseAddress:X} size=0x{modBase.Value.Size:X} (anchored all chains)", source: "memscan");
        Console.WriteLine($"memscan module-base name={modBase.Value.Name} base=0x{modBase.Value.BaseAddress:X} size=0x{modBase.Value.Size:X}");
        // ONE-bounded pointer-independent re-scan (SmartOffsetLoader.RefreshOffsets).
        // R1: the per-field sink is DEBUG-gated plus ~1/s-throttled, so with the default
        // quiet "info" bridge.log these lines are OFF; under --verbose they FLOW into
        // bridge.log at the mandated rate (never a 20Hz flood), while the bounded ScanTrace
        // candidate+winner burst is passed through complete at every level. R3: a
        // whole-struct LiveReGate is applied on EVERY sampling tick against the locked struct.
        var retry = new RetryingMemorySource(provider, mem.ProcessName, table,
            () => EdMoza.Memory.Models.VehicleMode.Ship, log,
            clock: () => EventLogNow(), retryIntervalSec: 1.0,
            validateOffsets: true,
            diagnosticLog: RateLimitedFieldSink(log),
            liveRegate: new LiveReGate());
        var bridge = new MemoryBridge(engine, log, retry, mem, clock: () => EventLogNow());
        int ticksDone = 0;
        // t_eb9164be: track EVERY structural-match candidate across the capture so the
        // operator's maneuvers (stop -> Speed~0, boost -> Surge, yaw -> Yaw) reveal the
        // real struct. The tracker holds its own read-only view and scans candidates once,
        // then observes each live tick. Declared here (try-scope would drop it before the
        // post-capture report below).
        // t_09fec095: game-state is PART OF the discovery pass, not an operational precondition.
        // Read the journal-verified state (Status.json + newest journal tail) up front and score
        // candidates against it: a candidate whose Speed CONTRADICTS that state is hard-rejected
        // by the tracker's scorer (deterministic, pilot-independent). Never guess the state: if no
        // telemetry resolves, regime=Unknown and no speed-based rejection applies.
        string? telemetryDir = telemetryDirOverride ?? GameStateReader.ResolveTelemetryDir(null);
        var game = telemetryDir is not null
            ? GameStateReader.Read(telemetryDir)
            : EdMoza.Harness.LiveConnect.GameStateEvidence.None;
        log.LogLine($"game-state regime={game.Regime} verified-by={game.VerifiedBy} details={game.Details}",
            source: "memscan");
        Console.WriteLine($"GAME-STATE regime={game.Regime} verified-by={game.VerifiedBy}");

        MotionCandidateTracker? tracker = null;
        try
        {
            // Drive the bridge loop directly (no background thread): attach, then sample
            // for the capture duration at SampleHz. The MemoryBridge emits its own
            // change-gated raw sample line; the throttled per-field sink provides the R1
            // field-level lines (chain/addr/raw/gate). No double-sampling: bridge.Tick()
            // is the sole driver.
            retry.EnsureAttached(EventLogNow());
            if (retry.Attached)
            {
                // t_96bd1749: the tracker scans for the motion struct by its mode-aware float
                // signature. Feed it the SELECTED table's channel deltas so the candidate
                // signature matches the actual game mode (Odyssey), not the Horizons default.
                long[]? layoutDeltas = table.ChannelDeltasForMotion(); // single source (t_4538c22b), same as the GUI host
                log.LogLine("memscan tracker layout-deltas=" + (layoutDeltas is null ? "off" : string.Join(",", layoutDeltas!.Select(d => "0x" + d.ToString("X")))), source: "memscan");
                tracker = MotionCandidatesFor(provider, mem.ProcessName, mem.SampleHz, survivorBases, layoutDeltas);
                // Score this pass's candidates against the journal-verified game-state.
                if (tracker is not null) tracker.SetGameState(game.Regime);
            }
            for (int i = 0; i < ticks && retry.Attached; i++)
            {
                Thread.Sleep((int)(1000.0 / mem.SampleHz));
                bridge.Tick();
                // t_eb9164be: observe the candidate set at a decimated rate so reading every
                // structural match every tick can't blow the wall-clock budget. The operator's
                // maneuvers last seconds; ~4-5 Hz effective sampling resolves them cleanly.
                if (tracker != null && tracker.ShouldObserveThisTick())
                {
                    tracker.ObserveTick();
                    // t_e1df8409: once survivors narrow to <=10, STREAM a live per-tick readout
                    // of each survivor's Speed/Pitch/Roll/Yaw (plus the current game-state) so
                    // the operator can move the stick and WATCH which candidate's fields follow
                    // it. No prompts — it streams every observed tick; empty until narrowing.
                    if (tracker.CandidateCount >= 1
                        && tracker.CandidateCount <= MotionCandidateTracker.LiveReadoutMaxCandidates)
                    {
                        // t_e1df8409 (Review CRITICAL 2): headless self-verify memscan has NO journal
                        // feed / VehicleModeTracker, so the game-state here is scope-marked as a
                        // PLACEHOLDER — never relabel connection telemetry (bridge.State/Signals are
                        // health, not a game-state). The GUI live host passes the real journal mode.
                        var live = tracker.LiveReadoutTick("mode=ship (memscan placeholder: no journal feed)");
                        if (live.Length > 0)
                        {
                            log.LogLine(live, source: "mem");
                            foreach (var line in live.Split("\n"))
                                Console.WriteLine($"[{EventLogNow():0.0f}] {"mem",-8} {line}");
                        }
                    }
                }
                ticksDone++;
            }
        }
        finally
        {
            bridge.Dispose();
        }

        // t_eb9164be multi-candidate discrimination: print the response table of every
        // structural match tracked across the capture (stop -> Speed~0, boost -> Surge,
        // yaw -> Yaw). The operator performed those maneuvers during the window; the
        // report shows which candidate actually responded (the real struct) vs the
        // frozen wall family.
        if (tracker != null && tracker.CandidateCount > 0)
        {
            var rep = tracker.Report();
            log.LogLine(rep, source: "mem");
            foreach (var line in rep.Split("\n"))
                Console.WriteLine($"[{EventLogNow():0.0f}] {"mem",-8} {line}");
            // t_eb9164be narrowing: emit the survivor set for the maneuvered channel so the
            // caller feeds it back as --bases for the next pass (just pitch -> just roll ->
            // just yaw), collapsing the candidates to the real struct.
            if (channel != "all")
            {
                var surv = tracker.SurvivorsAfter(channel);
                var parts = surv.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                Console.WriteLine($"SURVIVORS {channel} count={parts.Length}: {surv}");
                log.LogLine($"survivors {channel} count={parts.Length}: {surv}", source: "mem");
            }
        }
        // Print every record including the per-field / scan-trace lines.
        Console.WriteLine($"memscan pid={pid} attach={(retry.Attached ? "OK" : "FAILED")} " +
            $"state={bridge.State} signals={bridge.Signals} ticks={ticksDone}");
        foreach (var r in log.Records())
            Console.WriteLine($"[{r.TimestampSec:0.0f}] {r.Source,-8} {r.Detail}");
        Console.WriteLine($"bridge.log written: {bridgeSinkFile}");
        return retry.Attached ? 0 : 3;
    }

    // ------------------------------------------------------------------ memlive

    /// <summary>
    /// DO-FIRST (t_a56ecb9e): empirically prove the read layer is LIVE (each call
    /// re-serves current process memory) or PINNED (a cached snapshot). Attaches a
    /// fresh read-only view, enumerates the readable writable regions, samples the
    /// largest ones TWICE a beat apart through <see cref="ReadLivenessProbe"/>, and
    /// counts changed 4-byte cells. A live reader churns somewhere in a big span; a
    /// pinned reader returns zero changed words across every pass. Optionally re-reads
    /// a strongest-candidate base (--focus) so a frozen candidate is provably either a
    /// genuine constant (span live, focus frozen) or an artifact of a pinned layer
    /// (span also frozen). Returns 0 live, 3 pinned/not-sampled.
    /// </summary>
    private static int RunMemLive(string[] args)
    {
        int passes = 4;
        int beatMs = 500;
        long focus = 0;
        string? dir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--passes" && i + 1 < args.Length)
                passes = Math.Clamp(int.Parse(args[i + 1]), 1, 60);
            if (args[i] == "--beat" && i + 1 < args.Length)
                beatMs = Math.Clamp(int.Parse(args[i + 1]), 0, 60_000);
            if (args[i] == "--focus" && i + 1 < args.Length)
                long.TryParse(args[i + 1], System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out focus);
            if (args[i] == "--dir" && i + 1 < args.Length) dir = args[i + 1];
        }

        var provider = EdMoza.Harness.LiveConnect.ProcessMemoryViewProvider.Instance();
        var pid = provider.ResolvePid("EliteDangerous64");
        if (pid is null)
        {
            Console.WriteLine("memlive FATAL: EliteDangerous64 not running — cannot prove liveness");
            return 3;
        }
        var view = provider.Attach("EliteDangerous64");
        if (view is null)
        {
            Console.WriteLine($"memlive FATAL: could not attach to EliteDangerous64 pid={pid}");
            return 3;
        }
        var regions = EdMoza.Memory.Offsets.SmartOffsetLoader.ReadableRegionsOf(view);
        if (regions is null || regions.Count == 0)
        {
            Console.WriteLine($"memlive FATAL: no readable regions enumerated for pid={pid}");
            return 3;
        }

        var probe = new ReadLivenessProbe(view);
        const int passProbe = 4;
        var result = probe.Probe(regions, passes: passProbe, beatMs: beatMs, focusAddress: focus);
        var log = dir is not null
            ? Path.Combine(dir, "memlive.log")
            : Path.Combine(Directory.GetCurrentDirectory(), "memlive.log");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        try { File.AppendAllText(log, DateTime.UtcNow.ToString("O") + "  " + result.Verdict("EliteDangerous64") + "\n"); }
        catch (Exception ex) { Console.Error.WriteLine("memlive (could not write log): " + ex.Message); }

        Console.WriteLine($"memlive pid={pid} passes={passProbe} beat={beatMs}ms focus=0x{focus:X}");
        Console.WriteLine($"  readable regions: {regions.Count}  (largest sampled: {result.LargestSampledBytes:N0} bytes)");
        Console.WriteLine($"  sampled words: {result.TotalSampledWords:N0}  changed: {result.TotalChangedWords:N0}  passes: {result.PassCount}");
        foreach (var p in result.Passes)
            Console.WriteLine($"  pass start=0x{p.Start:X} bytes={p.Bytes:N0} changedWords={p.ChangedWords}");
        if (focus > 0)
            Console.WriteLine($"  focus 0x{focus:X} Speed={probe.ReadFloatAt(focus):G4}");
        Console.WriteLine(result.Verdict("EliteDangerous64"));
        return result.Live ? 0 : 3;
    }

    // ------------------------------------------------------------------ t_eb9164be multi-candidate
    /// <summary>Attach a FRESH read-only view onto the still-running process and collect
    /// every structurally-match candidate base (MotionPatternScanner.ScanSignalCandidates) for
    /// multi-tick discrimination. The ScanConfig carries the live readable regions but sets the
    /// liveness sleep to 0 — the discriminator is the whole-capture tracking (MotionCandidateTracker),
    /// not a one-shot probe, so we never pay the 120 ms-per-candidate crawl that previously hung
    /// the scan. Returns null when the attach or the region enumeration fails.</summary>
    private static MotionCandidateTracker? MotionCandidatesFor(
        EdMoza.Harness.LiveConnect.MemoryViewProvider provider,
        string processName, double sampleHz, IReadOnlyList<long> survivorBases,
        long[]? layoutDeltas)
    {
        try
        {
            var view = provider.Attach(processName);
            if (view is null) return null;
            // Decimate so the effective tracker rate is ~4 Hz regardless of the capture Hz,
            // keeping several hundred candidates readable within the wall-clock budget.
            int observeEvery = Math.Max(1, (int)Math.Round(sampleHz / 4.0));
            // Narrowing pass: track only the survivor bases from a prior maneuver.
            if (survivorBases.Count > 0)
                return new MotionCandidateTracker(view, survivorBases, observeEvery, layoutDeltas);
            var regions = EdMoza.Memory.Offsets.SmartOffsetLoader.ReadableRegionsOf(view);
            if (regions is null || regions.Count == 0) return null;
            var cfg = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500.0f, surgeRef: 0.0f);
            cfg.ReadableRegions = regions;
            cfg.LivenessProbeDelayMs = 0;
            cfg.ChannelDeltas = layoutDeltas;
            return new MotionCandidateTracker(view, cfg, observeEvery);
        }
        catch (Exception) { return null; }
    }

    // ------------------------------------------------------------------ verbosity + R1 throttling

    /// <summary>Resolve the durable bridge.log level for memscan. DEFAULT is QUIET
    /// ("info"): engine start/stop, attach/metadata lines, FFB effect sends, errors and
    /// build identity land by default, but the verbose per-field sample dump
    /// ("field=... chain=... raw=...") is DEBUG-gated and therefore OFF. Raise with
    /// --verbose (or --log-level debug|trace) when deep per-axis telemetry is needed —
    /// the HIGH-verbosity mode must emit the same field/chain/raw lines the offset
    /// evidence standard relies on (docs/live-test-observations.md).</summary>
    internal static string MemScanLogLevel(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (a == "--verbose") return "debug";
            if (a == "--log-level" && i + 1 < args.Count)
            {
                switch (args[i + 1].Trim().ToLowerInvariant())
                {
                    case "debug":
                    case "trace":
                        return "debug";
                    case "info": return "info";
                    case "warn":
                    case "warning": return "warn";
                    case "error": return "error";
                    default: return "info";   // unknown -> quiet default
                }
            }
        }
        return "info";
    }

    private static readonly object _fieldDiagLock = new();
    // Per-field throttle timestamps (canonical field name -> last emit). The old
    // GLOBAL throttle let Speed (read first every tick) win every ~1s window and
    // starved Yaw/Roll/Pitch/Surge/Sway/Heave forever — so axis-diagnostic captures
    // only ever logged Speed. Throttling PER-FIELD keeps the durable log bounded
    // (~1 line/channel/sec, 7 channels max) while every axis surfaces, which is the
    // whole point of an axis-verification capture.
    private static readonly Dictionary<string, double> _fieldDiagLastAt = new();

    /// <summary>R1 sink wrapper (internal so the harness tests can assert the debug
    /// gating). Two classes of lines travel through it: (1) the per-field 20Hz read
    /// diagnostics (chain/addr/raw/gate), which are DEBUG level AND ~1/s-throttled so
    /// bridge.log isn't flooded at the quiet default; and (2) the ScanTrace
    /// candidate+winner lines, which are a BOUNDED one-shot burst at scan time and must
    /// land in bridge.log COMPLETE at EVERY level (R1: candidate AND winner lines in the
    /// durable file). Scan-trace lines are therefore passed through untouched at info;
    /// only the field lines are demoted to debug and rate-limited to ~1/s.</summary>
    internal static Action<string> RateLimitedFieldSink(EventLog log)
    {
        return s =>
        {
            // ScanTrace lines: bounded one-time burst — always ship (never throttle away
            // the winner, which is the keystone R1 evidence). Prefix distinguishes them
            // from the repeating 20Hz field lines.
            if (s.StartsWith("scan candidate", StringComparison.Ordinal) ||
                s.StartsWith("scan candidates", StringComparison.Ordinal) ||
                s.StartsWith("scan winner", StringComparison.Ordinal))
            {
                try { log.LogLine("scan " + s, source: "mem"); } catch (Exception) { }
                return;
            }

            // Per-field ~1/s throttle: give EACH channel its own slot so every axis
            // surfaces in the durable log (the global throttle starved all but Speed).
            // t_9428733f: demoted to DEBUG so at the quiet "info" default these lines are
            // OFF; they flow only under --verbose / --log-level debug (deep telemetry).
            var now = EventLogNow();
            var key = FieldNameOf(s);   // "field=Speed chain=..." -> "Speed"
            bool emit;
            lock (_fieldDiagLock)
            {
                if (!_fieldDiagLastAt.TryGetValue(key, out var lastAt)) lastAt = double.NegativeInfinity;
                emit = now >= lastAt + 1.0;
                if (emit) _fieldDiagLastAt[key] = now;
            }
            if (!emit) return;
            try { log.LogLine("field " + s, source: "mem", level: "debug"); } catch (Exception) { }
        };
    }

    /// <summary>Extract the canonical field name from a per-field diagnostic line
    /// ("field=Speed chain=..." -> "Speed"); unknown shape falls back to a shared
    /// bucket so it still throttles rather than flooding.</summary>
    private static string FieldNameOf(string s)
    {
        var p = s.IndexOf("field=", StringComparison.Ordinal);
        if (p < 0) return "(other)";
        var start = p + "field=".Length;
        var end = s.IndexOf(' ', start);
        return end < 0 ? s.Substring(start) : s.Substring(start, end - start);
    }

    /// <summary>Seconds since epoch via the harness clock convention.</summary>
    private static double EventLogNow() => DateTime.UtcNow.Ticks / 10_000_000.0;

    private static int ListScenarios()
    {
        var dir = ResolveScenariosDir();
        if (!Directory.Exists(dir))
        {
            Console.Error.WriteLine($"no scenarios dir at {dir} — run from repo root (./src/EdMoza.Harness)");
            return 1;
        }
        foreach (var f in Directory.EnumerateFiles(dir, "*.json").OrderBy(x => x))
        {
            var sc = ScenarioLoader.Parse(f);
            Console.WriteLine($"  {Path.GetFileNameWithoutExtension(f),-28} "
                + $"{sc.Steps.Count,3} causes  step={sc.ClockMs:F0}ms");
        }
        return 0;
    }

    /// <summary>Resolve the bundled fixtures/scenarios dir relative to the repo.</summary>
    private static string ResolveScenariosDir()
    {
        // Prefer a repo-root fixtures per the current working directory, then
        // walk up from the build output to the repo root.
        var cwd = Directory.GetCurrentDirectory();
        var cwdCandidate = Path.Combine(cwd, "fixtures", "scenarios");
        if (Directory.Exists(cwdCandidate)) return cwdCandidate;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "fixtures", "scenarios");
            if (Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(AppContext.BaseDirectory, "fixtures", "scenarios");
    }
}
