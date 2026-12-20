// Tests for the community offset loaders against real data. The loader is config-
// driven: game updates are a data re-import, so we assert the parsers accept the
// actual community formats verbatim (Wagnard XML + EliteMotionTelemetry JSON).

using System.Collections.Generic;
using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

public class WagnardXmlOffsetTests
{
    [Fact]
    public void Bundled_Table_Loads_Horizons_And_Odyssey()
    {
        var tables = OffsetDataCatalog.LoadWagnard("4.4.1.0");
        Assert.Equal(2, tables.Count);
        Assert.Contains(tables, t => t.Section == "Horizons");
        Assert.Contains(tables, t => t.Section == "Odyssey");
        foreach (var t in tables)
        {
            Assert.Equal("wagnard-mit", t.Source);
            Assert.Equal("4.4.1.0", t.GameVersion);
            Assert.NotNull(t.Find("Speed"));
            Assert.NotNull(t.Find("SRV_Roll"));
        }
    }

    [Fact]
    public void Horizons_Fields_Reach_Seven_Ship_Plus_Seven_SRV()
    {
        var horizons = OffsetDataCatalog.LoadWagnard("4.4.1.0")
            .Find(t => t.Section == "Horizons")!;
        Assert.Equal(14, horizons.Fields.Count);
        // Every ship + SRV field name is present.
        foreach (var n in new[] { "Speed", "Surge", "Sway", "Heave", "Roll", "Pitch", "Yaw",
                                  "SRV_Speed", "SRV_Surge", "SRV_Sway", "SRV_Heave", "SRV_Roll", "SRV_Pitch", "SRV_Yaw" })
            Assert.NotNull(horizons.Find(n));
    }

    [Fact]
    public void SRV_Roll_Chain_Is_Seven_Hops()
    {
        var horizons = OffsetDataCatalog.LoadWagnard("4.4.1.0").Find(t => t.Section == "Horizons")!;
        var srvRoll = horizons.Find("SRV_Roll")!;
        Assert.Equal(7, srvRoll.Offsets.Length);
        Assert.Equal(0x041FB8A8, srvRoll.Offsets[0]);
        Assert.Equal(0x400, srvRoll.Offsets[6]);
    }

    [Fact]
    public void Ship_Speed_First_Offset_Is_Base_Pointer()
    {
        var odyssey = OffsetDataCatalog.LoadWagnard("4.4.1.0").Find(t => t.Section == "Odyssey")!;
        var speed = odyssey.Find("Speed")!;
        Assert.Equal(0x06073E38, speed.Offsets[0]);   // 4.5.0.2 root (was 0x05FADAB0 on 4.4.1.x)
        Assert.Equal(5, speed.Offsets.Length);
    }
}

// Version-tag discipline (M3-MEM-RESEARCH-1 §5/§8): the community XML carries no
// version inside the file, so the bundled set's measured-game tag lives in the
// catalog. Staleness against a live game version is a first-class, testable signal
// so an ED patch that moves pointers reads as "offsets are stale" — the operator
// heartbeat to re-import, not silent garbage.
public class OffsetVersionTagTests
{
    [Fact]
    public void Catalog_Reports_The_Bundled_Sets_Measured_Game_Version()
    {
        var tag = OffsetDataCatalog.BundledGameVersion();
        Assert.False(string.IsNullOrWhiteSpace(tag));
        Assert.Equal(tag, OffsetDataCatalog.LoadWagnard()[0].GameVersion);
    }

    [Fact]
    public void Bundled_Set_Is_Not_Stale_For_Its_Own_Version()
    {
        Assert.False(OffsetDataCatalog.TableStaleFor(OffsetDataCatalog.BundledGameVersion()));
    }

    [Fact]
    public void Bundled_Set_Is_Not_Stale_For_Blank_Or_Unparseable_Version()
    {
        // (Policy 2026-09-24) ED auto-updates: a blank/unknown GameVersion is "latest"
        // (serve bundled); an unparseable tag is never a stale-flag (never guess garbage).
        Assert.False(OffsetDataCatalog.TableStaleFor(null));
        Assert.False(OffsetDataCatalog.TableStaleFor(""));
        Assert.False(OffsetDataCatalog.TableStaleFor("not-a-version"));
    }

    [Fact]
    public void Bundled_Set_Flags_Any_Drift_Including_A_Point_Release()
    {
        // (Policy corrected 2026-09-24 by the 4.4.1.1 live trace): a point release
        // (4.4.1.1 vs bundled 4.4.1.0) DID move the Surge base pointer, so the bundled set
        // must not be blindly trusted — ANY parsed version drift is flagged so runtime
        // per-field validation runs (the misread, not the version, is the authority).
        Assert.True(OffsetDataCatalog.TableStaleFor("4.4.1.1"));
        Assert.True(OffsetDataCatalog.TableStaleFor("4.4.0.9"));
    }

    [Fact]
    public void Bundled_Set_Is_Stale_For_A_Major_Jump()
    {
        // A genuine major-version move (5.x) means pointer sets need re-importing.
        Assert.True(OffsetDataCatalog.TableStaleFor("5.0.0"));
        Assert.True(OffsetDataCatalog.TableStaleFor("6.1.0"));
    }

    [Fact]
    public void Only_A_Major_Jump_Is_Major_Drift()
    {
        // IsMajorDrift is the narrow "hard-refuse" signal (serve-not-at-all, PRD §8). A
        // point release / minor drift / blank / bundled-current are NOT major drifts — they
        // serve with runtime validation enabled so a moved field is caught by misread.
        Assert.True(OffsetDataCatalog.IsMajorDrift("5.0.0"));
        Assert.True(OffsetDataCatalog.IsMajorDrift("6.1.0"));
        Assert.False(OffsetDataCatalog.IsMajorDrift("4.4.1.1"));
        Assert.False(OffsetDataCatalog.IsMajorDrift("4.4.1.0"));
        Assert.False(OffsetDataCatalog.IsMajorDrift(null));
        Assert.False(OffsetDataCatalog.IsMajorDrift(""));
    }

    [Fact]
    public void LoadWagnard_Default_Tag_Matches_Catalog_Tag()
    {
        foreach (var t in OffsetDataCatalog.LoadWagnard())
            Assert.Equal(OffsetDataCatalog.BundledGameVersion(), t.GameVersion);
    }
}

public class MotionJsonOffsetTests
{
    private const string Real = @"
{
  ""HorizonsShip"": {
    ""Speed"": ""041D0448,0x8,0x368,0x4B8,0x150"",
    ""Sway"": ""041D0448,0x8,0x368,0x4B8,0x3B8"",
    ""Heave"": ""041D0448,0x8,0x368,0x4B8,0x3BC"",
    ""Surge"": ""041D0448,0x8,0x368,0x4B8,0x3C0"",
    ""Roll"": ""041D0448,0x8,0x368,0x4B8,0x3E0"",
    ""Pitch"": ""041D0448,0x8,0x368,0x4B8,0x3D8"",
    ""Yaw"": ""041D0448,0x8,0x368,0x4B8,0x3DC""
  },
  ""HorizonsSRV"": {
    ""Roll"": ""041C69A8,0x30,0x268,0x4C0,0x5B0,0x70,0x400"",
    ""Pitch"": ""041C69A8,0x30,0x268,0x4C0,0x5B0,0x70,0x3FC"",
    ""Speed"": ""041C69A8,0x30,0x268,0x428,0x560"",
    ""Sway"": ""041C69A8,0x30,0x268,0x428,0x558"",
    ""Surge"": ""041C69A8,0x30,0x268,0x428,0x5A0"",
    ""Heave"": ""041C69A8,0x30,0x268,0x428,0x55C"",
    ""Yaw"": ""041C69A8,0x30,0x268,0x4C0,0x5B0,0x70,0x5C0""
  }
}";

    [Fact]
    public void Loads_Four_Mapping_Set_Names()
    {
        var tables = new List<OffsetTable>();
        var loaded = MotionJsonOffsets.Load(Real, "4.4.1.0", "elitemotiontelemetry-bsd3");
        Assert.All(loaded, t => Assert.Equal("elitemotiontelemetry-bsd3", t.Source));
        Assert.All(loaded, t => Assert.Equal("4.4.1.0", t.GameVersion));
        Assert.Equal(2, loaded.Count);
        Assert.Equal("HorizonsShip", loaded[0].Section);
        Assert.Equal("HorizonsSRV", loaded[1].Section);
    }

    [Fact]
    public void SRV_Roll_Chain_Parses_Mixed_Prefixes()
    {
        var srv = MotionJsonOffsets.Load(Real, "4.4.1.0", "s").Find(t => t.Section == "HorizonsSRV")!;
        var roll = srv.Find("Roll")!;
        Assert.Equal(7, roll.Offsets.Length);
        Assert.Equal(0x041C69A8, roll.Offsets[0]);                       // bare hex
        Assert.Equal(0x30, roll.Offsets[1]);                              // 0x-prefixed
        Assert.Equal(0x400, roll.Offsets[6]);
    }

    [Fact]
    public void Ship_Speed_Chain_Is_Five_Hops()
    {
        var ship = MotionJsonOffsets.Load(Real, "4.4.1.0", "s").Find(t => t.Section == "HorizonsShip")!;
        var speed = ship.Find("Speed")!;
        Assert.Equal(5, speed.Offsets.Length);
        Assert.Equal(0x150, speed.Offsets[4]);
    }

    [Fact]
    public void Empty_Chain_Gives_Tolerable_Zero()
    {
        var loaded = MotionJsonOffsets.Load("{ \"A\": { \"Speed\": \"\" } }", "v", "s");
        Assert.Empty(loaded[0].Find("Speed")!.Offsets);
    }
}