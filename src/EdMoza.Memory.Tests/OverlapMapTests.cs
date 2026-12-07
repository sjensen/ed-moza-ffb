// Tests for the overlap map: every entry must reference one of the seven canonical
// memory channels, and lookups must round-trip consistently.

using System.Linq;
using EdMoza.Memory.Mapping;
using EdMoza.Memory.Models;

namespace EdMoza.Memory.Tests;

public class OverlapMapTests
{
    [Fact]
    public void Every_Entry_References_A_Canonical_Channel()
    {
        Assert.All(OverlapMap.Listing(), e => Assert.True(e.IsValid, $"{e.ActionKey} -> {e.Signal}"));
    }

    [Fact]
    public void All_Seven_Channels_Are_Covered()
    {
        foreach (var field in MemorySample.Fields)
            Assert.Contains(OverlapMap.ForSignal(field), e => e.Signal == field);
    }

    [Fact]
    public void Known_Flag_And_Event_Lookups_Resolve()
    {
        Assert.Equal("Speed", OverlapMap.ForAction("Supercruise", "flag")!.Signal);
        Assert.Equal("Surge", OverlapMap.ForAction("FSDJump", "event")!.Signal);
    }

    [Fact]
    public void Unmapped_Action_Returns_Null()
    {
        Assert.Null(OverlapMap.ForAction("Music", "event"));
        Assert.Null(OverlapMap.ForAction("Overheating", "event"));       // wrong kind
    }

    [Fact]
    public void No_Duplicate_Action_Keys()
    {
        var keys = OverlapMap.Listing().Select(e => e.Kind + "|" + e.ActionKey).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void Rotation_And_Translation_Channels_Each_Have_Correlates()
    {
        foreach (var field in new[] { "Roll", "Pitch", "Yaw", "Speed", "Surge", "Sway", "Heave" })
            Assert.NotEmpty(OverlapMap.ForSignal(field));
    }

    [Fact]
    public void Every_Entry_Carries_A_Research_Derived_Force_Character()
    {
        // M3-MEM-RESEARCH-2 (DCS-FFB-MAPPING.md §4) assigns a force character per
        // action; every overlap must record its DCS analog so the effect layer is
        // grounded. (By construction Force is a non-null value enum on the record.)
        Assert.All(OverlapMap.Listing(), e => Assert.NotNull(e.DcsAnalog));
    }

    [Fact]
    public void Force_Characters_Span_The_Recipe_Vocabulary()
    {
        var used = OverlapMap.Listing().Select(e => e.Force).Distinct().ToList();
        // The DCS recipe is a small vocabulary of shapes; all of them except the
        // purely-transient Clunk must appear across the mapped actions.
        foreach (var f in new[] { ForceCharacter.Thump, ForceCharacter.Pull,
                                  ForceCharacter.Rumble, ForceCharacter.Buzz,
                                  ForceCharacter.Pulse, ForceCharacter.Damper })
            Assert.Contains(used, u => u == f);
    }
}