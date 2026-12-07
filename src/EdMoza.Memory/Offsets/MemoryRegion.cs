// Readable-region enumeration for the LIVE process, enabling a genuinely
// pointer-independent float-signature scan. A real OS process mapper has NO
// "process base at address 0" (virtual address 0 is the unmapped null page), so
// the old anchor-based recovery — which derived a scan base by walking a bundled
// pointer chain — is structurally impossible on a live attach (t_3ff243e9 probe:
// every bundled chain on game build 4.4.1.1 collapses to address 0 -> NaN).
//
// A float-signature locator instead enumerates the regions of the attached
// process that are actually mapped and readable, then scans those regions for a
// recognisable motion-struct footprint. Region enumeration is platform-specific
// (VirtualQueryEx on Windows, /proc/<pid>/maps on Unix) but the region MODEL and
// the scan logic live here as pure, headless-testable code.
//
// A MemoryRegion is (Start, Length) in absolute virtual addresses. The scanner
// strides float-aligned 4-byte words within [Start, Start+Length).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace EdMoza.Memory.Offsets
{
    /// <summary>A contiguous readable virtual-memory region of a live process.</summary>
    public readonly struct MemoryRegion
    {
        /// <summary>Absolute virtual start address of the region.</summary>
        public long Start { get; }

        /// <summary>Number of readable bytes in the region.</summary>
        public long Length { get; }

        /// <summary>True when the region is writable (a data/heap region). A live
        /// motion struct is WRITTEN every frame, so it can only live in a writable
        /// region; read-only regions (the executable image, tool/data sections)
        /// are scanned to READ but never qualify as a struct home (t_3ff243e9:
        /// the read-only PE image still contains arbitrary floats that read like a
        /// plausible speed beside noise, producing a false winner).</summary>
        public bool Writable { get; }

        public MemoryRegion(long start, long length, bool writable = false)
        {
            Start = start;
            Length = length > 0 ? length : 0;
            Writable = writable;
        }

        public long End => Start + Length;

        public override string ToString() => $"0x{Start:X}-0x{End:X}({Length}){(Writable ? " rw" : " r-")}";
    }

    /// <summary>
    /// Pure parser for /proc/&lt;pid&gt;/maps region lines (Unix). Each line:
    ///   start-end perms offset dev inode pathname
    /// Only lines whose permission string contains 'r' (readable) yield a region,
    /// and only the affected range [start,end) is recorded. Extracted as a pure
    /// static so it is deterministically testable on any host without /proc.
    /// </summary>
    public static class ProcMapsParser
    {
        /// <summary>Parse one buffer of /proc/&lt;pid&gt;/maps content into readable regions.</summary>
        public static List<MemoryRegion> ParseReadable(string content)
        {
            var regions = new List<MemoryRegion>();
            if (string.IsNullOrWhiteSpace(content)) return regions;

            foreach (var raw in content.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;

                // Split on whitespace: [range] [perms] [offset] [dev] [inode] [path...]
                int sp = -1;
                for (int i = 0; i < line.Length; i++)
                {
                    if (line[i] == ' ' || line[i] == '\t') { sp = i; break; }
                }
                if (sp <= 0) continue;

                var range = line.Substring(0, sp);
                var rest = line.Substring(sp).TrimStart();
                int rp = -1;
                for (int i = 0; i < rest.Length; i++)
                {
                    if (rest[i] == ' ' || rest[i] == '\t') { rp = i; break; }
                }
                var perms = rp < 0 ? rest : rest.Substring(0, rp);
                if (perms.Length < 1 || perms[0] != 'r') continue; // not readable
                bool writable = perms.IndexOf('w') >= 0;

                int dash = range.IndexOf('-');
                if (dash <= 0) continue;
                if (!TryParseHex(range.Substring(0, dash), out long start)) continue;
                if (!TryParseHex(range.Substring(dash + 1), out long end)) continue;
                if (end <= start) continue;

                regions.Add(new MemoryRegion(start, end - start, writable));
            }

            return regions;
        }

        private static bool TryParseHex(string s, out long value)
        {
            value = 0;
            if (string.IsNullOrEmpty(s)) return false;
            var t = s;
            // Defensive: accept an optional "0x"/"0X" prefix so both /proc/maps
            // (bare hex) and a future emitter that prefixes are handled; the parser
            // must never reject a genuinely readable region over a prefix spelling.
            if (t.Length >= 2 && t[0] == '0' && (t[1] == 'x' || t[1] == 'X')) t = t.Substring(2);
            try
            {
                value = long.Parse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception) { return false; }
        }
    }

    /// <summary>
    /// Enumerates the readable regions of a live process from a platform resolver.
    /// The scanner depends only on this abstraction, so tests supply synthetic
    /// region lists and the live Windows/Unix paths plug their own enumerators in.
    /// </summary>
    public static class ProcessRegions
    {
        /// <summary>
        /// Resolve the readable regions of <paramref name="pid"/> using the current
        /// platform, or an empty list when the process cannot be enumerated (never
        /// throws — an empty region set makes the scan bail honestly to no-recovery).
        /// </summary>
        public static List<MemoryRegion> ReadableOf(long pid, Func<long, List<MemoryRegion>>? resolver = null)
        {
            try
            {
                if (resolver != null) return resolver(pid) ?? new List<MemoryRegion>();

                if (pid <= 0) return new List<MemoryRegion>();
                if (OperatingSystem.IsWindows())
                    return EnumerateMapsFromProvider(pid, ReadWindowsMaps);
                return EnumerateMapsFromProvider(pid, ReadUnixMaps);
            }
            catch (Exception) { return new List<MemoryRegion>(); }
        }

        private static List<MemoryRegion> EnumerateMapsFromProvider(long pid, Func<long, string?> provider)
        {
            var text = provider(pid);
            return text is null ? new List<MemoryRegion>() : ProcMapsParser.ParseReadable(text);
        }

        /// <summary>Unix: read /proc/&lt;pid&gt;/maps verbatim (or null when absent).</summary>
        public static string? ReadUnixMaps(long pid)
        {
            var path = "/proc/" + pid + "/maps";
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Windows: read the process's readable regions via VirtualQueryEx. Bound
        /// to kernel32 lazily; returns null when the surface is unavailable so the
        /// caller bails honestly rather than inventing regions. The native walk is
        /// implemented in <see cref="WinRegionNative"/> so it stays off the pure path.
        /// </summary>
        public static string? ReadWindowsMaps(long pid)
        {
            return WinVirtualQuery.EnumerateVirtualRegions(pid);
        }
    }
}