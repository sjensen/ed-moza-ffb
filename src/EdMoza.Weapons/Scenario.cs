using System.Text.Json;
using System.Text.Json.Serialization;

namespace EdMoza.Weapons;

/// <summary>
/// A scripted weapon session. Used to validate classification, timing and suppression without
/// the game or the tap: it is the golden-artifact input for the haptic-timeline tests.
/// </summary>
public sealed class Scenario
{
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    public List<Shot> Shots { get; set; } = new();

    public sealed class Shot
    {
        public long AtMs { get; set; }
        public uint EventId { get; set; }
        public ulong GameObject { get; set; } = 1;
        public string Kind { get; set; } = "post";
        public float DistanceM { get; set; }
        public float AzimuthDeg { get; set; }
        public bool LocalVerified { get; set; } = true;
    }

    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static Scenario Load(string path)
    {
        var s = JsonSerializer.Deserialize<Scenario>(File.ReadAllText(path), Opts)
                ?? throw new InvalidDataException($"scenario {path} is empty");
        s.Shots.Sort((a, b) => a.AtMs.CompareTo(b.AtMs));
        return s;
    }

    public IEnumerable<TapEvent> ToTapEvents(long sessionId = 1)
    {
        ulong seq = 0;
        foreach (var shot in Shots)
        {
            yield return new TapEvent(
                Seq: ++seq,
                TickMs: shot.AtMs,
                UnixMs: 1_700_000_000_000 + shot.AtMs,
                GameObject: shot.GameObject,
                EventId: shot.EventId,
                Kind: shot.Kind.ToLowerInvariant() switch
                {
                    "start" => TapEvent.KindStart,
                    "stop" => TapEvent.KindStop,
                    _ => TapEvent.KindPost,
                },
                Flags: shot.LocalVerified ? 1u : 0u,
                DistanceM: shot.DistanceM,
                AzimuthDeg: shot.AzimuthDeg,
                LocalVerified: shot.LocalVerified);
        }
    }
}
