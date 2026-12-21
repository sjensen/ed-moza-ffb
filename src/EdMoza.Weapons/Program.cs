using System.Text.Json;
using EdMoza.Weapons;

return Cli.Run(args);

internal static class Cli
{
    public static int Run(string[] args)
    {
        if (args.Length == 0) return Usage();
        try
        {
            return args[0] switch
            {
                "preview" => Preview(args),
                "replay" => ReplayCapture(args),
                "fit" => ShowFit(args),
                "verify" => VerifyCapture(args),
                "simulate" => Simulate(args),
                "lint" => Lint(args),
                "selftest" => SelfTest(),
                "-h" or "--help" or "help" => Usage(),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"error: {e.Message}");
            return 2;
        }
    }

    private static int Usage()
    {
        Console.WriteLine("""
EdMoza.Weapons - weapon haptic classification and timing (no game required)

  preview --scenario <file.json> --map <file.json> [--json] [--dedupe-ms N]
  replay  --capture <tap.log>     --map <file.json> [--json] [--from-seq N]
  fit     [--journal-dir <dir>]
  verify  --capture <tap.log>     --map <file.json> [--journal-dir <dir>]
  simulate --capture <tap.log>    --map <file.json> [--journal-dir <dir>]
  lint    --map <file.json>
  selftest

preview replays a scripted weapon session through the cue map and prints the haptic
timeline the bridge would emit. It sends no forces.

fit prints the ship's weapons straight from the newest journal Loadout event.

verify replays a capture and holds the result against the journal fit: any weapon
family that fired but is not fitted on the ship is reported as a hard failure.

simulate is the full offline pipeline: capture -> engine -> session guard -> haptic commands.
It prints the voices, gains and envelopes the base would receive, plus every hit the
guard refused because the ship does not carry that weapon.

replay runs the engine against a real tap capture, so every published cue can be
checked against the session it was measured in: how many hits fired per family, how
many continuous voices refreshed, and which ids are still unmapped.
""");
        return 0;
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"unknown command '{cmd}' (try --help)");
        return 2;
    }

    private static string? Arg(string[] a, string name)
    {
        for (int i = 0; i < a.Length - 1; i++)
            if (a[i] == name) return a[i + 1];
        return null;
    }

    private static bool Flag(string[] a, string name) => a.Contains(name);

    private static CueMap LoadMap(string path)
        // W7 (t_e313bf76): one loader for the CLI and the live runtime (CueMap.Load) so the
        // offline pipeline and the live one can never disagree about what a cue means.
        => CueMap.Load(path);

    private static int Lint(string[] args)
    {
        var path = Arg(args, "--map") ?? throw new ArgumentException("--map is required");
        var map = LoadMap(path);
        var problems = new List<string>();

        foreach (var g in map.Cues.GroupBy(c => c.EventId).Where(g => g.Count() > 1))
            problems.Add($"event {g.Key} appears {g.Count()} times (must be unique)");

        foreach (var c in map.Cues)
        {
            if (string.IsNullOrWhiteSpace(c.Family)) problems.Add($"event {c.EventId}: family is empty");
            if (string.IsNullOrWhiteSpace(c.Size)) problems.Add($"event {c.EventId}: size is empty");
            if (string.IsNullOrWhiteSpace(c.Voice)) problems.Add($"event {c.EventId}: voice is empty");
            if (c.Magnitude is < 0 or > 1) problems.Add($"event {c.EventId}: magnitude {c.Magnitude} outside 0..1");
            if (c.Kind is not ("post" or "start" or "stop")) problems.Add($"event {c.EventId}: kind '{c.Kind}'");
            if (string.IsNullOrWhiteSpace(c.Evidence))
                problems.Add($"event {c.EventId}: no evidence (a cue without provenance is a guess)");
        }

        Console.WriteLine($"map: {map.Cues.Count} cues, game {map.GameVersion}, source {map.Source}, captured {map.CapturedAt}");
        foreach (var p in problems) Console.WriteLine($"  ! {p}");
        Console.WriteLine(problems.Count == 0 ? "OK" : $"{problems.Count} problem(s)");
        return problems.Count == 0 ? 0 : 1;
    }

    private static int Preview(string[] args)
    {
        var scenarioPath = Arg(args, "--scenario") ?? throw new ArgumentException("--scenario is required");
        var mapPath = Arg(args, "--map") ?? throw new ArgumentException("--map is required");
        var asJson = Flag(args, "--json");
        var dedupeMs = int.TryParse(Arg(args, "--dedupe-ms"), out var d) ? d : 8;

        var scenario = Scenario.Load(scenarioPath);
        var map = LoadMap(mapPath);
        var engine = new WeaponEngine(map, new WeaponEngine.Options { DedupeMs = dedupeMs });

        var hits = new List<WeaponHit>();
        long last = 0;
        foreach (var e in scenario.ToTapEvents())
        {
            hits.AddRange(engine.Process(e));
            last = e.TickMs;
        }
        hits.AddRange(engine.FlushAll(last));

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                scenario = scenario.Name,
                map = map.GameVersion,
                hits,
                summary = new
                {
                    fired = engine.Fired,
                    deduped = engine.Deduped,
                    rate_capped = engine.RateCapped,
                    released = engine.Released,
                    unmapped = engine.Unmapped,
                },
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        Console.WriteLine($"scenario '{scenario.Name}' — {scenario.Shots.Count} tap events, map {map.GameVersion}");
        Console.WriteLine($"{"ms",7}  {"event",12}  {"obj",4}  {"voice",28}  {"kind",6}  {"mag",5}  disposition");
        foreach (var h in hits)
        {
            Console.WriteLine($"{h.AtMs,7}  {h.EventId,12}  {h.GameObject,4}  " +
                              $"{(h.Voice.Length > 0 ? h.Voice : "-"),-28}  {h.Kind,-6}  " +
                              $"{h.Magnitude,5:0.00}  {h.Disposition}");
        }
        Console.WriteLine();
        Console.WriteLine($"fired {engine.Fired}  deduped {engine.Deduped}  rate-capped {engine.RateCapped}  " +
                          $"released {engine.Released}  unmapped {engine.Unmapped}");
        return 0;
    }

    private static int ReplayCapture(string[] args)
    {
        var capturePath = Arg(args, "--capture") ?? throw new ArgumentException("--capture is required");
        var mapPath = Arg(args, "--map") ?? throw new ArgumentException("--map is required");
        var asJson = Flag(args, "--json");
        var fromSeq = ulong.TryParse(Arg(args, "--from-seq"), out var f) ? f : 0UL;

        var map = LoadMap(mapPath);
        var engine = new WeaponEngine(map);

        var families = new Dictionary<string, int>(StringComparer.Ordinal);
        var firedByVoice = new Dictionary<string, int>(StringComparer.Ordinal);
        long events = 0, firstTick = 0, lastTick = 0;

        foreach (var e in Replay.Read(capturePath, fromSeq))
        {
            if (events == 0) firstTick = e.TickMs;
            lastTick = e.TickMs;
            events++;
            foreach (var h in engine.Process(e))
            {
                if (h.Disposition != "fired") continue;
                families[h.Family] = families.GetValueOrDefault(h.Family) + 1;
                firedByVoice[h.Voice] = firedByVoice.GetValueOrDefault(h.Voice) + 1;
            }
        }
        engine.FlushAll(lastTick);

        // Re-run the unmapped ids so the report can name them (the counter alone is not actionable).
        var unmapped = Replay.Read(capturePath, fromSeq)
            .Where(e => !map.Cues.Any(c => c.EventId == e.EventId) && !map.Ignored.Any(i => i.EventId == e.EventId))
            .GroupBy(e => e.EventId)
            .Select(g => new { id = g.Key, n = g.Count(), objs = g.Select(e => e.GameObject).Distinct().Count() })
            .OrderByDescending(x => x.n)
            .Take(12)
            .ToList();

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                capture = Path.GetFileName(capturePath),
                map = map.GameVersion,
                events,
                duration_s = Math.Round((lastTick - firstTick) / 1000.0, 1),
                fired = engine.Fired,
                refreshed = engine.Refreshed,
                released = engine.Released,
                deduped = engine.Deduped,
                rate_capped = engine.RateCapped,
                ignored = engine.IgnoredCount,
                unmapped = engine.Unmapped,
                families,
                voices = firedByVoice,
                top_unmapped = unmapped,
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        Console.WriteLine($"capture {Path.GetFileName(capturePath)} — {events} events over {(lastTick - firstTick) / 1000.0:0.0} s, map {map.GameVersion}");
        Console.WriteLine($"fired {engine.Fired}  refreshed {engine.Refreshed}  released {engine.Released}  " +
                          $"deduped {engine.Deduped}  rate-capped {engine.RateCapped}  " +
                          $"ignored {engine.IgnoredCount}  unmapped {engine.Unmapped}");
        Console.WriteLine();
        foreach (var kv in families.OrderByDescending(k => k.Value))
            Console.WriteLine($"  {kv.Key,-22} {kv.Value,5} hits");
        if (unmapped.Count > 0)
        {
            Console.WriteLine("  unmapped ids (top 12):");
            foreach (var u in unmapped) Console.WriteLine($"    {u.id,-12} {u.n,5} events on {u.objs} obj");
        }
        return 0;
    }

    private static string DefaultJournalDir()
        => Environment.GetEnvironmentVariable("EDMOZA_JOURNAL_DIR")
           ?? "/mnt/c/Users/scott/Saved Games/Frontier Developments/Elite Dangerous";

    private static int ShowFit(string[] args)
    {
        var dir = Arg(args, "--journal-dir") ?? DefaultJournalDir();
        var fit = JournalFit.LoadLatest(dir) ?? throw new InvalidDataException($"no Loadout event found under {dir}");

        Console.WriteLine($"{fit.Ship} \"{fit.ShipName}\" {fit.ShipIdent}  ({fit.Timestamp:u}, {fit.JournalFile})");
        foreach (var w in fit.Weapons)
            Console.WriteLine($"  {w.Slot,-18} {w.Item,-38} {w.Family}/{w.Size}");
        return 0;
    }

    /// <summary>
    /// The check that stops a cue firing for a weapon the ship does not carry: replay a capture against
    /// the cue map, then hold the result up against the journal fit. A family that fired but is not
    /// fitted means the id means something else in this session, and that is a hard failure.
    /// </summary>
    private static int VerifyCapture(string[] args)
    {
        var capturePath = Arg(args, "--capture") ?? throw new ArgumentException("--capture is required");
        var mapPath = Arg(args, "--map") ?? throw new ArgumentException("--map is required");
        var dir = Arg(args, "--journal-dir") ?? DefaultJournalDir();

        var map = LoadMap(mapPath);
        var fit = JournalFit.LoadLatest(dir) ?? throw new InvalidDataException($"no Loadout event found under {dir}");
        var engine = new WeaponEngine(map);

        var fired = new Dictionary<string, int>(StringComparer.Ordinal);
        long events = 0, lastTick = 0;

        foreach (var e in Replay.Read(capturePath))
        {
            events++;
            lastTick = e.TickMs;
            foreach (var h in engine.Process(e))
            {
                if (h.Disposition != "fired") continue;
                fired[h.Family] = fired.GetValueOrDefault(h.Family) + 1;
            }
        }
        engine.FlushAll(lastTick);

        Console.WriteLine($"capture  {Path.GetFileName(capturePath)} — {events} events");
        Console.WriteLine($"fit      {fit.Ship} \"{fit.ShipName}\" {fit.ShipIdent} — {fit.Weapons.Count} hardpoints, {fit.Timestamp:u}");
        var fitted = fit.Weapons.Select(w => w.Family).Distinct().OrderBy(f => f).ToList();
        Console.WriteLine($"fitted   {string.Join(", ", fitted)}");
        Console.WriteLine();

        var problems = new List<string>();
        Console.WriteLine("family              fired  carried");
        foreach (var kv in fired.OrderByDescending(k => k.Value))
        {
            var carried = fit.Carries(kv.Key);
            Console.WriteLine($"  {kv.Key,-18} {kv.Value,5}  {(carried ? "yes" : "NO  <-- id means something else")}");
            if (!carried) problems.Add($"family '{kv.Key}' fired {kv.Value}x but the ship carries no {kv.Key}");
        }
        foreach (var f in fitted.Where(f => !fired.ContainsKey(f)))
            Console.WriteLine($"  {f,-18} {0,5}  yes  (fitted but never fired in this capture)");

        Console.WriteLine();
        Console.WriteLine($"ignored {engine.IgnoredCount}  unmapped {engine.Unmapped}  deduped {engine.Deduped}  " +
                          $"refreshed {engine.Refreshed}  released {engine.Released}  capped {engine.RateCapped}");

        foreach (var p in problems) Console.WriteLine($"  ! {p}");
        Console.WriteLine(problems.Count == 0 ? "OK - every fired family is carried by the ship" : $"{problems.Count} mismatch(es)");
        return problems.Count == 0 ? 0 : 1;
    }


    /// <summary>End-to-end offline: capture -> engine -> guard -> haptic commands.</summary>
    private static int Simulate(string[] args)
    {
        var capturePath = Arg(args, "--capture") ?? throw new ArgumentException("--capture is required");
        var mapPath = Arg(args, "--map") ?? throw new ArgumentException("--map is required");
        var dir = Arg(args, "--journal-dir") ?? DefaultJournalDir();

        var map = LoadMap(mapPath);
        var fit = JournalFit.LoadLatest(dir);
        var runtime = new WeaponRuntime(map, fit);

        var voices = new Dictionary<string, int>(StringComparer.Ordinal);
        var refused = new Dictionary<uint, string>();
        long lastTick = 0;
        var commands = new List<HapticCommand>();
        var sink = new RecordingSink();
        var scheduler = new HapticScheduler(sink);

        // t_6da02fdb item 4: a fired family with no measured envelope is REPORTED, never planned as
        // a guessed default impulse. The CLI must show it, or a missing family looks like silence.
        var unplanned = new List<(uint Id, string Family)>();

        void Route(WeaponHit hit, long atMs)
        {
            if (hit.Disposition == "refreshed") { scheduler.Refresh(hit.Voice, atMs); return; }
            var cmd = VoicePlan.Plan(hit);
            if (cmd is null)
            {
                if (hit.Disposition == "fired") unplanned.Add((hit.EventId, hit.Family));
                return;
            }
            commands.Add(cmd.Value);
            voices[cmd.Value.Voice] = voices.GetValueOrDefault(cmd.Value.Voice) + 1;
            scheduler.Submit(cmd.Value);
        }

        foreach (var e in Replay.Read(capturePath))
        {
            lastTick = e.TickMs;
            scheduler.Tick(e.TickMs);
            foreach (var hit in runtime.Process(e)) Route(hit, e.TickMs);
        }
        // W14 (t_435679a9): emit shots that were waiting for a possible layer pair, exactly like
        // the live runtime's end-of-drain flush - a lone cannon shot must not be lost.
        foreach (var hit in runtime.FlushCollapsed()) Route(hit, lastTick);
        runtime.FlushAll(lastTick);
        scheduler.Flush(lastTick);
        foreach (var kv in runtime.Guard.SuppressedIds) refused[kv.Key] = kv.Value;

        Console.WriteLine($"capture {Path.GetFileName(capturePath)}  fit {(fit is null ? "none" : $"{fit.Ship} \"{fit.ShipName}\"")}");
        Console.WriteLine($"commands {commands.Count}  voices {voices.Count}  " +
                          $"suppressed {runtime.Guard.Suppressed}  confirmed ids {runtime.Guard.Confirmed}");
        Console.WriteLine($"shot collapse: {runtime.Collapsed} layer(s) merged - one press is one command");
        Console.WriteLine($"mount binding: {runtime.SizeUnmapped} shot(s) with no hardpoint - cue size + counted (unmapped)");
        Console.WriteLine($"  breakdown: {runtime.NoFitUnmapped} no fit, {runtime.NotPairedUnmapped} not paired, {runtime.ExhaustedUnmapped} hardpoint exhausted");
        var distinctVoices = sink.Entries.Where(e => e.Action == "play").Select(e => e.Voice).Distinct().Count();
        Console.WriteLine($"engine: fired {runtime.Engine.Fired}  deduped {runtime.Engine.Deduped}  " +
                          $"rate-capped {runtime.Engine.RateCapped}  ignored {runtime.Engine.IgnoredCount}  " +
                          $"unmapped {runtime.Engine.Unmapped}");
        var bands = commands.Where(c => c.Shape != "continuous")
                            .GroupBy(c => WeaponVoiceCatalog.BandOf(c.Gain))
                            .OrderBy(g => g.Key)
                            .Select(g => $"g{g.Key}:{g.Count()}");
        Console.WriteLine($"sink traffic: {sink.Entries.Count} entries - started {scheduler.Started}, " +
                          $"refreshed-not-restarted {scheduler.RefreshedNotRestarted}, stopped {scheduler.Stopped}, " +
                          $"distinct voices {distinctVoices}");
        if (bands.Any()) Console.WriteLine("level bands: " + string.Join("  ", bands));
        Console.WriteLine();
        foreach (var kv in voices.OrderByDescending(k => k.Value))
        {
            var sample = commands.First(c => c.Voice == kv.Key);
            Console.WriteLine($"  {kv.Key,-30} {kv.Value,5}  gain {sample.Gain:0.00}  {sample.Shape}  " +
                              $"a{sample.AttackMs} d{sample.DecayMs}{(sample.SustainMs > 0 ? $" tail {sample.SustainMs}ms" : "")}");
        }
        if (refused.Count > 0)
        {
            Console.WriteLine("\n  suppressed (ship does not carry the family - id meaning is unproven here):");
            foreach (var kv in refused) Console.WriteLine($"    {kv.Key,-12} claimed {kv.Value}");
        }
        if (unplanned.Count > 0)
        {
            Console.WriteLine($"\n  no measured envelope for {unplanned.Count} shot(s) - reported unmapped, nothing fired:");
            foreach (var g in unplanned.GroupBy(u => u.Family).OrderByDescending(g => g.Count()))
                Console.WriteLine($"    family '{g.Key}' {g.Count(),5} shot(s), ids {string.Join(", ", g.Select(u => u.Id).Distinct())}");
        }
        return 0;
    }

    private static int SelfTest()
    {
        var failures = new List<string>();
        void Check(string name, bool ok) { if (!ok) failures.Add(name); }

        var map = new CueMap
        {
            GameVersion = "selftest",
            Cues =
            {
                new Cue { EventId = 1, Family = "multicannon", Size = "medium", Voice = "weapon_multicannon_medium", Magnitude = 0.5, Evidence = "selftest" },
                new Cue { EventId = 2, Family = "beam", Size = "medium", Voice = "weapon_beam_medium", Kind = "start",
                           Magnitude = 0.4, Continuous = true, TimeoutMs = 700, Evidence = "selftest" },
            },
            Ignored = { new IgnoredId { EventId = 3, Reason = "heat alarm, per-module", Evidence = "selftest" } },
        };

        var e = new WeaponEngine(map);
        var t = 0L;
        var a = e.Process(new TapEvent(1, t, 0, 1, 1, TapEvent.KindPost, 1, 0, 0, true));
        Check("first shot fires", a.Count == 1 && a[0].Disposition == "fired");

        var b = e.Process(new TapEvent(2, t + 2, 0, 1, 1, TapEvent.KindPost, 1, 0, 0, true));
        Check("same emitter inside dedupe window is deduped", b[0].Disposition == "deduped");

        var c = e.Process(new TapEvent(3, t + 2, 0, 2, 1, TapEvent.KindPost, 1, 0, 0, true));
        Check("second mount same weapon is a separate shot", c[0].Disposition == "fired");

        var d = e.Process(new TapEvent(4, t + 50, 0, 1, 999, TapEvent.KindPost, 1, 0, 0, true));
        Check("unknown event is reported unmapped", d[0].Disposition == "unmapped" && e.Unmapped == 1);

        var ig = e.Process(new TapEvent(6, t + 60, 0, 1, 3, TapEvent.KindPost, 1, 0, 0, true));
        Check("ignored id never becomes a voice", ig[0].Disposition == "ignored" && e.IgnoredCount == 1);

        var s = e.Process(new TapEvent(5, t + 100, 0, 5, 2, TapEvent.KindStart, 1, 0, 0, true));
        Check("beam start fires", s[0].Disposition == "fired");

        // A held beam re-posts kind=2 AND kind=1 on the same tick every ~500 ms (measured): the pair is a
        // refresh, and the start marker must not be mistaken for a release.
        var r1 = e.Process(new TapEvent(7, t + 600, 0, 5, 2, TapEvent.KindStart, 1, 0, 0, true));
        var r1b = e.Process(new TapEvent(8, t + 600, 0, 5, 2, TapEvent.KindPost, 1, 0, 0, true));
        Check("beam refresh does not re-fire", r1.Last().Disposition == "refreshed");
        Check("paired post cancels the inferred release", r1b.All(h => h.Disposition != "released"));

        // Released trigger: the game posts a kind=2 alone, never a kind=3. That lone marker is the stop.
        var loneMarker = e.Process(new TapEvent(9, t + 1100, 0, 5, 2, TapEvent.KindStart, 1, 0, 0, true));
        Check("lone kind=2 does not re-strike", loneMarker.Last().Disposition == "refreshed");
        var rel = e.ReleaseExpired(t + 1300);
        Check("lone kind=2 releases the beam with the trigger",
              rel.Any(h => h.Disposition == "released") && e.StopInferred >= 1);

        // The release must survive the planner: it used to be dropped here, which is why a released
        // beam kept buzzing. A release is a command with zero gain and the stop shape.
        var stopPlan = VoicePlan.Plan(new WeaponHit(0, 5, 6, "weapon_beam_large", "beam", "large", "stop", 0, "released"));
        Check("release plans a stop command", stopPlan is { Shape: "stop", Gain: 0.0 });

        // The cannon lesson: the tap posts kind=2 (start) on the SAME id 1250 ms after the shot, and
        // an impulse cue must neither run as a voice nor fire again. One shot, one hit.
        var tail = e.Process(new TapEvent(9, t + 5200, 0, 6, 1, TapEvent.KindStart, 1, 0, 0, true));
        Check("kind=2 on an impulse cue is ignored, not fired",
              tail[0].Disposition == "kind_ignored" && e.KindIgnored == 1);

        // The guard: a cue for a weapon this hull does not carry must never reach the base.
        var fitNoMc = new JournalFit
        {
            Ship = "test", ShipName = "TEST", Weapons = new[]
            {
                new JournalFit.Weapon("LargeHardpoint1", "hpt_beamlaser_fixed_large", "beam", "large"),
            },
        };
        var guard = new SessionGuard(fitNoMc);
        var mcHit = new WeaponHit(0, 1, 1, "weapon_multicannon_medium", "multicannon", "medium", "post", 0.5, "fired");
        Check("guard suppresses a family the ship lacks", !guard.Evaluate(mcHit).Allowed && guard.Suppressed == 1);

        var beamHit = new WeaponHit(0, 2, 1, "weapon_beam_large", "beam", "large", "start", 0.75, "fired");
        Check("guard allows a carried family and confirms it", guard.Evaluate(beamHit).Allowed && guard.Confirmed == 1);

        // A refresh carries no force but must reach the scheduler, or a held beam releases mid-hold.
        var refreshHit = new WeaponHit(0, 2, 1, "weapon_beam_large", "beam", "large", "refresh", 0, "refreshed");
        var refreshDecision = guard.Evaluate(refreshHit);
        Check("guard passes refreshes through without counting them as suppressed",
            refreshDecision.Allowed && guard.Suppressed == 1);

        var noFit = new SessionGuard(null);
        Check("guard without a fit does not invent permission from nothing",
            noFit.Evaluate(mcHit).Allowed && noFit.Confirmed == 0);

        // The plan: envelopes come from the measurements, not from taste.
        var beamPlan = VoicePlan.Plan(beamHit)!.Value;
        Check("beam plan is continuous", beamPlan.Shape == "continuous");

        var plasmaHit = new WeaponHit(0, 3, 1, "weapon_plasma_large", "plasma", "large", "post", 0.8, "fired");
        Check("plasma plan has no flight-sound tail", VoicePlan.Plan(plasmaHit)!.Value.SustainMs == 0);

        var feedHit = new WeaponHit(0, 4, 1, "weapon_cannon_huge_feed", "cannon_feed", "huge", "post", 0.35, "fired");
        Check("cannon feed has its own voice", VoicePlan.Plan(feedHit)!.Value.Voice != "weapon_cannon_huge");

        Check("non-fires produce no command", VoicePlan.Plan(mcHit with { Disposition = "deduped" }) is null);

        // Scheduler: the beam must not re-strike on every 500 ms refresh, and silence must release it.
        var rec = new RecordingSink();
        var sched = new HapticScheduler(rec);
        var beamCmd = new HapticCommand(0, "weapon_beam_large", 0.75, 80, 120, "continuous", 0, "test");
        sched.Submit(beamCmd);
        sched.Submit(beamCmd with { AtMs = 500 });
        sched.Submit(beamCmd with { AtMs = 1000 });
        Check("beam refresh never restarts the voice", sched.Started == 1 && sched.RefreshedNotRestarted == 2);
        sched.Tick(1700);
        Check("beam releases on silence", sched.Stopped == 1 && !sched.IsRunning("weapon_beam_large"));

        // Plasma tails must overlap, not cut each other.
        var rec2 = new RecordingSink();
        var sched2 = new HapticScheduler(rec2);
        var plasmaCmd = new HapticCommand(0, "weapon_plasma_large", 0.8, 20, 350, "impulse", 2200, "test");
        sched2.Submit(plasmaCmd);
        sched2.Submit(plasmaCmd with { AtMs = 3000 });
        Check("plasma impulses overlap", sched2.Started == 2 && rec2.Entries.Count == 2);

        // Bridge: the voice names must resolve to real engine gestures, not strings.
        var engine = new EdMoza.Harness.Engine.EffectEngine(() => 0.0);
        var registered = WeaponVoiceCatalog.Install(engine,
            new[] { "weapon_pulse_medium", "weapon_plasma_large", "weapon_beam_large", "weapon_cannon_huge" });
        Check("catalog parses family and size", WeaponVoiceCatalog.Parse("weapon_plasma_large") == ("plasma", "large"));
        Check("catalog builds a voice for a known family", WeaponVoiceCatalog.Build("weapon_cannon_huge") is not null);
        Check("catalog refuses an unknown family", WeaponVoiceCatalog.Build("weapon_photon_huge") is null);
        Check("engine accepts a registered weapon voice",
            engine.PlayVoice(WeaponVoiceCatalog.BandedId("weapon_pulse_medium", 2), "weapon") is not null);
        Check("bands split the magnitude range",
            WeaponVoiceCatalog.BandOf(0.10) == 1 && WeaponVoiceCatalog.BandOf(0.55) == 2
            && WeaponVoiceCatalog.BandOf(0.80) == 3 && WeaponVoiceCatalog.BandOf(1.00) == 4);
        Check("banded ids differ per level",
            WeaponVoiceCatalog.BandedId("weapon_pulse_medium", 1) != WeaponVoiceCatalog.BandedId("weapon_pulse_medium", 4));
        Check("engine holds a voice for every band",
            Enumerable.Range(1, WeaponVoiceCatalog.BandCount).All(b =>
                engine.PlayVoice(WeaponVoiceCatalog.BandedId("weapon_cannon_huge", b), "weapon") is not null));
        Check("engine refuses an unregistered voice", engine.PlayVoice("weapon_photon_huge", "weapon") is null);
        Check("size scales the voice level",
            WeaponVoiceCatalog.Build("weapon_pulse_huge")!.Tracks[0].Seq[0].Mag >
            WeaponVoiceCatalog.Build("weapon_pulse_small")!.Tracks[0].Seq[0].Mag);
        Check("plasma voice is a single step (no bolt-in-flight tail)",
            WeaponVoiceCatalog.Build("weapon_plasma_large")!.Tracks[0].Seq.Count == 1);

        var sink = new MozaHapticSink(engine);
        sink.Play(new HapticCommand(0, "weapon_pulse_medium", 0.6, 12, 60, "impulse", 0, "test"));
        sink.Play(new HapticCommand(0, "weapon_beam_large", 0.35, 80, 120, "continuous", 0, "test"));
        sink.Play(new HapticCommand(0, "weapon_photon_huge", 0.9, 12, 60, "impulse", 0, "test"));
        sink.Stop("weapon_beam_large", 1200, "silence");
        Check("sink plays registered voices and counts refusals",
            sink.Played == 2 && sink.Refused == 1 && sink.Released == 1);

        // W16 (t_037b47fe): the family x size voice profile table. Gain is literal, not a band.
        var voicesPath = new[] { "data/weapons-voices.json", "../../data/weapons-voices.json" }
            .FirstOrDefault(File.Exists);
        Check("shipped voice table found for the W16 checks", voicesPath is not null);
        if (voicesPath is not null)
        {
            VoiceProfileTable shipped = VoiceProfileTable.FromConfig(File.ReadAllText(voicesPath));
            Check("shipped voice table parses clean", shipped.IsValid);
            Check("shipped default reproduces cannon huge (0.50, constant, 95 ms)",
                shipped.Resolve("cannon", "huge") is { Gain: 0.50, Shape: "constant", DurationMs: 95 });
            Check("shipped default reproduces plasma large (0.25, 350 ms, no tail)",
                shipped.Resolve("plasma", "large") is { Gain: 0.25, Shape: "constant", DurationMs: 350, Tail: null });
        }

        // Resolution order: exact (family x size) -> family wildcard (size "*") -> compiled default.
        var res = VoiceProfileTable.FromConfig(
            """{"voices":[{"family":"cannon","size":"huge","gain":0.35,"shape":"constant","durationMs":95,"dirY":18000,"tail":null},{"family":"cannon","size":"*","gain":0.70,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}]}""");
        Check("resolution order: exact wins for its own size", res.Resolve("cannon", "huge")!.Gain == 0.35);
        Check("resolution order: wildcard serves the other sizes", res.Resolve("cannon", "small")!.Gain == 0.70);
        // Untabled family falls to the compiled default: plasma 0.80 x large 0.85 -> 0.68.
        Check("resolution order: compiled default last", res.Resolve("plasma", "large")!.Gain == 0.68);

        // A deliberately non-band gain must reach the physical voice verbatim, and the plain id
        // must finally be registered (not just the banded compat ids).
        var lit = res;
        var literalCannon = WeaponVoiceCatalog.BuildLiteral("weapon_cannon_huge", lit)!;
        Check("literal voice honours 0.35 (not banded to 0.25/0.50)",
            Math.Abs(literalCannon.Tracks[0].Seq[0].Mag - 0.35) < 0.001);
        Check("literal cannon pushes BACK and has no tail",
            literalCannon.Tracks[0].Seq[0].DirY == 18000 && literalCannon.Tracks[0].Seq.Count == 1);
        var litEngine = new EdMoza.Harness.Engine.EffectEngine(() => 0.0);
        var litMerged = WeaponVoiceCatalog.InstallLiteral(litEngine,
            new[] { "weapon_cannon_huge" }, lit);
        Check("plain id and banded id both registered for one cue voice",
            litMerged.ContainsKey("weapon_cannon_huge") && litMerged.ContainsKey("weapon_cannon_huge_g2"));
        var litSink = new MozaHapticSink(litEngine);
        litSink.Play(new HapticCommand(0, "weapon_cannon_huge", 0.35, 15, 120, "impulse", 0, "test"));
        Check("sink plays the literal 0.35 voice once", litSink.Played == 1 && litSink.Refused == 0);

        // The class-killer: EVERY voice the cue map can emit must build a real engine voice.
        // This is the test whose absence let 5 of 15 cue voices resolve to nothing at the bridge.
        var cueMapPath = new[] { "data/cue-map-20261219.json", "../../data/cue-map-20261219.json" }
            .FirstOrDefault(File.Exists);
        Check("cue map found for the buildability check", cueMapPath is not null);
        if (cueMapPath is not null)
        {
            var cueVoices = LoadMap(cueMapPath).Cues.Select(c => c.Voice)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var unbuildable = cueVoices.Where(v => WeaponVoiceCatalog.Build(v) is null).ToList();
            Check($"every cue-map voice builds ({cueVoices.Count} voices)", unbuildable.Count == 0);
            foreach (var bad in unbuildable) Console.WriteLine($"  unbuildable cue voice: {bad}");

            var bandCounts = cueVoices.ToDictionary(v => v,
                v => WeaponVoiceCatalog.BuildBanded(v).Count(), StringComparer.OrdinalIgnoreCase);
            Check("every cue voice yields a full band set",
                bandCounts.Values.All(n => n == WeaponVoiceCatalog.BandCount));
        }
        Check("cannon feed parses with the size in the middle",
            WeaponVoiceCatalog.Parse("weapon_cannon_huge_feed") == ("cannon_feed", "huge"));
        Check("rail discharge parses to the rail recipe",
            WeaponVoiceCatalog.Parse("weapon_rail_fire") == ("rail", "medium"));
        Check("staged rail charge keeps its stage",
            WeaponVoiceCatalog.ParseFull("weapon_rail_charge_3") is { family: "rail_charge", stage: 3 });

        // Rail stages must differ at the SAME band, or the ramp is only 1->2 (W9-QA nit 2).
        static double Band2Mag(string id) => WeaponVoiceCatalog.BuildBanded(id)
            .First(kv => kv.Key.EndsWith("_g2", StringComparison.Ordinal)).Value.Tracks[0].Seq[0].Mag;
        var stage1 = Band2Mag("weapon_rail_charge_1");
        var stage2 = Band2Mag("weapon_rail_charge_2");
        var stage3 = Band2Mag("weapon_rail_charge_3");
        Check("rail charge stages climb at the same band", stage1 < stage2 && stage2 < stage3);
        Check("rail charge stage 3 reaches the full band level", Math.Abs(stage3 - 0.5) < 0.001);

        // Recoil direction: a forward-firing gun must push BACK (dir_y 18000), not forward (0).
        static int FirstDirY(string id) => WeaponVoiceCatalog.BuildBanded(id)
            .First().Value.Tracks[0].Seq[0].DirY;
        Check("cannon pushes BACK", FirstDirY("weapon_cannon_huge") == 18000);
        Check("cannon feed clunk pushes BACK", FirstDirY("weapon_cannon_huge_feed") == 18000);
        Check("frag pushes BACK", FirstDirY("weapon_frag_large") == 18000);
        Check("plasma pushes BACK", FirstDirY("weapon_plasma_large") == 18000);
        Check("rail pushes BACK", FirstDirY("weapon_rail_fire") == 18000);
        Check("beam stays neutral (no recoil)", FirstDirY("weapon_beam_large") == 0);
        // Frag is a thump, not a buzz (operator, live test).
        Check("frag is a constant thump", WeaponVoiceCatalog.BuildBanded("weapon_frag_large")
            .First().Value.Tracks[0].Seq[0].Type == "constant");

        // W14 (t_435679a9): one shot is ONE thump - co-occurring layers of the same press collapse.
        var layer1 = new WeaponHit(1000, 10, 7, "weapon_cannon_huge", "cannon", "huge", "post", 0.9, "fired");
        var layer2 = new WeaponHit(1000, 11, 7, "weapon_cannon_huge", "cannon", "huge", "post", 0.9, "fired");
        var layer3 = new WeaponHit(1050, 11, 7, "weapon_cannon_huge", "cannon", "huge", "post", 0.9, "fired");
        var collapse = new ShotCollapser();
        Check("layer pair is held for its window", collapse.Push(layer1).Count == 0 && collapse.Push(layer2).Count == 0);
        // A same-key shot closes the window, but the completed shot must NOT jump the queue mid-drain
        // (that would let it steal a hardpoint from an earlier object still pending at the flush).
        Check("window close is deferred, never emitted mid-drain", collapse.Push(layer3).Count == 0);
        var flushed = collapse.Flush();
        Check("flush emits the collapsed pair at the earliest tick, then the next shot",
            flushed.Count == 2 && flushed[0].AtMs == 1000 && flushed[0].Magnitude == 0.9
            && flushed[1].AtMs == 1050 && collapse.Merged == 1);
        var tailHit = new WeaponHit(5000, 12, 9, "weapon_cannon_huge_feed", "cannon_feed", "huge", "post", 0.35, "fired");
        var feedTest = new ShotCollapser();
        Check("layer pair is held for its window", feedTest.Push(layer1).Count == 0);
        Check("feed clunk is never merged into the shot",
            feedTest.Push(tailHit).Count == 0 && feedTest.Merged == 0);
        var feedFlush = feedTest.Flush();
        Check("feed and shot flush as separate events, shot first",
            feedFlush.Count == 2 && feedFlush[0].AtMs == 1000 && feedFlush[1].AtMs == 5000);
        var lone = new ShotCollapser();
        Check("layer pair is held for its window", lone.Push(layer1).Count == 0);
        var loneFlush = lone.Flush();
        Check("lone shot flushes at drain end", loneFlush.Count == 1 && loneFlush[0].AtMs == 1000);

        var burstTrain = new ShotCollapser();
        var burst1 = new WeaponHit(1000, 20, 8, "weapon_burst_medium", "burst", "medium", "post", 0.55, "fired");
        var burst2 = new WeaponHit(1005, 21, 8, "weapon_burst_medium", "burst", "medium", "post", 0.55, "fired");
        Check("burst train keeps its own cadence",
            burstTrain.Push(burst1).Count == 1 && burstTrain.Push(burst2).Count == 1 && burstTrain.Merged == 0);

        // W14: the thump must know the mount - size from the journal hardpoint, not the capture.
        Check("size rewrite renames the voice",
            WeaponVoiceCatalog.WithSize("weapon_cannon_huge", "small") == "weapon_cannon_small"
            && WeaponVoiceCatalog.WithSize("weapon_cannon_huge_feed", "small") == "weapon_cannon_small_feed");
        Check("no size token means no rename, gain carries the size",
            WeaponVoiceCatalog.WithSize("weapon_rail_fire", "small") is null);

        var cannonFit = new JournalFit
        {
            Ship = "anaconda", ShipName = "DAUNTLESS", Weapons = new[]
            {
                new JournalFit.Weapon("HugeHardpoint1", "hpt_cannon_gimbal_huge", "cannon", "huge"),
                new JournalFit.Weapon("SmallHardpoint2", "hpt_cannon_gimbal_small", "cannon", "small"),
            },
        };
        var binder = new MountBinder(cannonFit);
        var bigShot = binder.Resolve(layer1 with { GameObject = 100 });
        Check("first object binds the huge mount", bigShot.Voice == "weapon_cannon_huge"
            && Math.Abs(bigShot.Magnitude - 0.9) < 0.0001 && binder.FreeSlots["cannon"] == 1);
        var smallShot = binder.Resolve(layer1 with { GameObject = 101 });
        Check("second object binds the small mount and lands in a lower band",
            smallShot.Voice == "weapon_cannon_small"
            && WeaponVoiceCatalog.BandOf(smallShot.Magnitude) < WeaponVoiceCatalog.BandOf(bigShot.Magnitude)
            && binder.FreeSlots["cannon"] == 0);
        var orphanShot = binder.Resolve(layer1 with { GameObject = 102 });
        Check("unbound object falls back to the cue size and is counted",
            orphanShot.Voice == "weapon_cannon_huge" && orphanShot.Size == "huge" && binder.SizeUnmapped == 1);
        var refreshReword = binder.Resolve(layer1 with { GameObject = 101, Magnitude = 0, Disposition = "refreshed" });
        Check("refreshes keep the bound voice (scheduler keying)",
            refreshReword.Voice == "weapon_cannon_small");

        // End-to-end: same-tick layer pair on the same object becomes ONE command.
        var w14Map = new CueMap
        {
            GameVersion = "selftest-w14",
            Cues =
            {
                new Cue { EventId = 10, Family = "cannon", Size = "huge", Voice = "weapon_cannon_huge",
                          Magnitude = 0.9, Evidence = "selftest" },
                new Cue { EventId = 11, Family = "cannon", Size = "huge", Voice = "weapon_cannon_huge",
                          Magnitude = 0.9, Evidence = "selftest" },
            },
            Ignored = { },
        };
        var w14Runtime = new WeaponRuntime(w14Map, cannonFit, log: _ => { });
        var w14Rec = new RecordingSink();
        var w14Sched = new HapticScheduler(w14Rec);
        long w14Tick = 1000;
        foreach (var hit in w14Runtime.Process(new TapEvent(1, w14Tick, 0, 300, 10, TapEvent.KindPost, 1, 0, 0, true)))
            Handle(w14Sched, w14Rec, hit);
        foreach (var hit in w14Runtime.Process(new TapEvent(2, w14Tick, 0, 300, 11, TapEvent.KindPost, 1, 0, 0, true)))
            Handle(w14Sched, w14Rec, hit);
        foreach (var hit in w14Runtime.FlushCollapsed()) Handle(w14Sched, w14Rec, hit);
        Check("one press produces ONE command after collapse",
            w14Rec.Entries.Count(e => e.Action == "play") == 1 && w14Runtime.Collapsed == 1);

        static void Handle(HapticScheduler s, RecordingSink r, WeaponHit hit)
        {
            if (hit.Disposition == "refreshed") { s.Refresh(hit.Voice, hit.AtMs); return; }
            var cmd = VoicePlan.Plan(hit);
            if (cmd is null) return;
            s.Submit(cmd.Value);
        }

        foreach (var f in failures) Console.WriteLine($"FAIL {f}");
        Console.WriteLine(failures.Count == 0 ? "selftest OK" : $"{failures.Count} failure(s)");
        return failures.Count == 0 ? 0 : 1;
    }
}
