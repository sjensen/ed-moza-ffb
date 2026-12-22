// W4 §6 (t_cf045e18): the machine-readable status file.
//
// Every install/uninstall/status run writes one JSON record, atomically, so an operator (or the
// bridge on its next start) reads the same facts the installer acted on. Bypass is a RECORD, not a
// silence: <see cref="TapStatusFile.WriteBypass"/> is the only way the "installed nothing" outcome
// is published, and it carries the observed reason.

using EdMoza.Install;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Install.Tests;

public class TapStatusFileTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private static TapStatusRecord Sample() => new(
        State: TapStates.ProxyConflict,
        Reason: "another dinput8.dll occupies the slot",
        Detail: "refused to overwrite C:\\game\\dinput8.dll",
        Evidence: new[] { "slot exists", "manifest absent" },
        AtUtc: T0,
        TapPath: "C:\\game\\dinput8.dll",
        TapSha256: new string('a', 64),
        GameDirectory: "C:\\game",
        Warnings: new[] { TapStates.MapStale });

    [Fact]
    public void Status_Round_Trips_With_Machine_Readable_Fields()
    {
        var dir = Fixtures.TempDir("status-roundtrip");
        var path = Path.Combine(dir, "tap-status.json");

        TapStatusFile.Save(path, Sample());
        var loaded = TapStatusFile.Load(path);

        Assert.Equal(Sample(), loaded);
        var json = File.ReadAllText(path);
        Assert.Contains("\"state\":\"ProxyConflict\"", json, StringComparison.Ordinal);
        Assert.Contains("\"reason\":", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Status_Save_Is_Atomic_And_Leaves_No_Temp_File()
    {
        var dir = Fixtures.TempDir("status-atomic");
        var path = Path.Combine(dir, "tap-status.json");

        TapStatusFile.Save(path, Sample());

        Assert.Empty(Directory.GetFiles(dir).Where(f => f != path));
    }

    [Fact]
    public void A_Bypass_Record_Says_Bypassed_And_Carries_The_Observed_Reason()
    {
        var dir = Fixtures.TempDir("status-bypass");
        var path = Path.Combine(dir, "tap-status.json");

        TapStatusFile.WriteBypass(path, "0/4 hooks installed (+0/2 name-based); missing: PostEvent, SetPosition", T0);
        var loaded = TapStatusFile.Load(path);

        Assert.NotNull(loaded);
        Assert.Equal(TapStates.Bypassed, loaded!.State);
        Assert.Contains("0/4", loaded.Reason);
        Assert.Equal(T0, loaded.AtUtc);
        Assert.Null(loaded.TapPath);
        Assert.Null(loaded.GameDirectory);
    }

    [Fact]
    public void A_Missing_Status_File_Loads_As_Null_With_A_Reason()
    {
        var path = Path.Combine(Fixtures.TempDir("status-missing"), "none.json");

        var loaded = TapStatusFile.Load(path, out var error);

        Assert.Null(loaded);
        Assert.NotNull(error);
    }

    [Fact]
    public void A_Malformed_Status_File_Is_Not_Trusted()
    {
        var dir = Fixtures.TempDir("status-malformed");
        var path = Path.Combine(dir, "tap-status.json");
        File.WriteAllText(path, "{ \"state\": }");

        var loaded = TapStatusFile.Load(path, out var error);

        Assert.Null(loaded);
        Assert.Contains("status", error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_Status_Record_With_An_Unknown_State_Still_Loads_Verbatim()
    {
        // The file is data, not a contract this build may silently rewrite: an unknown state from a
        // newer installer must reach the operator, not be dropped.
        var dir = Fixtures.TempDir("status-unknown-state");
        var path = Path.Combine(dir, "tap-status.json");
        TapStatusFile.Save(path, Sample() with { State = "SomeFutureState" });

        var loaded = TapStatusFile.Load(path);

        Assert.Equal("SomeFutureState", loaded!.State);
    }

    [Fact]
    public void The_Default_Status_Path_Sits_Next_To_The_Manifest()
    {
        Assert.Equal(
            Path.Combine("C:\\Users\\pilot\\AppData\\Local", "EDMozaTap", "tap-status.json"),
            TapStatusFile.DefaultPath("C:\\Users\\pilot\\AppData\\Local"));

        Assert.Equal(
            Path.Combine("C:\\Users\\pilot\\AppData\\Local", "EDMozaTap", "install-manifest.json"),
            TapInstallManifest.DefaultPath("C:\\Users\\pilot\\AppData\\Local"));
    }
}