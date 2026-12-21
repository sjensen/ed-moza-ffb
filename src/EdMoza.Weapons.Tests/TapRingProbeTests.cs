// t_9f673a05: unit tests for the tap ring probe — the read-only peek at the tap's 64-byte header
// and the honest mapping from what it observed onto the install state. These are the boundary
// cases the runtime-level tests do not pin: the 2 s freshness edge, a beat in the future (clock
// skew), a directory where the file should be, and the ring path derivation.

using System.Buffers.Binary;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Weapons.Tests;

public class TapRingProbeTests
{
    private static string RingPath(string name)
        => Path.Combine(TestRepo.TempDir("tap-ring-" + name), "tap.bin");

    [Fact]
    public void An_Absent_File_Is_Observed_As_Absent_Not_As_An_Error()
    {
        var header = TapRingProbe.Read(RingPath("absent"));

        Assert.Equal(TapRingHeaderStatus.Absent, header.Status);
        Assert.False(header.IsOurProtocol);
        Assert.Contains("absent", TapRingProbe.Evidence(header));
    }

    [Fact]
    public void A_Full_Header_Is_Parsed_Field_By_Field()
    {
        var path = RingPath("full");
        var beat = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        TestRepo.WriteTapRing(path, heartbeatUtc: beat);

        var header = TapRingProbe.Read(path);

        Assert.Equal(TapRingHeaderStatus.Read, header.Status);
        Assert.Equal(TapRingProbe.Magic, header.Magic);
        Assert.True(header.MagicMatches);
        Assert.Equal(TapRingProbe.SupportedVersion, header.Version);
        Assert.True(header.VersionMatches);
        Assert.True(header.IsOurProtocol);
        Assert.Equal(beat, header.HeartbeatUtc);
        Assert.Equal(TapRingProbe.HeaderBytes, header.LengthBytes);
    }

    [Fact]
    public void A_Header_With_No_Heartbeat_Is_Not_Treated_As_Fresh()
    {
        var path = RingPath("nobeat");
        TestRepo.WriteTapRing(path, heartbeatUtc: null);

        var header = TapRingProbe.Read(path);

        Assert.True(header.NeverBeated);
        Assert.Null(header.HeartbeatUtc);
        var facts = TapRingProbe.ToFacts(header, DateTime.UtcNow);
        Assert.Equal(TapStates.InstalledNotLoaded, facts.ReportedState);
        Assert.Null(facts.HeartbeatUtc);
    }

    [Fact]
    public void A_Foreign_Magic_Is_A_Protocol_Mismatch_Not_A_Guess()
    {
        var path = RingPath("magic");
        TestRepo.WriteTapRing(path, heartbeatUtc: DateTime.UtcNow, magic: 0x01020304u);

        var header = TapRingProbe.Read(path);

        Assert.False(header.MagicMatches);
        Assert.Contains("magic", TapRingProbe.Evidence(header), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TapStates.ProtocolMismatch, TapRingProbe.ToFacts(header, DateTime.UtcNow).ReportedState);
    }

    [Fact]
    public void A_Short_Header_Is_Unreadable_And_Never_Mapped_To_A_State()
    {
        var path = RingPath("short");
        TestRepo.WriteTapRing(path, heartbeatUtc: DateTime.UtcNow, truncateTo: 8);

        var header = TapRingProbe.Read(path);

        Assert.Equal(TapRingHeaderStatus.Unreadable, header.Status);
        Assert.Contains("8 of 64", header.Reason!);
        var facts = TapRingProbe.ToFacts(header, DateTime.UtcNow);
        Assert.Null(facts.ReportedState);
        Assert.Contains("unreadable", facts.RingEvidence!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_Directory_Where_The_Ring_Should_Be_Is_Unreadable_Not_A_Throw()
    {
        var dir = TestRepo.TempDir("tap-ring-dir");
        var path = Path.Combine(dir, "tap.bin");
        Directory.CreateDirectory(path);   // a directory, not a file

        var header = TapRingProbe.Read(path);

        Assert.Equal(TapRingHeaderStatus.Unreadable, header.Status);
        Assert.NotNull(header.Reason);
        Assert.Null(TapRingProbe.ToFacts(header, DateTime.UtcNow).ReportedState);
    }

    [Fact]
    public void The_Two_Second_Freshness_Edge_Separates_Running_From_Stale()
    {
        var path = RingPath("edge");
        var now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        TestRepo.WriteTapRing(path, heartbeatUtc: now.AddMilliseconds(-1999));
        var header = TapRingProbe.Read(path);

        Assert.Equal(TapStates.Running, TapRingProbe.ToFacts(header, now).ReportedState);

        TestRepo.WriteTapRing(path, heartbeatUtc: now.AddMilliseconds(-2000));
        header = TapRingProbe.Read(path);
        Assert.Equal(TapStates.Stale, TapRingProbe.ToFacts(header, now).ReportedState);
    }

    [Fact]
    public void A_Heartbeat_In_The_Future_Is_Running_Not_Negative_Age()
    {
        var path = RingPath("future");
        var now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        TestRepo.WriteTapRing(path, heartbeatUtc: now.AddSeconds(30));   // local clock behind the tap

        var facts = TapRingProbe.ToFacts(TapRingProbe.Read(path), now);

        Assert.Equal(TapStates.Running, facts.ReportedState);
        var reading = TapStateReadout.Read(facts, now);
        Assert.Equal(TimeSpan.Zero, reading.HeartbeatAge);
    }

    [Fact]
    public void A_Garbage_Heartbeat_Is_Unreadable_Not_A_Throw()
    {
        var path = RingPath("garbage-beat");
        TestRepo.WriteTapRing(path, heartbeatUtc: DateTime.UtcNow);
        var buf = File.ReadAllBytes(path);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(TapRingProbe.HeartbeatOffset), ulong.MaxValue);
        File.WriteAllBytes(path, buf);

        var header = TapRingProbe.Read(path);

        Assert.Equal(TapRingHeaderStatus.Unreadable, header.Status);
        Assert.Contains("not a valid timestamp", header.Reason!);
        Assert.Null(TapRingProbe.ToFacts(header, DateTime.UtcNow).ReportedState);
    }

    [Fact]
    public void The_Ring_Is_Derived_Next_To_The_Tap_Log()
    {
        // The tap writes tap.bin beside tap.log in %LOCALAPPDATA%\EDMozaTap; the derivation must
        // follow whatever directory the (already resolved) tap log lives in, on either separator.
        var tapLog = Path.Combine(Path.GetTempPath(), "edmoza-tap-derive", "tap.log");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "edmoza-tap-derive", "tap.bin"),
            WeaponsRuntime.ResolveTapRing(tapLog));
        Assert.Equal("tap.bin", WeaponsRuntime.ResolveTapRing("tap.log"));
    }
}
