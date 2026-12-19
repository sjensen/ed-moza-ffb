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
  lint    --map <file.json>
  selftest

preview replays a scripted weapon session through the cue map and prints the haptic
timeline the bridge would emit. It sends no forces; hardware wiring lands with the
tap (W1) so tuning is judged against real events.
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
    {
        var opts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        var map = JsonSerializer.Deserialize<CueMap>(File.ReadAllText(path), opts)
                  ?? throw new InvalidDataException($"{path}: empty cue map");
        if (map.Cues.Count == 0) throw new InvalidDataException($"{path}: no cues");
        return map;
    }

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
                new Cue { EventId = 2, Family = "beam", Size = "medium", Voice = "weapon_beam_medium", Kind = "start", Magnitude = 0.4, Evidence = "selftest" },
            },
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

        var s = e.Process(new TapEvent(5, t + 100, 0, 5, 2, TapEvent.KindStart, 1, 0, 0, true));
        Check("beam start fires", s[0].Disposition == "fired");
        var rel = e.ReleaseExpired(t + 5000);
        Check("beam auto-releases after timeout", rel.Any(h => h.Disposition == "released"));

        foreach (var f in failures) Console.WriteLine($"FAIL {f}");
        Console.WriteLine(failures.Count == 0 ? "selftest OK" : $"{failures.Count} failure(s)");
        return failures.Count == 0 ? 0 : 1;
    }
}
