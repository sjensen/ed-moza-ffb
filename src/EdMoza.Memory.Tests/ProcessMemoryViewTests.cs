// M3-MEM-WIRE: real process-memory attach tests for the /proc/<pid>/mem backend
// (Unix/Linux/CI/WSL) and the process-name resolver. These are the only tests
// that read a LIVE process: they attach to the test runner itself and confirm the
// view returns real bytes matching a direct FileStream read, and that failed /
// unmapped reads degrade to the "0" stale marker rather than throwing or minting
// a value. The Windows WinAPI backend's LAYOUT and BUFFER DECODE are covered
// headless in ProcessEntryLayoutTests (pure PROCESSENTRY32W model, no OS call);
// the remaining Windows-only P/Invoke jump (CreateToolhelp32Snapshot +
// Process32FirstW/NextW) is exercised on the runtime ED box, not CI.

using System;
using System.IO;
using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

/// <summary>Process-memory attach over the Unix /proc/&lt;pid&gt;/mem backend.</summary>
public class ProcessMemoryViewTests
{
    private static bool Supported()
    {
        try
        {
            return File.Exists("/proc/self/mem") && OwnComm().Length > 0;
        }
        catch (Exception) { return false; }
    }

    private static string OwnComm()
    {
        try { return File.ReadAllText("/proc/self/comm").Trim(); }
        catch (Exception) { return ""; }
    }

    /// <summary>The test process's own pid, parsed from /proc/self/stat (first
    /// field). Opening our own /proc/&lt;pid&gt;/mem needs no cross-process ptrace
    /// permission, so live reads are deterministic on any Linux/WSL box.</summary>
    private static long SelfPid()
    {
        try
        {
            var stat = File.ReadAllText("/proc/self/stat");
            var space = stat.IndexOf(' ');
            return space < 0 ? 0L : ParseDigits(stat.Substring(0, space));
        }
        catch (Exception) { return 0L; }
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

    [Fact]
    public void Resolve_Unknown_Process_Returns_Zero()
    {
        Assert.Equal(0L, ProcessMemory.ResolvePid("no_such_proc_edmoza_zzz_9999"));
    }

    [Fact]
    public void Resolve_Blank_Process_Returns_Zero()
    {
        Assert.Equal(0L, ProcessMemory.ResolvePid(""));
        Assert.Equal(0L, ProcessMemory.ResolvePid("   "));
    }

    [Fact]
    public void Open_Rejects_NonPositive_Pid()
    {
        Assert.Null(ProcessMemory.Open(0));
        Assert.Null(ProcessMemory.Open(-1));
    }

    [Fact]
    public void Resolve_Matching_Process_Returns_A_Positive_Pid()
    {
        if (!Supported()) return;
        // Name resolution finds a live process by its comm name (may be our test
        // runner or a sibling 'dotnet'); the open/read backend is exercised on self
        // below so no cross-process ptrace permission is required.
        Assert.True(ProcessMemory.ResolvePid(OwnComm()) > 0);
    }

    [Fact]
    public void Attach_Real_Process_Returns_Live_View_With_Positive_Pid()
    {
        if (!Supported()) return;   // no /proc/self/mem (Windows/CI) -> nothing to assert live
        var pid = SelfPid();
        Assert.True(pid > 0);
        var view = ProcessMemory.Open(pid);
        Assert.NotNull(view);
        Assert.Equal(pid, ((ProcessMemoryView)view!).Pid);
        view.Dispose();
    }

    [Fact]
    public void View_Reads_Match_Direct_Proc_Mem_At_A_Mapped_Region()
    {
        if (!Supported()) return;
        var pid = SelfPid();
        Assert.True(pid > 0);
        var view = ProcessMemory.Open(pid);
        Assert.NotNull(view);

        var addr = FirstMappedReadableRegion(pid);
        Assert.True(addr > 0, "expected at least one readable mapped region to probe");
        var direct = DirectRead(pid, addr, 8);
        Assert.Equal(8, direct.Length);                        // region mapped + readable
        Assert.Equal(Float32.UInt64Le(direct, 0), view.ReadPointer(addr));
        view.Dispose();
    }

    [Fact]
    public void Unmapped_Address_Reads_Stale_Zero_Not_Garbage()
    {
        if (!Supported()) return;
        var pid = SelfPid();
        Assert.True(pid > 0);
        var view = ProcessMemory.Open(pid);
        Assert.NotNull(view);
        // Absurd virtual addresses must degrade to the 0 stale marker, never throw.
        Assert.Equal(0L, view!.ReadPointer(0x7FFF_FFFF_FFFF_FFFFL));
        Assert.Equal(0.0f, view.ReadFloat(0x7FFF_0000_0000_0000L));
        view.Dispose();
    }

    // --- /proc helpers -------------------------------------------------------

    private static long FirstMappedReadableRegion(long pid)
    {
        try
        {
            var maps = File.ReadAllText("/proc/" + pid + "/maps");
            foreach (var line in maps.Split('\n'))
            {
                var start = RegionStart(line);
                if (start > 0 && DirectRead(pid, start, 8).Length == 8) return start;
            }
        }
        catch (Exception) { }
        return 0L;
    }

    private static byte[] DirectRead(long pid, long addr, int len)
    {
        var fs = new FileStream("/proc/" + pid + "/mem", FileMode.Open, FileAccess.Read);
        try
        {
            fs.Seek(addr, SeekOrigin.Begin);
            var buf = new byte[len];
            int got = fs.Read(buf);
            return got < len ? new byte[0] : buf;
        }
        catch (Exception) { return new byte[0]; }
        finally { fs.Close(); }
    }

    /// <summary>Start address of /proc/&lt;pid&gt;/maps line when it is readable
    /// and file-backed (not a pseudo/guard region), else 0.</summary>
    private static long RegionStart(string line)
    {
        var space = line.IndexOf(' ');
        if (space < 0) return 0L;
        var perms = line.Substring(space + 1, 4);
        if (perms.Length < 4 || perms[0] != 'r') return 0L;   // not readable
        if (line.IndexOf('[') >= 0) return 0L;                // pseudo-region ([stack] etc.)
        var dash = line.IndexOf('-');
        if (dash <= 0) return 0L;
        return ParseHex(line.Substring(0, dash));
    }

    private static long ParseHex(string s)
    {
        long v = 0;
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            int d = c <= '9' ? (c - '0')
                : (c >= 'a' && c <= 'f' ? (c - 'a' + 10)
                : (c >= 'A' && c <= 'F' ? (c - 'A' + 10) : -1));
            if (d < 0) return 0L;
            v = (v << 4) + d;
        }
        return v;
    }
}