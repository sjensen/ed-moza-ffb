// Abstraction over process-memory access, so the pointer-chain walker is pure
// logic testable against synthetic/captured buffers on any platform. The live
// Windows attach implements this interface; tests use the byte-array view.
//
// Byte arithmetic is written out explicitly (no BitConverter dependency) so the
// exact IEEE-754 / little-endian semantics are self-contained and cross-platform.

namespace EdMoza.Memory.Offsets;

/// <summary>Seam over raw memory for a remote process. Live = Windows attach;
/// tests = byte buffer. Addresses are absolute virtual addresses; reads LE.</summary>
public interface MemoryView
{
    /// <summary>Read a 64-bit pointer (little-endian) at <paramref name="address"/>.</summary>
    long ReadPointer(long address);

    /// <summary>Read a 32-bit IEEE float (little-endian) at <paramref name="address"/>.</summary>
    float ReadFloat(long address);
}

/// <summary>
/// Optional bulk-read capability on a <see cref="MemoryView"/>. A live Windows
/// attach implements it so the signature scan can read whole regions with ONE
/// ReadProcessMemory call per chunk instead of one P/Invoke per 4-byte float —
/// over the WSL interop boundary, per-float syscalls on the huge game heap are
/// the runtime cost that made live scans hang (t_eb9164be). Views that do not
/// implement it signal that by omitting the interface; the scanner falls back to
/// per-float <see cref="MemoryView.ReadFloat"/> reads unchanged.
/// </summary>
public interface IBulkReadableMemoryView
{
    /// <summary>
    /// Read up to <paramref name="length"/> bytes at <paramref name="address"/>
    /// in one call. Returns a fresh buffer whose length equals the number of
    /// bytes actually read (may be &lt; length at a region boundary), or null when
    /// the requested range is not readable.
    /// </summary>
    byte[]? ReadBytes(long address, int length);
}

/// <summary>
/// An in-memory <see cref="MemoryView"/> over a flat byte map, for deterministic
/// captured-buffer testing. Out-of-range reads return 0 (a stale-pointer marker).
/// </summary>
public sealed class ByteArrayMemoryView : MemoryView, IBulkReadableMemoryView
{
    private readonly byte[] _bytes;
    private readonly long _base;

    public ByteArrayMemoryView(byte[] bytes, long baseAddress) { _bytes = bytes; _base = baseAddress; }

    private bool InRange(long address, int length)
    {
        long offset = address - _base;
        return offset >= 0 && offset + length <= _bytes.Length;
    }

    public long ReadPointer(long address)
    {
        if (InRange(address, 8)) return Float32.UInt64Le(_bytes, (int)(address - _base));
        return 0L;
    }

    public float ReadFloat(long address)
    {
        if (InRange(address, 4)) return Float32.DecodeLe(_bytes, (int)(address - _base));
        return 0.0f;
    }

    public byte[]? ReadBytes(long address, int length)
    {
        if (length < 0 || !InRange(address, length)) return null;
        var dst = new byte[length];
        Array.Copy(_bytes, (int)(address - _base), dst, 0, length);
        return dst;
    }
}