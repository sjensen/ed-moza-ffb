using System.Text.Json.Serialization;

namespace EdMoza.Harness.Weapons;

/// <summary>
/// W10 (t_79621b29): the harness CLI's read-side of the bridge's <c>weapons:</c>
/// config section — the SAME config.json the GUI reads, so one file drives both
/// the AvaloniaUI bridge and the CLI bridge. Mirrors EdMoza.AvaloniaUI's
/// WeaponsConfig shape exactly (the harness cannot reference the AvaloniaUI
/// project without a dependency cycle, so this is its deserializer for the
/// shared file — not a second config system).
/// OFF by default: an absent section or <c>enabled:false</c> means the bridge
/// behaves exactly as it does today — no threads, no file handles, no log noise.
/// Blank override paths fall back to the repo's resolution conventions (tap log:
/// %LOCALAPPDATA%\EDMozaTap\tap.log; journal dir: Saved Games\Frontier
/// Developments\Elite Dangerous, honouring the EDMOZA_TAP_LOG / EDMOZA_JOURNAL_DIR
/// environment overrides); <c>cueMap</c> defaults to the same shipped map the
/// offline CLI gates on.
/// </summary>
public sealed record WeaponsConfig(
    [property: JsonPropertyName("enabled")] bool Enabled = false,
    [property: JsonPropertyName("tapLog")] string TapLog = "",
    [property: JsonPropertyName("journalDir")] string JournalDir = "",
    [property: JsonPropertyName("cueMap")] string CueMap = "data/cue-map-20261219.json",
    [property: JsonPropertyName("voicesFile")] string VoicesFile = "data/weapons-voices.json",
    // t_e279e9ee: mirrors the GUI's weapons section — R2.1 §1's local attribution radius
    // (default 30 m, configurable). Nonsense values fall back to 30 in the runtime.
    [property: JsonPropertyName("localRadiusM")] float LocalRadiusM = 30f);
