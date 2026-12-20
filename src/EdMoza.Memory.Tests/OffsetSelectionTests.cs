// t_4538c22b (phase-6 governing architecture): the engine — not the UI — is the
// single source of truth for offset-table SECTION selection and for the mode-aware
// motion-channel deltas. The bug: the GUI production path (HarnessHost) picked the
// FIRST table carrying the config channel (always Horizons) instead of the
// game-mode-correct Odyssey section, so StartMemory read the wrong chain (frozen
// 739.2 wall) while the memscan CLI route read the correct one. Both routes must
// now flow through the SAME selection decision, and the delta derivation must live
// on the table (one place) instead of being duplicated in Program.cs.

using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Memory.Offsets;
using Xunit;

namespace EdMoza.Memory.Tests;

public class OffsetSelectionTests
{
    [Fact]
    public void SelectGameModeTable_AutoPrefers_Odyssey_Not_First_Horizons()
    {
        // The bundled XML lists Horizons FIRST and Odyssey SECOND. The old
        // production selection matched the config channel and always landed on
        // Horizons; the single-sourced selector must auto-prefer Odyssey (current
        // live mode) regardless of document order.
        var tables = OffsetDataCatalog.LoadWagnard("4.4.1.0");
        var selected = OffsetDataCatalog.SelectGameModeTable(tables);
        Assert.NotNull(selected);
        Assert.Equal("Odyssey", selected.Section);
        Assert.NotEqual("Horizons", selected.Section);
    }

    [Fact]
    public void SelectGameModeTable_ExplicitOverride_Selects_That_Section()
    {
        var tables = OffsetDataCatalog.LoadWagnard("4.4.1.0");
        Assert.Equal("Horizons", OffsetDataCatalog.SelectGameModeTable(tables, "horizons")!.Section);
        Assert.Equal("Horizons", OffsetDataCatalog.SelectGameModeTable(tables, "HORIZONS")!.Section);
        Assert.Equal("Odyssey", OffsetDataCatalog.SelectGameModeTable(tables, "odyssey")!.Section);
    }

    [Fact]
    public void SelectGameModeTable_NoOdyssey_FallsBack_To_First()
    {
        var t1 = Synth("general1");
        var t2 = Synth("general2");
        var selected = OffsetDataCatalog.SelectGameModeTable(new List<OffsetTable> { t1, t2 });
        Assert.Equal("general1", selected!.Section);
    }

    [Fact]
    public void SelectGameModeTable_Empty_Or_Null_Returns_Null()
    {
        Assert.Null(OffsetDataCatalog.SelectGameModeTable(null));
        Assert.Null(OffsetDataCatalog.SelectGameModeTable(new List<OffsetTable>()));
    }

    private static OffsetTable Synth(string section)
        => new OffsetTable("synth", "v", section,
            new List<OffsetField> { new OffsetField("Speed", new long[] { 0x10 }) });
}

public class OffsetChannelDeltaTests
{
    [Fact]
    public void Odyssey_Table_Derives_ModeAware_Motion_Deltas()
    {
        var odyssey = OffsetDataCatalog.LoadWagnard("4.5.0.2").First(t => t.Section == "Odyssey");
        var deltas = odyssey.ChannelDeltasForMotion();
        Assert.NotNull(deltas);
        // Surge, Sway, Heave, Pitch, Roll, Yaw each = (channel final - Speed 0x650).
        // 4.5.0.2 leaves move out (Sway 0x918, Heave 0x91C, Surge 0x920, Pitch 0x938,
        // Roll 0x940, Yaw 0x93C), so the deltas grew by 0x30 from the 4.4.1.x set.
        Assert.Equal(new long[] { 0x2D0, 0x2C8, 0x2CC, 0x2E8, 0x2F0, 0x2EC }, deltas);
    }

    [Fact]
    public void Horizons_Table_Derives_Horizons_Motion_Deltas()
    {
        var horizons = OffsetDataCatalog.LoadWagnard("4.5.0.2").First(t => t.Section == "Horizons");
        var deltas = horizons.ChannelDeltasForMotion();
        Assert.NotNull(deltas);
        Assert.Equal(new long[] { 0x270, 0x268, 0x26C, 0x288, 0x290, 0x28C }, deltas);
    }

    [Fact]
    public void Odyssey_And_Horizons_Deltas_Differ()
    {
        var loaded = OffsetDataCatalog.LoadWagnard("4.4.1.0");
        var o = loaded.First(t => t.Section == "Odyssey").ChannelDeltasForMotion();
        var h = loaded.First(t => t.Section == "Horizons").ChannelDeltasForMotion();
        Assert.False(o!.SequenceEqual(h!), "the two modes must resolve different layouts");
    }

    [Fact]
    public void Incomplete_Table_Returns_Null()
    {
        // Only Speed present (missing Surge/Sway/Heave/Pitch/Roll/Yaw): cannot derive.
        var table = new OffsetTable("s", "v", "S",
            new List<OffsetField> { new OffsetField("Speed", new long[] { 0x10 }) });
        Assert.Null(table.ChannelDeltasForMotion());
    }
}
