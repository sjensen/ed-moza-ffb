// Card t_ffc806ae — "Add Effect must open a full parameter dialog (incl. Action)".
// The dialog must validate ACTION NON-BLANK + UNIQUE and every numeric range it edits
// (mag [0,1], dur/ms [0,65535], direction [-100,100], envelope levels [0,1]) so an
// invalid or duplicated effect is blocked in-dialog and can never reach the config.
// These are pure VM/data-layer tests (the dialog is an Avalonia Window, headless-unsafe
// to drive directly); the render suite in Headless/ covers the dialog opening/commit/cancel.
using EdMoza.AvaloniaUI.ViewModels;
using System;
using System.Collections.Generic;

namespace EdMoza.AvaloniaUI.Tests;

public class EffectDraftRangeAndUniquenessTests
{
    private static EffectDraft ValidDraft(string name = "NewAction") => new EffectDraft
    {
        Name = name,
        Enabled = true,
        TypeName = "sine",
        Mag = 0.5,
        DurationMs = 300,
        AxisName = "both",
        DirectionX = 0,
        DirectionY = 0,
        AttackLevel = 0.4,
        FadeLevel = 0.2,
        AttackMs = 30,
        FadeMs = 60,
    };

    // ---- B2: Action is mandatory -------------------------------------------------

    [Fact]
    public void Blank_Action_Is_Rejected()
    {
        var draft = ValidDraft("   ");
        Assert.False(draft.Validate(out var error));
        Assert.Contains("name", error, StringComparison.OrdinalIgnoreCase);
    }

    // ---- B2: Action is UNIQUE (duplicate journal-event mapping blocked in-dialog) --

    [Fact]
    public void Duplicate_Action_Is_Rejected_Against_Existing_Ids()
    {
        var draft = ValidDraft("FSDJump"); // FSDJump is in the shipped default catalog
        Assert.False(draft.Validate(out var error, new[] { "FSDJump", "HullDamage" }));
        Assert.Contains("already", error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unique", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Duplicate_Action_Is_Rejected_Case_Insensitive()
    {
        var draft = ValidDraft("fsdjump"); // differs in case -> still a duplicate
        Assert.False(draft.Validate(out _, new[] { "FSDJump" }));
    }

    [Fact]
    public void Unique_Action_Passes_When_No_Collision()
    {
        var draft = ValidDraft("BrandNewEvent");
        Assert.True(draft.Validate(out var error, new[] { "FSDJump", "HullDamage" }), error);
    }

    [Fact]
    public void Editing_Row_Keeps_Its_Own_Id_Exempt_From_Duplicate_Check()
    {
        // When editing an existing effect ("FSDJump" is that row's own id), keeping the id
        // must not be reported as a duplicate of itself.
        var draft = ValidDraft("FSDJump");
        Assert.True(draft.Validate(out _, new[] { "FSDJump" }, selfId: "FSDJump"));
    }

    // ---- B2: invalid numeric ranges blocked in-dialog ---------------------------

    [Theory]
    [InlineData(1.5)]
    [InlineData(-0.1)]
    public void Out_Of_Range_AttackLevel_Is_Rejected(double value)
    {
        var draft = ValidDraft(); draft.AttackLevel = value;
        Assert.False(draft.Validate(out var error));
        Assert.Contains("attack", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(-0.1)]
    public void Out_Of_Range_FadeLevel_Is_Rejected(double value)
    {
        var draft = ValidDraft(); draft.FadeLevel = value;
        Assert.False(draft.Validate(out var error));
        Assert.Contains("fade", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-101)]
    [InlineData(101)]
    public void Out_Of_Range_DirectionX_Is_Rejected(int value)
    {
        var draft = ValidDraft(); draft.DirectionX = value;
        Assert.False(draft.Validate(out var error));
        Assert.Contains("direction x", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-101)]
    [InlineData(101)]
    public void Out_Of_Range_DirectionY_Is_Rejected(int value)
    {
        var draft = ValidDraft(); draft.DirectionY = value;
        Assert.False(draft.Validate(out var error));
        Assert.Contains("direction y", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(70000)]
    public void Out_Of_Range_AttackMs_Is_Rejected(int value)
    {
        var draft = ValidDraft(); draft.AttackMs = value;
        Assert.False(draft.Validate(out var error));
        Assert.Contains("attack", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(70000)]
    public void Out_Of_Range_FadeMs_Is_Rejected(int value)
    {
        var draft = ValidDraft(); draft.FadeMs = value;
        Assert.False(draft.Validate(out var error));
        Assert.Contains("fade", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unrecognized_Type_And_Axis_Are_Rejected()
    {
        var badType = ValidDraft(); badType.TypeName = "bogus";
        Assert.False(badType.Validate(out var typeError));
        Assert.Contains("type", typeError, StringComparison.OrdinalIgnoreCase);

        var badAxis = ValidDraft(); badAxis.AxisName = "zz";
        Assert.False(badAxis.Validate(out var axisError));
        Assert.Contains("axis", axisError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Fully_Valid_Draft_Passes()
    {
        var draft = ValidDraft();
        Assert.True(draft.Validate(out var error), error);
    }

    // ---- Inline rename (grid edit path) also enforces uniqueness -----------------

    [Fact]
    public void EffectItem_Rename_To_Existing_Id_Is_Rejected_Leaving_Name_Unchanged()
    {
        var vm = new ConfigureViewModel(); // ships the default catalog (incl. FSDJump)
        var item = vm.EffectItems[0];
        var original = item.Id;

        // Renaming the first row to an id already used elsewhere must be ignored.
        item.Id = "FSDJump";

        Assert.Equal(original, item.Id);
        Assert.Equal(original, vm.Config.Effects[0].Id);
    }
}