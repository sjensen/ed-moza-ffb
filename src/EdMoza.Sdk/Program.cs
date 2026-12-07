// ED-MOZA FFB write path CLI (M2, t_ba9e9ec1).
//
// Modes:
//   ffb-replay <scenario.json>   zero-HW: run a scenario through the whole
//                                write path and print the exact 603–610
//                                command stream a base would receive.
//   recipes                      list + validate the M2 effect recipes.
//   send <scenario.json> [--send]  run a scenario against real hardware via the
//                                MozaSdkAdapter (Windows + MOZA base required).
//   ffb-test                     fire each supported effect type without a game
//                                (hardware required; SDD §9.4).
//   live [--dir DIR]             the live→write bridge (t_f255ee6e): tail a
//                                running ED session's journal/Status and drive
//                                FFB on the base in real time until Ctrl+C
//                                (hardware + live ED telemetry required).
//
// The zero-HW mode needs no stick and no MOZA service — it proves the engine→
// command mapping deterministically on any machine.

using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using EdMoza.Harness.Replay;
using EdMoza.Sdk;
using EdMoza.Sdk.Mapping;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Native;
using EdMoza.Sdk.Write;
using System.Threading;

internal static class Program
{
    private const string Usage =
        "ED-MOZA FFB write path (M2)\n\n"
        + "USAGE:\n"
        + "  edmoza-sdk ffb-replay <scenario.json>     zero-HW: print 603-610 command stream\n"
        + "  edmoza-sdk recipes                        list + validate M2 effect recipes\n"
        + "  edmoza-sdk send <scenario.json> [--send]  drive real hardware (Windows + MOZA base)\n"
        + "               [--trace-successes]  also log every '-> OK' send line to adapter-trace.log (default: only FAILs)\n"
        + "  edmoza-sdk live [--dir DIR] [--trace-successes]  live ED journal -> FFB until Ctrl+C (M1->M2 bridge)\n"
        + "  edmoza-sdk ffb-test                       fire each effect type (hardware required)\n"
        + "  edmoza-sdk ffb-roll [--hold MS] [--mag M]  roll/aileron X-axis bind test (hardware required)\n"
        + "  edmoza-sdk ffb-fire --type <t> --mag <m> [--freq <hz>|--period <ms>] --dur <ms> --axis <x|y|both>\n"
        + "               [--dir <xdeg,ydeg>] [--hold] [--voice <id>]   fire an arbitrary effect on the base\n"
        + "               (no ED needed). Repeatable with new numbers. t: constant|sine|ramp|square|triangle|\n"
        + "               sawtoothUp|sawtoothDown|damper|spring|inertia|friction.\n"
        + "  edmoza-sdk ffb-save --voice <effectId> --type <t> --mag <m> [--freq <hz>|--period <ms>]\n"
        + "               --dur <ms> --axis <x|y|both> [--dir <xdeg,ydeg>] [--path <json>]   record the tuned voice as the new\n"
        + "               AUTHORITATIVE default (EffectTuning overlay) so the engine uses it next start.\n"
        + "  edmoza-sdk ffb-save --sc-thrust 0.6  record the in-system Supercruise surge/thrust pull scale (0.6 = gentler cruise)\n"
        + "  edmoza-sdk ffb-save --srv-thrust 0.6 [--path config.json]  record the SRV-ONLY surge dampening scale into config.json\n"
        + "               thrustVectors.srvSurgeScale (0.6 = default SRV Y/surge feel out of the box; lower dampens the Y/surge\n"
        + "               axis while driving an SRV; X/sway untouched). The GUI 'SRV Surge Scale' knob is the authoritative single\n"
        + "               source and wins on load (this CLI writes the SAME config field, so shown == run == tuned). No rebuild.\n"
        + "  edmoza-sdk ffb-save --srv-sway 0.6 [--path config.json]  record the SRV-ONLY sway/X dampening scale into config.json\n"
        + "               thrustVectors.srvSwayScale (0.6 = default SRV X/sway feel out of the box; lower dampens the X/sway\n"
        + "               Y/surge untouched). The GUI 'SRV Sway Scale (X)' knob is the authoritative single source and wins on load\n"
        + "               (this CLI writes the SAME config field, so shown == run == tuned). No rebuild.\n"
        + "  edmoza-sdk ffb-save --sway \"mag,periodMs,ratio,doubledAxis,phaseUnits\"  record the two-voice\n"
        + "               sideways-8 (infinity) tunnel-sway defaults (no rebuild) — doubledAxis y=Y-at-2x (∞) or x.\n"
        + "  edmoza-sdk ffb-save --glide-sway \"mag,periodMs,ratio,doubledAxis,phaseUnits\"  record the GLIDE\n"
        + "               infinity two-voice sway (URGENT preset defaults: 0.22*1.3 @ 600ms base) — no rebuild.\n"
        + "  edmoza-sdk ffb-sway [--glide] [--mag M] [--period BASEms] [--ratio R] [--doubled y|x] [--phase UNITS]\n"
        + "               [--hold]  fire the two-voice Lissajous sway LIVE on the base (--glide = the URGENT\n"
        + "               glide preset; feel-probe the figure-8 in-game, no ED for the tunnel variant).\n"
        + "  edmoza-sdk voice-list [--path <json>]  list the named voices (seed library + config \"voices:\")\n"
        + "  edmoza-sdk voice-test --voice <id> [--secs S] [--hold] [--path <json>]  fire a WHOLE named voice\n"
        + "               on the base live (composed-voice equivalent of ffb-fire; plays through the same\n"
        + "               engine cadence player + MasterGain). No ED needed. A continuous voice (e.g. the\n"
        + "               Hyperspace sway) plays a short burst then releases; --hold keeps it until Ctrl+C.\n"
        + "  edmoza-sdk voice-save --name <id> --seq \"type,mag,dur[,period,axis,dirx,diry,phase];…\"\n"
        + "               [--seq …] [--display-name <name>] [--path <json>]  persist a named voice into the\n"
        + "               config \"voices:\" section (non-destructive merge — every other field preserved).\n"
        + "               Repeat --seq for PARALLEL tracks. Then voice-test it, or the Configure UI lists it.\n"
        + "  edmoza-sdk voice-bind --event <eventOrFlag> --voice <id> [--path <json>]  bind a named voice to an\n"
        + "               action/event (journal name like MaterialCollected, or a flag edge like Gear:ON) so that\n"
        + "               event plays the composed voice — no rebuild (engine reads the same config).\n"
        + "               Pass --unbind to clear an existing binding (the voices section is preserved).\n";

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
        if (args.Length == 0) { Console.WriteLine(Usage); return 2; }

        switch (args[0])
        {
            case "ffb-replay": return FfbReplay(args.Skip(1).ToArray());
            case "recipes":    return ListRecipes();
            case "send":       return Send(args.Skip(1).ToArray());
            case "ffb-test":   return FfbTest(args.Skip(1).ToArray());
            case "ffb-hold":   return FfbHold(args.Skip(1).ToArray());
            case "ffb-circle": return FfbCircle(args.Skip(1).ToArray());
            case "ffb-thrust": return FfbThrust(args.Skip(1).ToArray());
            case "ffb-couple": return FfbCouple(args.Skip(1).ToArray());
            case "ffb-compass": return FfbCompass(args.Skip(1).ToArray());
            case "ffb-roll":   return FfbRoll(args.Skip(1).ToArray());
            case "ffb-fire":   return FfbFire(args.Skip(1).ToArray());
            case "ffb-sway":   return FfbSway(args.Skip(1).ToArray());
            case "ffb-save":   return FfbSave(args.Skip(1).ToArray());
            case "voice-list": return VoiceList(args.Skip(1).ToArray());
            case "voice-test": return VoiceTest(args.Skip(1).ToArray());
            case "voice-save": return VoiceSave(args.Skip(1).ToArray());
            case "voice-bind": return VoiceBind(args.Skip(1).ToArray());
            case "live":       return Live(args.Skip(1).ToArray());
            case "ffb-baseline": return FfbBaseline();
            case "probe":      return Probe();
            case "help" or "-h" or "--help": Console.WriteLine(Usage); return 0;
            default:
                Console.Error.WriteLine($"unknown command '{args[0]}'");
                Console.WriteLine(Usage);
                return 2;
        }
    }

    /// <summary>Zero-HW: replay a scenario and dump the deterministic command stream.</summary>
    private static int FfbReplay(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith("--"))
        {
            Console.Error.WriteLine("ffb-replay requires a scenario path");
            return 2;
        }

        var scenario = ScenarioLoader.Parse(args[0]);
        var recorder = new RecordingSink();
        var replay = new ZeroHardwareReplay(recorder);
        replay.RunFile(args[0]);
        var lines = recorder.Lines();

        Console.WriteLine($"# replay of '{scenario.Name}' — {scenario.Steps.Count} causes →");
        Console.WriteLine($"# {lines.Count} SDK commands (603-610), zero hardware");
        Console.WriteLine($"# col 1 = command id; remaining = SDK argument order");
        foreach (var line in lines) Console.WriteLine(line);
        return 0;
    }

    /// <summary>List and validate the requested ED effect recipes.</summary>
    private static int ListRecipes()
    {
        bool ok = Recipes.ValidateAll();
        foreach (var r in Recipes.All)
            Console.WriteLine($"  {r.Name,-24} {r.EffectType,-10} {r.Description}");
        Console.WriteLine(ok ? "\nall recipes resolve to a mapped effect + supported SDK type"
                             : "\nWARNING: one or more recipes did not validate");
        return ok ? 0 : 1;
    }

    /// <summary>Drive a scenario onto real hardware (Windows + MOZA base).</summary>
    private static int Send(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith("--"))
        {
            Console.Error.WriteLine("send requires a scenario path");
            return 2;
        }
        // t_dd5ca805: per-send '-> OK' trace lines are OFF unless the operator
        // asks for them (adapter-trace.log stays quiet at default; FAILs always log).
        bool traceSuccesses = args.Contains("--trace-successes");
        Console.WriteLine("send: initialising MozaSdkAdapter…");
        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        if (!adapter.ReadFfbEnable())
        {
            Console.Error.WriteLine("Main_CtrlFfbEnable is 0 — FFB disabled, not sending.");
            adapter.Shutdown();
            return 1;
        }

        adapter.ResetAndStartFfb();
        try
        {
            // Same driver as zero-HW, but routing to the hardware sink.
            var sink = new AdapterSink(adapter, traceSuccesses);
            var replay = new ZeroHardwareReplay(sink);
            replay.RunFile(args[0]);
            Console.WriteLine($"sent {sink.Sent} commands to the base");
            adapter.Control(FfbControlCode.StopAll);
            return 0;
        }
        finally
        {
            adapter.Shutdown();
        }
    }

    /// <summary>Fire each supported effect type briefly (SDD §9.4; hardware required).</summary>
    private static int FfbBaseline()
    {
        Console.WriteLine("ffb-baseline: open base (with discovery wait) + fire one constant effect.");
        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        Console.WriteLine($"ffb-baseline: base open (handle {adapter.Handle})");

        // The FfbEnable(312) read currently fails against this DeviceService
        // (SDK-internal deserialization timeout). Log it, don't hard-fail — the
        // baseline goal is to prove the send path moves the stick.
        try
        {
            bool en = adapter.ReadFfbEnable();
            Console.WriteLine($"ffb-baseline: Main_CtrlFfbEnable = {(en ? 1 : 0)}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ffb-baseline: FfbEnable read failed (non-fatal): {ex.Message}");
        }

        adapter.ResetAndStartFfb();
        try
        {
            int block = adapter.RegisterEffect(SignalToCommand.TypeCodeOf("constant"), 1);
            Console.WriteLine($"ffb-baseline: registered constant effect -> block {block}");
            adapter.SendConstant(block, 0.3, 500, "y");
            Console.WriteLine("ffb-baseline: sent constant 0.3 / 500ms on Y — stick should pulse NOW");
            adapter.EffectOperation(block, FfbOperation.Start);
            Thread.Sleep(800);
            adapter.EffectOperation(block, FfbOperation.Stop);
            adapter.EffectOperation(block, FfbOperation.Free);
            Console.WriteLine("ffb-baseline: effect fired, stopped, freed");
            return 0;
        }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }

    /// <summary>Hold a constant effect at a set magnitude for several seconds —
    /// answers "does the SDK push back and HOLD enough force to resist a pilot?"
    /// (vector-matched FFB feasibility, t_1d7927b1). Hardware required.</summary>
    private static int FfbHold(string[] args)
    {
        double mag = 1.0;          // default full scale
        int holdMs = 8000;         // default 8s hold
        string axis = "y";         // pitch
        int? rawMag = null;        // --raw N: bypass SdkScale cap, send raw int16 magnitude
        int dirX = 0, dirY = 0;    // --dirx/diry N: constant direction angle (Angle*100) for X/Y
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mag" && i + 1 < args.Length) mag = double.Parse(args[i + 1]);
            else if (args[i] == "--hold" && i + 1 < args.Length) holdMs = int.Parse(args[i + 1]);
            else if (args[i] == "--axis" && i + 1 < args.Length) axis = args[i + 1];
            else if (args[i] == "--raw" && i + 1 < args.Length) rawMag = int.Parse(args[i + 1]);
            else if (args[i] == "--dirx" && i + 1 < args.Length) dirX = int.Parse(args[i + 1]);
            else if (args[i] == "--diry" && i + 1 < args.Length) dirY = int.Parse(args[i + 1]);
        }

        Console.WriteLine(rawMag is null
            ? $"ffb-hold: constant mag={mag:F2} hold={holdMs}ms axis={axis} — push against it."
            : $"ffb-hold: constant RAW int16={rawMag} hold={holdMs}ms axis={axis} — push against it (past the 10000 cap).");
        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        try { adapter.ReadFfbEnable(); } catch (Exception ex) { Console.WriteLine($"ffb-hold: FfbEnable read failed (non-fatal): {ex.Message}"); }

        adapter.ResetAndStartFfb();
        try
        {
            int code = SignalToCommand.TypeCodeOf("constant");
            int block = adapter.RegisterEffect(code, 1);
            if (block == 0) { Console.Error.WriteLine("register constant failed"); return 1; }
            // Build the constant command: scaled OR raw int16 magnitude.
            FfbCommand cmd;
            if (rawMag is not null)
            {
                int bits = AxisBits.Parse(axis).Packed;
                var payload = new FfbConstant(block, rawMag.Value, holdMs, bits, dirX, dirY);
                cmd = new FfbCommand(FfbCommandIds.Constant, payload.ToArguments());
            }
            else
            {
                cmd = SignalCommand.constant(block, mag, holdMs, axis);
            }
            adapter.SendSync(cmd);
            Console.WriteLine($"ffb-hold: payload 604 [{string.Join(" ", cmd.Arguments.Select(a => a.Value))}] -> sent");
            adapter.EffectOperation(block, FfbOperation.Start);
            Console.WriteLine($"ffb-hold: constant active on {axis} — HOLDING. Push against it now.");
            for (int t = 0; t < holdMs; t += 1000)
            {
                Thread.Sleep(1000);
                Console.WriteLine($"  ... {t + 1000}ms elapsed ({(rawMag is not null ? $"raw={rawMag}" : $"mag={mag:F2}")})");
            }
            adapter.EffectOperation(block, FfbOperation.Stop);
            adapter.EffectOperation(block, FfbOperation.Free);
            Console.WriteLine("ffb-hold: released.");
            return 0;
        }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }

    /// <summary>
    /// FIRE AN ARBITRARY EFFECT on the base — the operator's live-tune tool
    /// (ffb-fire, priority 2026-10-16). Opens the base, registers + programs +
    /// starts the requested voice, holds it (one-shot for the given duration, or
    /// press-and-hold with --hold), then stops/frees cleanly. Repeatable with new
    /// numbers — each call re-opens and fires fresh, so the operator can iterate
    /// in seconds. No Elite Dangerous needed.
    /// Args: --type constant|ramp|sine|square|triangle|sawtoothUp|sawtoothDown|
    ///       damper|spring|inertia|friction
    ///       --mag <double>  --freq <hz> (or --period <ms>)  --dur <ms>
    ///       --axis x|y|both  [--dir <xdeg,ydeg>]  [--hold]  [--count N]
    /// </summary>
    private static int FfbFire(string[] args)
    {
        string type = "sine";
        double mag = 0.3;
        double freq = 0;      // 0 = no override
        long period = 0;
        int durMs = 500;
        string axis = "y";
        int dirX = 0, dirY = 0;
        bool hold = false;
        int count = 1;
        string? voice = null;
        string? seq = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--type" && i + 1 < args.Length) type = args[++i];
            else if (args[i] == "--mag" && i + 1 < args.Length) mag = double.Parse(args[++i]);
            else if (args[i] == "--freq" && i + 1 < args.Length) freq = double.Parse(args[++i]);
            else if (args[i] == "--period" && i + 1 < args.Length) period = long.Parse(args[++i]);
            else if (args[i] == "--dur" && i + 1 < args.Length) durMs = int.Parse(args[++i]);
            else if (args[i] == "--axis" && i + 1 < args.Length) axis = args[++i];
            else if (args[i] == "--dir" && i + 1 < args.Length)
            {
                var parts = args[++i].Split(',');
                dirX = int.Parse(parts[0].Trim());
                dirY = parts.Length > 1 ? int.Parse(parts[1].Trim()) : 0;
            }
            else if (args[i] == "--hold") hold = true;
            else if (args[i] == "--count" && i + 1 < args.Length) count = Math.Max(1, int.Parse(args[++i]));
            else if (args[i] == "--voice" && i + 1 < args.Length) voice = args[++i];
            else if (args[i] == "--seq") seq = (i + 1 < args.Length) ? args[++i] : "";
            else { Console.Error.WriteLine($"ffb-fire: unknown option '{args[i]}'"); return 2; }
        }

        // Frequency is the primary knob; --period (ms) overrides it when given.
        long effPeriod = period > 0 ? period
            : freq > 0 ? SignalToCommand.FrequencyToPeriodMs(freq)
            : 0;
        string effectName = voice ?? $"tune:{type}";
        var spec = HarnessEffectBuilder.Build(effectName, true, type, mag, durMs, axis,
            frequencyHz: 0, periodMsOverride: (int)effPeriod)
            ?? new EffectSpec(effectName, type, mag, durMs, axis, false, (int)(effPeriod > 0 ? effPeriod : 200));

        Console.WriteLine($"ffb-fire: {type} mag={mag:F3}{(freq > 0 ? $" freq={freq}Hz" : "")}{(effPeriod > 0 ? $" period={effPeriod}ms" : "")} dur={durMs}ms axis={axis} dir=({dirX},{dirY}) hold={hold} x{count} — opening base…");

        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        try { adapter.ReadFfbEnable(); } catch (Exception ex) { Console.WriteLine($"ffb-fire: FfbEnable read failed (non-fatal): {ex.Message}"); }
        adapter.ResetAndStartFfb();
        // Build the shot list: a --seq timeline (phase;phase;...) plays every phase
        // back-to-back in THIS single base open (no per-phase re-open, so it reads
        // as one continuous action, not separate bumps). Otherwise repeat the single
        // spec `count` times. Phase format: "type,mag,dur;type,mag,dur;..."
        List<EffectSpec> shots = new();
        if (!string.IsNullOrEmpty(seq))
        {
            foreach (var raw in seq.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = raw.Split(',');
                if (p.Length < 3) { Console.Error.WriteLine($"ffb-fire: bad seq phase '{raw}' (type,mag,dur)"); return 2; }
                double pmag = double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture);
                int pdur = int.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture);
                int pperiod = p.Length > 3 ? int.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture) : (int)(effPeriod > 0 ? effPeriod : 200);
                shots.Add(new EffectSpec($"seq:{p[0]}", p[0], pmag, pdur, axis, false, pperiod));
            }
            Console.WriteLine($"ffb-fire: sequence of {shots.Count} phases, one base open — {string.Join(" -> ", shots.Select(s => $"{s.EffectType} {s.Magnitude:F2}/{s.DurationMs}ms"))} axis={axis} dir=({dirX},{dirY})");
        }
        else
        {
            for (int n = 0; n < count; n++) shots.Add(spec);
        }

        try
        {
            var firer = new EffectTestFirer(adapter);
            for (int i = 0; i < shots.Count; i++)
            {
                var s = shots[i];
                int block = firer.Fire(s, dirX, dirY);
                Console.WriteLine($"ffb-fire[{i + 1}/{shots.Count}]: {s.EffectType} mag={s.Magnitude:F3} dur={s.DurationMs}ms axis={s.Axis} on block #{block}");
                if (hold && shots.Count == 1)
                {
                    Console.WriteLine("ffb-fire: HOLDING. Press Ctrl+C to release.");
                    WaitForCtrlC();
                    firer.ReleaseNow();
                    Console.WriteLine("ffb-fire: released.");
                    break;
                }
                if (i < shots.Count - 1)
                {
                    // Play each phase for its full duration, then the next Fire
                    // supersedes (stop+free) it on the same base — continuous gesture.
                    int wait = s.DurationMs > 0 ? s.DurationMs : 1000;
                    Thread.Sleep(wait);
                }
                else if (s.DurationMs > 0)
                {
                    Thread.Sleep(s.DurationMs); // let the last phase finish
                }
            }
            return 0;
        }
        catch (OperationCanceledException) { return 0; }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }

    /// <summary>
    /// FIRE the two-voice Lissajous tunnel sway live (ffb-sway, t_hyperspaceLissajous)
    /// — the operator's feel-probe for the sideways-8. Opens the base, registers TWO
    /// periodic voices on TWO blocks (X at f with DirX 9000, Y at 2f with DirY 0 fwd),
    /// starts them together, holds (one-shot or --hold), then releases both together so
    /// no single axis force is left stuck. Reads the sway config from
    /// EffectTuning.ResolveSpaceTurbulenceSway (recorded --sway overlay or defaults).
    /// Args: [--mag double] [--period ms] [--ratio double] [--doubled y|x] [--phase units]
    ///       [--hold] [--secs S]. No Elite Dangerous needed.
    /// </summary>
    private static int FfbSway(string[] args)
    {
        // t_glide_inf: --glide fires the GLIDE infinity sway (the SAME two-voice
        // figure-8 but with the URGENT preset — faster base period + harder
        // amplitude from EffectTuning.ResolveGlideSway) so the operator can feel
        // the glide ∞ and A/B it in-game before recording.
        bool glide = false;
        if (args.Length > 0 && string.Equals(args[0], "--glide", StringComparison.OrdinalIgnoreCase))
        {
            glide = true;
            args = args.Skip(1).ToArray();
        }
        var cfg = glide ? EffectTuning.ResolveGlideSway() : EffectTuning.ResolveSpaceTurbulenceSway();
        double mag = cfg.MagnitudeX;
        long basePeriod = cfg.BasePeriodMs;
        double ratio = cfg.FrequencyRatio;
        string doubled = cfg.DoubledAxis;
        int phaseUnits = cfg.PhaseUnits;
        bool hold = false;
        int secs = 9;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mag" && i + 1 < args.Length) mag = double.Parse(args[++i]);
            else if (args[i] == "--period" && i + 1 < args.Length) basePeriod = long.Parse(args[++i]);
            else if (args[i] == "--ratio" && i + 1 < args.Length) ratio = double.Parse(args[++i]);
            else if (args[i] == "--doubled" && i + 1 < args.Length) doubled = args[++i];
            else if (args[i] == "--phase" && i + 1 < args.Length) phaseUnits = int.Parse(args[++i]);
            else if (args[i] == "--hold") hold = true;
            else if (args[i] == "--secs" && i + 1 < args.Length) secs = Math.Max(1, int.Parse(args[++i]));
            else { Console.Error.WriteLine($"ffb-sway: unknown option '{args[i]}'"); return 2; }
        }
        int tx = Math.Max(1, (int)basePeriod);
        int ty = Math.Max(1, (int)Math.Round(tx / Math.Max(1.0, ratio)));
        bool doubleX = string.Equals(doubled, SpaceTurbulenceSwayConfig.DoubledX, StringComparison.OrdinalIgnoreCase);
        int xPeriod = doubleX ? ty : tx;   // which axis runs at the 2x-fast period
        int yPeriod = doubleX ? tx : ty;
        int xPhase = doubleX ? phaseUnits : 0;
        int yPhase = doubleX ? 0 : phaseUnits;

        Console.WriteLine($"{(glide ? "ffb-gsway" : "ffb-sway")}: {(glide ? "GLIDE " : "")}X sine {mag:F3}/{xPeriod}ms DirX9000 phase{xPhase} + " +
            $"Y sine {mag:F3}/{yPeriod}ms DirY0 phase{yPhase} — {SecsDescription(secs)} — opening base…");

        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        try { adapter.ReadFfbEnable(); } catch (Exception ex) { Console.WriteLine($"ffb-sway: FfbEnable read failed (non-fatal): {ex.Message}"); }
        adapter.ResetAndStartFfb();
        try
        {
            int code = SignalToCommand.TypeCodeOf("sine");
            int xBits = AxisBits.Parse("x").Packed;
            int yBits = AxisBits.Parse("y").Packed;
            int durMs = hold ? 60000 : secs * 1000;

            int bx = adapter.RegisterEffect(code, 1);
            int by = adapter.RegisterEffect(code, 2);
            if (bx == 0 || by == 0) { Console.Error.WriteLine("ffb-sway: register failed"); return 1; }

            // Sync start: send BOTH voice params, then start BOTH blocks (like the
            // engine's EngageSpaceTurbulence — together, whole figure).
            adapter.SendSync(new FfbCommand(FfbCommandIds.Periodic,
                new FfbPeriodic(bx, SdkScale.Magnitude(mag), 0, xPhase, xPeriod, durMs, xBits, ThrustVector.DirX_Left, 0).ToArguments()));
            adapter.SendSync(new FfbCommand(FfbCommandIds.Periodic,
                new FfbPeriodic(by, SdkScale.Magnitude(mag), 0, yPhase, yPeriod, durMs, yBits, 0, ThrustVector.DirY_Forward).ToArguments()));
            adapter.EffectOperation(bx, FfbOperation.Start);
            adapter.EffectOperation(by, FfbOperation.Start);

            if (hold)
            {
                Console.WriteLine("ffb-sway: HOLDING. Press Ctrl+C to release.");
                WaitForCtrlC();
            }
            else
            {
                Thread.Sleep(durMs);
            }
            // Sync release: stop BOTH blocks together (no stuck single-axis force).
            adapter.EffectOperation(bx, FfbOperation.Stop);
            adapter.EffectOperation(by, FfbOperation.Stop);
            adapter.EffectOperation(bx, FfbOperation.Free);
            adapter.EffectOperation(by, FfbOperation.Free);
            Console.WriteLine("ffb-sway: released (both voices).");
            return 0;
        }
        catch (OperationCanceledException) { return 0; }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }

    private static string SecsDescription(int secs) => $"{secs}s{(secs == 1 ? "" : "s")} hold";

    // ------------------------------------------------------------ V4 voices

    /// <summary>voice-list [--path <json>] — list the named voice library (seed +
    /// any config "voices:" overrides) the test surface fires.</summary>
    private static int VoiceList(string[] args)
    {
        string? path = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--path" && i + 1 < args.Length) path = args[++i];
            else { Console.Error.WriteLine($"voice-list: unknown option '{args[i]}'"); return 2; }
        }
        var voices = NamedVoiceCommands.LoadVoices(path);
        var lines = NamedVoiceCommands.RenderVoiceList(voices);
        Console.WriteLine($"voice-list: {lines.Count} named voice(s)"
            + (path is not null ? $" (config: {path})" : ""));
        foreach (var line in lines) Console.WriteLine($"  {line}");
        var bindings = NamedVoiceCommands.LoadVoiceBindings(path);
        if (bindings.Count > 0)
        {
            Console.WriteLine($"voice-list: {bindings.Count} event/flag binding(s) (voiceBindings):");
            foreach (var b in NamedVoiceCommands.RenderVoiceBindings(bindings))
                Console.WriteLine($"  {b}");
        }
        return 0;
    }

    /// <summary>
    /// voice-test --voice &lt;id&gt; [--secs S] [--hold] [--path &lt;json&gt;] — fire a WHOLE
    /// named voice on the base (composed-voice equivalent of ffb-fire). Routes through
    /// the engine's PlayVoice → SignalRouter → AdapterSink, so the exact V1 cadence /
    /// V2 parallel player + MasterGain the live engine uses are what the operator feels.
    /// A finite voice plays its timeline then releases; a continuous (held) voice plays a
    /// short burst by default (--secs) or holds until Ctrl+C (--hold). No ED needed.
    /// </summary>
    private static int VoiceTest(string[] args)
    {
        string? voice = null;
        string? path = null;
        bool hold = false;
        int secs = 3;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--voice" && i + 1 < args.Length) voice = args[++i];
            else if (args[i] == "--path" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--hold") hold = true;
            else if (args[i] == "--secs" && i + 1 < args.Length) secs = Math.Max(1, int.Parse(args[++i]));
            else { Console.Error.WriteLine($"voice-test: unknown option '{args[i]}'"); return 2; }
        }
        if (string.IsNullOrWhiteSpace(voice))
        {
            Console.Error.WriteLine("voice-test: --voice <id> is required (see voice-list).");
            return 2;
        }
        var voices = NamedVoiceCommands.LoadVoices(path);
        string? refusal = NamedVoiceCommands.RefusalFor(voices, voice);
        if (refusal is not null)
        {
            Console.Error.WriteLine($"voice-test: {refusal}");
            return 2;
        }

        Console.WriteLine($"voice-test: '{voice}' — opening base…");
        using var firer = new VoiceTestFirer();
        try
        {
            firer.Open();
            var result = firer.Fire(voices, voice);
            if (!result.Played)
            {
                Console.Error.WriteLine($"voice-test: {result.Refusal}");
                return 2;
            }
            if (hold)
            {
                Console.WriteLine($"voice-test: '{voice}' HOLDING. Press Ctrl+C to release.");
                WaitForCtrlC();
                firer.Release();
            }
            else
            {
                string runDesc = result.Continuous
                    ? $"continuous — playing {secs}s burst"
                    : $"finite {result.TotalMs}ms timeline";
                Console.WriteLine($"voice-test: '{voice}' fired ({runDesc}); releasing…");
                firer.WaitAndRelease(result, result.Continuous ? secs * 1000 : (int?)null);
            }
            Console.WriteLine($"voice-test: released (no force left on the base).");
            return 0;
        }
        catch (OperationCanceledException) { return 0; }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"voice-test: hardware error: {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// voice-save --name &lt;id&gt; --seq "type,mag,dur[,period,axis,dirx,diry,phase];…"
    /// [--seq …] [--display-name &lt;name&gt;] [--path &lt;json&gt;] — persist a named voice into
    /// the config "voices:" section (the same surface the Configure UI lists and tests).
    /// Each --seq is ONE TRACK (a sequence of timed primitives); repeat --seq for
    /// PARALLEL tracks (e.g. the two-track Hyperspace sway). The write is a NON-DESTRUCTIVE
    /// merge: every other field of the config is preserved. voice-test it afterwards.
    /// </summary>
    private static int VoiceSave(string[] args)
    {
        string? name = null;
        string? displayName = null;
        string? path = null;
        var tracks = new List<List<VoiceStep>>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--name" && i + 1 < args.Length) name = args[++i];
            else if (args[i] == "--display-name" && i + 1 < args.Length) displayName = args[++i];
            else if (args[i] == "--path" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--seq" && i + 1 < args.Length)
            {
                var steps = new List<VoiceStep>();
                foreach (var raw in args[++i].Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = raw.Split(',');
                    if (p.Length < 3)
                    {
                        Console.Error.WriteLine($"voice-save: bad step '{raw}' (type,mag,dur[,period,axis,dirx,diry,phase])");
                        return 2;
                    }
                    double pmag = double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture);
                    int pdur = int.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture);
                    int pperiod = p.Length > 3 ? int.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture) : 200;
                    string paxis = p.Length > 4 ? p[4].Trim() : "y";
                    int pdirx = p.Length > 5 ? int.Parse(p[5], System.Globalization.CultureInfo.InvariantCulture) : 0;
                    int pdiry = p.Length > 6 ? int.Parse(p[6], System.Globalization.CultureInfo.InvariantCulture) : 0;
                    int pphase = p.Length > 7 ? int.Parse(p[7], System.Globalization.CultureInfo.InvariantCulture) : 0;
                    steps.Add(new VoiceStep(p[0], pmag, pdur, pperiod, paxis, pdirx, pdiry, pphase));
                }
                if (steps.Count == 0)
                {
                    Console.Error.WriteLine("voice-save: --seq produced no steps (empty string?)");
                    return 2;
                }
                tracks.Add(steps);
            }
            else { Console.Error.WriteLine($"voice-save: unknown option '{args[i]}'"); return 2; }
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine("voice-save: --name <id> is required (e.g. --name cargo_collect).");
            return 2;
        }
        if (tracks.Count == 0)
        {
            Console.Error.WriteLine("voice-save: at least one --seq \"type,mag,dur[,period,axis,dirx,diry,phase]\" is required; repeat --seq for parallel tracks.");
            return 2;
        }
        var voice = new Voice(string.IsNullOrEmpty(displayName) ? name : displayName,
            VoiceLibrary.BlockAuto, tracks.Select(t => new VoiceTrack(t)).ToArray());
        string cfgPath = path ?? "config.json";
        bool ok = NamedVoiceCommands.WriteVoiceToConfig(cfgPath, name, voice);
        if (!ok)
        {
            Console.Error.WriteLine($"voice-save: FAILED to write {cfgPath} (not found / not writable).");
            return 1;
        }
        Console.WriteLine($"voice-save: persisted '{name}' ({tracks.Count} track(s)) -> {cfgPath} voices.{name}");
        foreach (var (ti, track) in tracks.Select((t, i) => (i, t)))
            Console.WriteLine($"  track {ti + 1}: " + string.Join(" -> ", track.Select(s =>
                $"{s.Type} {s.Mag:F3}/{s.DurMs}ms{(s.PeriodMs != 200 ? $"@{s.PeriodMs}ms" : "")} ax={s.Axis} dir=({s.DirX},{s.DirY}){(s.Phase != 0 ? $" ph={s.Phase}" : "")}")));
        Console.WriteLine($"voice-save: try `edmoza-sdk voice-test --voice {name}` to feel it on the rig.");
        return 0;
    }

    /// <summary>
    /// voice-bind --event &lt;eventOrFlag&gt; --voice &lt;id&gt; [--path &lt;json&gt;] — bind a named
    /// voice to an action/event (a journal name like MaterialCollected / FSDJump, or a
    /// flag transition like Gear:ON) in the config "voiceBindings:" section, so THAT
    /// event plays the composed voice. No rebuild: the engine reads the same config.
    /// Pass --unbind to clear an existing binding (the "voices:" section is preserved).
    /// The voice id is validated against the merged library before persisting; an
    /// unknown voice is refused (exit code 2) and never reaches the config.
    /// </summary>
    private static int VoiceBind(string[] args)
    {
        string? eventOrFlag = null;
        string? voiceId = null;
        string? path = null;
        bool unbind = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--event" && i + 1 < args.Length) eventOrFlag = args[++i];
            else if (args[i] == "--voice" && i + 1 < args.Length) voiceId = args[++i];
            else if (args[i] == "--path" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--unbind") unbind = true;
            else { Console.Error.WriteLine($"voice-bind: unknown option '{args[i]}'"); return 2; }
        }
        if (string.IsNullOrWhiteSpace(eventOrFlag))
        {
            Console.Error.WriteLine("voice-bind: --event <eventOrFlag> is required (e.g. MaterialCollected, FSDJump, or Gear:ON).");
            return 2;
        }
        if (!unbind && string.IsNullOrWhiteSpace(voiceId))
        {
            Console.Error.WriteLine("voice-bind: --voice <id> is required (or --unbind to clear the binding).");
            return 2;
        }
        string cfgPath = path ?? "config.json";
        // Validate the voice against the merged library BEFORE persisting, so a typo'd
        // (or FSD-charge-sweep seam) id never lands in the config as a dead binding.
        if (!unbind && voiceId is not null)
        {
            var voices = NamedVoiceCommands.LoadVoices(path);
            var voiceRefusal = NamedVoiceCommands.RefusalFor(voices, voiceId);
            if (voiceRefusal is not null)
            {
                Console.Error.WriteLine($"voice-bind: cannot bind '{eventOrFlag}' -> '{voiceId}': {voiceRefusal}");
                return 2;
            }
        }
        bool ok = NamedVoiceCommands.WriteVoiceBindingToConfig(cfgPath, eventOrFlag, unbind ? null : voiceId);
        if (!ok)
        {
            Console.Error.WriteLine($"voice-bind: FAILED to write {cfgPath} (not found / not writable).");
            return 1;
        }
        if (unbind)
        {
            Console.WriteLine($"voice-bind: removed the '{eventOrFlag}' binding from -> {cfgPath} voiceBindings.");
        }
        else
        {
            Console.WriteLine($"voice-bind: bound '{eventOrFlag}' -> '{voiceId}' ({cfgPath} voiceBindings.{eventOrFlag});");
            Console.WriteLine($"voice-bind: the event now plays the composed voice; run `edmoza-sdk voice-test --voice {voiceId}` to feel it on the rig.");
        }
        return 0;
    }

    /// <summary>
    /// RECORD a tuned voice as the new AUTHORITATIVE default (ffb-save, priority
    /// 2026-10-16). Writes the given params into the EffectTuning single-source-of-
    /// truth overlay (persisted so the engine / GUI uses them on next start) — so a
    /// voice the operator just felt and liked becomes the default for next run.
    /// Args: --voice <effectId> --type <t> --mag <m> [--freq <hz>|--period <ms>]
    ///       --dur <ms> --axis <x|y|both> [--state deploy|retract] [--path <json>]
    /// Note: --voice CargoScoopDeploy / CargoScoopRetract retune the hydraulic scoop.
    /// For a MULTI-PHASE scoop gesture pass --seq "type,mag,dur[,period];type,mag,dur[,period];…"
    /// (mirrors ffb-fire --seq); the whole timeline replaces the compiled scoop
    /// gesture so the operator edits phase VALUES in a file with no rebuild.
    /// </summary>
    private static int FfbSave(string[] args)
    {
        string? voice = null;
        string type = "sine";
        double mag = 0.3;
        double freq = 0;
        long period = 0;
        int durMs = 0;
        string axis = "y";
        int dirX = 0, dirY = 0;
        string? path = null;
        string? seq = null;
        string? swaySpec = null;
        string? glideSwaySpec = null;
        double? scThrustScale = null;
        double? srvThrustScale = null;
        double? srvSwayScale = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--voice" && i + 1 < args.Length) voice = args[++i];
            else if (args[i] == "--type" && i + 1 < args.Length) type = args[++i];
            else if (args[i] == "--mag" && i + 1 < args.Length) mag = double.Parse(args[++i]);
            else if (args[i] == "--freq" && i + 1 < args.Length) freq = double.Parse(args[++i]);
            else if (args[i] == "--period" && i + 1 < args.Length) period = long.Parse(args[++i]);
            else if (args[i] == "--dur" && i + 1 < args.Length) durMs = int.Parse(args[++i]);
            else if (args[i] == "--axis" && i + 1 < args.Length) axis = args[++i];
            else if (args[i] == "--dir" && i + 1 < args.Length)
            {
                var parts = args[++i].Split(',');
                dirX = int.Parse(parts[0].Trim());
                dirY = parts.Length > 1 ? int.Parse(parts[1].Trim()) : 0;
            }
            else if (args[i] == "--path" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--seq") seq = (i + 1 < args.Length) ? args[++i] : "";
            else if (args[i] == "--sway") swaySpec = (i + 1 < args.Length) ? args[++i] : "";
            else if (args[i] == "--glide-sway") glideSwaySpec = (i + 1 < args.Length) ? args[++i] : "";
            else if (args[i] == "--sc-thrust" && i + 1 < args.Length) scThrustScale = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else if (args[i] == "--srv-thrust" && i + 1 < args.Length) srvThrustScale = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else if (args[i] == "--srv-sway" && i + 1 < args.Length) srvSwayScale = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else { Console.Error.WriteLine($"ffb-save: unknown option '{args[i]}'"); return 2; }
        }

        // v3.4 (t_srv_surge): record the SRV-ONLY surge dampening scale into the SAME
        // config.json the GUI "SRV Surge Scale" knob edits (thrustVectors.srvSurgeScale).
        // GUI config is the authoritative single source and wins on load; this CLI writes
        // that same field so shown == run == tuned. 0.6 = default out-of-the-box dampening;
        // lower dampens the Y/surge axis ONLY while driving an SRV (X/sway untouched).
        // Patches the JSON field in place so every other persisted value is preserved.
        if (srvThrustScale is { } srv)
        {
            string cfgPath = path ?? "config.json";
            double clamped = Math.Max(0.0, Math.Min(2.0, srv));
            bool ok = WriteSrvScaleToConfig(cfgPath, "srvSurgeScale", clamped);
            Console.WriteLine(ok
                ? $"ffb-save: recorded 'SRV Surge Scale' = {clamped:F3}x -> {cfgPath} (thrustVectors.srvSurgeScale; GUI knob is authoritative, engine dampens SRV surge->Y only)"
                : $"ffb-save: FAILED to write {cfgPath} (config.json not found / not writable)");
            return ok ? 0 : 1;
        }

        // v3.4.1 (t_srv_sway): record the SRV-ONLY sway/X dampening scale into the SAME
        // config.json the GUI "SRV Sway Scale (X)" knob edits (thrustVectors.srvSwayScale).
        // GUI config is the authoritative single source and wins on load; this CLI writes
        // that same field so shown == run == tuned. 0.6 = default out-of-the-box dampening;
        // lower dampens the X/sway axis ONLY while driving an SRV (Y/surge untouched).
        // Patches the JSON field in place so every other persisted value is preserved.
        if (srvSwayScale is { } swayScale)
        {
            string cfgPath = path ?? "config.json";
            double clamped = Math.Max(0.0, Math.Min(2.0, swayScale));
            bool ok = WriteSrvScaleToConfig(cfgPath, "srvSwayScale", clamped);
            Console.WriteLine(ok
                ? $"ffb-save: recorded 'SRV Sway Scale (X)' = {clamped:F3}x -> {cfgPath} (thrustVectors.srvSwayScale; GUI knob is authoritative, engine dampens SRV sway->X only)"
                : $"ffb-save: FAILED to write {cfgPath} (config.json not found / not writable)");
            return ok ? 0 : 1;
        }

        // t_sc_thrust (2026-10-16): record the in-system Supercruise surge/thrust pull
        // scale (~0.6 default) so commuting a system feels lighter — no rebuild.
        if (scThrustScale is { } scThrust)
        {
            string scPath = path ?? EdMoza.Harness.Engine.EffectTuningOverlay.DefaultPath();
            bool ok = EffectTuning.RecordSupercruiseThrustScale(scThrust);
            if (ok) EffectTuning.Overlay.Save(scPath);
            Console.WriteLine($"ffb-save: recorded 'Supercruise thrust pull' scale = {scThrust:F3}x (0.6 = gentler in-system cruise)");
            Console.WriteLine($"ffb-save: overlay persisted -> {scPath} (engine plays it on next start)");
            return ok ? 0 : 1;
        }

        // t_glide_inf: a recorded GLIDE two-voice sway (--glide-sway
        // "mag,periodMs,ratio,doubledAxis,phaseUnits") overrides the GLIDE infinity
        // figure-8 preset (faster base period + harder amplitude than hyperspace)
        // with no rebuild. Same shape as --sway but stored under the glide overlay.
        if (!string.IsNullOrEmpty(glideSwaySpec))
        {
            string swaySavePath = path ?? EdMoza.Harness.Engine.EffectTuningOverlay.DefaultPath();
            var p = glideSwaySpec.Split(',');
            if (p.Length < 5)
            {
                Console.Error.WriteLine("ffb-save: --glide-sway needs 'mag,periodMs,ratio,doubledAxis,phaseUnits'");
                return 2;
            }
            double smag = double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture);
            int speriod = int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture);
            double sratio = double.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture);
            string sdoubled = p[3].Trim();
            int sphase = int.Parse(p[4], System.Globalization.CultureInfo.InvariantCulture);
            var glideSway = new SpaceTurbulenceSwayConfig(true, smag, smag, speriod, sratio, sdoubled, sphase);
            bool ok = EffectTuning.RecordGlideSway(glideSway);
            if (ok) EffectTuning.Overlay.Save(swaySavePath);
            Console.WriteLine($"ffb-save: recorded 'GLIDE sway' = mag {smag:F3} base {speriod}ms ratio {sratio:F1} doubled {sdoubled} phase {sphase} (urgent two-voice Lissajous)");
            Console.WriteLine($"ffb-save: overlay persisted -> {swaySavePath} (engine plays it on next start)");
            return ok ? 0 : 1;
        }

        // A recorded two-voice Lissajous sway (t_hyperspaceLissajous): --sway
        // "mag,periodMs,ratio,doubledAxis,phaseUnits" overrides the SpaceTurbulence
        // tunnel-sway feel with no rebuild. doubledAxis = y (Y at 2x = sideways-8) or
        // x (vertical 8). Phase in SDK units 0..36000 (0 = natural 8). No --voice needed.
        if (!string.IsNullOrEmpty(swaySpec))
        {
            string swaySavePath = path ?? EdMoza.Harness.Engine.EffectTuningOverlay.DefaultPath();
            var p = swaySpec.Split(',');
            if (p.Length < 5)
            {
                Console.Error.WriteLine("ffb-save: --sway needs 'mag,periodMs,ratio,doubledAxis,phaseUnits'");
                return 2;
            }
            double smag = double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture);
            int speriod = int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture);
            double sratio = double.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture);
            string sdoubled = p[3].Trim();
            int sphase = int.Parse(p[4], System.Globalization.CultureInfo.InvariantCulture);
            var sway = new SpaceTurbulenceSwayConfig(true, smag, smag, speriod, sratio, sdoubled, sphase);
            bool ok = EffectTuning.RecordSpaceTurbulenceSway(sway);
            if (ok) EffectTuning.Overlay.Save(swaySavePath);
            Console.WriteLine($"ffb-save: recorded 'SpaceTurbulence sway' = mag {smag:F3} base {speriod}ms ratio {sratio:F1} doubled {sdoubled} phase {sphase} (two-voice Lissajous)");
            Console.WriteLine($"ffb-save: overlay persisted -> {swaySavePath} (engine plays it on next start)");
            return ok ? 0 : 1;
        }

        if (string.IsNullOrWhiteSpace(voice))
        {
            Console.Error.WriteLine("ffb-save: --voice <effectId> is required (e.g. --voice FSDCharge, CargoScoopDeploy, CargoScoopRetract).");
            return 2;
        }
        string savePath = path ?? EdMoza.Harness.Engine.EffectTuningOverlay.DefaultPath();

        // A multi-phase timeline (t_scoopseq general): parse and persist the WHOLE
        // gesture, replacing that effect's single spec with the operator's tuned
        // values. Works for ANY effect (cargo scoop, hardpoints, gear, …).
        if (!string.IsNullOrEmpty(seq))
        {
            var phases = new List<ScoopPhase>();
            foreach (var raw in seq.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = raw.Split(',');
                if (p.Length < 3)
                {
                    Console.Error.WriteLine($"ffb-save: bad seq phase '{raw}' (type,mag,dur[,period])");
                    return 2;
                }
                double pmag = double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture);
                int pdur = int.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture);
                int pperiod = p.Length > 3
                    ? int.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture)
                    : 200;
                phases.Add(new ScoopPhase(p[0], pmag, pdur, pperiod, axis, dirX, dirY));
            }
            if (phases.Count == 0) { Console.Error.WriteLine("ffb-save: --seq produced no phases"); return 2; }
            bool ok = EffectTuning.RecordDefaultScoopSequence(voice!, phases);
            if (ok) EffectTuning.Overlay.Save(savePath);
            Console.WriteLine($"ffb-save: recorded '{voice}' as a {phases.Count}-phase sequence — " +
                string.Join(" -> ", phases.Select(p => $"{p.EffectType} {p.Magnitude:F3}/{p.DurationMs}ms{(p.PeriodMs != 200 ? $"@{p.PeriodMs}ms" : "")}")) +
                $" axis={axis} dir=({dirX},{dirY})");
            Console.WriteLine($"ffb-save: overlay persisted -> {savePath} (engine plays it on next start; edit the JSON to re-tune in-game)");
            return ok ? 0 : 1;
        }

        // A frequency knob maps to the wave period; --period wins if both given.
        long effPeriod = period > 0 ? period
            : freq > 0 ? SignalToCommand.FrequencyToPeriodMs(freq)
            : 0;

        bool ok2 = EffectTuning.RecordDefault(voice!, type, mag, durMs, axis,
            freq > 0 ? freq : 0, dirX, dirY);
        if (ok2) EffectTuning.Overlay.Save(savePath);

        string periodInfo = effPeriod > 0 ? $" period={effPeriod}ms" : "";
        string dirInfo = (dirX != 0 || dirY != 0) ? $" dir=({dirX},{dirY})" : "";
        Console.WriteLine($"ffb-save: recorded '{voice}' = {type} mag={mag:F3}{periodInfo} dur={durMs}ms axis={axis}{dirInfo} as the new AUTHORITATIVE default");
        Console.WriteLine($"ffb-save: overlay persisted -> {savePath} (engine uses it on next start)");
        return ok2 ? 0 : 1;
    }

    /// <summary>
    /// v3.4 / v3.4.1 (t_srv_surge / t_srv_sway): patch ONE <c>thrustVectors.&lt;key&gt;</c> field
    /// (srvSurgeScale | srvSwayScale) into the operator's config.json in place (the same
    /// file the GUI "SRV Surge Scale" / "SRV Sway Scale (X)" knobs edit), so the GUI value
    /// is the authoritative single source and shown == run == tuned. The entire existing
    /// config is preserved — only that one numeric field is set (created under thrustVectors
    /// if the section is absent). Returns false (no partial write) when the file is missing
    /// or unreadable/unwritable.
    /// </summary>
    private static bool WriteSrvScaleToConfig(string path, string key, double scale)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path));
            if (node is not System.Text.Json.Nodes.JsonObject root) return false;
            var tv = root["thrustVectors"] as System.Text.Json.Nodes.JsonObject
                ?? new System.Text.Json.Nodes.JsonObject();
            tv[key] = scale;
            root["thrustVectors"] = tv;
            var opts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(path, root.ToJsonString(opts));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Trace a SLOW smooth circle by AXIS COMPOSITING: drive the Y axis
    /// (pitch) with cos(theta) and the X axis (roll) with sin(theta) as two
    /// independent single-axis forces; the base composites them into a circular
    /// orbit (verified 2026-10-16 that independent single-axis forces composite
    /// into diagonals). Args: [--secs per-rev S] [--mag M] [--steps N] [--revs R].
    /// Slow by default (one rev over --secs).</summary>
    private static int FfbCircle(string[] args)
    {
        double mag = 0.5;
        int secs = 9;       // seconds per revolution (smooth + comfortable)
        int steps = 180;    // theta steps per revolution (~2deg)
        int revs = 2;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mag" && i + 1 < args.Length) mag = double.Parse(args[i + 1]);
            else if (args[i] == "--secs" && i + 1 < args.Length) secs = int.Parse(args[i + 1]);
            else if (args[i] == "--steps" && i + 1 < args.Length) steps = int.Parse(args[i + 1]);
            else if (args[i] == "--revs" && i + 1 < args.Length) revs = int.Parse(args[i + 1]);
        }

        Console.WriteLine($"ffb-circle: compositing circle mag={mag:F2} {secs}s/rev x{revs}, {steps} steps/rev (slow).");
        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        try { adapter.ReadFfbEnable(); } catch (Exception ex) { Console.WriteLine($"ffb-circle: FfbEnable read failed (non-fatal): {ex.Message}"); }
        adapter.ResetAndStartFfb();
        try
        {
            int code = SignalToCommand.TypeCodeOf("constant");
            int xBits = AxisBits.Parse("x").Packed;   // field0 -> roll (left/right)
            int yBits = AxisBits.Parse("y").Packed;   // field1 -> pitch (fwd/back)
            int stepMs = Math.Max(60, (int)(secs * 1000.0 / steps));

            int bx = adapter.RegisterEffect(code, 1);
            int by = adapter.RegisterEffect(code, 2);
            if (bx == 0 || by == 0) { Console.Error.WriteLine("register failed"); return 1; }

            // Guide order per block: set constant(604) THEN start(609). Send both
            // initial constants (theta=0: full forward on Y, none on X) before starting.
            var px0 = new FfbConstant(bx, SdkScale.Magnitude(mag * 0.0), 20000, xBits, 27000, 0);
            var py0 = new FfbConstant(by, SdkScale.Magnitude(mag * 1.0), 20000, yBits, 0, 0);
            adapter.SendSync(new FfbCommand(FfbCommandIds.Constant, px0.ToArguments()));
            adapter.SendSync(new FfbCommand(FfbCommandIds.Constant, py0.ToArguments()));
            adapter.EffectOperation(bx, FfbOperation.Start);
            adapter.EffectOperation(by, FfbOperation.Start);

            for (int r = 0; r < revs; r++)
            {
                for (int k = 0; k < steps; k++)
                {
                    double ang = (k % steps) * 2.0 * Math.PI / steps;
                    double sx = Math.Sin(ang);   // X (roll) component
                    double cy = Math.Cos(ang);   // Y (pitch) component
                    int xDir = sx < 0 ? 9000 : 27000;   // left / right
                    int yDir = cy < 0 ? 18000 : 0;       // back / forward
                    int xRaw = SdkScale.Magnitude(mag * Math.Abs(sx));
                    int yRaw = SdkScale.Magnitude(mag * Math.Abs(cy));
                    var px = new FfbConstant(bx, xRaw, 20000, xBits, xDir, 0);
                    var py = new FfbConstant(by, yRaw, 20000, yBits, 0, yDir);
                    adapter.SendSync(new FfbCommand(FfbCommandIds.Constant, px.ToArguments()));
                    adapter.SendSync(new FfbCommand(FfbCommandIds.Constant, py.ToArguments()));
                    Thread.Sleep(stepMs);
                }
            }

            adapter.EffectOperation(bx, FfbOperation.Stop);
            adapter.EffectOperation(by, FfbOperation.Stop);
            adapter.EffectOperation(bx, FfbOperation.Free);
            adapter.EffectOperation(by, FfbOperation.Free);
            Console.WriteLine("ffb-circle: released.");
            return 0;
        }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }

    /// <summary>Probe whether the base composites TWO independent single-axis forces
    /// into a diagonal: apply a Y-forward push (single Y, field1), then ~1.5s later
    /// LAYER an X-right push (single X, directionX=27000) on a second effect block,
    /// and watch if the stick sums them into a forward-right diagonal. If it does,
    /// the 360 map collapses to simply driving each axis separately. Hardware
    /// required. Args: [--mag M] [--yhold ms] [--xhold ms].</summary>
    private static int FfbCouple(string[] args)
    {
        double mag = 0.5;
        int yHoldMs = 1500, xHoldMs = 2000;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mag" && i + 1 < args.Length) mag = double.Parse(args[i + 1]);
            else if (args[i] == "--yhold" && i + 1 < args.Length) yHoldMs = int.Parse(args[i + 1]);
            else if (args[i] == "--xhold" && i + 1 < args.Length) xHoldMs = int.Parse(args[i + 1]);
        }
        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        try { adapter.ReadFfbEnable(); } catch (Exception ex) { Console.WriteLine($"ffb-couple: FfbEnable read failed (non-fatal): {ex.Message}"); }
        adapter.ResetAndStartFfb();
        try
        {
            int code = SignalToCommand.TypeCodeOf("constant");
            int yBits = AxisBits.Parse("y").Packed;      // field1 only -> Y forward
            int xBits = AxisBits.Parse("x").Packed;      // field0 only -> X (roll)
            int magRaw = SdkScale.Magnitude(mag);

            int b1 = adapter.RegisterEffect(code, 1);
            if (b1 == 0) { Console.Error.WriteLine("register Y failed"); return 1; }
            var y = new FfbConstant(b1, magRaw, yHoldMs + xHoldMs + 500, yBits, 0, 0);
            adapter.SendSync(new FfbCommand(FfbCommandIds.Constant, y.ToArguments()));
            adapter.EffectOperation(b1, FfbOperation.Start);
            Console.WriteLine($"ffb-couple: Y-forward active on block {b1} [{b1} {magRaw} {yHoldMs+xHoldMs+500} {yBits} 0 0] -> stick leans FWD");
            Thread.Sleep(yHoldMs);

            int b2 = adapter.RegisterEffect(code, 2);
            if (b2 == 0) { Console.Error.WriteLine("register X failed"); return 1; }
            var x = new FfbConstant(b2, magRaw, xHoldMs + 500, xBits, 27000, 0);
            adapter.SendSync(new FfbCommand(FfbCommandIds.Constant, x.ToArguments()));
            adapter.EffectOperation(b2, FfbOperation.Start);
            Console.WriteLine($"ffb-couple: X-right LAYERED on block {b2} [{b2} {magRaw} {xHoldMs+500} {xBits} 27000 0] -> does stick sum to FWD+RIGHT?");
            Thread.Sleep(xHoldMs);

            adapter.EffectOperation(b1, FfbOperation.Stop);
            adapter.EffectOperation(b2, FfbOperation.Stop);
            adapter.EffectOperation(b1, FfbOperation.Free);
            adapter.EffectOperation(b2, FfbOperation.Free);
            Console.WriteLine("ffb-couple: released.");
            return 0;
        }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }

    /// <summary>Definitive 8-point compass calibration. Both axes enabled, directionY
    /// held at the doc's canonical 0, directionX stepped through 8 bearings
    /// (0,45,...315 deg *100, each held ~1.4s) printing index 0-7 so the operator
    /// can call out which compass direction each index pulls the stick. Locks the
    /// real bearing->stick mapping for the 360 thrust map. Args: [--mag M]</summary>
    private static int FfbCompass(string[] args)
    {
        double mag = 0.55;
        int holdMs = 1400;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mag" && i + 1 < args.Length) mag = double.Parse(args[i + 1]);
            else if (args[i] == "--hold" && i + 1 < args.Length) holdMs = int.Parse(args[i + 1]);
        }
        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        try { adapter.ReadFfbEnable(); } catch (Exception ex) { Console.WriteLine($"ffb-compass: FfbEnable read failed (non-fatal): {ex.Message}"); }
        adapter.ResetAndStartFfb();
        try
        {
            int code = SignalToCommand.TypeCodeOf("constant");
            int bits = AxisBits.Parse("both").Packed;
            int magRaw = SdkScale.Magnitude(mag);
            Console.WriteLine("ffb-compass: rolling 8 bearings; call out direction for each index 0-7");
            for (int i = 0; i < 8; i++)
            {
                int dirX = i * 4500;                 // bearing 0..315 deg*100
                int dirY = (dirX + 9000) % 36000;    // must stay orthogonal (90 deg apart) to render cleanly
                int block = adapter.RegisterEffect(code, 1);   // fresh block per pull
                if (block == 0) { Console.Error.WriteLine("register failed"); return 1; }
                var payload = new FfbConstant(block, magRaw, holdMs + 300, bits, dirX, dirY);
                adapter.SendSync(new FfbCommand(FfbCommandIds.Constant, payload.ToArguments()));
                adapter.EffectOperation(block, FfbOperation.Start);
                Thread.Sleep(holdMs);
                Console.WriteLine($"ffb-compass: index {i} done (dirX={dirX} dirY={dirY})");
                adapter.EffectOperation(block, FfbOperation.Stop);
                adapter.EffectOperation(block, FfbOperation.Free);
                adapter.Control(FfbControlCode.StopAll);        // full reset -> stick returns to neutral
                Thread.Sleep(600);
            }
            return 0;
        }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }

    /// <summary>Drive the 360 thrust map: vector-sum surge (longitudinal, Y/pitch)
    /// and sway (lateral, X/roll) G into ONE constant whose direction vector +
    /// magnitude reflect the true G the pilot should feel. Surge: forward=+1
    /// (stick pushed back), back=-1 (pushed forward). Sway: right=+1 (stick pushed
    /// left), left=-1 (pushed right). Heave ignored (no controllable Z).
    /// Magnitude = Euclidean length of the resultant (not the sum), so a 45deg
    /// diagonal at 1G feels 1G. DIRECTION = verified 4-quadrant snap (the base
    /// renders only the four corners cleanly, not a smooth compass):
    /// FWD-LEFT=[9000,0], FWD-RIGHT=[27000,0], BACK-LEFT=[9000,18000],
    /// BACK-RIGHT=[27000,18000]; all rig-verified 2026-10-16.
    /// Hardware required. Args: [--surge G] [--sway G] [--mag M scale] [--hold ms].</summary>
    private static int FfbThrust(string[] args)
    {
        double surge = 0.0, sway = 0.0, magScale = 1.0;
        int holdMs = 2500;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--surge" && i + 1 < args.Length) surge = double.Parse(args[i + 1]);
            else if (args[i] == "--sway" && i + 1 < args.Length) sway = double.Parse(args[i + 1]);
            else if (args[i] == "--mag" && i + 1 < args.Length) magScale = double.Parse(args[i + 1]);
            else if (args[i] == "--hold" && i + 1 < args.Length) holdMs = int.Parse(args[i + 1]);
        }
        double norm = Math.Sqrt(surge * surge + sway * sway);
        if (norm > 1.0) norm = 1.0;                      // sanity-clamp resultant G to 1g
        double mag = (norm <= 0.001) ? 0.0 : magScale * norm;   // magnitude = true G vector length
        // 4-quadrant snap (verified on stick 2026-10-16; base renders only the
        // four corners cleanly, not a smooth compass):
        //   reaction = OPPOSITE of ship motion: accel fwd -> push BACK; move right -> push LEFT.
        int dirX = sway < 0 ? 27000 : 9000;              // move LEFT  -> push RIGHT(27000); move RIGHT -> push LEFT(9000)
        int dirY = surge < 0 ? 0 : 18000;                // decel      -> push FWD(0);        accel fwd   -> push BACK(18000)
        Console.WriteLine($"ffb-thrust: surge={surge:F2} sway={sway:F2} -> resultant {norm:F2}G, dirX={dirX} dirY={dirY}, mag={mag:F2}");

        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        try { adapter.ReadFfbEnable(); } catch (Exception ex) { Console.WriteLine($"ffb-thrust: FfbEnable read failed (non-fatal): {ex.Message}"); }

        adapter.ResetAndStartFfb();
        try
        {
            int code = SignalToCommand.TypeCodeOf("constant");
            int block = adapter.RegisterEffect(code, 1);
            if (block == 0) { Console.Error.WriteLine("register constant failed"); return 1; }
            int bits = AxisBits.Parse("both").Packed;
            int magRaw = SdkScale.Magnitude(mag);
            var payload = new FfbConstant(block, magRaw, holdMs + 200, bits, dirX, dirY);
            adapter.SendSync(new FfbCommand(FfbCommandIds.Constant, payload.ToArguments()));
            adapter.EffectOperation(block, FfbOperation.Start);
            Console.WriteLine($"ffb-thrust: payload 604 [{block} {magRaw} {holdMs+200} {bits} {dirX} {dirY}] -> HOLDING 2D thrust.");
            Thread.Sleep(holdMs);
            adapter.EffectOperation(block, FfbOperation.Stop);
            adapter.EffectOperation(block, FfbOperation.Free);
            Console.WriteLine("ffb-thrust: released.");
            return 0;
        }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }

    /// <summary>Prove the roll (aileron / X) axis moves the stick: register a
    /// condition effect, route its force to the aileron channel via param 360
    /// ForceBind, and HOLD the condition on roll. Roll is addressed through the
    /// aileron force-bind (360), not the constant/condition enableAxis field0 —
    /// established 2026-10: field0=X yields zero force, field1=Y (pitch) moved
    /// the stick. Hardware required.</summary>
    private static int FfbRoll(string[] args)
    {
        double mag = 1.0;          // default full scale
        int holdMs = 2000;         // default 2s hold
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mag" && i + 1 < args.Length) mag = double.Parse(args[i + 1]);
            else if (args[i] == "--hold" && i + 1 < args.Length) holdMs = int.Parse(args[i + 1]);
        }

        Console.WriteLine($"ffb-roll: condition mag={mag:F2} hold={holdMs}ms -> aileron bind 360 on roll (X).");
        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        try { adapter.ReadFfbEnable(); } catch (Exception ex) { Console.WriteLine($"ffb-roll: FfbEnable read failed (non-fatal): {ex.Message}"); }

        adapter.ResetAndStartFfb();
        try
        {
            int code = SignalToCommand.TypeCodeOf("spring");
            int block = adapter.RegisterEffect(code, 1);
            if (block == 0) { Console.Error.WriteLine("register condition (spring) failed"); return 1; }
            Console.WriteLine($"ffb-roll: registered condition (spring) effect -> block {block}");

            // Route this condition effect's force to the aileron (roll/X) channel.
            adapter.SetAileronBind(block);
            Console.WriteLine($"ffb-roll: wrote aileron force-bind param 360 = {block}");

            adapter.SetCondition(block, mag, holdMs, "x");
            Console.WriteLine("ffb-roll: sent condition on roll (X) — stick should deflect NOW.");
            adapter.EffectOperation(block, FfbOperation.Start);
            Console.WriteLine($"ffb-roll: conditioning on roll — HOLDING. Feel the lateral deflection.");
            for (int t = 0; t < holdMs; t += 500)
            {
                Thread.Sleep(500);
                Console.WriteLine($"  ... {t + 500}ms elapsed");
            }
            adapter.EffectOperation(block, FfbOperation.Stop);
            adapter.EffectOperation(block, FfbOperation.Free);
            Console.WriteLine("ffb-roll: released.");
            return 0;
        }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }
    /// <summary>Fire each supported effect type briefly (SDD §9.4; hardware required).</summary>
    private static int Probe()
    {
        Console.WriteLine("probe: poll Moza_DeviceGetList for up to 10s to test the device-discovery race.");
        var native = new MozaSdkDll();
        var err = native.Initialize();
        Console.WriteLine($"probe: Initialize -> errno {err}");
        if (err != 0 && err != MozaErrno.AlreadyInitialized)
        {
            Console.Error.WriteLine($"probe: init failed ({MozaErrno.Describe(err)})");
            return 1;
        }

        for (int tick = 0; tick < 40; tick++)
        {
            var (e, devices) = native.GetDeviceList();
            var desc = devices.Count == 0
                ? "(empty)"
                : string.Join(", ", devices.Select(d => $"id={d.Id} cat={d.Category} \"{d.Name}\""));
            Console.WriteLine($"probe: t={tick * 250}ms errno={e} count={devices.Count} {desc}");
            if (devices.Count > 0)
            {
                var target = devices.FirstOrDefault(d => d.Category == 2);
                if (target is null) { Console.WriteLine("probe: no AS device in list"); return 0; }
                var (eo, handle) = native.DeviceOpen(target.Id);
                Console.WriteLine($"probe: DeviceOpen({target.Id}) -> errno={eo} handle={handle}");
                if (eo == 0 && handle != 0)
                {
                    var (ep, v) = native.ParameterGetValueSync(handle, 312, 100);
                    Console.WriteLine($"probe: readFfbEnable(312) -> errno={ep} value={v?.IntValue}");
                }
                native.Shutdown();
                return 0;
            }
            Thread.Sleep(250);
        }
        Console.WriteLine("probe: no device appeared in 10s — NOT a race; hard enumeration gap.");
        native.Shutdown();
        return 2;
    }

    /// <summary>Fire each supported effect type briefly (SDD §9.4; hardware required).
    /// Args: [--axis x|y] [--only constant|sine|...] — run one axis, one type.</summary>
    private static int FfbTest(string[]? args = null)
    {
        args ??= Array.Empty<string>();
        string axis = "y";
        string? only = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--axis" && i + 1 < args.Length) axis = args[i + 1];
            else if (args[i] == "--only" && i + 1 < args.Length) only = args[i + 1];
        }
        Console.WriteLine($"ffb-test: hardware-gated; requires Windows + a MOZA AS base. (axis={axis}{(only is null ? "" : $" only={only}")})");
        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        // FfbEnable(312) read is broken against the current DeviceService
        // (SDK-internal deserialization timeout). Log it, don't hard-fail.
        try
        {
            bool en = adapter.ReadFfbEnable();
            Console.WriteLine($"ffb-test: Main_CtrlFfbEnable = {(en ? 1 : 0)}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ffb-test: FfbEnable read failed (non-fatal): {ex.Message}");
        }

        adapter.ResetAndStartFfb();
        try
        {
            const double M = 1.0;   // full scale — final ceiling check (Cockpit gain 100%)
            var effects = new (string Name, Action<int> Send)[] {
                ("constant",      b => adapter.SendConstant(b, M, 600, axis)),
                ("ramp",          b => adapter.SendRamp(b, 0, M, 600, axis)),
                ("square",        b => adapter.SendPeriodic(b, M, 200, 600, axis)),
                ("sine",          b => adapter.SendPeriodic(b, M, 200, 600, axis)),
                ("triangle",      b => adapter.SendPeriodic(b, M, 200, 600, axis)),
                ("sawtooth_up",   b => adapter.SendPeriodic(b, M, 200, 600, axis)),
                ("sawtooth_down", b => adapter.SendPeriodic(b, M, 200, 600, axis)),
                ("damper",        b => adapter.SetCondition(b, M, 600, axis)),
                ("spring",        b => adapter.SetCondition(b, M, 600, axis)),
                ("inertia",       b => adapter.SetCondition(b, M, 600, axis)),
                ("friction",      b => adapter.SetCondition(b, M, 600, axis)),
            };
            for (int i = 0; i < effects.Length; i++)
            {
                if (only is not null && !string.Equals(only, effects[i].Name, StringComparison.OrdinalIgnoreCase)) continue;
                string type = effects[i].Name;
                int code = SignalToCommand.TypeCodeOf(type);
                int block = adapter.RegisterEffect(code, i + 1);
                if (block == 0) { Console.Error.WriteLine($"register {type} failed"); return 1; }
                for (int rep = 0; rep < 3; rep++)
                {
                    effects[i].Send(block);
                    adapter.EffectOperation(block, FfbOperation.Start);
                    Console.WriteLine($"  [{i + 1}/11] {type} (block {block}) rep {rep + 1}/3 — hold...");
                    Thread.Sleep(600);
                    adapter.EffectOperation(block, FfbOperation.Stop);
                    if (rep < 2) Thread.Sleep(1000);   // 1s pause between reps
                }
                adapter.EffectOperation(block, FfbOperation.Free);
                Thread.Sleep(300);
            }
            return 0;
        }
        finally
        {
            adapter.Control(FfbControlCode.StopAll);
            adapter.Shutdown();
        }
    }

    /// <summary>
    /// LIVE→WRITE bridge (t_f255ee6e): tail a running ED session (journal +
    /// Status.json) and drive the MOZA base in real time until Ctrl+C. This is
    /// the missing M1→M2 link — the live harness signals, which previously
    /// only fed diagnostics, are now translated to 603–610 commands and sent.
    /// </summary>
    private static int Live(string[] args)
    {
        string? dir = null;
        // t_dd5ca805: '-> OK' trace lines default OFF (adapter-trace stays quiet);
        // FAILs always log. --trace-successes re-records every send for diagnostics.
        bool traceSuccesses = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dir" && i + 1 < args.Length) { dir = args[++i]; }
            else if (args[i] == "--trace-successes") { traceSuccesses = true; }
            else if (args[i] is "--help" or "-h") { Console.WriteLine(Usage); return 0; }
            else { Console.Error.WriteLine($"live: unknown option '{args[i]}'"); return 2; }
        }

        Console.WriteLine("live: opening MOZA base…");
        var adapter = new MozaSdkAdapter();
        adapter.Initialize();
        adapter.OpenFirstFlightBase();

        // FfbEnable(312) read is a known non-fatal SDK-internal timeout; log,
        // don't abort — the bridge's job is to prove the live path drives the
        // stick, exactly like ffb-baseline/ffb-test.
        try
        {
            bool en = adapter.ReadFfbEnable();
            Console.WriteLine($"live: Main_CtrlFfbEnable = {(en ? 1 : 0)}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"live: FfbEnable read failed (non-fatal): {ex.Message}");
        }

        adapter.ResetAndStartFfb();

        var engine = new EffectEngine();
        var log = new EventLog();
        var sink = new AdapterSink(adapter, traceSuccesses);
        using var bridge = new LiveToWriteBridge(engine, log, sink);
        bridge.Attach();                 // route every live signal before draining
        bridge.Start(dir);               // throws if no telemetry dir resolves

        Console.WriteLine($"live: bridging '{bridge.TelemetryDir}' -> FFB. Ctrl+C to stop.");
        try
        {
            WaitForCtrlC();
            bridge.Stop();
            adapter.Control(FfbControlCode.StopAll);
            Console.WriteLine("live: stopped; base released.");
            return 0;
        }
        finally
        {
            adapter.Shutdown();
        }
    }

    /// <summary>Block until the operator presses Ctrl+C (or Ctrl+Break).</summary>
    private static void WaitForCtrlC()
    {
        using var done = new ManualResetEvent(false);
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; done.Set(); };
        Console.CancelKeyPress += handler;
        try { done.WaitOne(); }
        finally { Console.CancelKeyPress -= handler; }
    }
}