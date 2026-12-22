using System.Text.Json;

namespace EdMoza.Weapons;

/// <summary>
/// What the ship is actually carrying, read from the game's own journal.
///
/// This exists because the cue map is keyed by event id and ids are learned from captures: without the
/// fit, an id that means "cannon" on one hull could be trusted on a hull that has no cannon at all.
/// The journal is authoritative for the fit; the tap is authoritative for events; this class is where
/// the two are allowed to disagree out loud.
/// </summary>
public sealed class JournalFit
{
    public sealed record Weapon(string Slot, string Item, string Family, string Size);

    public string Ship { get; init; } = "";
    public string ShipName { get; init; } = "";
    public string ShipIdent { get; init; } = "";
    public DateTimeOffset Timestamp { get; init; }
    public string JournalFile { get; init; } = "";
    public IReadOnlyList<Weapon> Weapons { get; init; } = Array.Empty<Weapon>();

    /// <summary>Map a journal module id to the cue-map family vocabulary.</summary>
    public static string FamilyOf(string item)
    {
        var i = item.ToLowerInvariant();
        if (i.Contains("multicannon")) return "multicannon";
        if (i.Contains("beamlaser")) return "beam";
        if (i.Contains("pulselaserburst")) return "burst";
        if (i.Contains("pulselaser")) return "pulse";
        if (i.Contains("railgun")) return "rail";
        if (i.Contains("plasmaaccelerator")) return "plasma";
        if (i.Contains("slugshot") || i.Contains("fragmentcannon")) return "frag";
        if (i.Contains("cannon")) return "cannon";
        if (i.Contains("missilerack") || i.Contains("torpedo") || i.Contains("torppylon")) return "missile";
        if (i.Contains("mininglaser")) return "mining";
        return "other";
    }

    /// <summary>Hardpoint size from the slot name, because module ids do not always say it.</summary>
    public static string SizeOf(string slot, string item)
    {
        var s = slot.ToLowerInvariant();
        if (s.StartsWith("huge")) return "huge";
        if (s.StartsWith("large")) return "large";
        if (s.StartsWith("medium")) return "medium";
        if (s.StartsWith("small")) return "small";
        var i = item.ToLowerInvariant();
        if (i.EndsWith("_huge")) return "huge";
        if (i.EndsWith("_large")) return "large";
        if (i.EndsWith("_medium")) return "medium";
        if (i.EndsWith("_small")) return "small";
        return "unknown";
    }

    /// <summary>Newest Loadout event across the journal directory. Returns null when there is none.</summary>
    public static JournalFit? LoadLatest(string journalDir)
    {
        if (!Directory.Exists(journalDir)) return null;

        var files = Directory.GetFiles(journalDir, "Journal.*.log")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Take(4);

        JournalFit? best = null;
        foreach (var file in files)
        {
            foreach (var line in File.ReadLines(file))
            {
                if (!line.Contains("\"Loadout\"", StringComparison.Ordinal)) continue;
                using var doc = Parse(line);
                if (doc is null) continue;
                var root = doc.RootElement;
                if (root.TryGetProperty("event", out var ev) && ev.GetString() != "Loadout") continue;

                var weapons = new List<Weapon>();
                if (root.TryGetProperty("Modules", out var modules))
                {
                    foreach (var m in modules.EnumerateArray())
                    {
                        var slot = m.TryGetProperty("Slot", out var st) ? st.GetString() ?? "" : "";
                        var item = m.TryGetProperty("Item", out var it) ? it.GetString() ?? "" : "";
                        if (!slot.StartsWith("Huge") && !slot.StartsWith("Large") &&
                            !slot.StartsWith("Medium") && !slot.StartsWith("Small")) continue;
                        weapons.Add(new Weapon(slot, item, FamilyOf(item), SizeOf(slot, item)));
                    }
                }

                var ts = root.TryGetProperty("timestamp", out var t) && DateTimeOffset.TryParse(t.GetString(), out var parsed)
                    ? parsed
                    : DateTimeOffset.MinValue;

                if (best is not null && ts <= best.Timestamp) continue;
                best = new JournalFit
                {
                    Ship = root.TryGetProperty("Ship", out var s) ? s.GetString() ?? "" : "",
                    ShipName = root.TryGetProperty("ShipName", out var sn) ? sn.GetString() ?? "" : "",
                    ShipIdent = root.TryGetProperty("ShipIdent", out var si) ? si.GetString() ?? "" : "",
                    Timestamp = ts,
                    JournalFile = Path.GetFileName(file),
                    Weapons = weapons,
                };
            }
        }
        return best;
    }

    private static JsonDocument? Parse(string line)
    {
        try { return JsonDocument.Parse(line); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Cue families are narrower than weapon families: the cannon's magazine clunk is its own voice
    /// ("cannon_feed") but it is still the cannon. Without this, a correct cue map reports a false
    /// mismatch on every shot.
    /// </summary>
    public static string BaseFamily(string family) => family switch
    {
        "cannon_feed" => "cannon",
        "rail_charge" => "rail",
        "beam_stop" => "beam",
        _ => family,
    };

    public bool Carries(string family)
    {
        var b = BaseFamily(family);
        return Weapons.Any(w => BaseFamily(w.Family) == b);
    }
}
