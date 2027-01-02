using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// Versioned schema for the persisted <c>config.json</c> + an UPGRADE CHAIN so a
    /// config carried forward across a version change (e.g. by the auto-update install,
    /// which by policy PRESERVES the operator's config) always loads safely into a newer
    /// build. A config whose <c>configSchemaVersion</c> is OLDER is stepped through every
    /// intermediate upgrade; missing keys are backfilled with their code defaults;
    /// renamed/removed fields are mapped/removed; an UNKNOWN or OLDER-THAN-SUPPORTED
    /// version (e.g. written by a future build) is refused: the loader falls back to
    /// fresh defaults and surfaces a WARNING — it never crashes.
    ///
    /// The migration is run by <see cref="Config.FromPersistedJson"/> (the single loader
    /// shared by app start, Import, LoadProfile, the Configure-view import, and the CLI
    /// read path), so "any source of config" goes through the same chain. The upgrade
    /// mutates a JsonNode copy of the raw file; every marker used by the legacy logic
    /// migrations (<c>ffbSource</c>, <c>memoryForces</c>, <c>recipeVersion</c>) survives
    /// intact. This is purely presentational/logical — it never touches the engine.
    /// </summary>
    public static class ConfigSchemaMigrator
    {
        /// <summary>Current config schema. Every config saved going forward is stamped with this.</summary>
        public const int CurrentSchemaVersion = 2;

        /// <summary>JSON key the schema version is stamped under (top-level).</summary>
        public const string VersionKey = "configSchemaVersion";

        /// <summary>Backfill value for logging.level (default became 'warn' — the quiet durable log).</summary>
        public const string DefaultLogLevel = "warn";

        /// <summary>Read the persisted schema version (0 when absent/unparseable — the pre-versioning default).</summary>
        public static int ReadVersion(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty(VersionKey, out var v) && v.TryGetInt32(out int n))
                    return n;
            }
            catch { /* malformed => treat as version 0 (upgrade from legacy) */ }
            return 0;
        }

        /// <summary>True when the config's version is one we can load (i.e. ≤ current).</summary>
        public static bool IsSupported(string json)
            => ReadVersion(json) <= CurrentSchemaVersion;

        /// <summary>True when the config predates (has no) schema versioning and needs upgrading.</summary>
        public static bool NeedsUpgrade(string json)
            => ReadVersion(json) < CurrentSchemaVersion;

        /// <summary>
        /// Upgrade the config JSON to the current schema, in chain steps. Returns the
        /// upgraded JSON (schema stamped). <paramref name="fromVersion"/> is the version
        /// the config arrived at (0 for an unversioned legacy config);
        /// <paramref name="migrated"/> is true when at least one upgrade step ran.
        /// A config already at the current version is returned unchanged. Never throws.
        /// </summary>
        public static string Upgrade(string json, out int fromVersion, out bool migrated)
        {
            migrated = false;
            fromVersion = ReadVersion(json);

            JsonObject? obj;
            try { obj = JsonNode.Parse(json) as JsonObject; }
            catch { obj = null; }
            if (obj is null) return json;                 // not JSON — left as-is for the deserializer to (safely) default

            // Chain the upgrade steps against a working copy so `fromVersion` keeps
            // reporting the version the config ARRIVED at (the caller's contract).
            int v = fromVersion;
            if (v < 1)
            {
                UpgradeLegacyToV1(obj, ref migrated);
                v = 1;
            }
            if (v < 2)
            {
                UpgradeV1ToV2(obj, ref migrated);
                v = 2;
            }
            if (!obj.ContainsKey(VersionKey))
            {
                obj[VersionKey] = CurrentSchemaVersion;
                migrated = true;
            }
            else if (TryReadIntVersion(obj, out int declared) && declared < CurrentSchemaVersion)
            {
                obj[VersionKey] = CurrentSchemaVersion;
                migrated = true;
            }
            // An unparseable/hand-edited version ("1", null, 1.5) is left EXACTLY as it is:
            // this method is called unguarded by the single loader (Config.FromPersistedJson)
            // and its contract is "Never throws" — the base build returned such JSON unchanged.
            // Future version steps would be appended here (2->3, 3->4, ...) as
            // separate methods, keeping the chain additive and per-step testable.

            return obj.ToJsonString();
        }

        /// <summary>
        /// Read the schema version from the in-memory object. False when the key is absent
        /// or holds a non-integer value (string / null / fractional) — such a value is never
        /// rewritten and never thrown on, so a hand-edited config cannot crash the loader.
        /// </summary>
        private static bool TryReadIntVersion(JsonObject obj, out int version)
        {
            version = 0;
            if (!obj.TryGetPropertyValue(VersionKey, out var node) || node is not JsonValue value)
                return false;
            try
            {
                if (value.TryGetValue(out int n))
                {
                    version = n;
                    return true;
                }
            }
            catch { /* "1" / 1.5 / null => unparseable, left untouched */ }
            return false;
        }

        /// <summary>
        /// Step 1→2 (2027-01-01, operator directive):
        ///  * <c>weapons.enabled</c> becomes TRUE — weapon haptics are part of the product
        ///    now, not an opt-in experiment, so a carried-forward config stops silently
        ///    shipping them off. A missing tap log is survivable, so this is safe on a
        ///    machine that never installed the tap.
        ///  * the two docking-request outcome cues are BOUND when the config has no
        ///    binding for them: DockingGranted → the single "confirmed" buzz,
        ///    DockingDenied → the double buzz. An explicit operator binding is kept.
        ///  * the VOICES those bindings name are seeded into the carrier's own
        ///    <c>voices</c> object when it is missing them. A real v1.1.0 config
        ///    persists the whole (then 12-entry) library, and deserialization REPLACES
        ///    Config.Voices with that dict — so binding without seeding would ship a
        ///    binding that points at nothing: PlayVoice refuses an unknown id
        ///    (DroppedNoEffect++), the bound branch returns before the flat recipe, and
        ///    the docking answer is SILENT. Additive only: an existing entry wins.
        /// Any other binding the operator set is untouched.
        /// </summary>
        private static void UpgradeV1ToV2(JsonObject obj, ref bool migrated)
        {
            if (obj["weapons"] is JsonObject weapons)
            {
                weapons["enabled"] = true;
                migrated = true;
            }

            // Seed the voices FIRST so the binding added below always resolves inside the
            // same config (acceptance: "both voices exist in that same config").
            if (obj["voices"] is JsonObject voices)
            {
                if (SeedVoice(voices, EdMoza.Harness.Engine.VoiceLibrary.Ids.DockingConfirmed)) migrated = true;
                if (SeedVoice(voices, EdMoza.Harness.Engine.VoiceLibrary.Ids.DockingRejected)) migrated = true;
            }

            if (obj["voiceBindings"] is JsonObject bindings)
            {
                bool added = false;
                void Bind(string eventId, string voiceId)
                {
                    if (bindings.ContainsKey(eventId)) return;   // operator's choice wins
                    bindings[eventId] = voiceId;
                    added = true;
                }
                Bind("DockingGranted", EdMoza.Harness.Engine.VoiceLibrary.Ids.DockingConfirmed);
                Bind("DockingDenied", EdMoza.Harness.Engine.VoiceLibrary.Ids.DockingRejected);
                if (added) migrated = true;
            }
        }

        /// <summary>
        /// Add <paramref name="id"/> from the authoritative seed library into the persisted
        /// <c>voices</c> object when it is absent. Never overwrites: an existing entry (any
        /// casing — the engine's voice library is OrdinalIgnoreCase) is the operator's and
        /// wins. Returns true when a voice was added.
        /// </summary>
        private static bool SeedVoice(JsonObject voices, string id)
        {
            foreach (var existing in voices)
                if (string.Equals(existing.Key, id, StringComparison.OrdinalIgnoreCase))
                    return false;

            if (!EdMoza.Harness.Engine.VoiceLibrary.Seed().TryGetValue(id, out var voice))
                return false;                              // never invent a voice we do not ship
            voices[id] = JsonSerializer.SerializeToNode(voice);
            return true;
        }

        /// <summary>
        /// Step 0→1 (the pre-versioning legacy config). Covers the known historical
        /// drifts captured as test fixtures:
        ///  * logging.level default changed 'info'/'quiet' → 'warn' — a config that did
        ///    NOT persist an explicit level gets the new default (an explicit user value
        ///    is honoured and left alone).
        ///  * statusPollHz: a short-lived polling field that was ADDED then REMOVED —
        ///    it is dropped so a carried config cannot hang a dead key.
        ///  * voices / voiceBindings structure: if either ever persisted in a non-object
        ///    (array/legacy) shape, it is dropped so the deserializer re-seeds the
        ///    authoritative voice library / empty bindings from code defaults.
        /// Unknown extra keys are left untouched (the deserializer ignores them).
        /// </summary>
        private static void UpgradeLegacyToV1(JsonObject obj, ref bool migrated)
        {
            if (obj["logging"] is JsonObject logging)
                BackfillLogLevel(logging, ref migrated);
            else if (obj.ContainsKey("logging"))
            {
                // A logging section in a legacy (non-object) shape is dropped so the
                // deserializer falls back to the full default logging config.
                obj.Remove("logging");
                migrated = true;
            }

            if (obj.Remove("statusPollHz")) migrated = true;

            if (obj["voices"] is not JsonObject)
            {
                obj.Remove("voices");                    // non-object/legacy → reseed from VoiceLibrary
                migrated = true;
            }
            if (obj["voiceBindings"] is not JsonObject)
            {
                obj.Remove("voiceBindings");             // non-object/legacy → reseed from code defaults
                migrated = true;
            }
        }

        private static void BackfillLogLevel(JsonObject logging, ref bool migrated)
        {
            if (logging["level"] is null)
            {
                logging["level"] = DefaultLogLevel;
                migrated = true;
                return;
            }
            var level = logging["level"] is JsonValue lv ? lv.GetValue<string>() : null;
            if (string.IsNullOrWhiteSpace(level))
            {
                logging["level"] = DefaultLogLevel;
                migrated = true;
            }
        }
    }
}