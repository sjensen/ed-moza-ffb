// Smart offset validation that refreshes the pointer table when the live game
// version differs from the bundled version. The bundled set is 4.4.1.0; if the
// live process is 4.4.1.1, we validate the offsets and refresh if necessary.

using System;
using System.IO;
using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Offsets;

/// <summary>Strategy for loading offset tables with version validation.</summary>
public static class SmartOffsetLoader
{
    /// <summary>
    /// Load offset tables, validating against the live game version.
    /// If the live process version differs from bundled version, attempt to
    /// validate and refresh offsets.
    /// </summary>
    public static List<OffsetTable> LoadWithValidation(MemoryView view, string? liveGameVersion = null,
        Action<string>? scanTraceSink = null)
    {
        var bundled = OffsetDataCatalog.LoadWagnard();

        // Only a PROVEN-CURRENT version (parses and equals the bundled set) may bypass
        // runtime validation. A null/unknown live version — the common live-flight case —
        // and ANY drift (incl. a point release 4.4.1.1 vs 4.4.1.0) MUST go through the
        // runtime validation below: a live trace proved a point release moved the Surge
        // base pointer, so the reader can't trust version alone to catch a per-field
        // misread; it must validate against the actual memory view.
        if (!string.IsNullOrEmpty(liveGameVersion) && !OffsetDataCatalog.TableStaleFor(liveGameVersion))
        {
            return bundled;
        }

        // Table is (or may be) stale; attempt runtime validation and refresh.
        var validated = ValidateAndRefresh(view, bundled, liveGameVersion ?? OffsetDataCatalog.BundledGameVersion(),
            scanTraceSink);
        return validated ?? bundled;
    }

    /// <summary>
    /// Validate current offsets against live memory, refresh if mismatch detected.
    /// Returns null if validation fails and we fall back to bundled.
    /// </summary>
    private static List<OffsetTable>? ValidateAndRefresh(
        MemoryView view,
        List<OffsetTable> bundled,
        string liveGameVersion,
        Action<string>? scanTraceSink = null)
    {
        try
        {
            // Strategy: Sample Speed and other fields, compare against expected ranges
            // If any field produces implausible values (NaN, all zeros), attempt to re-scan
            var speedField = FindField(bundled, "Speed");
            var rollField = FindField(bundled, "Roll");
            var surgeField = FindField(bundled, "Surge");

            if (speedField == null || rollField == null || surgeField == null)
            {
                // Missing required fields, cannot validate
                return null;
            }

            // Attempt to read motion values
            var speed = ChainWalker.Read(speedField, view);
            var roll = ChainWalker.Read(rollField, view);
            var surge = ChainWalker.Read(surgeField, view);

            // Check for NaN (offset misalignment)
            if (double.IsNaN(speed) || double.IsNaN(roll) || double.IsNaN(surge))
            {
                // Offsets appear wrong; try to refresh
                return RefreshOffsets(view, liveGameVersion, scanTraceSink);
            }

            // Check if values are plausible (not all zeros, reasonable ranges)
            // Speed: 0-5000 m/s typical for flight
            // Roll/Pitch: -100 to 100 m/s typical rotation rates
            var isPlausible = IsPlausibleValues(speed, roll, surge);

            if (!isPlausible)
            {
                return RefreshOffsets(view, liveGameVersion, scanTraceSink);
            }

            // Offsets are valid
            return bundled;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Attempt to refresh offsets by scanning for known patterns.</summary>
    private static List<OffsetTable>? RefreshOffsets(MemoryView view, string gameVersion,
        Action<string>? scanTraceSink = null)
    {
        // Anchor the scan on a field of the bundled table that STILL reads plausibly.
        // A real OS process mapper has no "process base at address 0", so a scan with no
        // anchor would bail at once (t_d06f1838); a working field's resolved float
        // address is the only reliable place to anchor a bounded re-scan. If no bundled
        // field reads plausibly (the whole struct moved / not attached), we cannot recover
        // and fall back to the bundled set (no-signal), exactly as before.
        var config = new ScanConfig(expectedSpeed: 500.0f, surgeRef: 0.0f);

        // Pointer-independent float-signature path FIRST (t_3ff243e9 core): locate the
        // motion struct by scanning the process's READABLE REGIONS for its known float
        // layout — no version-locked root slot, no bundled pointer. A game patch that
        // moves the root pointer (4.4.1.1) cannot break a scan keyed on the struct's own
        // values. The regions come from the live attach's pid; when the view exposes one
        // (ProcessMemoryView), we enumerate them; otherwise we fall through to the
        // anchored/legacy path. The trace records every candidate tried so the reader can
        // log it (R1 diagnostic-first).
        var trace = new ScanTrace();
        var regions = ReadableRegionsOf(view);
        if (regions is { Count: > 0 })
        {
            config.ReadableRegions = regions;
            // Live process attach: only accept a candidate whose Speed is REWRITTEN
            // between two reads (a real in-flight struct changes every frame). Frozen
            // constants — static buffers, even inside large allocations — never change
            // bits and are rejected (t_3ff243e9: every prior live winner was one).
            // Synthetic/buffer views use the default 0 (off) so static fixtures pass.
            config.LivenessProbeDelayMs = 120;
        }
        else
        {
            // ResolveAnchor returns the float address of the Speed field when Speed itself
            // still reads finite — and 0 otherwise. Only Speed may anchor the re-scan. The
            // anchored path relabels the anchor "Speed" and re-derives EVERY other field as a
            // delta FROM it (MotionPatternScanner.ScanSpeedField), so anchoring on any other
            // field (say Roll, when Speed is the stale one) would silently relabel that field
            // "Speed" and shift every derived delta by (field-Speed): wrong-but-finite motion,
            // worse than an honest no-recovery (t_434fc24d). ResolveAnchor therefore never
            // returns a non-Speed anchor. When no Speed anchor exists (address 0), the scan
            // falls through to its anchor-free legacy path, which on a real process mapper
            // bails honestly (no base at address 0 -> null -> no-signal) and in synthetic
            // buffer views uses the faked base as before.
            config.AnchorAddress = ResolveAnchor(view,
                FindWorkingAnchorFields(OffsetDataCatalog.LoadWagnard()));
        }

        var scanned = MotionPatternScanner.ScanForFields(view, config, trace);
        OffsetLogger.LogScanTrace(trace, scanTraceSink);

        if (scanned != null)
        {
            // Successfully scanned; validate by sampling
            var speedField = scanned.Find("Speed");
            if (speedField != null)
            {
                var speed = ChainWalker.Read(speedField, view);
                if (!double.IsNaN(speed) && speed > 0.0)
                {
                    // Valid scan result
                    return new List<OffsetTable> { scanned };
                }
            }
        }

        // No honest recovery possible (no Speed anchor resolved and the anchor-free scan
        // did not validate): fall back to bundled (no-signal.)
        return null;
    }

    /// <summary>Enumerate the readable regions of the process <paramref name="view"/>
    /// reads — the pointer-independent scan surface. A real live attach (ProcessMemoryView)
    /// exposes its pid, so regions come from the OS; synthetic/buffer views yield an empty
    /// set and the caller uses the anchored/legacy path instead. Never throws (empty set
    /// on any failure).</summary>
    public static IReadOnlyList<MemoryRegion> ReadableRegionsOf(MemoryView view)
    {
        try
        {
            if (view is ProcessMemoryView pv) return ProcessRegions.ReadableOf(pv.Pid);
            return new List<MemoryRegion>();
        }
        catch (Exception) { return new List<MemoryRegion>(); }
    }

    /// <summary>The ONE field that may anchor the runtime re-scan. The anchored path of
    /// MotionPatternScanner relabels the anchor as "Speed" and re-derives every other
    /// field as a delta FROM it, so ONLY Speed can ever be an anchor. Offering any other
    /// field (t_434fc24d originally offered Speed/Roll/Pitch/Sway/Heave) let the anchor
    /// fall onto e.g. Roll when Speed was stale, silently fabricating a Roll-as-Speed
    /// table — so the candidate set is exactly { Speed }; ResolveAnchor still re-checks
    /// the name as a defensive assertion should this ever grow again.</summary>
    private static List<OffsetField> FindWorkingAnchorFields(List<OffsetTable>? tables)
    {
        var result = new List<OffsetField>();
        if (tables is null) return result;
        var f = FindField(tables, "Speed");
        if (f != null) result.Add(f);
        return result;
    }

    /// <summary>
    /// The resolved float address of the Speed field when Speed still reads a finite,
    /// plausible live value — or 0 when it does not (cannot honestly recover; fall back
    /// to bundled). Only the Speed field may anchor the re-scan: MotionPatternScanner
    /// relabels the anchor "Speed" and re-derives every other field as a delta FROM it, so
    /// an anchor resolved onto any other field (e.g. Roll when Speed is stale) would
    /// silently fabricate wrong-but-finite motion (t_434fc24d). Trying the later fields
    /// would be a bug, NOT a fallback — hence they are skipped outright. This is the
    /// authoritative guard that makes a non-Speed anchor impossible; ScanSpeedField's
    /// finite-and-positive bar is defense in depth on top.
    /// </summary>
    private static long ResolveAnchor(MemoryView view, List<OffsetField> candidates)
    {
        foreach (var f in candidates)
        {
            if (!string.Equals(f.Name, "Speed", System.StringComparison.OrdinalIgnoreCase)) continue;
            var addr = ChainWalker.FloatAddress(f, view);
            if (addr <= 0) return 0L;
            var v = ChainWalker.Read(f, view);
            if (double.IsFinite(v)) return addr;
        }
        return 0L;
    }

    /// <summary>Check if motion values are within plausible ranges.</summary>
    private static bool IsPlausibleValues(double speed, double roll, double surge)
    {
        // Speed: should be >0 in flight
        if (speed <= 0.0) return false;

        // Roll/Pitch: reasonable rotation rates
        if (double.IsNaN(roll) || Math.Abs(roll) > 5000.0) return false;

        // Surge: should be non-negative in forward flight
        return surge >= -10.0; // Allow slight backward surge
    }

    /// <summary>Find a field by name case-insensitively.</summary>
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