// UI DEFECT t_cdfe4caa: the Add-Effect dialog was too limited — it added a
// generic "NewEffect" and the name could not be set or edited, so the operator
// could not create (or rename) an effect to MATCH a diagnostics signal (e.g.
// "SrvTurret:On"). These tests lock in the data layer behind the flushed-out
// Add/Edit effect dialog: naming an effect, full parametrization (type, mag,
// duration, axis, direction, envelope), validation, and per-row rename.
//
// The dialog itself is an Avalonia Window (headless-run unsafe), so all the
// logic that decides what the dialog emits lives in testable C# here: the
// EffectDraft (dialog backing model) and the ConfigureViewModel/EffectItem
// mutation surface.

using EdMoza.AvaloniaUI.ViewModels;
using System;
using System.IO;

namespace EdMoza.AvaloniaUI.Tests;

public class EffectNamingDialogTests
{
    private readonly ConfigureViewModel _vm;

    public EffectNamingDialogTests()
    {
        _vm = new ConfigureViewModel();
    }

    // ---- Acceptance #1: the dialog can name the effect to match an observed
    // ---- diagnostics signal exactly ("SrvTurret:On"). -----------------------

    [Fact]
    public void AddEffect_With_Name_Matching_Diagnostics_Signal_Persists_That_Name()
    {
        // The diagnostic log shows "SrvTurret:On". Adding an effect for it must
        // carry that exact logical id into the configured actions.
        var effect = new Effect("SrvTurret:On", true, EffectType.square, 0.5, 150, EffectAxis.y,
            new[] { 0, -10 }, new EffectEnvelope(0.2, 0.0, 20, 40));

        var start = _vm.Config.Effects.Count;
        _vm.AddEffect(effect);

        Assert.Equal(start + 1, _vm.Config.Effects.Count);
        Assert.Equal(start + 1, _vm.EffectItems.Count);

        var last = _vm.Config.Effects[start];
        Assert.Equal("SrvTurret:On", last.Id);
        Assert.Equal(EffectType.square, last.Type);
        Assert.Equal(0.5, last.Mag);
        Assert.Equal(150, last.DurationMs);
        Assert.Equal(EffectAxis.y, last.Axis);
        Assert.Equal(0, last.Direction[0]);
        Assert.Equal(-10, last.Direction[1]);

        // The edit row must surface the same effect and id.
        Assert.Equal("SrvTurret:On", _vm.EffectItems[start].Id);
    }

    [Fact]
    public void NoArg_AddEffect_Remains_Backwards_Compatiable_Appending_A_Default()
    {
        // The plain Add Effect path (no dialog arguments) must still work when
        // called without a name — it appends a default effect row rather than
        // throwing or being removed. (Dialog path is the primary UI now, but the
        // no-arg surface stays for callers/tests that pre-date the dialog.)
        var start = _vm.Config.Effects.Count;
        _vm.AddEffect();

        Assert.Equal(start + 1, _vm.Config.Effects.Count);
        Assert.Equal(start + 1, _vm.EffectItems.Count);
    }

    // ---- Acceptance #2: additional effect types / parametrization beyond the
    // ---- old minimal set (the dialog configures every envelope + direction
    // ---- parameter, and every SDK type). ------------------------------------

    [Theory]
    [InlineData("constant")]
    [InlineData("ramp")]
    [InlineData("square")]
    [InlineData("sine")]
    [InlineData("triangle")]
    [InlineData("sawtoothUp")]
    [InlineData("sawtoothDown")]
    [InlineData("spring")]
    [InlineData("damper")]
    [InlineData("inertia")]
    [InlineData("friction")]
    public void EffectDraft_Accepts_Every_SDK_Effect_Type(string typeName)
    {
        var draft = new EffectDraft
        {
            Name = "HullDamage",
            Enabled = true,
            TypeName = typeName,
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

        Assert.True(draft.Validate(out var error), $"type '{typeName}' should be valid: {error}");
        var effect = draft.ToEffect();
        Assert.Equal(typeName, effect.Type.ToString());
    }

    [Fact]
    public void EffectDraft_ToEffect_Populates_Every_Parameter()
    {
        var draft = new EffectDraft
        {
            Name = "UnderAttack",
            Enabled = true,
            TypeName = "square",
            Mag = 0.6,
            DurationMs = 400,
            AxisName = "y",
            DirectionX = -25,
            DirectionY = 15,
            AttackLevel = 0.5,
            FadeLevel = 0.1,
            AttackMs = 40,
            FadeMs = 80,
        };

        var effect = draft.ToEffect();

        Assert.Equal("UnderAttack", effect.Id);
        Assert.True(effect.Enabled);
        Assert.Equal(EffectType.square, effect.Type);
        Assert.Equal(0.6, effect.Mag);
        Assert.Equal(400, effect.DurationMs);
        Assert.Equal(EffectAxis.y, effect.Axis);
        Assert.Equal(new[] { -25, 15 }, effect.Direction);
        Assert.Equal(0.5, effect.Envelope.attackLevel);
        Assert.Equal(0.1, effect.Envelope.fadeLevel);
        Assert.Equal(40, effect.Envelope.attackMs);
        Assert.Equal(80, effect.Envelope.fadeMs);
    }

    // ---- Validation: a bad draft is rejected with a useful message, so the
    // ---- dialog cannot emit an effect the bridge would refuse. ---------------

    [Fact]
    public void EffectDraft_Rejects_Blank_Name()
    {
        var draft = new EffectDraft { Name = "   ", Mag = 0.5, DurationMs = 300 };
        Assert.False(draft.Validate(out var error));
        Assert.Contains("name", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EffectDraft_Rejects_Out_Of_Range_Magnitude()
    {
        var draft = new EffectDraft { Name = "Boom", Mag = 1.5, DurationMs = 300 };
        Assert.False(draft.Validate(out var error));
        Assert.Contains("mag", error, StringComparison.OrdinalIgnoreCase);

        var low = new EffectDraft { Name = "Boom", Mag = -0.1, DurationMs = 300 };
        Assert.False(low.Validate(out _));
    }

    [Fact]
    public void EffectDraft_Rejects_Negative_Duration()
    {
        var draft = new EffectDraft { Name = "Boom", Mag = 0.5, DurationMs = -5 };
        Assert.False(draft.Validate(out var error));
        Assert.Contains("duration", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EffectDraft_Trims_Name_On_Output()
    {
        var draft = new EffectDraft { Name = "  SrvTurret:On  ", Mag = 0.5, DurationMs = 150 };
        Assert.True(draft.Validate(out _));
        Assert.Equal("SrvTurret:On", draft.ToEffect().Id);
    }

    // ---- Per-row rename: the Configured Actions table lets the operator
    // ---- re-name an existing effect to whatever the diag shows. ---------------

    [Fact]
    public void EffectItem_Can_Rename_And_Writes_Back_To_Config()
    {
        _vm.AddEffect(new Effect("NewEffect", true, EffectType.sine, 0.5, 300, EffectAxis.both,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));
        var item = _vm.EffectItems[^1];

        item.Id = "SrvTurret:On";

        Assert.Equal("SrvTurret:On", _vm.Config.Effects[^1].Id);
        Assert.Equal("SrvTurret:On", item.Id);
    }

    [Fact]
    public void EffectItem_Rename_Rejects_Blank_Leaving_Name_Unchanged()
    {
        _vm.AddEffect(new Effect("NewEffect", true, EffectType.sine, 0.5, 300, EffectAxis.both,
            new[] { 0, 0 }, new EffectEnvelope(0.0, 0.0, 0, 0)));
        var item = _vm.EffectItems[^1];

        item.Id = "   ";

        Assert.Equal("NewEffect", _vm.Config.Effects[^1].Id);
    }
}