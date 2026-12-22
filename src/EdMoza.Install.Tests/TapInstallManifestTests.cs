// W4 §3 (t_cf045e18): the manifest is the ONLY record of what was installed where. It must carry
// path, hash, timestamp and tap version, survive a round trip, refuse to pretend a malformed file
// is valid, and never leave a half-written file behind.

using EdMoza.Install;

namespace EdMoza.Install.Tests;

public class TapInstallManifestTests
{
    private static TapInstallManifest Sample(string root) => new(
        GameExePath: Path.Combine(root, "EliteDangerous64.exe"),
        GameDirectory: root,
        TapPath: Path.Combine(root, "dinput8.dll"),
        TapSha256: new string('a', 64),
        TapVersion: "2",
        InstalledUtc: new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc),
        BackupPath: Path.Combine(root, "dinput8.dll.edmoza-backup-20261221T120000Z-deadbeef"),
        BackupSha256: new string('b', 64));

    [Fact]
    public void Manifest_Round_Trips_Every_Field()
    {
        var root = Fixtures.TempDir("manifest-roundtrip");
        var path = Path.Combine(root, "install-manifest.json");
        var sample = Sample(root);

        TapInstallManifest.Save(path, sample);
        var loaded = TapInstallManifest.Load(path);

        Assert.Equal(sample, loaded);
    }

    [Fact]
    public void Manifest_Save_Is_Atomic_And_Leaves_No_Temp_File()
    {
        var root = Fixtures.TempDir("manifest-atomic");
        var path = Path.Combine(root, "state", "install-manifest.json");

        TapInstallManifest.Save(path, Sample(root));

        Assert.True(File.Exists(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!).Where(f => f != path));
    }

    [Fact]
    public void Manifest_Save_Overwrites_A_Previous_Manifest_Completely()
    {
        var root = Fixtures.TempDir("manifest-overwrite");
        var path = Path.Combine(root, "install-manifest.json");
        TapInstallManifest.Save(path, Sample(root));

        var replaced = Sample(root) with { TapSha256 = new string('c', 64), BackupPath = null, BackupSha256 = null };
        TapInstallManifest.Save(path, replaced);

        Assert.Equal(replaced, TapInstallManifest.Load(path));
    }

    [Fact]
    public void Missing_Manifest_Loads_As_Null_With_A_Reason()
    {
        var path = Path.Combine(Fixtures.TempDir("manifest-missing"), "nope.json");

        var manifest = TapInstallManifest.Load(path, out var error);

        Assert.Null(manifest);
        Assert.NotNull(error);
    }

    [Fact]
    public void Malformed_Manifest_Loads_As_Null_And_Says_Why_Instead_Of_Guessing()
    {
        var root = Fixtures.TempDir("manifest-malformed");
        var path = Path.Combine(root, "install-manifest.json");
        File.WriteAllText(path, "{ \"tapPath\": 12, ");

        var manifest = TapInstallManifest.Load(path, out var error);

        Assert.Null(manifest);
        Assert.Contains("manifest", error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_Manifest_Missing_Its_Tap_Hash_Is_Not_Trusted()
    {
        var root = Fixtures.TempDir("manifest-nohash");
        var path = Path.Combine(root, "install-manifest.json");
        File.WriteAllText(path,
                    $$"""
                      { "gameExePath": "{{Path.Combine(root, "x.exe")}}", "gameDirectory": "{{root}}",
                        "tapPath": "{{Path.Combine(root, "dinput8.dll")}}", "tapSha256": "",
                        "tapVersion": "2", "installedUtc": "2026-12-21T12:00:00Z" }
                      """);

        var manifest = TapInstallManifest.Load(path, out var error);

        Assert.Null(manifest);
        Assert.Contains("hash", error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_Default_Manifest_Path_Is_Under_The_Tap_State_Directory()
    {
        var path = TapInstallManifest.DefaultPath("C:\\Users\\pilot\\AppData\\Local");

        Assert.Equal(Path.Combine("C:\\Users\\pilot\\AppData\\Local", "EDMozaTap", "install-manifest.json"), path);
    }
}