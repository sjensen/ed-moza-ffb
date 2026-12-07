// Loader for the EliteMotionTelemetry-style JSON offset table (BSD-3 format).
// Shape (verified against the real community file):
//   { "HorizonsShip": { "Speed": "041D0448,0x8,0x368,0x4B8,0x150", ... },
//     "HorizonsSRV": {...}, "OdysseyShip": {...}, "OdysseySRV": {...} }
// Each value is a comma-separated chain; the first token is a bare hex pointer
// offset, subsequent tokens may carry a "0x" prefix. Null/empty chains yield an
// empty (all-zero) field so a bad import degrades without throwing.

using System.Collections.Generic;
using System.Text.Json;

namespace EdMoza.Memory.Offsets;

public static class MotionJsonOffsets
{
    /// <summary>Parse a MotionOffsets.json document into one table per mapping set.</summary>
    public static List<OffsetTable> Load(string json, string gameVersion, string source)
    {
        var result = new List<OffsetTable>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        foreach (var section in root.EnumerateObject())
        {
            var fields = new List<OffsetField>();
            foreach (var field in section.Value.EnumerateObject())
            {
                var chain = field.Value.ValueKind == JsonValueKind.String ? (field.Value.GetString() ?? "") : "";
                fields.Add(new OffsetField(field.Name, ParseChain(chain)));
            }
            result.Add(new OffsetTable(source, gameVersion, section.Name, fields));
        }
        return result;
    }

    private static long[] ParseChain(string chain)
    {
        if (string.IsNullOrWhiteSpace(chain)) return System.Array.Empty<long>();
        var parts = chain.Split(',');
        var arr = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++) arr[i] = Hex.Parse(parts[i]);
        return arr;
    }
}