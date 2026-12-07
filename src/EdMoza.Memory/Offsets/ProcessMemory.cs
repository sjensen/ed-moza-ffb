// Real OS process-memory attach for the memory-motion path (M3-MEM-WIRE rework).
// This is the LIVE MemoryView the shipped app wires into the composition root so
// the UI memory toggle reads the game's REAL process memory - not a fabricated or
// replayed value. Reads are bounded and strictly read-only (PRD: EAC tolerance);
// every failed read degrades to the established "0" stale-pointer marker (never
// throws, never invents a float), which the MemoryMotionSource sanity gate turns
// into NaN => "no signal". That contract matches the deterministic
// ByteArrayMemoryView used by the buffer-based tests.
//
// Backends, both mapping an absolute virtual address to a bounded read:
//   * Windows  -> OpenProcess + ReadProcessMemory (WinAPI P/Invoke; the runtime
//                 ED box). Binds the kernel32 surface lazily and only on Windows;
//                 a failed bind/attach degrades to "no process", never a crash.
//   * Unix     -> pread over /proc/<pid>/mem, whose file offset IS the virtual
//                 address. Used on the dev/CI Linux/WSL boxes for real reads and
//                 exercised end-to-end by ProcessMemoryViewTests.
//
// The provider resolves a process NAME to a pid (scanning /proc on Unix, the
// WinAPI process snapshot on Windows) and returns a live view or null ("no
// process" / not attachable) - Attach never throws.

using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace EdMoza.Memory.Offsets;

/// <summary>
/// Bounded, read-only handle onto one live process's memory at the process's
/// absolute virtual addresses. Implements the <see cref="MemoryView"/> seam so a
/// real process plugs straight into the pointer-chain walker.
/// </summary>
public sealed class ProcessMemoryView : MemoryView, IBulkReadableMemoryView, IDisposable
{
    private readonly ProcessMemoryBackend _backend;
    private readonly long _pid;

    internal ProcessMemoryView(ProcessMemoryBackend backend, long pid)
    {
        _backend = backend;
        _pid = pid;
    }

    /// <summary>The OS process id this view reads.</summary>
    public long Pid => _pid;

    public long ReadPointer(long address) => _backend.ReadPointer(address);
    public float ReadFloat(long address) => _backend.ReadFloat(address);
    public byte[]? ReadBytes(long address, int length) => _backend.ReadBytes(address, length);

    public void Dispose() => _backend.Close();
}

/// <summary>Read strategy underneath a process view (platform-specific).</summary>
interface ProcessMemoryBackend
{
    long ReadPointer(long address);
    float ReadFloat(long address);
    byte[]? ReadBytes(long address, int length);
    void Close();
}

/// <summary>
/// Entry point to the real process-memory reader: open a bounded view onto a live
/// process, or resolve a process name to a pid. Both degrade to null on failure so
/// the harness reports "no process" rather than manufacturing a force.
/// </summary>
public static class ProcessMemory
{
    /// <summary>Open a bounded, read-only view onto the process with <paramref
    /// name="pid"/>, or null when the process cannot be attached (no such pid /
    /// not readable - EAC tolerance, bounded read-only).</summary>
    public static ProcessMemoryView? Open(long pid)
    {
        if (pid <= 0) return null;
        try
        {
            var backend = OperatingSystem.IsWindows()
                ? (ProcessMemoryBackend?)WinProcMem.Open(pid)
                : (ProcessMemoryBackend?)ProcMemFile.Open(pid);
            return backend is null ? null : new ProcessMemoryView(backend, pid);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Resolve a process NAME (e.g. "EliteDangerous64") to its pid, or 0
    /// when no matching process is found. Empty => 0 (never throws).</summary>
    public static long ResolvePid(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return 0L;
        return OperatingSystem.IsWindows()
            ? WinProcMem.ResolvePid(processName)
            : ProcMemFile.ResolvePid(processName);
    }
}

// ---------------------------------------------------------------------------- Unix

/// <summary>Unix/Linux backend: pread over /proc/&lt;pid&gt;/mem. The file is
/// byte-addressable by absolute virtual address, so seek offset == address.</summary>
sealed class ProcMemFile : ProcessMemoryBackend
{
    private readonly object _lock = new();
    private FileStream? _fh;

    private ProcMemFile(FileStream fh)
    {
        _fh = fh;
    }

    public static ProcMemFile? Open(long pid)
    {
        var path = "/proc/" + pid + "/mem";
        if (!File.Exists(path)) return null;
        return new ProcMemFile(new FileStream(path, FileMode.Open, FileAccess.Read));
    }

    private int ReadAt(long address, byte[] buf)
    {
        lock (_lock)
        {
            var fh = _fh;
            if (fh is null) return -1;
            try
            {
                fh.Seek(address, SeekOrigin.Begin);
                return fh.Read(buf);
            }
            catch (Exception) { return -1; }
        }
    }

    public long ReadPointer(long address)
    {
        var buf = new byte[8];
        return ReadAt(address, buf) >= 8 ? Float32.UInt64Le(buf, 0) : 0L;
    }

    public float ReadFloat(long address)
    {
        var buf = new byte[4];
        return ReadAt(address, buf) >= 4 ? Float32.DecodeLe(buf, 0) : 0.0f;
    }

    public byte[]? ReadBytes(long address, int length)
    {
        if (length <= 0) return null;
        var buf = new byte[length];
        int n = ReadAt(address, buf);
        if (n <= 0) return null;
        if (n == length) return buf;
        var partial = new byte[n];
        Array.Copy(buf, partial, n);
        buf = partial;
        return buf;
    }

    public void Close()
    {
        lock (_lock)
        {
            try { _fh?.Close(); } catch (Exception) { }
            _fh = null;
        }
    }

    /// <summary>Scan /proc for a process whose command line / comm matches
    /// <paramref name="want"/>. Case-insensitive; ".exe" suffixes tolerated;
    /// falling back to the truncated comm name (15-char POSIX limit).
    /// Returns 0 when no process matches; never throws.</summary>
    public static long ResolvePid(string want)
    {
        var normalized = NormalizeName(want);
        try
        {
            // Eager materialization: procfs enumerators can throw mid-scan when a
            // process exits (DirectoryNotFoundException); materialize inside the
            // guard so a churning /proc degrades to "no process", never an error.
            var dirs = Directory.EnumerateDirectories("/proc", "*").ToList();
            foreach (var entryPath in dirs)
            {
                var pid = PidOf(entryPath);
                if (pid <= 0) continue;
                var cmd = CommandName(pid);
                if (NormalizeName(cmd) == normalized) return pid;
                var commPath = "/proc/" + pid + "/comm";
                if (!File.Exists(commPath)) continue;
                var commName = CommName(commPath);
                if (NormalizeName(commName).StartsWith(normalized) && normalized.Length >= 6) return pid;
            }
        }
        catch (Exception) { }
        return 0L;
    }

    private static string CommandName(long pid)
    {
        try
        {
            var text = File.ReadAllText("/proc/" + pid + "/cmdline");
            var idx = text.IndexOf('\0');
            var first = idx < 0 ? "" : text.Substring(0, idx);
            if (string.IsNullOrEmpty(first)) return "";
            var slash = first.LastIndexOf("/");
            return slash < 0 ? first : first.Substring(slash + 1);
        }
        catch (Exception) { return ""; }
    }

    private static string CommName(string commPath)
    {
        try { return File.ReadAllText(commPath).Trim(); } catch (Exception) { return ""; }
    }

    private static long PidOf(string path)
    {
        // "/proc/1234/comm" or "/proc/1234" -> 1234; non-numeric segment -> 0.
        var p = path;
        if (p.EndsWith("/comm")) p = p.Substring(0, p.Length - "/comm".Length);
        var slash = p.LastIndexOf("/");
        var seg = slash < 0 ? p : p.Substring(slash + 1);
        var v = ParseDigits(seg);
        return v >= 0 ? v : 0L;
    }

    private static long ParseDigits(string s)
    {
        long v = 0;
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c < '0' || c > '9') return -1L;
            v = v * 10 + (c - '0');
        }
        return v;
    }

    internal static string NormalizeName(string name)
    {
        var s = name is null ? "" : name.Trim().ToLowerInvariant();
        return s.EndsWith(".exe") ? s.Substring(0, s.Length - 4) : s;
    }
}

// -------------------------------------------------------------------------- Windows

/// <summary>
/// Pure, cross-platform model of the WinAPI PROCESSENTRY32W snapshot entry
/// (tlhelp32.h). Lives OUTSIDE the P/Invoke surface so its layout constants and
/// byte-decoding are exercised by headless unit tests on any host (CI/WSL),
/// not just the runtime Windows box -- the WinAPI toolhelp functions only fill
/// this byte layout, so decoding it never touches the OS.
///
/// Layout (x64, authoritative from tlhelp32.h + confirmed on the deployment
/// box's kernel32 exports):
///   DWORD     dwSize;              @ 0
///   DWORD     cntUsage;            @ 4
///   DWORD     th32ProcessID;       @ 8
///   ULONG_PTR th32DefaultHeapID;   @16  (8 bytes, 8-aligned -> pads over @12)
///   DWORD     th32ModuleID;        @24
///   DWORD     cntThreads;          @28
///   DWORD     th32ParentProcessID; @32
///   LONG      pcPriClassBase;      @36
///   DWORD     dwFlags;             @40
///   WCHAR     szExeFile[260];      @44  (UTF-16LE, MAX_PATH code units)
/// sizeof = 44 + 260*2 = 564 -> padded to 8 -> 568. Process32NextW requires
/// dwSize == sizeof(PROCESSENTRY32W) exactly, so 568 (NOT 564) must be set.
/// </summary>
public static class ProcessEntry32W
{
    /// <summary>sizeof(PROCESSENTRY32W) on x64, including 8-byte tail padding.
    /// This exact value must be written to dwSize@0 or Process32NextW returns
    /// ERROR_BAD_LENGTH. (The pre-padding size 44+520=564 is NOT accepted.)</summary>
    public const int Size = 568;

    /// <summary>Byte offset of the DWORD dwSize member (the struct's first field).</summary>
    public const int SizeOffset = 0;

    /// <summary>Byte offset of the DWORD th32ProcessID member.</summary>
    public const int ProcessIdOffset = 8;

    /// <summary>Byte offset of the DWORD th32ParentProcessID member.</summary>
    public const int ParentProcessIdOffset = 32;

    /// <summary>Byte offset of the WCHAR[] szExeFile member (UTF-16LE).</summary>
    public const int ExeFileOffset = 44;

    /// <summary>Code-unit length of szExeFile (MAX_PATH = 260).</summary>
    public const int ExeFileLength = 260;

    /// <summary>4-DWORD prefix size: dwSize + cntUsage + th32ProcessID @0..11.</summary>
    public const int PreambleBytes = 12;

    /// <summary>Read the little-endian th32ProcessID from a snapshot-entry buffer.</summary>
    public static long ReadProcessId(byte[] entry)
    {
        if (entry is null || entry.Length < ProcessIdOffset + 4) return 0L;
        return (long)((entry[ProcessIdOffset] & 0xFF)
            | ((entry[ProcessIdOffset + 1] & 0xFF) << 8)
            | ((entry[ProcessIdOffset + 2] & 0xFF) << 16)
            | ((entry[ProcessIdOffset + 3] & 0xFF) << 24));
    }

    /// <summary>Decode szExeFile as a NUL-terminated UTF-16LE string from a
    /// snapshot-entry buffer (case preserved, no trailing NUL).</summary>
    public static string ReadExeFile(byte[] entry)
    {
        if (entry is null) return "";
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < ExeFileLength; i++)
        {
            var o = ExeFileOffset + i * 2;
            if (o + 1 >= entry.Length) break;
            var code = (entry[o] & 0xFF) | ((entry[o + 1] & 0xFF) << 8);
            if (code == 0) break;
            sb.Append((char)code);
        }
        return sb.ToString();
    }

    /// <summary>Pure name match used by ResolvePid: true when the entry's
    /// szExeFile image name (case-insensitive, ".exe"-tolerant) equals
    /// <paramref name="want"/>. Replaceable in tests by a synthetic buffer.</summary>
    public static bool HasName(byte[] entry, string want)
        => ProcMemFile.NormalizeName(ReadExeFile(entry)) == ProcMemFile.NormalizeName(want);

    /// <summary>The resolve DECISION, shared verbatim by the native walk in
    /// <see cref="WinProcMem.ResolvePid"/> and by headless tests: return the
    /// entry's pid when its image name matches (case-insensitive,
    /// ".exe"-tolerant), else 0. Splitting this out instead of embedding the
    /// match inside the OS loop keeps the previously-broken
    /// "known-name&rarr;pid / fake-name&rarr;0" behavior deterministically
    /// testable on CI with synthetic buffers, so the shipped Windows resolve is
    /// not only exercised on the live box.</summary>
    public static long MatchPid(byte[] entry, string want)
        => HasName(entry, want) ? ReadProcessId(entry) : 0L;

    /// <summary>The multi-match RESOLVE DECISION, shared verbatim by the native
    /// walk in <see cref="WinProcMem.ResolvePid"/> and by headless tests: among
    /// all processes that share the requested image name (a running game and
    /// same-named launcher/trace stubs frequently collide on one name), return
    /// the pid with the LARGEST working set. The real ~GBs game dwarfs the ~64 KB
    /// stubs, so this picks the live game instead of the FIRST match (the bug
    /// where memscan attached to a stub and reported attach FAILED). Ties
    /// resolve to the first candidate encountered; an empty list yields 0 (no
    /// matching process), so Attach() degrades to null -> "no process".</summary>
    public static long PickLargestWorkingSet(IReadOnlyList<ProcessCandidate> candidates)
    {
        var bestPid = 0L;
        ulong bestWs = 0UL;
        var have = false;
        foreach (var c in candidates)
        {
            if (!have || c.WorkingSetBytes > bestWs)
            {
                have = true;
                bestWs = c.WorkingSetBytes;
                bestPid = c.Pid;
            }
        }
        return bestPid;
    }
}

/// <summary>A single name-matched process and the size of its working set
/// (bytes), the discriminator used to pick the real live game out of a set of
/// same-named processes.</summary>
public readonly record struct ProcessCandidate(long Pid, ulong WorkingSetBytes);

/// <summary>
/// Pure, cross-platform model of the WinAPI PROCESS_MEMORY_COUNTERS structure
/// (psapi.h), used to read a process's working set via GetProcessMemoryInfo.
/// Lives OUTSIDE the P/Invoke surface so its layout constants and byte decoding
/// are exercised by headless unit tests on any host (CI/WSL), not just the
/// runtime Windows box.
///
/// Layout (x64, from psapi.h):
///   DWORD  cb;                            @0
///   DWORD  PageFaultCount;                @4
///   SIZE_T PeakWorkingSetSize;            @8
///   SIZE_T WorkingSetSize;                @16
///   SIZE_T QuotaPeakPagedPoolUsage;       @24
///   SIZE_T QuotaPagedPoolUsage;           @32
///   SIZE_T QuotaPeakNonPagedPoolUsage;    @40
///   SIZE_T QuotaNonPagedPoolUsage;        @48
///   SIZE_T PagefileUsage;                 @56
///   SIZE_T PeakPagefileUsage;             @64
/// sizeof = 4 + 4 + 8*8 = 72.
/// </summary>
public static class ProcessMemoryCounters
{
    /// <summary>sizeof(PROCESS_MEMORY_COUNTERS) on x64. This exact value must be
    /// written to cb@0 or GetProcessMemoryInfo fails.</summary>
    public const int Size = 72;

    /// <summary>Byte offset of the DWORD cb member (struct size, first field).</summary>
    public const int SizeOffset = 0;

    /// <summary>Byte offset of the SIZE_T WorkingSetSize member on x64.</summary>
    public const int WorkingSetSizeOffset = 16;

    /// <summary>Read the little-endian 64-bit SIZE_T WorkingSetSize from a
    /// PROCESS_MEMORY_COUNTERS buffer. Degrades to 0 (unmeasurable) on a null or
    /// too-short buffer, mirroring <see cref="ProcessEntry32W.ReadProcessId"/>'s
    /// never-throws contract.</summary>
    public static ulong ReadWorkingSetSize(byte[] buffer)
    {
        if (buffer is null || buffer.Length < WorkingSetSizeOffset + 8) return 0UL;
        ulong lo = (uint)((buffer[WorkingSetSizeOffset] & 0xFF)
            | ((buffer[WorkingSetSizeOffset + 1] & 0xFF) << 8)
            | ((buffer[WorkingSetSizeOffset + 2] & 0xFF) << 16)
            | ((buffer[WorkingSetSizeOffset + 3] & 0xFF) << 24));
        ulong hi = (uint)((buffer[WorkingSetSizeOffset + 4] & 0xFF)
            | ((buffer[WorkingSetSizeOffset + 5] & 0xFF) << 8)
            | ((buffer[WorkingSetSizeOffset + 6] & 0xFF) << 16)
            | ((buffer[WorkingSetSizeOffset + 7] & 0xFF) << 24));
        return lo | (hi << 32);
    }
}

/// <summary>
/// Pure, cross-platform model of the WinAPI MODULEENTRY32W snapshot entry
/// (tlhelp32.h). Like <see cref="ProcessEntry32W"/>, it lives OUTSIDE the
/// P/Invoke surface so its layout constants and byte-decoding are exercised by
/// headless unit tests on any host (CI/WSL) — the WinAPI toolhelp functions
/// only fill this byte layout, so decoding it never touches the OS.
///
/// This is the static-module-range source for the read-only PointerScanner:
/// the base+image-size of, e.g., EliteDangerous64.exe anchors the restart-
/// persistent pointer chain (t_c5414e0c).
///
/// Layout (x64, authoritative from tlhelp32.h; default 8-byte member align):
///   DWORD   dwSize;             @ 0
///   DWORD   th32ModuleID;       @ 4
///   DWORD   th32ProcessID;      @ 8
///   DWORD   GlblcntUsage;       @12
///   DWORD   ProccntUsage;       @16
///   pad                          @20  (align the PVOID to 8)
///   BYTE   *modBaseAddr;         @24  (8 bytes — the module image base)
///   DWORD   modBaseSize;         @32  (image size in bytes)
///   pad                          @36  (align HMODULE to 8)
///   HMODULE hModule;             @40  (8 bytes)
///   WCHAR   szModule[256];       @48  (MAX_MODULE_NAME32+1, UTF-16LE)
///   WCHAR   szExePath[260];      @560 (MAX_PATH, UTF-16LE)
/// sizeof = 560 + 260*2 = 1080. Module32FirstW/NextW require dwSize ==
/// sizeof(MODULEENTRY32W) exactly, so Size == 1080 must be written to dwSize@0.
/// </summary>
public static class ModuleEntry32W
{
    /// <summary>sizeof(MODULEENTRY32W) on x64 (including pointer padding).
    /// This exact value must be written to dwSize@0 or Module32First/NextW
    /// return ERROR_BAD_LENGTH and walk nothing.</summary>
    public const int Size = 1080;

    /// <summary>Byte offset of the DWORD dwSize member (struct's first field).</summary>
    public const int SizeOffset = 0;

    /// <summary>Byte offset of the 8-byte modBaseAddr member (module image base).</summary>
    public const int BaseAddressOffset = 24;

    /// <summary>Byte offset of the DWORD modBaseSize member (image size).</summary>
    public const int ImageSizeOffset = 32;

    /// <summary>Byte offset of the WCHAR[] szModule member (module basename, UTF-16LE).</summary>
    public const int NameOffset = 48;

    /// <summary>Code-unit length of szModule (MAX_MODULE_NAME32 + 1 = 256).</summary>
    public const int NameLength = 256;

    /// <summary>Read the little-endian 8-byte modBaseAddr from a snapshot-entry buffer.</summary>
    public static long ReadBaseAddress(byte[] entry)
    {
        if (entry is null || entry.Length < BaseAddressOffset + 8) return 0L;
        var o = BaseAddressOffset;
        ulong v = 0;
        for (int i = 0; i < 8; i++)
            v |= (ulong)entry[o + i] << (8 * i);
        return (long)v;
    }

    /// <summary>Read the little-endian DWORD modBaseSize (image size) from a
    /// snapshot-entry buffer.</summary>
    public static int ReadImageSize(byte[] entry)
    {
        if (entry is null || entry.Length < ImageSizeOffset + 4) return 0;
        var o = ImageSizeOffset;
        return (int)((uint)(entry[o] & 0xFF)
            | ((uint)(entry[o + 1] & 0xFF) << 8)
            | ((uint)(entry[o + 2] & 0xFF) << 16)
            | ((uint)(entry[o + 3] & 0xFF) << 24));
    }

    /// <summary>Decode szModule as a NUL-terminated UTF-16LE string (case
    /// preserved, no trailing NUL).</summary>
    public static string ReadName(byte[] entry)
    {
        if (entry is null) return "";
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < NameLength; i++)
        {
            var o = NameOffset + i * 2;
            if (o + 1 >= entry.Length) break;
            var code = (entry[o] & 0xFF) | ((entry[o + 1] & 0xFF) << 8);
            if (code == 0) break;
            sb.Append((char)code);
        }
        return sb.ToString();
    }

    /// <summary>True when the entry's szModule matches <paramref name="want"/>
    /// (case-insensitive, ".exe"-tolerant). Pure name match shared by the
    /// native module walk and headless tests.</summary>
    public static bool HasName(byte[] entry, string want)
        => ProcMemFile.NormalizeName(ReadName(entry)) == ProcMemFile.NormalizeName(want);
}

/// <summary>
/// Windows backend: OpenProcess + ReadProcessMemory + the toolhelp
/// process-snapshot walk, all via the WinAPI (kernel32). The snapshot walk uses
/// the WIDE (W) exports, filling PROCESSENTRY32W with a UTF-16LE szExeFile, and
/// delegates every byte to the pure <see cref="ProcessEntry32W"/> model above --
/// so the layout/decoding logic is CI-tested headless while the P/Invoke surface
/// itself stays bound lazily and ONLY on Windows (the ED deployment box).
/// </summary>
sealed class WinProcMem : ProcessMemoryBackend
{
    private readonly IntPtr _handle;

    private WinProcMem(IntPtr handle)
    {
        _handle = handle;
    }

    public static WinProcMem? Open(long pid)
    {
        if (!WinProcMemNative.Bind()) return null;
        var handle = WinProcMemNative.OpenProcess(
            0x10 | 0x400 /* PROCESS_VM_READ | PROCESS_QUERY_INFORMATION */, false, (uint)pid);
        return handle == IntPtr.Zero ? null : new WinProcMem(handle);
    }

    public long ReadPointer(long address)
    {
        var buf = Marshal.AllocHGlobal(8);
        try
        {
            return WinProcMemNative.ReadProcessMemory(_handle, address, buf, 8, IntPtr.Zero)
                ? Marshal.ReadInt64(buf, 0)
                : 0L;
        }
        catch (Exception) { return 0L; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public float ReadFloat(long address)
    {
        var buf = Marshal.AllocHGlobal(4);
        try
        {
            return WinProcMemNative.ReadProcessMemory(_handle, address, buf, 4, IntPtr.Zero)
                ? Float32.DecodeBits(Marshal.ReadInt32(buf, 0))
                : 0.0f;
        }
        catch (Exception) { return 0.0f; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public byte[]? ReadBytes(long address, int length)
    {
        if (length <= 0) return null;
        var buf = Marshal.AllocHGlobal(length);
        try
        {
            if (!WinProcMemNative.ReadProcessMemory(_handle, address, buf, length, IntPtr.Zero))
                return null;
            var result = new byte[length];
            Marshal.Copy(buf, result, 0, length);
            return result;
        }
        catch (Exception) { return null; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public void Close()
    {
        try { WinProcMemNative.CloseHandle(_handle); } catch (Exception) { }
    }

    /// <summary>Enumerate live processes via CreateToolhelp32Snapshot and match
    /// the image basename (case-insensitive, ".exe"-tolerant); among all
    /// matches (a running game and same-named launcher/trace stubs can share one
    /// image name) return the pid with the LARGEST working set - the running
    /// game dwarfs the ~64 KB stubs. 0 when none matches or the snapshot surface
    /// is unavailable. Uses the WIDE (W) toolhelp exports, so szExeFile arrives
    /// as UTF-16LE and is parsed by the pure <see cref="ProcessEntry32W"/> model
    /// (headless-tested); working set is read via the pure
    /// <see cref="ProcessMemoryCounters"/> model - the only OS-specific parts
    /// here are the native enumeration loop and the counter P/Invoke.</summary>
    public static long ResolvePid(string want)
    {
        var wanted = ProcMemFile.NormalizeName(want);
        if (!WinProcMemNative.Bind()) return 0L;
        var snap = WinProcMemNative.CreateToolhelp32Snapshot(0x2 /*TH32CS_SNAPPROCESS*/, 0);
        if (snap == IntPtr.Zero) return 0L;
        try
        {
            var entry = Marshal.AllocHGlobal(ProcessEntry32W.Size);
            try
            {
                // dwSize must hold sizeof(PROCESSENTRY32W) = 568 on x64, else
                // Process32FirstW/NextW return ERROR_BAD_LENGTH and walk nothing.
                Marshal.WriteInt32(entry, ProcessEntry32W.SizeOffset, ProcessEntry32W.Size);
                var bytes = new byte[ProcessEntry32W.Size];
                var candidates = new List<ProcessCandidate>();
                var hasNext = WinProcMemNative.Process32FirstW(snap, entry);
                while (hasNext)
                {
                    ReadNative(entry, bytes);
                    var pid = ProcessEntry32W.MatchPid(bytes, wanted);
                    // Every name match becomes a candidate; measure its working
                    // set. A lone unmeasurable candidate (0) still counts, so a
                    // single match never degrades into "no process".
                    if (pid != 0L) candidates.Add(new ProcessCandidate(pid, WorkingSetBytes(pid)));
                    hasNext = WinProcMemNative.Process32NextW(snap, entry);
                }
                return ProcessEntry32W.PickLargestWorkingSet(candidates);
            }
            finally { Marshal.FreeHGlobal(entry); }
        }
        catch (Exception) { }
        finally { WinProcMemNative.CloseHandle(snap); }
        return 0L;
    }

    /// <summary>Measure a process's working set (PROCESS_MEMORY_COUNTERS.
    /// WorkingSetSize) via GetProcessMemoryInfo using the least permissive access
    /// (PROCESS_QUERY_LIMITED_INFORMATION) so even elevated/protected same-named
    /// processes return a size. Returns 0 when the process can't be opened or its
    /// counters can't be read - a degradable candidate that won't win the resolve
    /// unless it's the only match.</summary>
    private static ulong WorkingSetBytes(long pid)
    {
        if (!WinProcMemNative.Bind()) return 0UL;
        var handle = WinProcMemNative.OpenProcess(
            0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, (uint)pid);
        if (handle == IntPtr.Zero) return 0UL;
        try
        {
            var buf = Marshal.AllocHGlobal(ProcessMemoryCounters.Size);
            try
            {
                // cb must hold sizeof(PROCESS_MEMORY_COUNTERS) = 72 on x64, else
                // GetProcessMemoryInfo fails.
                Marshal.WriteInt32(buf, ProcessMemoryCounters.SizeOffset, ProcessMemoryCounters.Size);
                if (!WinProcMemNative.GetProcessMemoryInfo(handle, buf, ProcessMemoryCounters.Size))
                    return 0UL;
                var raw = new byte[ProcessMemoryCounters.Size];
                ReadNative(buf, raw);
                return ProcessMemoryCounters.ReadWorkingSetSize(raw);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (Exception) { return 0UL; }
        finally { try { WinProcMemNative.CloseHandle(handle); } catch (Exception) { } }
    }

    /// <summary>Copy <paramref name="dst"/>.Length bytes from a native buffer
    /// into <paramref name="dst"/> so the pure decoder can parse the entry
    /// without touching the OS.</summary>
    private static void ReadNative(IntPtr src, byte[] dst)
    {
        for (var i = 0; i < dst.Length; i++) dst[i] = Marshal.ReadByte(src, i);
    }
}

/// <summary>
/// Windows readable-region enumeration via VirtualQueryEx. Enumerates the COMMITted,
/// non-guard pages of a live process and emits them in the same "start-end r-- ..."
/// /proc/maps text format that <see cref="ProcMapsParser"/> parses, so the pure region
/// model and the signature-scan logic are shared verbatim across Windows and Unix
/// (headless-testable). Never throws — a failed probe yields an empty set, which makes
/// the float-signature scan bail honestly to no-recovery instead of inventing regions.
/// </summary>
internal static class WinVirtualQuery
{
    // MEMORY_BASIC_INFORMATION on x64 (lsz=48, aligned SIZE_T fields).
    private const int MbiBaseAddress = 0;   // PVOID
    private const int MbiRegionSize = 24;   // SIZE_T (region bytes)
    private const int MbiState = 32;        // DWORD
    private const int MbiProtect = 36;      // DWORD
    private const int MbiSize = 48;

    private const uint MEM_COMMIT = 0x1000;
    private const uint PAGE_READONLY = 0x02;
    private const uint PAGE_READWRITE = 0x04;
    private const uint PAGE_WRITECOPY = 0x08;
    private const uint PAGE_EXECUTE_READ = 0x20;
    private const uint PAGE_EXECUTE_READWRITE = 0x40;
    private const uint PAGE_EXECUTE_WRITECOPY = 0x80;
    private const uint PAGE_GUARD = 0x100;
    private const uint ReadableProtection =
        PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY |
        PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY;

    /// <summary>
    /// Enumerate the readable COMMITted regions of <paramref name="pid"/> as
    /// "start-end r--" map lines, or null when the process/surface is unavailable.
    /// Each region is the maximal run of pages sharing one readable protection so the
    /// emitted output mirrors /proc/&lt;pid&gt;/maps granularity.
    /// </summary>
    public static string? EnumerateVirtualRegions(long pid)
    {
        if (!WinProcMemNative.Bind()) return null;
        var handle = WinProcMemNative.OpenProcess(
            0x10 | 0x400 /* PROCESS_VM_READ | PROCESS_QUERY_INFORMATION */, false, (uint)pid);
        if (handle == IntPtr.Zero) return null;

        try
        {
            var buf = Marshal.AllocHGlobal(MbiSize);
            var sb = new System.Text.StringBuilder();
            try
            {
                long cursor = 0;
                // Bounded walk: advance to the end of each returned region; stop when
                // VirtualQueryEx reports no further region (out of address space).
                int guard = 0;
                while (guard++ < 10_000_000)
                {
                    var got = WinProcMemNative.VirtualQueryEx(handle, (long)cursor, buf, MbiSize);
                    if (got < MbiSize) break; // failure / past last region

                    var baseAddr = Marshal.ReadInt64(buf, MbiBaseAddress);
                    var regionSize = Marshal.ReadInt64(buf, MbiRegionSize);
                    var state = (uint)Marshal.ReadInt32(buf, MbiState);
                    var protect = (uint)Marshal.ReadInt32(buf, MbiProtect);

                    if (regionSize <= 0) break; // defensive: no forward progress
                    cursor = baseAddr + regionSize;

                    bool readable = (state & MEM_COMMIT) != 0
                        && (protect & ReadableProtection) != 0
                        && (protect & PAGE_GUARD) == 0;
                    if (readable)
                    {
                        // Window is writable only when the protection grants a write
                        // bit; the read-only PE image then reports r-- (never a struct
                        // home) while committed heap reports rw-. /proc/maps format
                        // (no 0x prefix — the parser is proven against that exact
                        // shape; a 0x prefix would be rejected).
                        bool writable = (protect & (PAGE_READWRITE | PAGE_WRITECOPY
                                        | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) != 0;
                        // /proc/maps permission spelling: r-- for read-only, rw- for writable.
                        sb.Append(baseAddr.ToString("X")).Append('-')
                          .Append((baseAddr + regionSize).ToString("X"))
                          .Append(writable ? " rw- 00000000 00:00 0\n" : " r-- 00000000 00:00 0\n");
                    }
                    if (cursor <= baseAddr) break; // defensive zero-length edge
                }
                return sb.Length == 0 ? null : sb.ToString();
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (Exception) { return null; }
        finally { try { WinProcMemNative.CloseHandle(handle); } catch (Exception) { } }
    }
}

/// <summary>
/// Windows module-image enumeration via the toolhelp snapshot. Emits each loaded
/// module of a live process as a "NAME 0x&lt;base&gt; 0x&lt;size&gt;" line that the pure
/// <see cref="ModuleListParser"/> turns into <see cref="ModuleImage"/> values — the
/// static-module-range input for the read-only PointerScanner. Read-only snapshot
/// (CreateToolhelp32Snapshot + Module32First/NextW); never writes to the process.
/// Null on failure so the scanner bails honestly instead of inventing a range.
/// </summary>
internal static class WinModuleEnum
{
    private const uint TH32CS_SNAPMODULE = 0x00000008;
    private const uint TH32CS_SNAPMODULE32 = 0x00000010;

    /// <summary>
    /// Enumerate the loaded modules of <paramref name="pid"/> as
    /// "NAME 0x&lt;base&gt; 0x&lt;size&gt;" lines (the main image first, the way the
    /// toolhelp snapshot lists them), or null when the process/surface is
    /// unavailable. Every byte is decoded by the pure <see cref="ModuleEntry32W"/>
    /// model (headless-tested); only the native enumeration loop is OS-specific.
    /// </summary>
    public static string? EnumerateModules(long pid)
    {
        if (!WinProcMemNative.Bind()) return null;
        var snap = WinProcMemNative.CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, (uint)pid);
        if (snap == IntPtr.Zero) return null;
        try
        {
            var entry = Marshal.AllocHGlobal(ModuleEntry32W.Size);
            var sb = new System.Text.StringBuilder();
            try
            {
                // dwSize must hold sizeof(MODULEENTRY32W) == 1080 on x64, else
                // Module32FirstW/NextW return ERROR_BAD_LENGTH and walk nothing.
                Marshal.WriteInt32(entry, ModuleEntry32W.SizeOffset, ModuleEntry32W.Size);
                var bytes = new byte[ModuleEntry32W.Size];
                var hasNext = WinProcMemNative.Module32FirstW(snap, entry);
                while (hasNext)
                {
                    ReadNative(entry, bytes);
                    var baseAddr = ModuleEntry32W.ReadBaseAddress(bytes);
                    var size = ModuleEntry32W.ReadImageSize(bytes);
                    var name = ModuleEntry32W.ReadName(bytes);
                    if (baseAddr > 0 && size > 0 && name.Length > 0)
                    {
                        sb.Append(name).Append(' ')
                          .Append("0x").Append(baseAddr.ToString("X", System.Globalization.CultureInfo.InvariantCulture)).Append(' ')
                          .Append("0x").Append(((long)size).ToString("X", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
                    }
                    hasNext = WinProcMemNative.Module32NextW(snap, entry);
                }
                return sb.Length == 0 ? null : sb.ToString();
            }
            finally { Marshal.FreeHGlobal(entry); }
        }
        catch (Exception) { return null; }
        finally { WinProcMemNative.CloseHandle(snap); }
    }

    /// <summary>Copy <paramref name="dst"/>.Length bytes from a native buffer so
    /// the pure <see cref="ModuleEntry32W"/> decoder parses it without the OS.</summary>
    private static void ReadNative(IntPtr src, byte[] dst)
    {
        for (var i = 0; i < dst.Length; i++) dst[i] = Marshal.ReadByte(src, i);
    }
}

/// <summary>
/// Platform-neutral resolver for the static module range of a live process — the
/// restart-persistent anchor for the read-only PointerScanner. Mirrors
/// <see cref="ProcessRegions"/>: tests inject a synthetic resolver/text, the live
/// Windows path uses the toolhelp module snapshot, the Unix dev path derives it
/// from /proc/&lt;pid&gt;/maps (first readable mapping is the image base).
/// </summary>
public static class ProcessModules
{
    /// <summary>
    /// Resolve the module named <paramref name="moduleName"/> inside <paramref
    /// name="pid"/> to a <see cref="ModuleImage"/>, or null when the process/module
    /// cannot be enumerated (never throws). An injectable <paramref name="resolver"/>
    /// returns module-list text (see <see cref="ModuleListParser.Parse"/>); the
    /// default uses the current platform's native enumerator.
    /// </summary>
    public static ModuleImage? Find(long pid, string moduleName, Func<long, string?>? resolver = null)
    {
        try
        {
            if (pid <= 0 || string.IsNullOrWhiteSpace(moduleName)) return null;
            string? text = resolver != null
                ? resolver(pid)
                : (OperatingSystem.IsWindows()
                    ? WinModuleEnum.EnumerateModules(pid)
                    : ReadUnixModules(pid));
            if (text is null) return null;
            var wanted = ProcMemFile.NormalizeName(moduleName);
            foreach (var image in ModuleListParser.Parse(text))
            {
                if (ProcMemFile.NormalizeName(image.Name) == wanted) return image;
            }
            return null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Unix dev path: derive the module range from /proc/&lt;pid&gt;/maps. Emitted as
    /// the same "NAME 0xbase 0xsize" line the parser understands; the first
    /// readable (r-x) mapping is taken as the image base and its span as the size.
    /// Never throws — null means "no process / not readable".
    /// </summary>
    private static string? ReadUnixModules(long pid)
    {
        var text = ProcessRegions.ReadUnixMaps(pid);
        if (text is null) return null;
        long baseAddr = 0, endAddr = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            int sp = -1;
            for (int i = 0; i < line.Length && sp < 0; i++)
                if (line[i] == ' ' || line[i] == '\t') sp = i;
            if (sp <= 0) continue;
            var range = line.Substring(0, sp);
            var rest = line.Substring(sp).TrimStart();
            int dash = range.IndexOf('-');
            if (dash <= 0) continue;
            if (!TryHex(range.Substring(0, dash), out long start)) continue;
            if (!TryHex(range.Substring(dash + 1), out long end)) continue;
            if (end <= start) continue;
            if (!IsReadExecute(rest)) continue;
            if (baseAddr == 0) { baseAddr = start; endAddr = end; }
            else { endAddr = Math.Max(endAddr, end); }
        }
        if (baseAddr <= 0 || endAddr <= baseAddr) return null;
        var size = endAddr - baseAddr;
        // The basename of the first r-x mapping's path is a plausible module name.
        return $"module 0x{baseAddr:X} 0x{size:X}\n";
    }

    private static bool IsReadExecute(string mapFields)
    {
        // map fields: perms offset dev inode [pathname...] — perms is first.
        int sp = -1;
        for (int i = 0; i < mapFields.Length && sp < 0; i++)
            if (mapFields[i] == ' ' || mapFields[i] == '\t') sp = i;
        var perms = sp < 0 ? mapFields : mapFields.Substring(0, sp);
        return perms.Length >= 3 && perms[0] == 'r' && perms[2] == 'x';
    }

    private static bool TryHex(string s, out long value)
    {
        value = 0;
        if (string.IsNullOrEmpty(s)) return false;
        var t = s;
        if (t.Length >= 2 && t[0] == '0' && (t[1] == 'x' || t[1] == 'X')) t = t.Substring(2);
        try { value = long.Parse(t, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture); return true; }
        catch (Exception) { return false; }
    }
}

/// <summary>P/Invoke surface onto the Windows WinAPI (kernel32). Bound lazily and
/// only on Windows; mirrors the MozaSdkDll probe-and-resolve idiom so the externs
/// resolve to the loaded kernel32 handle at runtime.</summary>
internal static class WinProcMemNative
{
    public const string Library = "kernel32";

    const CallingConvention Cc = CallingConvention.Cdecl;

    private static IntPtr _handle;
    private static bool _attempted;
    private static bool _bound;

    /// <summary>Load kernel32 and point the [DllImport] resolver at it. Only
    /// meaningful on Windows; a failed probe leaves Bind() false => no process.</summary>
    public static bool Bind()
    {
        if (_attempted) return _bound;
        _attempted = true;
        try
        {
            if (!OperatingSystem.IsWindows()) return false;
            if (NativeLibrary.TryLoad(Library, out IntPtr handle))
            {
                _handle = handle;
                NativeLibrary.SetDllImportResolver(typeof(WinProcMemNative).Assembly, ResolveImport);
                _bound = true;
            }
        }
        catch (Exception) { _bound = false; }
        return _bound;
    }

    private static IntPtr ResolveImport(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        => string.Equals(libraryName, Library, StringComparison.OrdinalIgnoreCase) ? _handle : IntPtr.Zero;

    [DllImport(Library, EntryPoint = "OpenProcess", CallingConvention = Cc)]
    internal static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport(Library, EntryPoint = "ReadProcessMemory", CallingConvention = Cc)]
    internal static extern bool ReadProcessMemory(IntPtr hProcess, long baseAddress, IntPtr buffer, long size, IntPtr bytesReadOut);

    [DllImport(Library, EntryPoint = "CloseHandle", CallingConvention = Cc)]
    internal static extern bool CloseHandle(IntPtr handle);

    [DllImport(Library, EntryPoint = "CreateToolhelp32Snapshot", CallingConvention = Cc)]
    internal static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint threadId);

    [DllImport(Library, EntryPoint = "Process32FirstW", CallingConvention = Cc)]
    internal static extern bool Process32FirstW(IntPtr snapshot, IntPtr processEntry);

    [DllImport(Library, EntryPoint = "Process32NextW", CallingConvention = Cc)]
    internal static extern bool Process32NextW(IntPtr snapshot, IntPtr processEntry);

    [DllImport(Library, EntryPoint = "Module32FirstW", CallingConvention = Cc)]
    internal static extern bool Module32FirstW(IntPtr snapshot, IntPtr moduleEntry);

    [DllImport(Library, EntryPoint = "Module32NextW", CallingConvention = Cc)]
    internal static extern bool Module32NextW(IntPtr snapshot, IntPtr moduleEntry);

    [DllImport(Library, EntryPoint = "VirtualQueryEx", CallingConvention = Cc)]
    internal static extern long VirtualQueryEx(IntPtr hProcess, long lpAddress, IntPtr lpBuffer, long dwLength);

    // GetProcessMemoryInfo measures a candidate's working set so ResolvePid can
    // pick the real (multi-GB) game out of the same-named ~64 KB stubs. The
    // kernel32 K32GetProcessMemoryInfo export forwards to psapi; binding it
    // through the already-loaded kernel32 resolver (Library) keeps the P/Invoke
    // surface self-contained on the deployment box.
    [DllImport(Library, EntryPoint = "K32GetProcessMemoryInfo", CallingConvention = Cc)]
    internal static extern bool GetProcessMemoryInfo(IntPtr hProcess, IntPtr ppsmemCounters, int cb);
}
