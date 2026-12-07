// Tests for the pointer-chain walker against synthetic (in-memory) buffers.
// The walk follows the single community rule: deref a 64-bit pointer at every
// offset except the last, add the last offset, read a little-endian float32.

using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

public class ChainWalkerTests
{
    private const long Base = 0x1000;

    private static void Write64(byte[] b, int off, long v)
    {
        for (var i = 0; i < 8; i++) b[off + i] = (byte)((v >> (8 * i)) & 0xFF);
    }

    private static byte[] Buffer(int size) => new byte[Base + size];

    private static ByteArrayMemoryView View(byte[] bytes) => new(bytes, Base);

    [Fact]
    public void MultiHop_Chain_Resolves_Expected_Float()
    {
        // offsets = [0x40, 0x20, 0x10]; base at 0x1000
        // hop1: ReadPointer(0x1000+0x40)=ReadPointer(0x1040) -> pointer to 0x1100
        // hop2: ReadPointer(0x1100+0x20)=ReadPointer(0x1120) -> pointer to 0x1200
        // read: ReadFloat(0x1200+0x10)=ReadFloat(0x1210)
        var buf = Buffer(0x300);
        Write64(buf, 0x40, 0x1100);
        Write64(buf, 0x120, 0x1200);
        Float32.EncodeLe(buf, 0x210, 4.5f);

        var field = new OffsetField("Test", new long[] { 0x40, 0x20, 0x10 }, Base);
        Assert.Equal(4.5, ChainWalker.Read(field, View(buf)), 5);
    }

    [Fact]
    public void Single_Offset_Chain_Reads_At_Base_Plus_Offset()
    {
        var buf = Buffer(0x20);
        Float32.EncodeLe(buf, 0x10, -2.25f);
        var field = new OffsetField("Test", new long[] { 0x10 }, Base);
        Assert.Equal(-2.25, ChainWalker.Read(field, View(buf)), 5);
    }

    [Fact]
    public void OutOfRange_Chain_Yields_NaN_Not_Garbage()
    {
        // No pointers planted: every deref reads 0 -> address collapses to <= 0 -> NaN.
        var buf = Buffer(0x40);
        var field = new OffsetField("Test", new long[] { 0x40, 0x20, 0x10 }, Base);
        Assert.True(double.IsNaN(ChainWalker.Read(field, View(buf))));
    }

    [Fact]
    public void NullTerminated_Pointer_Yields_NaN()
    {
        // First hop reads a valid pointer; second hop lands on a zero pointer (stale).
        var buf = Buffer(0x300);
        Write64(buf, 0x40, 0x1100);
        Write64(buf, 0x120, 0L);                                          // stale
        var field = new OffsetField("Test", new long[] { 0x40, 0x20, 0x10 }, Base);
        Assert.True(double.IsNaN(ChainWalker.Read(field, View(buf))));
    }

    [Fact]
    public void Empty_Or_Null_Chain_Yields_NaN()
    {
        var buf = Buffer(0x40);
        var view = View(buf);
        Assert.True(double.IsNaN(ChainWalker.Read(null!, view)));
        Assert.True(double.IsNaN(ChainWalker.Read(new OffsetField("E", new long[0], Base), view)));
    }
}