// W4 §6 (t_cf045e18): Bypass is a stated outcome, and it must be READ from what the tap actually
// did, never inferred. The tap already writes its hook-resolution line to tap.log
// ("edmoza-tap: 4/4 hooks installed (+2/2 name-based)") and one "export NOT FOUND" line per missing
// export. Parsing that log is the honest source for "the six hooks did not resolve".
//
// These tests pin: the LAST load wins in an append-only multi-session log, missing exports are
// named in the reason, a log that cannot be read never becomes a Bypassed claim, and malformed
// lines are ignored rather than guessed.

using EdMoza.Install;

namespace EdMoza.Install.Tests;

public class TapLogProbeTests
{
    private static readonly string[] Loaded =
    {
        "edmoza-tap: loaded, pid=4242",
        "edmoza-tap: ring=C:\\Users\\pilot\\AppData\\Local\\EDMozaTap tap.bin session=99",
        "edmoza-tap: PostEvent hooked at 0x7ff",
        "edmoza-tap: ExecuteActionOnEvent hooked at 0x800",
        "edmoza-tap: SetPosition hooked at 0x900",
        "edmoza-tap: SetDefaultListeners hooked at 0xA00",
        "edmoza-tap: PostEvent(name) hooked at 0xB00",
        "edmoza-tap: ExecuteActionOnEvent(name) hooked at 0xC00",
        "edmoza-tap: 4/4 hooks installed (+2/2 name-based), publishing",
        "edmoza-tap: alive seq=10 name_posts=3 pos_calls=7",
    };

    [Fact]
    public void A_Fully_Hooked_Load_Is_Parsed_As_Not_Bypassed()
    {
        var obs = TapLogProbe.Parse(Loaded);

        Assert.True(obs.Loaded);
        Assert.Equal(4, obs.HooksInstalled);
        Assert.Equal(2, obs.HooksNamed);
        Assert.Equal(4242, obs.Pid);
        Assert.False(obs.Bypassed);
        Assert.Empty(obs.MissingExports);
    }

    [Fact]
    public void A_Failed_Hook_Resolution_Is_Bypassed_With_The_Missing_Exports_Named()
    {
        var lines = new[]
        {
            "edmoza-tap: loaded, pid=7",
            "edmoza-tap: PostEvent export NOT FOUND",
            "edmoza-tap: ExecuteActionOnEvent export NOT FOUND",
            "edmoza-tap: SetPosition export NOT FOUND",
            "edmoza-tap: SetDefaultListeners export NOT FOUND",
            "edmoza-tap: PostEvent(name) export NOT FOUND",
            "edmoza-tap: ExecuteActionOnEvent(name) export NOT FOUND",
            "edmoza-tap: 0/4 hooks installed (+0/2 name-based), publishing",
        };

        var obs = TapLogProbe.Parse(lines);

        Assert.True(obs.Bypassed);
        Assert.Equal(0, obs.HooksInstalled + obs.HooksNamed);
        Assert.Equal(6, obs.MissingExports.Count);
        Assert.Contains("PostEvent", obs.MissingExports);
        Assert.Contains("SetPosition", obs.MissingExports);
        Assert.Contains("0/4", obs.Reason, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(obs.Reason));
    }

    [Fact]
    public void A_Partially_Hooked_Load_Is_Not_Bypassed_But_Reports_What_Missed()
    {
        var lines = new[]
        {
            "edmoza-tap: loaded, pid=8",
            "edmoza-tap: ExecuteActionOnEvent export NOT FOUND",
            "edmoza-tap: PostEvent(name) export NOT FOUND",
            "edmoza-tap: 3/4 hooks installed (+1/2 name-based), publishing",
        };

        var obs = TapLogProbe.Parse(lines);

        Assert.False(obs.Bypassed);
        Assert.Equal(3, obs.HooksInstalled);
        Assert.Equal(1, obs.HooksNamed);
        Assert.Contains("ExecuteActionOnEvent", obs.MissingExports);
        Assert.Contains(obs.Evidence, e => e.Contains("3/4", StringComparison.Ordinal));
    }

    [Fact]
    public void The_Last_Load_In_An_Append_Only_Log_Wins()
    {
        var lines = Loaded
            .Concat(new[]
            {
                "edmoza-tap: loaded, pid=5151",
                "edmoza-tap: PostEvent export NOT FOUND",
                "edmoza-tap: ExecuteActionOnEvent export NOT FOUND",
                "edmoza-tap: SetPosition export NOT FOUND",
                "edmoza-tap: SetDefaultListeners export NOT FOUND",
                "edmoza-tap: PostEvent(name) export NOT FOUND",
                "edmoza-tap: ExecuteActionOnEvent(name) export NOT FOUND",
                "edmoza-tap: 0/4 hooks installed (+0/2 name-based), publishing",
            })
            .ToArray();

        var obs = TapLogProbe.Parse(lines);

        Assert.True(obs.Bypassed);
        Assert.Equal(5151, obs.Pid);
        Assert.Equal(6, obs.MissingExports.Count);
    }

    [Fact]
    public void A_Log_With_No_Hook_Line_Makes_No_Claim_About_Bypass()
    {
        var obs = TapLogProbe.Parse(new[]
        {
            "edmoza-tap: loaded, pid=9",
            "edmoza-tap: ring=C:\\x tap.bin session=1",
        });

        Assert.Null(obs.Bypassed);
        Assert.Null(obs.HooksInstalled);
        Assert.Contains(obs.Evidence, e => e.Contains("no hook-resolution", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Malformed_Lines_Are_Ignored_Not_Guessed()
    {
        var obs = TapLogProbe.Parse(new[]
        {
            "",
            "garbage",
            "edmoza-tap: 9/4 hooks installed (+9/9 name-based), publishing", // impossible counts
            "edmoza-tap: loaded, pid=notanumber",
            "edmoza-tap: 4/4 hooks installed (+2/2 name-based), publishing",
        });

        Assert.Equal(4, obs.HooksInstalled);
        Assert.Equal(2, obs.HooksNamed);
        Assert.Null(obs.Pid);
    }

    [Fact]
    public void A_Log_File_That_Does_Not_Exist_Is_Reported_As_Absent_And_Claims_Nothing()
    {
        var path = Path.Combine(Fixtures.TempDir("taplog-absent"), "tap.log");

        var obs = TapLogProbe.Read(path);

        Assert.False(obs.Present);
        Assert.Null(obs.Bypassed);
        Assert.Null(obs.HooksInstalled);
    }

    [Fact]
    public void A_Log_File_Is_Read_With_Sharing_So_A_Running_Tap_Is_Not_Blocked()
    {
        var root = Fixtures.TempDir("taplog-shared");
        var path = Path.Combine(root, "tap.log");
        File.WriteAllLines(path, Loaded);

        // Hold the log open the way the tap does (append, share read/write) while the probe reads.
        using var hold = new FileStream(path, FileMode.Append, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);

        var obs = TapLogProbe.Read(path);

        Assert.True(obs.Present);
        Assert.Equal(4, obs.HooksInstalled);
        Assert.NotNull(obs.LastWriteUtc);
    }

    [Fact]
    public void An_Unreadable_Path_Is_Reported_With_Its_Reason_Not_As_Bypassed()
    {
        var dir = Fixtures.TempDir("taplog-dir");
        var path = Path.Combine(dir, "tap.log");
        Directory.CreateDirectory(path); // a directory where the log should be

        var obs = TapLogProbe.Read(path);

        Assert.False(obs.Present);
        Assert.Null(obs.Bypassed);
        Assert.NotNull(obs.Reason);
    }
}