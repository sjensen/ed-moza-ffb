// UI fixes t_ui4 — four Configure-screen issues fixed in one branch:
//   (1) CheckBox contrast: the Enabled toggle's box + checkmark now read clearly on the
//       gold-on-navy theme (checked fill is a bright GREEN, distinct from every gold
//       accent; unchecked box border is light grey; check glyph is dark navy) — the box
//       is obvious at a glance whether checked or not.
//   (2) Enabled-state reconciliation: a status-flag / journal row that is ACTUALLY
//       active — a bound/active voice seam, or an enabled MOZA take-over, or a
//       dedicated voice-seam flag — reports IsActive so it appears in the active
//       (non-greyed) group, WITHOUT changing the persisted config Enabled.
//   (3) Type pulldown now offers named-voice entries ("voice: <id>") alongside the SDK
//       primitives; picking one binds that voice (complementing the Voice column).
//   (4) A voice-type row's parameter cells stay editable and apply as a VOICE-WIDE
//       override (all tracks+steps) persisted on the row's config record.

using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using EdMoza.Harness.Engine;
using System.Linq;
using System.Text.Json;

namespace EdMoza.AvaloniaUI.Tests;

public class ConfigureUiFixesTests
{
    // ---- (1) CheckBox contrast ------------------------------------------------

    [AvaloniaFact]
    public async Task Enabled_Checkbox_Renders_With_Distinct_Contrast()
    {
        var vm = HeadlessUiHarness.CleanConfiguredActionsVm();
        var view = new VoicesFfbView { DataContext = vm.ConfigureViewModel };
        await HeadlessUiHarness.MountInWindowAsync(view);

        // The default catalog is enabled-first, so an action row's Enabled checkbox
        // is realized in the CHECKED state — exactly the case that was gold-on-gold.
        var checkedBox = HeadlessUiHarness.Descendants(view)
            .OfType<CheckBox>()
            .FirstOrDefault(cb => cb.IsChecked == true);
        Assert.NotNull(checkedBox);

        // The Fluent CheckBox template's concrete visual parts we re-themed, found on
        // the realized tree (GetTemplateChild is not public on this Avalonia build).
        var parts = HeadlessUiHarness.Descendants(checkedBox).ToList();
        var box = parts.OfType<Border>().FirstOrDefault(b => b.Name == "NormalRectangle");
        var glyph = parts.OfType<Avalonia.Controls.Shapes.Path>().FirstOrDefault(p => p.Name == "CheckGlyph");
        Assert.NotNull(box);
        Assert.NotNull(glyph);

        var fill = (box.Background as ISolidColorBrush)?.Color;
        Assert.NotNull(fill);

        var gold = Color.Parse("#D9B462");
        var navy = Color.Parse("#0A0E22");

        // (a) The checked fill is NOT the star-gold accent — fixed gold-on-gold.
        Assert.NotEqual(gold, fill!.Value);
        // (b) The checked fill does NOT blend with the navy canvas it sits on.
        Assert.NotEqual(navy, fill!.Value);
        // (c) The check glyph is a distinct dark color on that fill (readable check).
        var glyphColor = (glyph.Fill as ISolidColorBrush)?.Color;
        Assert.NotNull(glyphColor);
        Assert.NotEqual(fill!.Value, glyphColor!.Value);
        // (d) An UNCHECKED box's border is a light grey (visible against navy), so an
        //     empty box is clearly read as "off" even without a dot. Find a realized
        //     unchecked checkbox (all the default-flag rows are unchecked) and read its
        //     themed border directly.
        var uncheckedBox = HeadlessUiHarness.Descendants(view)
            .OfType<CheckBox>()
            .FirstOrDefault(cb => cb.IsChecked == false);
        Assert.NotNull(uncheckedBox);
        var emptyBox = HeadlessUiHarness.Descendants(uncheckedBox)
            .OfType<Border>()
            .FirstOrDefault(b => b.Name == "NormalRectangle");
        Assert.NotNull(emptyBox);
        var stroke = (emptyBox.BorderBrush as ISolidColorBrush)?.Color;
        Assert.True(stroke is { } s && s.R > 200 && s.G > 200 && s.B > 200,
            "unchecked box border must be a light, high-contrast color on navy");
    }

    // ---- (2) Enabled-state reconciliation -------------------------------------

    [Fact]
    public void Active_Voice_Seam_Flag_Reconciles_To_IsActive_Without_Changing_Config()
    {
        var vm = new ConfigureViewModel();

        // A flag with NO seam/voice/MOZA overlap is genuinely inactive at default.
        var quiet = vm.StatusFlagTriggerItems.First(i => i.Flag == "HasLatLong");
        Assert.False(quiet.Enabled);
        Assert.False(quiet.IsActive);

        // Give it a bound/active voice seam (the engine voice-binding surface).
        quiet.BoundVoice = VoiceLibrary.Ids.CargoScoopDown;

        // The row now reconciles to ACTIVE: full opacity, bucketed into the live group.
        Assert.False(quiet.Enabled, "persisted config Enabled must stay untouched");
        Assert.True(quiet.IsActive, "an active voice seam reconciles the row as active");
        Assert.Equal(1.0, quiet.RowOpacity);
        // And clearing the binding returns it to inactive.
        quiet.BoundVoice = ConfigureViewModel.NoVoice;
        Assert.False(quiet.IsActive);
    }

    [Fact]
    public void Dedicated_Seam_And_Moza_Takeover_Flags_Are_Active_By_Default()
    {
        var vm = new ConfigureViewModel();

        // The operator's DEDICATED voice-seam flags fire live regardless of the opt-in
        // toggle, so they must never appear in the "all off" greyed group.
        var gear = vm.StatusFlagTriggerItems.First(i => i.Flag == "Gear");
        Assert.False(gear.Enabled);
        Assert.True(gear.IsActive, "a dedicated voice-seam flag reconciles as active");

        // An ENABLED (taken-over) MOZA event covers its overlapping flag/action rows.
        // StartJump overlaps the fsdStartup MOZA event, which is ON by default.
        var start = vm.EffectItems.First(e => e.Id == "StartJump");
        Assert.True(start.Enabled);
        Assert.True(start.IsActive);
    }

    [Fact]
    public void IsActiveChecked_Reconciles_Checkbox_With_Active_State()
    {
        var vm = new ConfigureViewModel();

        // (a) A row ACTIVE via a dedicated voice-seam flag (Enabled=false) reports
        // CHECKED — the checkbox now matches its white/active appearance.
        var gear = vm.StatusFlagTriggerItems.First(i => i.Flag == "Gear");
        Assert.False(gear.Enabled);
        Assert.True(gear.IsActive);
        Assert.True(gear.IsActiveChecked, "an active voice-seam row must show CHECKED");

        // (b) An enabled row reports CHECKED, and unchecking an active row writes
        // Enabled=false and flips it to inactive (re-bucket / reorder / grey-out path).
        // HullDamage has no MOZA overlap and is not a voice-seam flag, so it is active
        // SOLELY via Enabled — a clean probe of the write-through.
        var row = vm.EffectItems.First(e => e.Id == "HullDamage");
        Assert.True(row.Enabled);
        Assert.True(row.IsActive);
        Assert.True(row.IsActiveChecked);

        row.IsActiveChecked = false;               // operator unchecks an active row
        Assert.False(row.Enabled, "unchecking an active row must persist Enabled=false");
        Assert.False(row.IsActive, "the row must flip to inactive after unchecking");
        Assert.False(row.IsActiveChecked, "the checkbox must reflect the inactive state");
        Assert.Equal(0.5, row.RowOpacity);

        // (c) Re-checking an inactive row writes Enabled=true and activates it.
        // (Re-enable the same row we just unchecked in (b) — deterministic.)
        Assert.False(row.Enabled);
        row.IsActiveChecked = true;
        Assert.True(row.Enabled, "checking an inactive row must persist Enabled=true");
        Assert.True(row.IsActive, "the row must flip to active after checking");
        Assert.True(row.IsActiveChecked);

        // (d) Unchecking a dedicated voice-seam flag leaves Enabled=false but the row
        // STAYS active — the seam fires regardless of the toggle (display-only).
        var shields = vm.StatusFlagTriggerItems.First(i => i.Flag == "Shields");
        Assert.False(shields.Enabled);
        Assert.True(shields.IsActive);
        shields.IsActiveChecked = false;
        Assert.False(shields.Enabled);
        Assert.True(shields.IsActive, "a voice-seam flag fires regardless of the toggle");
    }

    // (3) Type pulldown includes voice entries ------------------------------

    [Fact]
    public void Type_Driven_Voice_Binding_Persists_To_Config_And_Round_Trips()
    {
        var vm = new ConfigureViewModel();
        var voiceId = vm.VoiceOptions[1];   // first real voice id (after "(none)")

        // (a) Selecting 'voice: <id>' in the Type cell writes the binding into the
        // SAME Config.VoiceBindings surface the engine reads live (no rebuild).
        var row = vm.EffectItems.First(e => e.Id == "StartJump");
        row.TypeName = ConfigureViewModel.VoiceTypePrefix + " " + voiceId;
        Assert.Equal(voiceId, row.BoundVoice);
        Assert.Equal(voiceId, vm.Config.VoiceBindings[row.Id]);
        Assert.True(
            string.Equals(
                ConfigureViewModel.VoiceTypePrefix + " " + voiceId,
                row.TypeName,
                StringComparison.Ordinal),
            "an active voice row must DISPLAY the voice id in the Type cell, not a generic token");

        // (b) Selecting a primitive Type clears the binding (explicit flat-effect row),
        // removing it from the engine-facing map as well as the row view model.
        row.TypeName = "sine";
        Assert.False(row.IsVoiceType);
        Assert.False(vm.Config.VoiceBindings.ContainsKey(row.Id),
            "choosing a primitive must clear the persisted binding");
        Assert.Equal("sine", row.TypeName);

        // (c) Round-trip: the binding survives a save/load so the engine configuration
        // carries it. Re-bind, serialize, deserialize, and re-read from the restored map.
        row.TypeName = ConfigureViewModel.VoiceTypePrefix + " " + voiceId;
        var json = JsonSerializer.Serialize(vm.Config, new JsonSerializerOptions { WriteIndented = true });
        var back = JsonSerializer.Deserialize<Config>(json) ?? new Config();
        Assert.True(
            string.Equals(
                voiceId,
                back.VoiceBindings[row.Id],
                StringComparison.Ordinal),
            "the Type-driven voice binding must round-trip through save/load");

        // (d) The same applies to a STATUS-FLAG row: a Both-edge flag binds BOTH its
        // transition keys so the engine resolves the voice across set and cleared edges.
        var flag = vm.StatusFlagTriggerItems.First(i => i.Flag == "HasLatLong");
        flag.Edge = FlagEdge.Both.ToString();
        flag.TypeName = ConfigureViewModel.VoiceTypePrefix + " " + voiceId;
        Assert.Equal(voiceId, flag.BoundVoice);
        Assert.Equal(voiceId, vm.Config.VoiceBindings["HasLatLong:ON"]);
        Assert.Equal(voiceId, vm.Config.VoiceBindings["HasLatLong:OFF"]);
        Assert.Equal(
            ConfigureViewModel.VoiceTypePrefix + " " + voiceId,
            flag.TypeName);
    }

    [Fact]
    public void Type_Choices_Include_Voice_Entries_And_Bind_The_Voice()
    {
        var vm = new ConfigureViewModel();
        var voiceId = vm.VoiceOptions[1];   // first real voice id (after "(none)")

        // Primitives stay present AND voice entries are offered.
        Assert.Contains("sine", vm.TypeChoices);
        Assert.Contains(ConfigureViewModel.VoiceTypePrefix + " " + voiceId, vm.TypeChoices);
        Assert.Contains(ConfigureViewModel.VoiceTypePrefix + " " + voiceId, vm.EffectItems[0].TypeChoices);

        // Picking 'voice: <id>' in Type binds that voice (complementing the Voice column).
        var row = vm.EffectItems.First(e => e.Id == "StartJump");
        row.TypeName = ConfigureViewModel.VoiceTypePrefix + " " + voiceId;
        Assert.Equal(voiceId, row.BoundVoice);
        Assert.Equal(ConfigureViewModel.VoiceTypePrefix + " " + voiceId, row.TypeName);
        Assert.True(row.IsVoiceType);

        // Picking a primitive Type clears a voice binding (explicit flat-effect row).
        row.TypeName = "sine";
        Assert.Equal(ConfigureViewModel.NoVoice, row.BoundVoice);
        Assert.False(row.IsVoiceType);
    }

    // ---- (4) Voice-type row parameters = a VOICE-WIDE override -----------------

    [Fact]
    public void VoiceType_Row_Edited_Param_Persists_As_Voice_Wide_Override()
    {
        var vm = new ConfigureViewModel();
        var voiceId = vm.VoiceOptions[1];
        var row = vm.EffectItems.First(e => e.Id == "StartJump");
        row.TypeName = ConfigureViewModel.VoiceTypePrefix + " " + voiceId;
        Assert.True(row.IsVoiceType);

        row.Mag = 0.77;

        // The edit landed on the row's VOICE-WIDE override (all tracks+steps), not the
        // flat single-step Effect field, and it is persisted back into Config.
        Assert.Null(row.Effect.VoiceOverride?.DurationMs);
        Assert.False(row.Effect.VoiceOverride == null, "voice-type edit must create the override");
        Assert.Equal(0.77, row.Effect.VoiceOverride!.Mag);
        Assert.Equal(0.77, vm.Config.Effects[row.Index].VoiceOverride!.Mag);
        // The read-back shows the override value to the operator.
        Assert.Equal(0.77, row.Mag);

        // JSON round-trip survives a save/load so the whole-voice override persists.
        var json = JsonSerializer.Serialize(vm.Config, new JsonSerializerOptions { WriteIndented = true });
        var back = JsonSerializer.Deserialize<Config>(json) ?? new Config();
        Assert.Equal(0.77, back.Effects[row.Index].VoiceOverride!.Mag);
    }

    [Fact]
    public void Voice_Type_Flag_Row_Param_Persists_As_Voice_Wide_Override()
    {
        var vm = new ConfigureViewModel();
        var voiceId = vm.VoiceOptions[1];
        var flag = vm.StatusFlagTriggerItems.First(i => i.Flag == "HasLatLong");
        flag.BoundVoice = voiceId;
        Assert.True(flag.IsVoiceType);

        flag.DurationMs = 999;

        Assert.Equal(999, flag.Trigger.VoiceOverride!.DurationMs);
        Assert.True(flag.Trigger.VoiceOverride!.Mag is null, "untouched params stay null");
        // The flat trigger DurationMs is not the one the voice row edits (it is the
        // non-voice fallback); the override carries the whole-voice tuning.
        Assert.Equal(999, flag.DurationMs);
        Assert.Equal(999, vm.Config.StatusFlagTriggers!["HasLatLong"].VoiceOverride!.DurationMs);
    }
}