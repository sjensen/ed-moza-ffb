using System.Text.Json;
using System.Text.Json.Serialization;

namespace EdMoza.Weapons;

/// <summary>
/// One operator-tunable voice profile for a <c>family x size</c> combination. The card's shape:
/// <c>{"family":"cannon","size":"huge","gain":0.50,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}</c>.
/// <c>gain</c> is the LITERAL force (0..1) — never a band — and <c>dirY</c> uses the engine's
/// corner encoding (0 = forward, 18000 = back). <c>size</c> of <c>"*"</c> means "any size"
/// (a wildcard row for the whole family). <c>tail</c> is null unless the operator asks for one;
/// plasma's bolt-in-flight sine must not come back by default.
/// </summary>
public sealed record VoiceProfile(
    [property: JsonPropertyName("family")] string Family,
    [property: JsonPropertyName("size")] string Size,
    [property: JsonPropertyName("gain")] double Gain,
    [property: JsonPropertyName("shape")] string Shape,
    [property: JsonPropertyName("durationMs")] int DurationMs,
    [property: JsonPropertyName("dirY")] int DirY,
    [property: JsonPropertyName("tail")] string? Tail)
{
    /// <summary>The wildcard size: a row with this size serves every size for the family.</summary>
    public const string AnySize = "*";

    /// <summary>The sizes the engine knows (plus the wildcard). Anything else is invalid.</summary>
    public static readonly string[] KnownSizes = { "small", "medium", "large", "huge" };

    /// <summary>The primitive waveforms a weapon voice may use (the catalog's existing types).</summary>
    public static readonly string[] KnownShapes = { "constant", "sine", "ramp" };

    /// <summary>Short human key for change reports, e.g. "cannon/huge".</summary>
    public string Key => $"{Family}/{Size}";
}

/// <summary>
/// W16 (t_037b47fe): the <c>family x size</c> voice profile table. Loaded from config (or the
/// shipped default) and hot-reloaded on save. Resolution order is strict:
///   exact (family x size) -> family wildcard (size "*") -> compiled default.
/// The whole table is validated before it is swapped in; an invalid table is rejected whole so
/// a typo can never silently change a single weapon's feel.
/// </summary>
public sealed class VoiceProfileTable
{
    private readonly IReadOnlyList<VoiceProfile> _entries;
    private readonly Dictionary<(string, string), VoiceProfile> _exact;
    private readonly Dictionary<string, VoiceProfile> _wildcard; // family -> size "*" row

    /// <summary>True when the table parsed and validated cleanly.</summary>
    public bool IsValid { get; }

    /// <summary>Human reason the table is invalid ("" when valid).</summary>
    public string Error { get; }

    /// <summary>The parsed rows, in config order.</summary>
    public IReadOnlyList<VoiceProfile> Entries => _entries;

    private VoiceProfileTable(IReadOnlyList<VoiceProfile> entries, bool valid, string error)
    {
        _entries = entries;
        IsValid = valid;
        Error = error;
        _exact = new Dictionary<(string, string), VoiceProfile>();
        _wildcard = new Dictionary<string, VoiceProfile>(StringComparer.Ordinal);
        foreach (var p in entries)
        {
            if (p.Size == VoiceProfile.AnySize) _wildcard[p.Family] = p;
            else _exact[(p.Family, p.Size)] = p;
        }
    }

    /// <summary>A table from an explicit profile list (code/tests, already validated or trusted).</summary>
    public static VoiceProfileTable FromProfiles(IEnumerable<VoiceProfile> profiles)
        => new(profiles.ToList(), true, "");

    /// <summary>
    /// Parse + validate a whole <c>{"voices":[...]}</c> section. Never throws: any malformed or
    /// invalid content yields an invalid table whose <see cref="Error"/> says why. Absent or empty
    /// <c>voices</c> is a valid empty table (every resolve falls to the compiled default), so the
    /// caller — not this loader — decides when a shipped default must step in.
    /// </summary>
    public static VoiceProfileTable FromConfig(string json, JsonSerializerOptions? options = null)
    {
        var entries = new List<VoiceProfile>();
        var problems = new List<string>();
        try
        {
            var docOpts = DocOptions(options);
            using var doc = JsonDocument.Parse(json, docOpts);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("voices", out var arr)
                && arr.ValueKind == JsonValueKind.Array)
            {
                var i = 0;
                foreach (var el in arr.EnumerateArray())
                {
                    ParseEntry(el, $"[voices][{i}]", entries, problems);
                    i++;
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var i = 0;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    ParseEntry(el, $"[{i}]", entries, problems);
                    i++;
                }
            }
        }
        catch (Exception e)
        {
            problems.Add($"not valid JSON ({e.Message})");
        }

        if (problems.Count > 0) return new(entries, false, string.Join("; ", problems));
        return new(entries, true, "");
    }

    /// <summary>Serialize the current rows back to the operator-facing <c>{"voices":[...]}</c> shape.</summary>
    public string ToConfigJson(JsonSerializerOptions? options = null) => Serialize(_entries);

    /// <summary>Serialize an explicit set of rows to the operator-facing shape (UI/text-editor surface).</summary>
    public static string Serialize(IEnumerable<VoiceProfile> profiles)
    {
        var opts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
        };
        return JsonSerializer.Serialize(new { voices = profiles }, opts);
    }

    /// <summary>
    /// Resolve the profile for (family, size). Order is exact -> wildcard -> compiled default.
    /// Null only when the family has no recipe anywhere (the catalog refuses to guess).
    /// </summary>
    public VoiceProfile? Resolve(string family, string size)
    {
        if (_exact.TryGetValue((family, size), out var exact)) return exact;
        if (_wildcard.TryGetValue(family, out var wild)) return wild;
        return WeaponVoiceCatalog.CompiledDefault(family, size);
    }

    /// <summary>True when this (family,size) resolves to a real profile (exact, wildcard, or default).</summary>
    public bool Knows(string family, string size) => Resolve(family, size) is not null;

    private static void ParseEntry(JsonElement el, string path, List<VoiceProfile> entries, List<string> problems)
    {
        var start = problems.Count;
        if (el.ValueKind != JsonValueKind.Object)
        {
            problems.Add($"{path}: not an object");
            return;
        }

        var family = StringOf(el, "family");
        var size = StringOf(el, "size");
        var shape = StringOf(el, "shape");
        var gain = OptDouble(el, "gain");
        var dur = OptInt(el, "durationMs");
        var dirY = OptInt(el, "dirY");
        var tail = StringOf(el, "tail");

        if (string.IsNullOrWhiteSpace(family)) problems.Add($"{path}: 'family' is required");
        if (!IsKnownSize(size)) problems.Add($"{path}: size '{size}' must be one of *|small|medium|large|huge");
        if (string.IsNullOrWhiteSpace(shape)) problems.Add($"{path}: 'shape' is required");
        else if (!IsKnownShape(shape)) problems.Add($"{path}: unknown shape '{shape}'");
        if (!gain.HasValue) problems.Add($"{path}: 'gain' is required");
        else if (gain.Value < 0 || gain.Value > 1) problems.Add($"{path}: gain {gain.Value:0.000} is outside 0..1");
        if (!dur.HasValue) problems.Add($"{path}: 'durationMs' is required");
        else if (dur.Value < 0) problems.Add($"{path}: durationMs {dur.Value} is negative");
        if (dirY is not null && (dirY.Value < 0 || dirY.Value > 36000))
            problems.Add($"{path}: dirY {dirY.Value} is outside the engine corner units 0..36000");
        if (tail is not null && !IsKnownShape(tail)) problems.Add($"{path}: unknown tail '{tail}'");

        if (problems.Count != start) return; // reject the whole entry, name every problem above

        var fam = family!.Trim();
        var sz = size!.Trim();
        // dirY defaults to the family's recoil direction when the operator omits it, so a
        // cannon row without dirY still pushes BACK instead of silently pushing forward.
        var dir = dirY ?? WeaponVoiceCatalog.RecoilDirY(fam);
        entries.Add(new VoiceProfile(fam, sz, gain!.Value, shape!.Trim(), dur!.Value, dir, tail?.Trim()));
    }

    private static bool IsKnownSize(string? s)
        => s is not null && (s.Trim() == VoiceProfile.AnySize || VoiceProfile.KnownSizes.Contains(s.Trim()));

    private static bool IsKnownShape(string? s)
        => s is not null && VoiceProfile.KnownShapes.Contains(s.Trim());

    private static string? StringOf(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? OptDouble(JsonElement o, string name)
    {
        if (!o.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) return null;
        return v.GetDouble();
    }

    private static int? OptInt(JsonElement o, string name)
    {
        if (!o.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetInt32();
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var n)) return n;
        return null;
    }

    private static JsonDocumentOptions DocOptions(JsonSerializerOptions? o)
    {
        var d = new JsonDocumentOptions
        {
            AllowTrailingCommas = o?.AllowTrailingCommas ?? false,
            CommentHandling = o is { ReadCommentHandling: JsonCommentHandling.Skip }
                ? JsonCommentHandling.Skip
                : JsonCommentHandling.Disallow, // tolerate the project's comment/trailing-comma conventions
        };
        if (o?.AllowTrailingCommas ?? false) d.AllowTrailingCommas = true;
        return d;
    }
}