// Tests for the offset validator.

using System;
using Xunit;
using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

public class OffsetValidatorTests
{
    // Test fixtures for synthetic memory views with known byte patterns

    // Fixed version that properly handles pointer-chaining for testing
    private sealed class KnownMemoryView : EdMoza.Memory.Offsets.MemoryView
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

        // Return the pointer value stored in this memory slot
        public long ReadPointer(long address)
        {
            if (address < _base || address >= _base + _pointerMemory.Length) return 0L;
            var offset = (int)(address - _base);
            if (offset >= _pointerMemory.Length) return 0L;
            var ptrVal = _pointerMemory[offset];
            return (long)BitConverter.ToUInt64(BitConverter.GetBytes((ulong)ptrVal), 0);
        }

        // Return the actual value at this address
        public float ReadFloat(long address)
        {
            if (address < _base || address >= _base + _valueMemory.Length) return 0.0f;
            var offset = (int)(address - _base);
            if (offset >= _valueMemory.Length) return 0.0f;
            return _valueMemory[offset];
        }
    }
    [Fact]
    public void ValidateOffsets_WithValidValues_ReturnsTrue()
    {
        // Arrange: Create memory with plausible values
        var memory = new float[1024];
        memory[0] = 500.0f;   // Speed
        memory[0x30] = 1.5f;  // Roll
        memory[0x28] = 0.3f;  // Pitch

        var view = new KnownMemoryView(memory, 0x4206C48);
        var table = CreateTestTable(
            new OffsetField("Speed", new long[] { 0 }, 0x4206C48),
            new OffsetField("Roll", new long[] { 0x30 }, 0x4206C48),
            new OffsetField("Pitch", new long[] { 0x28 }, 0x4206C48)
        );

        // Act
        var result = OffsetValidator.ValidateOffsets(view, new List<OffsetTable> { table }, "test");

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void ValidateOffsets_WithNaNSpeed_ReturnsFalse()
    {
        // Arrange: Memory with NaN speed
        var memory = new float[1024];
        memory[0] = float.NaN;
        memory[0x30] = 1.5f;

        var view = new KnownMemoryView(memory, 0x1000);
        var table = CreateTestTable(
            new OffsetField("Speed", new long[] { 0 }, 0x1000),
            new OffsetField("Roll", new long[] { 0x30 }, 0x1000),
            new OffsetField("Pitch", new long[] { 0x28 }, 0x1000)
        );

        // Act
        var result = OffsetValidator.ValidateOffsets(view, new List<OffsetTable> { table });

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void ValidateOffsets_WithZeroSpeed_ReturnsTrue()
    {
        // Speed can be zero (e.g., at stop)
        var memory = new float[1024];
        memory[0] = 0.0f;
        memory[0x30] = 0.0f;

        var view = new KnownMemoryView(memory, 0x1000);
        var table = CreateTestTable(
            new OffsetField("Speed", new long[] { 0, 8, 0x168, 0x4B8 }, 0),
            new OffsetField("Roll", new long[] { 0, 8, 0x168, 0x4B8 }, 0)
        );

        // Act
        var result = OffsetValidator.ValidateOffsets(view, new List<OffsetTable> { table });

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void ValidateOffsets_WithRollOutOfBounds_ReturnsFalse()
    {
        // Arrange: Roll at extreme value
        var memory = new float[1024];
        memory[0] = 500.0f;
        memory[0x30] = 10000.0f; // Far beyond typical

        var view = new KnownMemoryView(memory, 0x1000);
        var table = CreateTestTable(
            new OffsetField("Speed", new long[] { 0 }, 0x1000),
            new OffsetField("Roll", new long[] { 0x30 }, 0x1000),
            new OffsetField("Pitch", new long[] { 0x28 }, 0x1000)
        );

        // Act
        var result = OffsetValidator.ValidateOffsets(view, new List<OffsetTable> { table });

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void ValidateOffsets_WithNegativeSurge_ReturnsFalse()
    {
        // Surge should not be negative
        var memory = new float[1024];
        memory[0] = 500.0f;
        memory[0x30] = 1.0f;
        memory[0x28] = 0.3f;
        memory[0x3C0] = -10.0f; // Surge below -5 tolerance (invalid)

        var view = new KnownMemoryView(memory, 0x1000);
        var table = CreateTestTable(
            new OffsetField("Speed", new long[] { 0 }, 0x1000),
            new OffsetField("Roll", new long[] { 0x30 }, 0x1000),
            new OffsetField("Pitch", new long[] { 0x28 }, 0x1000),
            new OffsetField("Surge", new long[] { 0x3C0 }, 0x1000)
        );

        // Act
        var result = OffsetValidator.ValidateOffsets(view, new List<OffsetTable> { table });

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void ValidateOffsets_WithInvalidView_ReturnsFalse()
    {
        // Act
        var result = OffsetValidator.ValidateOffsets(null, new List<OffsetTable>());
        var result2 = OffsetValidator.ValidateOffsets(view: new KnownMemoryView(new float[0], 0), tables: null);

        // Assert
        Assert.False(result);
        Assert.False(result2);
    }

    /// <summary>Helper to create a simple test table.</summary>
    private OffsetTable CreateTestTable(params OffsetField[] fields)
    {
        return new OffsetTable("test", "4.0", "test", new System.Collections.Generic.List<OffsetField>(fields));
    }
}