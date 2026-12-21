using System.Globalization;
using System.Text.RegularExpressions;

namespace EdMoza.Weapons;

/// <summary>
/// Reads a tap capture (the same line format EdMoza.Tap writes to tap.log) and returns real
/// TapEvents. This is what makes "the engine works" a claim about measured data instead of a
/// scripted happy path: every published cue can be replayed against the session it came from.
/// </summary>
public static class Replay
{
    // v1 of the tap wrote only seq/tick/id/obj; v2 added kind/sem/d/az/fl. Both must replay, or the
    // earliest captures cannot be used as regression evidence.
    private static readonly Regex Ev = new(
        @"ev seq=(?<seq>\d+)\s+tick=(?<tick>\d+)\s+id=(?<id>\d+)\s+obj=(?<obj>\d+)" +
        @"(?:\s+kind=(?<kind>\d+))?(?:\s+sem=(?<sem>\d+))?(?:\s+d=(?<d>-?[\d.]+))?" +
        @"(?:\s+az=(?<az>-?[\d.]+))?(?:\s+fl=(?<fl>\d+))?",
        RegexOptions.Compiled);

    private static int Int(Group g, int fallback) => g.Success ? int.Parse(g.Value, CultureInfo.InvariantCulture) : fallback;
    private static float Float(Group g, float fallback) => g.Success ? float.Parse(g.Value, CultureInfo.InvariantCulture) : fallback;

    /// <summary>
    /// Parse ONE tap log line. Non-event lines (the ring header, blank lines, partial trailing
    /// writes) return false so a live tail can feed every complete line through the exact same
    /// parser the offline tools use.
    /// </summary>
    public static bool TryParseLine(string line, out TapEvent ev)
    {
        var m = Ev.Match(line);
        if (!m.Success)
        {
            ev = default;
            return false;
        }
        var flags = (uint)Int(m.Groups["fl"], 1);
        var distanceM = Float(m.Groups["d"], 0f);
        ev = new TapEvent(
            Seq: ulong.Parse(m.Groups["seq"].Value, CultureInfo.InvariantCulture),
            TickMs: long.Parse(m.Groups["tick"].Value, CultureInfo.InvariantCulture),
            UnixMs: 0,
            GameObject: ulong.Parse(m.Groups["obj"].Value, CultureInfo.InvariantCulture),
            EventId: uint.Parse(m.Groups["id"].Value, CultureInfo.InvariantCulture),
            Kind: (ushort)Int(m.Groups["kind"], TapEvent.KindPost),
            Flags: flags,
            DistanceM: distanceM,
            AzimuthDeg: Float(m.Groups["az"], 0f),
            // t_e279e9ee: fl is a BITFIELD (bit0 positioned, bit1 no listener, bit2 far), not a
            // boolean - fl=2 means "no listener", which is the opposite of local-verified. Derive
            // the verdict from the same predicate the live gate uses, so replay/analysis agree.
            LocalVerified: AttributionGate.IsLocalVerified(flags, distanceM));
        return true;
    }

    public static IEnumerable<TapEvent> Read(string path)
    {
        using var reader = new StreamReader(path);
        string? line;
        while ((line = reader.ReadLine()) is not null)
            if (TryParseLine(line, out var ev)) yield return ev;
    }

    /// <summary>Only events inside [fromSeq, toSeq] (inclusive), for boundary-disciplined analysis.</summary>
    public static IEnumerable<TapEvent> Read(string path, ulong fromSeq, ulong toSeq = ulong.MaxValue)
        => Read(path).Where(e => e.Seq >= fromSeq && e.Seq <= toSeq);
}
