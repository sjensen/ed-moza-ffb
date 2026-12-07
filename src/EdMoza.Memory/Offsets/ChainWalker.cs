// Pure pointer-chain walker. Given a field's chain and a MemoryView (synthetic
// buffer or live process), resolves the motion value under the single unified
// community rule: deref a 64-bit pointer at every offset except the last, add
// the last offset, read a little-endian float32.
//
// Defensive behaviour: an empty/null chain or an address that collapses to a
// non-positive pointer (stale-offset marker) yields NaN — "no reliable value
// this tick" — so a bad import degrades to nothing instead of garbage.

namespace EdMoza.Memory.Offsets;

public static class ChainWalker
{
    /// <summary>Resolve a field's value against a memory view. Returns NaN when
    /// the chain is unreliable (empty, or a deref produced a non-positive pointer).</summary>
    public static double Read(OffsetField field, MemoryView view)
    {
        var addr = FloatAddress(field, view);
        return addr <= 0 ? double.NaN : view.ReadFloat(addr);
    }

    /// <summary>Resolve the absolute VIRTUAL ADDRESS of a field's final float32
    /// (the address the last offset is added to), or 0 when the chain is
    /// unreliable (empty/null, or a deref collapsed to a non-positive pointer).
    /// This is the recovery scan's anchor: the float address of a field that still
    /// reads plausibly anchors a bounded re-scan, instead of the impossible
    /// "process base at address 0" guess (t_d06f1838).</summary>
    public static long FloatAddress(OffsetField field, MemoryView view)
    {
        if (field == null || field.Offsets == null || field.Offsets.Length == 0) return 0L;

        var address = field.Base;
        var offs = field.Offsets;
        var last = offs.Length - 1;

        // Deref at every offset except the last: follow each 64-bit pointer in turn.
        // Note: field.Base is legitimately 0 for the bundled chains — the root
        // pointer VALUE lives in Offsets[0] (see WagnardXmlOffsets), so 0 is a
        // fine starting address, not a stale marker. The non-positive guard must
        // apply to each deref RESULT, not the starting address, or every Base-0
        // chain collapses to 0 on the first iteration (t_d06f1838).
        for (var i = 0; i < last; i++)
        {
            address = view.ReadPointer(address + offs[i]);
            if (address <= 0) return 0L;
        }

        if (address <= 0) return 0L;
        return address + offs[last];
    }
}