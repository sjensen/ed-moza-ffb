// Headless tests for the native module-resolution seam of the read-only
// PointerScanner (t_c5414e0c): the MODULEENTRY32W byte decoder and the
// ProcessModules resolver, without any Windows API. The WinAPI toolhelp
// functions only fill this byte layout — decoding it never touches the OS.

using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

public sealed class ModuleEntry32WTests
{
    private static byte[] Entry(long baseAddr, int imageSize, string name)
    {
        var entry = new byte[ModuleEntry32W.Size];
        // dwSize@0
        entry[ModuleEntry32W.SizeOffset] = (byte)(ModuleEntry32W.Size & 0xFF);
        entry[ModuleEntry32W.SizeOffset + 1] = (byte)((ModuleEntry32W.Size >> 8) & 0xFF);
        entry[ModuleEntry32W.SizeOffset + 2] = (byte)((ModuleEntry32W.Size >> 16) & 0xFF);
        entry[ModuleEntry32W.SizeOffset + 3] = (byte)((ModuleEntry32W.Size >> 24) & 0xFF);
        // modBaseAddr@24 (8 bytes LE)
        for (int i = 0; i < 8; i++)
            entry[ModuleEntry32W.BaseAddressOffset + i] = (byte)((ulong)baseAddr >> (8 * i));
        // modBaseSize@32 (4 bytes LE)
        entry[ModuleEntry32W.ImageSizeOffset] = (byte)(imageSize & 0xFF);
        entry[ModuleEntry32W.ImageSizeOffset + 1] = (byte)((imageSize >> 8) & 0xFF);
        entry[ModuleEntry32W.ImageSizeOffset + 2] = (byte)((imageSize >> 16) & 0xFF);
        entry[ModuleEntry32W.ImageSizeOffset + 3] = (byte)((imageSize >> 24) & 0xFF);
        // szModule@48 (UTF-16LE, NUL-terminated)
        for (int i = 0; i < name.Length; i++)
        {
            entry[ModuleEntry32W.NameOffset + i * 2] = (byte)(name[i] & 0xFF);
            entry[ModuleEntry32W.NameOffset + i * 2 + 1] = (byte)((name[i] >> 8) & 0xFF);
        }
        return entry;
    }

    [Fact]
    public void DecodesModuleEntry()
    {
        var entry = Entry(0x7FF6F0000000L, 0x24EB000, "EliteDangerous64.exe");

        Assert.Equal(0x7FF6F0000000L, ModuleEntry32W.ReadBaseAddress(entry));
        Assert.Equal(0x24EB000, ModuleEntry32W.ReadImageSize(entry));
        Assert.Equal("EliteDangerous64.exe", ModuleEntry32W.ReadName(entry));
        Assert.True(ModuleEntry32W.HasName(entry, "elitedangerous64"));
    }

    [Fact]
    public void HandlesShortAndNullBuffersSafely()
    {
        Assert.Equal(0L, ModuleEntry32W.ReadBaseAddress(null!));
        Assert.Equal(0L, ModuleEntry32W.ReadBaseAddress(new byte[4]));
        Assert.Equal(0, ModuleEntry32W.ReadImageSize(null!));
        Assert.Equal("", ModuleEntry32W.ReadName(null!));
    }

    [Fact]
    public void ProcessModulesFind_MatchesByNameFromResolver()
    {
        const string text =
            "ntdll.dll 0x7FF6F4000000 0x120000\n" +
            "EliteDangerous64.exe 0x7FF6F0000000 0x24EB000\r\n";
        ModuleImage? found = ProcessModules.Find(1234, "EliteDangerous64", _ => text);
        Assert.NotNull(found);
        var image = found.Value;

        Assert.Equal("EliteDangerous64.exe", image.Name);
        Assert.Equal(0x7FF6F0000000L, image.BaseAddress);
        Assert.Equal(0x24EB000L, image.Size);
        Assert.True(image.Contains(0x7FF6F0100000L));
        Assert.False(image.Contains(0x7FF6F3000000L));
    }

    [Fact]
    public void ProcessModulesFind_ReturnsNullOnNoMatchOrFailure()
    {
        Assert.Null(ProcessModules.Find(0, "x", _ => "a 0x1 0x1"));              // bad pid
        Assert.Null(ProcessModules.Find(1234, "", _ => "a 0x1 0x1"));           // blank name
        Assert.Null(ProcessModules.Find(1234, "nope", _ => "a 0x1 0x1\n"));     // no match
        Assert.Null(ProcessModules.Find(1234, "x", _ => null));                 // resolver null
    }
}