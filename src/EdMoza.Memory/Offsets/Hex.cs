// Self-contained hexadecimal parser for community offset tables. Values in the
// community files are plain uppercase hex (e.g. "04206C48", "0x8", "368") and
// always fit in an unsigned 32-bit word, but we parse to long to stay future-proof.
// Written without Convert/long.Parse(token, 16) so the loader has zero stdlib
// parsing assumptions and never throws on malformed input.

namespace EdMoza.Memory.Offsets;

public static class Hex
{
    /// <summary>Parse an unsigned hex string (optional "0x"/"0X" prefix) to a long.
    /// Returns 0 when the string is empty or not entirely hex digits.</summary>
    public static long Parse(string? text)
    {
        if (text == null) return 0L;
        var s = text.Trim();
        if (s.StartsWith("0x") || s.StartsWith("0X")) s = s.Substring(2);
        s = s.Trim();
        if (s.Length == 0) return 0L;

        long v = 0L;
        foreach (var c in s)
        {
            var d = Digit(c);
            if (d < 0) return 0L;
            v = (v << 4) | (long)d;
        }
        return v;
    }

    private static int Digit(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }
}