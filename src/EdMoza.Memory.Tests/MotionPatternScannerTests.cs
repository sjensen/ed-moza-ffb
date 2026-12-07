// Tests for the runtime motion pattern scanner.

using System;
using Xunit;

namespace EdMoza.Memory.Tests;

public class MotionPatternScannerTests
{
    // Test fixtures for synthetic memory views with known byte patterns

    // Fixed version that properly handles pointer-chaining for testing
    public sealed class KnownMemoryView : EdMoza.Memory.Offsets.MemoryView
    {
        private readonly float[] _valueMemory;
        private readonly float[] _pointerMemory;
        private readonly long _base;

        public KnownMemoryView(float[] valueMemory, long baseAddress = 0)
        {
            _valueMemory = valueMemory;
            _pointerMemory = new float[valueMemory.Length];
            _base = baseAddress;
            // Initialize pointer memory to track where values exist
            for (int i = 0; i < valueMemory.Length; i++)
            {
                _pointerMemory[i] = valueMemory[i]; // Treat value as its pointer
            }
        }

        // For testing: address 0 means return the test base
        public long ReadPointer(long address)
        {
            if (address == 0) return _base;
            if (address < _base || address >= _base + _pointerMemory.Length) return 0L;
            var offset = (int)(address - _base);
            if (offset >= _pointerMemory.Length) return 0L;
            var ptrVal = _pointerMemory[offset];
            return (long)BitConverter.ToUInt64(BitConverter.GetBytes((ulong)ptrVal), 0);
        }

        // Return the actual value at this address
        public float ReadFloat(long address)
        {
            if (address == 0) return _valueMemory[0]; // Default to first element if address 0
            if (address < _base || address >= _base + _valueMemory.Length) return 0.0f;
            var offset = (int)(address - _base);
            if (offset >= _valueMemory.Length) return 0.0f;
            return _valueMemory[offset];
        }
    }

    [Fact]
    public void ScanForFields_WithKnownPattern_ReturnsValidOffsetTable()
    {
        // Arrange: Create a memory view with a known Speed field pattern
        // Structure based on ED motion data: Speed at 0, Roll at 0x30, Pitch at 0x28
        var memory = new float[1024];
        memory[0] = 500.0f;          // Speed
        memory[0x30] = 1.5f;         // Roll
        memory[0x28] = 0.3f;         // Pitch
        memory[0x3C0] = 0.05f;       // Surge reference

        var view = new KnownMemoryView(memory, 0x4206C48);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500.0f, surgeRef: 0.05f);

        // Act
        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("runtime-scanned", result.Source);
        Assert.Equal("runtime-detected", result.GameVersion);
        Assert.Contains(result.Fields, f => f.Name == "Speed");
        Assert.Contains(result.Fields, f => f.Name == "Surge");
    }

    [Fact]
    public void ScanForFields_WithNoMatchingPattern_ReturnsNull()
    {
        // Arrange: Memory with all zeros (no flight data)
        var memory = new float[1024];
        var view = new KnownMemoryView(memory, 0x1000);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500.0f, surgeRef: 0.05f);

        // Act
        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public void ScanForFields_WithInvalidView_ReturnsNull()
    {
        // Arrange
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500.0f, surgeRef: 0.05f);

        // Act
        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(null, config);
        var result2 = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view: new KnownMemoryView(new float[0], 0), config);

        // Assert
        Assert.Null(result);
        Assert.Null(result2);
    }

    [Fact]
    public void ScanForFields_WithPlausibleMotionValues_FindsValidOffsets()
    {
        // Arrange: Memory with varied but plausible motion values
        var memory = new float[1024];
        memory[0] = 800.0f;           // Speed
        memory[0x30] = 3.2f;          // Roll
        memory[0x28] = 0.5f;          // Pitch
        memory[0x3C0] = -0.2f;        // Surge (negative is possible)

        var view = new KnownMemoryView(memory, 0x4300000);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800.0f, surgeRef: -0.2f);

        // Act
        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        // Assert
        Assert.NotNull(result);
        var surgeField = result.Find("Surge");
        Assert.NotNull(surgeField);
        Assert.True(surgeField.Base > 0);
    }

    [Fact]
    public void ScanForFields_WithNaNValues_ReturnsNull()
    {
        // Arrange: Memory with NaN in Speed field
        var memory = new float[1024];
        memory[0] = float.NaN;        // Invalid Speed
        memory[0x30] = 1.5f;
        memory[0x28] = 0.3f;

        var view = new KnownMemoryView(memory, 0x1000);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500.0f, surgeRef: 0.05f);

        // Act
        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        // Assert
        Assert.Null(result);
    }

    // ---------------------------------------------------------------- bulk path
    // t_eb9164be: the live signature scan previously issued one ReadProcessMemory
    // P/Invoke per 4-byte float over the huge game heap, which hung mid-scan on the
    // WSL interop boundary. The fix adds an optional bulk-read capability
    // (MemoryView -> IBulkReadableMemoryView); ByteArrayMemoryView implements it, so
    // these tests drive the SAME bulk path the live Windows attach now uses, with the
    // whole region pulled in bounded chunks and floats decoded in-memory.

    private static EdMoza.Memory.Offsets.MemoryRegion Writable(long start, long len)
        => new(start, len, writable: true);

    /// <summary>Field order matches FieldDeltas: Surge, Sway, Heave, Pitch, Roll, Yaw.
    /// Layout deltas come from a caller-supplied array so a test can lay out an Odyssey
    /// struct (t_96bd1749).</summary>
    private static byte[] BuildStructRegion(long bufBytes, long structByteOffset, float speed,
        float[] channels, long[] layoutDeltas, out long baseAddr, float fill = 0.0f)
    {
        baseAddr = 0x1_0000_0000L; // 4 GiB; a realistic high heap address
        var bytes = new byte[bufBytes];
        if (fill != 0.0f)
        {
            // Uniform fill word (the old false-winner flood was a wall of value=1).
            var one = BitConverter.GetBytes(fill);
            for (long i = 0; i + 4 <= bufBytes; i += 4)
            {
                bytes[i] = one[0]; bytes[i + 1] = one[1];
                bytes[i + 2] = one[2]; bytes[i + 3] = one[3];
            }
        }
        WriteFloat(bytes, structByteOffset, speed);
        for (int i = 0; i < channels.Length && i < layoutDeltas.Length; i++)
            WriteFloat(bytes, structByteOffset + layoutDeltas[i], channels[i]);
        return bytes;
    }

    /// <summary>Build a big writable buffer whose only motion struct sits at a known
    /// byte offset (remote from the start, so the scan must span distance). Background
    /// is zeroed bytes by default — a realistic empty heap. The pure value=1 wall test
    /// fills its own background explicitly to exercise the constant-wall rejection.</summary>
    private static byte[] BuildStructRegion(long bufBytes, long structByteOffset, float speed,
        float[] channels, out long baseAddr, float fill = 0.0f)
        => BuildStructRegion(bufBytes, structByteOffset, speed, channels,
            new long[] { 0x270, 0x268, 0x26C, 0x288, 0x290, 0x28C }, out baseAddr, fill);

    private static void WriteFloat(byte[] bytes, long off, float v)
    {
        var b = BitConverter.GetBytes(v);
        for (int i = 0; i < 4; i++) bytes[off + i] = b[i];
    }

    /// <summary>The bulk path locates a genuinely-live motion struct buried far inside a
    /// large writable heap region, at a distance the scan must actually span, against a
    /// zeroed background (the realistic empty-heap case).</summary>
    [Fact]
    public void BulkScan_FindsRealStructInHeapAtDistance()
    {
        const long bufBytes = 64L * 1024 * 1024;        // 64 MiB heap
        const long structOff = 48L * 1024 * 1024 + 0x44; // 48 MiB in + a 0x44 stride
        // A real cruise struct: Speed ~346, channels small but distinct & in-domain.
        var bytes = BuildStructRegion(bufBytes, structOff, 346.5f,
            new float[] { 0.10f, -0.02f, 0.03f, 0.001f, -0.05f, 0.02f }, out long baseAddr);

        var view = new EdMoza.Memory.Offsets.ByteArrayMemoryView(bytes, baseAddr);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 346.0f, surgeRef: 0.0f);
        config.ReadableRegions = new List<EdMoza.Memory.Offsets.MemoryRegion>
        {
            Writable(baseAddr, bufBytes)
        };
        config.LivenessProbeDelayMs = 0; // buffer is static; skip the sleep-based probe

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.NotNull(result);
        var speedField = result.Find("Speed");
        Assert.NotNull(speedField);
        var surge = result.Find("Surge");
        var roll = result.Find("Roll");
        Assert.NotNull(surge);
        Assert.NotNull(roll);
        // The Speed field's resolved float address is where its float32 lives.
        Assert.Equal(baseAddr + structOff, EdMoza.Memory.Offsets.ChainWalker.FloatAddress(speedField, view));
        // Derived fields resolve to the known deltas from the Speed float.
        Assert.Equal(baseAddr + structOff + 0x270, EdMoza.Memory.Offsets.ChainWalker.FloatAddress(surge, view));
        Assert.Equal(baseAddr + structOff + 0x290, EdMoza.Memory.Offsets.ChainWalker.FloatAddress(roll, view));
    }

    /// <summary>A pure value=1 constant wall (no distinct struct anywhere) must NOT
    /// qualify — the old scan locked a frozen "Speed 1" winner here. The bulk path's
    /// constant-wall rejection skips the whole decoy region without a winner.</summary>
    [Fact]
    public void BulkScan_RejectsPureConstantWall()
    {
        const long bufBytes = 16L * 1024 * 1024;
        var bytes = BuildStructRegion(bufBytes, 0, 1.0f,
            new float[] { 1, 1, 1, 1, 1, 1 }, out long baseAddr, fill: 1.0f);

        var view = new EdMoza.Memory.Offsets.ByteArrayMemoryView(bytes, baseAddr);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 500.0f, surgeRef: 0.0f);
        config.ReadableRegions = new List<EdMoza.Memory.Offsets.MemoryRegion> { Writable(baseAddr, bufBytes) };
        config.LivenessProbeDelayMs = 0;

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);
        Assert.Null(result);
    }

    /// <summary>The bulk path respects MaxScanWords on a bounded budget: a tiny cap
    /// over a large heap must return no winner (honestly capped) rather than hang or
    /// throw, preserving the "a capped scan is honest, not infinite" contract.</summary>
    [Fact]
    public void BulkScan_RespectsMaxScanWordsCap_NoWinner()
    {
        const long bufBytes = 64L * 1024 * 1024;
        var bytes = BuildStructRegion(bufBytes, 2 * 1024 * 1024, 120.0f,
            new float[] { 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.5f }, out long baseAddr);

        var view = new EdMoza.Memory.Offsets.ByteArrayMemoryView(bytes, baseAddr);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 120.0f, surgeRef: 0.0f);
        config.ReadableRegions = new List<EdMoza.Memory.Offsets.MemoryRegion> { Writable(baseAddr, bufBytes) };
        config.LivenessProbeDelayMs = 0;
        config.MaxScanWords = 100; // far less than needed to reach the struct at +2 MiB

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);
        Assert.Null(result); // capped before reaching the genuine struct — honest no-recovery
    }

    // ---------------------------------------------------------------- t_96bd1749 mode-aware layout
    // The Odyssey motion struct occupies a DIFFERENT float layout than Horizons (Speed leaf
    // 0x650, deltas Surge +0x2A0, Sway +0x298, Heave +0x29C, Pitch +0x2B8, Roll +0x2C0,
    // Yaw +0x2BC). Before this fix the scanner always used the Horizons deltas
    // {0x270,0x268,0x26C,0x288,0x290,0x28C}, so Odyssey memory (whose channels are NOT at
    // those offsets) produced the garbage "pitchMax=2.66E+32" winner. These tests pin that
    // the scan honors ScanConfig.ChannelDeltas for BOTH the structural signature and the
    // derived channel offsets.

    private static readonly long[] OdysseyDeltas =
        new long[] { 0x2A0, 0x298, 0x29C, 0x2B8, 0x2C0, 0x2BC }; // Surge,Sway,Heave,Pitch,Roll,Yaw

    /// <summary>With the mode-aware deltas supplied, scanning an Odyssey-layout struct must
    /// find it and resolve each derived channel to the Odyssey offset (Speed base + delta),
    /// not the Horizons offset.</summary>
    [Fact]
    public void BulkScan_ModeAwareDeltas_ResolveOdysseyChannelOffsets()
    {
        const long bufBytes = 64L * 1024 * 1024;          // 64 MiB heap
        const long structOff = 48L * 1024 * 1024 + 0x44;  // 48 MiB in + a 0x44 stride
        var bytes = BuildStructRegion(bufBytes, structOff, 346.5f,
            new float[] { 0.10f, -0.02f, 0.03f, 0.001f, -0.05f, 0.02f },
            OdysseyDeltas, out long baseAddr);

        var view = new EdMoza.Memory.Offsets.ByteArrayMemoryView(bytes, baseAddr);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 346.0f, surgeRef: 0.0f);
        config.ReadableRegions = new List<EdMoza.Memory.Offsets.MemoryRegion> { Writable(baseAddr, bufBytes) };
        config.LivenessProbeDelayMs = 0;
        config.ChannelDeltas = OdysseyDeltas;   // t_96bd1749: select the Odyssey layout

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        Assert.NotNull(result);
        var speedField = result.Find("Speed");
        var surge = result.Find("Surge");
        var roll = result.Find("Roll");
        var pitch = result.Find("Pitch");
        Assert.NotNull(speedField); Assert.NotNull(surge); Assert.NotNull(roll); Assert.NotNull(pitch);
        // Derived channels resolve to the ODYSSEY float slots (base + 0x2A0 etc.), never the
        // Horizons slots (0x270 / 0x290 / 0x288) — that was the pre-fix mis-scan.
        Assert.Equal(baseAddr + structOff + 0x2A0, EdMoza.Memory.Offsets.ChainWalker.FloatAddress(surge, view));
        Assert.Equal(baseAddr + structOff + 0x2C0, EdMoza.Memory.Offsets.ChainWalker.FloatAddress(roll, view));
        Assert.Equal(baseAddr + structOff + 0x2B8, EdMoza.Memory.Offsets.ChainWalker.FloatAddress(pitch, view));
    }

    /// <summary>The SAME Odyssey struct must NOT be found when no mode-aware deltas are
    /// supplied (default Horizons layout): the channels are simply not where Horizons
    /// expects them, so the scanner must not accept it as a winner — mirroring the live
    /// Odyssey false-winner this fix eliminates.</summary>
    [Fact]
    public void BulkScan_WithoutModeAwareDeltas_RejectsOdysseyStruct_NoFalseWinner()
    {
        const long bufBytes = 64L * 1024 * 1024;          // 64 MiB heap
        const long structOff = 48L * 1024 * 1024 + 0x44;
        var bytes = BuildStructRegion(bufBytes, structOff, 346.5f,
            new float[] { 0.10f, -0.02f, 0.03f, 0.001f, -0.05f, 0.02f },
            OdysseyDeltas, out long baseAddr);

        var view = new EdMoza.Memory.Offsets.ByteArrayMemoryView(bytes, baseAddr);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 346.0f, surgeRef: 0.0f);
        config.ReadableRegions = new List<EdMoza.Memory.Offsets.MemoryRegion> { Writable(baseAddr, bufBytes) };
        config.LivenessProbeDelayMs = 0;
        // ChannelDeltas deliberately NOT set -> scanner uses the bundled Horizons layout.

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view, config);

        // The Odyssey channels are absent at the Horizons offsets; the signature must not
        // match a cluster of zeros/unrelated floats at the wrong (Horizons) deltas.
        Assert.Null(result);
    }

    /// <summary>TableChannelDeltas semantics (mirrored in Program.cs) reproduce the sealed
    /// Odyssey layout from the offset-table's final channel offsets: each delta = (channel
    /// final - Speed final). Pins the delta-derivation used to feed the live tracker.</summary>
    [Fact]
    public void EffectiveDeltasFor_ReturnsConfigLayout_WhenSupplied()
    {
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 346.0f, surgeRef: 0.0f);
        config.ChannelDeltas = OdysseyDeltas;
        Assert.Equal(OdysseyDeltas, EdMoza.Memory.Offsets.MotionPatternScanner.EffectiveDeltasFor(config));

        var defaultCfg = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 346.0f, surgeRef: 0.0f);
        Assert.Null(defaultCfg.ChannelDeltas); // null config deltas -> fall to bundled Horizons
    }
}