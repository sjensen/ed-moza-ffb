using System.Text.Json.Serialization;

namespace EdMoza.Harness.Weapons;

/// <summary>
/// W10 (t_79621b29): the harness CLI's read-side of the bridge's <c>weapons:</c>
/// config section — the SAME config.json the GUI reads, so one file drives both
/// the AvaloniaUI bridge and the CLI bridge. It mirrors EdMoza.AvaloniaUI's
/// WeaponsConfig shape exactly, INCLUDING the <c>enabled</c> default (the harness
/// cannot reference the AvaloniaUI project without a dependency cycle, so this is
/// its deserializer for the shared file — not a second config system). Keep the two
/// records in lock-step: a section that omits <c>enabled</c> must read the same way
/// in both bridges (pinned by Weapons_Enabled_Default_Agrees_Between_The_Gui_And_The_Harness_View).
/// ON by default (operator directive 2027-01-01: weapons are part of the product,
/// not an opt-in experiment); an ABSENT section is still the silent today-default
/// (BridgeConfigFile.Load returns null), and a missing tap log is survivable — the
/// bridge logs one line and waits.
/// Blank override paths fall back to the repo's resolution conventions (tap log:
/// %LOCALAPPDATA%\EDMozaTap\tap.log; journal dir: Saved Games\Frontier
/// Developments\Elite Dangerous, honouring the EDMOZA_TAP_LOG / EDMOZA_JOURNAL_DIR
/// environment overrides); <c>cueMap</c> defaults to the same shipped map the
/// offline CLI gates on.
/// </summary>
public sealed record WeaponsConfig(
    [property: JsonPropertyName("enabled")] bool Enabled = true,
    [property: JsonPropertyName("tapLog")] string TapLog = "",
    [property: JsonPropertyName("journalDir")] string JournalDir = "",
    [property: JsonPropertyName("cueMap")] string CueMap = "data/cue-map-20261219.json",
    [property: JsonPropertyName("voicesFile")] string VoicesFile = "data/weapons-voices.json");
