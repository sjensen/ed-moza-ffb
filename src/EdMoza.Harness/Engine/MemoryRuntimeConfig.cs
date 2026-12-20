// M3-MEM-WIRE: the runtime "how to read" surface for the memory-motion telemetry
// path — the dual of MemoryForceConfig ("how to feel"). Binds the process to read,
// the offset source/version (staleness authority), the sample rate, and the
// independent enable kill-switch (PRD §4b #1). This is what the UI toggle drives.

namespace EdMoza.Harness.Engine;

/// <summary>
/// The read/telemetry surface of the memory path. Enabled is the independent
/// kill-switch that keeps the memory path separately disposable from the
/// journal/event path; GameVersion feeds the offset-staleness check so a moved
/// game reads as no-signal rather than garbage (PRD §8). SurvivorBases carries an
/// explicit narrowed survivor set (the memscan narrowing feed, --bases / config
/// field) so a later pass tracks ONLY those bases instead of re-walking memory
/// (t_eb9164be); empty means scan the attached view like a fresh pass.
/// </summary>
public sealed record MemoryRuntimeConfig(
    bool Enabled,        // independent kill-switch (PRD §4b #1)
    string ProcessName,  // e.g. "EliteDangerous64"
    string Source,       // offset source format: "wagnard-xml" | "motion-json"
    string GameVersion,  // live game build; empty/!= catalog => stale => no-signal
    int SampleHz,        // per-tick read rate (validated 1..200)
    MemoryForceConfig Force,
    IReadOnlyList<long>? SurvivorBases = null,   // narrowed set to track (t_eb9164be feed)
    // t_37863d97: the ATMOSPHERE / GLIDE AIR-RESISTANCE channel. Null = channel
    // OFF (backward compatible with all existing callers/tests); a non-null config
    // (its Enabled flag also gates) arms the speed-driven air-resistance haptic.
    AtmosphereForceConfig? Atmosphere = null,
    // t_c58e1c60: the MOZA FFB TRANSLATION LAYER. Null = layer OFF (backward
    // compatible with all existing callers/tests); a non-null config (its Enabled
    // flag also gates) arms the multi-axis Surge/Sway/Heave -> MOZA SDK-effects
    // mapping (Surge = constant G-pull, Sway/Heave = gated sine texture), superseding
    // the single-channel Surge->damper PROTO placeholder that MemoryForceConfig owns.
    MotionTranslationConfig? Translation = null,
    // t_a5017a23: the GLIDE SWAY channel. Null = channel OFF (backward compatible
    // with all existing callers/tests); a non-null config (its Enabled flag also
    // gates) arms the low-frequency directional sway felt during the glide descent,
    // gated by the authoritative GlideMode Status flag.
    GlideSwayConfig? GlideSway = null,
    // t_360thrust: the SWAY FIGURE-8 TEXTURE. Null = channel OFF (backward compatible);
    // a non-null config (its Enabled flag also gates) arms the gentle slow Lissajous
    // "sideways-8" swell layered on the lateral (X) sway magnitude of the thrust voice.
    SwayFigure8Config? SwayFigure8 = null,
    // t_6bd03ec5 / W13-DEV: VERSION-MATCHED OFFSETS AT STARTUP (operator mandate —
    // "whenever started check the ED ver and look for a matching offset"). Both fields
    // defaulted so every existing caller/test still compiles unchanged.
    // AutoUpdateOffsets=true arms the bounded background fetch (one attempt per
    // version per session, verified-before-adopt) when no local table matches the
    // live game version; false = mismatch only logs, never fetched.
    bool AutoUpdateOffsets = true,
    // The pinned upstream URL for the fetch (null/empty = use the fetcher's own
    // PinnedSourceUrl). The AVAILABILITY of a matching table — not this string —
    // decides whether anything is fetched.
    string? OffsetsSource = null)
{
    /// <summary>Memory path off (kill-switch tripped or never enabled).</summary>
    public static MemoryRuntimeConfig Off() =>
        new(false, "", "", "", 0, MemoryForceConfig.Off());
}