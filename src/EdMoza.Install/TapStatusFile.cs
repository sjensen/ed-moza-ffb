// W4 §6 (t_cf045e18): the machine-readable status file.
//
// "Bypass is a stated outcome, not a failure to hide." When the tap's hooks do not resolve, the
// installer writes nothing into the game directory and publishes a Bypassed record with the
// observed reason here. The bridge's next start (or the operator) reads the same facts.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace EdMoza.Install;

/// <summary>One published lifecycle observation. <see cref="State"/> is a W4 state tag verbatim.</summary>
public sealed record TapStatusRecord(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("detail")] string Detail,
    [property: JsonPropertyName("evidence")] IReadOnlyList<string> Evidence,
    [property: JsonPropertyName("atUtc")] DateTime AtUtc,
    [property: JsonPropertyName("tapPath")] string? TapPath = null,
    [property: JsonPropertyName("tapSha256")] string? TapSha256 = null,
    [property: JsonPropertyName("gameDirectory")] string? GameDirectory = null,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string>? Warnings = null)
{
    // A status file is compared by VALUE, including its evidence lists — a JSON round trip must not
    // turn an equal record into a different one just because one side is an array and the other a list.
    public bool Equals(TapStatusRecord? other) =>
        other is not null
        && string.Equals(State, other.State, StringComparison.Ordinal)
        && string.Equals(Reason, other.Reason, StringComparison.Ordinal)
        && string.Equals(Detail, other.Detail, StringComparison.Ordinal)
        && AtUtc == other.AtUtc
        && string.Equals(TapPath, other.TapPath, StringComparison.Ordinal)
        && string.Equals(TapSha256, other.TapSha256, StringComparison.Ordinal)
        && string.Equals(GameDirectory, other.GameDirectory, StringComparison.Ordinal)
        && SequenceEqual(Evidence, other.Evidence)
        && SequenceEqual(Warnings, other.Warnings);

    public override int GetHashCode() => HashCode.Combine(State, Detail, AtUtc);

    private static bool SequenceEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right) =>
        (left ?? Array.Empty<string>()).SequenceEqual(right ?? Array.Empty<string>(), StringComparer.Ordinal);
}

public static class TapStatusFile
{
    public static string DefaultPath(string? localAppData = null) =>
        Path.Combine(TapStatePaths.StateDirectory(localAppData), "tap-status.json");

    /// <summary>
    /// Publish the "the tap installed nothing and the game runs unmodified" outcome. This is the
    /// ONLY writer for <see cref="EdMoza.Weapons.Diagnostics.TapStates.Bypassed"/>.
    /// </summary>
    public static void WriteBypass(string path, string reason, DateTime atUtc, IReadOnlyList<string>? evidence = null)
    {
        Save(path, new TapStatusRecord(
            State: EdMoza.Weapons.Diagnostics.TapStates.Bypassed,
            Reason: reason,
            Detail: "the tap resolved none of its hooks; nothing was written into the game directory",
            Evidence: evidence ?? Array.Empty<string>(),
            AtUtc: atUtc));
    }

    /// <summary>Write the record atomically (temp in the same directory, then rename).</summary>
    public static void Save(string path, TapStatusRecord record)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        var temp = path + ".edmoza-tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var json = JsonSerializer.Serialize(record, SerializerOptions);
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(fs))
            {
                writer.Write(json);
                writer.Flush();
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>Load a published status. Malformed data is null with a reason, never guessed.</summary>
    public static TapStatusRecord? Load(string path, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(path))
            {
                error = $"no tap status at '{path}'";
                return null;
            }
            var record = JsonSerializer.Deserialize<TapStatusRecord>(File.ReadAllText(path), SerializerOptions);
            if (record is null || string.IsNullOrWhiteSpace(record.State))
            {
                error = $"tap status '{path}' is empty or carries no state";
                return null;
            }
            return record;
        }
        catch (Exception ex)
        {
            error = $"tap status '{path}' could not be read: {ex.Message}";
            return null;
        }
    }

    public static TapStatusRecord? Load(string path) => Load(path, out _);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        // Machine-readable means compact: one line, keys exactly as tagged, no pretty spacing that
        // would make a grep-based reader miss "state":"ProxyConflict".
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}