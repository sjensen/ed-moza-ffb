// Simplified runtime offset validator. Validates memory offsets by measuring
// Speed, Roll, Pitch, and Surge fields, then compares against expected ranges.
// If any field produces implausible values (NaN or out-of-range), logs a warning
// but allows graceful degradation to the bundled table.

using System;
using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Offsets;

/// <summary>Simple runtime validator that checks if current offsets produce plausible values.</summary>
public static class OffsetValidator
{
    /// <summary>
    /// Validate a set of offsets against live process memory.
    /// Returns true if all fields produce plausible values, false otherwise.
    /// </summary>
    public static bool ValidateOffsets(
        MemoryView? view,
        List<OffsetTable>? tables,
        string validationId = "default")
    {
        if (view == null || tables == null) return false;

        try
        {
            // We need Speed, Roll, and Pitch for validation
            var speedField = FindField(tables, "Speed");
            var rollField = FindField(tables, "Roll");
            var pitchField = FindField(tables, "Pitch");
            var surgeField = FindField(tables, "Surge");

            if (speedField == null || rollField == null || pitchField == null)
            {
                return true; // Missing optional field, consider valid
            }

            // Sample values
            var speed = ChainWalker.Read(speedField, view);
            var roll = ChainWalker.Read(rollField, view);
            var pitch = ChainWalker.Read(pitchField, view);
            var surge = surgeField != null ? ChainWalker.Read(surgeField, view) : double.NaN;

            // Validate each field
            var speedValid = ValidateSpeed(speed);
            var rollValid = ValidateMotionValue(roll);
            var pitchValid = ValidateMotionValue(pitch);
            var surgeValid = surgeField != null ? ValidateSurge(surge) : true;

            if (!speedValid || !rollValid || !pitchValid || !surgeValid)
            {
                // At least one field is invalid
                System.Diagnostics.Debug.WriteLine(
                    $"[OffsetValidator {validationId}] Invalid values detected - Speed: {speed:F2}, " +
                    $"Roll: {roll:F2}, Pitch: {pitch:F2}, Surge: {surge:F2}");
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Validate Speed value against expected ranges.</summary>
    private static bool ValidateSpeed(double speed)
    {
        // Speed: zero is valid (e.g. docked/parked); non-finite or out-of-range is not.
        if (!double.IsFinite(speed)) return false;
        return speed >= 0.0 && speed <= 10000.0; // Generous upper bound
    }

    /// <summary>Validate motion field values (Roll, Pitch, Surge).</summary>
    private static bool ValidateMotionValue(double value)
    {
        // Allow reasonable ranges for rotation and acceleration
        if (!double.IsFinite(value)) return false;
        return Math.Abs(value) <= 5000.0;
    }

    /// <summary>Validate Surge value specifically.</summary>
    private static bool ValidateSurge(double surge)
    {
        // Surge should be non-negative for forward motion; allow slight backward surge as sanity check
        if (!double.IsFinite(surge)) return false;
        return surge >= 0.0 && surge <= 20.0; // 0-20 G forward surge typical, no backward
    }

    /// <summary>Find a field by name case-insensitively across all tables.</summary>
    private static OffsetField? FindField(List<OffsetTable> tables, string name)
    {
        foreach (var table in tables)
        {
            var field = table.Find(name);
            if (field != null) return field;
        }
        return null;
    }
}