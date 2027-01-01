using System;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Models;

namespace EdMoza.Harness.Engine;

/// <summary>
/// epic t_20e2567c — the NAMED VOICE LIBRARY seed (V0).
///
/// One-for-one snapshots of EVERY existing source-built tuned voice. Each entry
/// is DERIVED from the same authoritative resolve method the engine runs
/// (<see cref="EffectTuning"/> phases, the sway config, and the EffectMap SRV
/// single-effect recipes) rather than re-typed literals, so a seed can never
/// drift from what the engine actually fires — byte-for-byte equivalence is
/// guaranteed by construction (§0.2 / §3.6 of the epic design). The migration
/// test then locks it in (V0 asserts the PRIMITIVE/phase level; V1's player card
/// asserts the real-clock register/send/start stream).
///
/// NON-DESTRUCTIVE: this library only READS the source-built voices; it never
/// writes the flat EffectSpec defaults or the recorded-defaults overlay. Existing
/// tuned behavior is untouched (HARD RULE §0.1). An overlay-recorded phase list
/// (ffb-save --seq) or sway (ffb-save --sway) flows through automatically because
/// these snapshots call the SAME overlay-aware resolvers the engine uses.
/// </summary>
public static class VoiceLibrary
{
    public const string BlockAuto = "auto";

    /// <summary>Canonical voice ids — the keys under the config "voices:" section.</summary>
    public static class Ids
    {
        public const string CargoScoopDown = "cargo_scoop_down";
        public const string CargoScoopUp = "cargo_scoop_up";
        public const string HardpointsDown = "hardpoints_down";
        public const string HardpointsUp = "hardpoints_up";
        public const string LandingGearDown = "landing_gear_down";
        public const string LandingGearUp = "landing_gear_up";
        public const string SrvDeploy = "srv_deploy";
        public const string SrvRetrieve = "srv_retrieve";
        public const string HyperspaceSway = "hyperspace_sway";
        public const string CargoCollect = "cargo_collect";
        public const string FsdCharge = "fsd_charge";
        public const string GlideSway = "glide_sway";   // t_8170d4b5: JetConeBoost / config bind target

        // Docking-request outcome cues (operator request 2027-01-01): the station's
        // answer to a docking request gets its own voice — one warm buzz for a grant,
        // a double buzz for a refusal.
        public const string DockingConfirmed = "docking_confirmed";
        public const string DockingRejected = "docking_rejected";
    }

    /// <summary>
    /// Build the full seed library: every existing tuned voice, derived 1:1 from
    /// the source-built authoritative recipes. Keys are the canonical voice ids.
    /// </summary>
    public static IReadOnlyDictionary<string, Voice> Seed()
    {
        var map = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase);

        // Cargo scoop deploy (3 phases) / retract (2 phases) — EffectTuning timeline.
        Add(map, Ids.CargoScoopDown, "Cargo Scoop Down", EffectTuning.ScoopDeployPhases());
        Add(map, Ids.CargoScoopUp, "Cargo Scoop Up", EffectTuning.ScoopRetractPhases());

        // Hardpoints deploy (5 phases) + retract derived via reverse+invert
        // (the same withdraw rule the engine uses for the compiled default).
        var hardpointsDeploy = EffectTuning.HardpointsDeployPhases();
        Add(map, Ids.HardpointsDown, "Hardpoints Down", hardpointsDeploy);
        Add(map, Ids.HardpointsUp, "Hardpoints Up", EffectTuning.ReverseInvert(hardpointsDeploy));

        // Landing gear deploy/retract — a dedicated pair, both forward (no flip).
        Add(map, Ids.LandingGearDown, "Landing Gear Down", EffectTuning.GearDeployPhases());
        Add(map, Ids.LandingGearUp, "Landing Gear Up", EffectTuning.GearRetractPhases());

        // SRV deploy/retrieve — single-effect constant 0.35/200/y (EffectMap recipe).
        // Revert t_f37994a6: the multi-phase bay gesture does not sync to the real
        // SRV deploy/retract animation, so these voices are flat single steps again.
        map[Ids.SrvDeploy] = FromEffect("SRV Deploy", "constant", 0.35, 200, "y");
        map[Ids.SrvRetrieve] = FromEffect("SRV Retrieve", "constant", 0.35, 200, "y");

        // Cargo collect — the 4-phase MaterialCollected gesture (one block).
        Add(map, Ids.CargoCollect, "Cargo Collect", EffectTuning.MaterialCollectedPhases());

        // Hyperspace sway — the 2-TRACK infinity (Lissajous) voice: X at f,
        // Y at 2f, derived from the authoritative sway config so overlay-retunes
        // (ffb-save --sway) flow through exactly as the engine plays them.
        map[Ids.HyperspaceSway] = SwayVoice();

        // FSD charge — ENGINE-SIDE SWEEP SEAM (§3.6 / §5.4): a live-frequency
        // build, not a fixed primitive list. Seed carries only the BASE feel
        // (start period) for documentation/show==run; marked sweepSeam so the
        // V1 player delegates to the engine's acceleration seam.
        map[Ids.FsdCharge] = new Voice(
            "FSD Charge Sweep", BlockAuto,
            new[] { new VoiceTrack(new[] { new VoiceStep("sine", EffectTuning.FsdChargeMagnitude,
                0, EffectTuning.FsdChargePeriodMs, EffectTuning.FsdChargeAxis) }) },
            SweepSeam: true);

        // Glide sway (t_8170d4b5) — the 2-track infinity figure-8 as a FINITE burst
        // (the JetConeBoost bind: a fixed 15s hold that AUTO-RELEASES — never a held
        // continuous block, since a one-shot journal event has no OFF partner). Derived
        // from the SAME ResolveGlideSway recipe the flag-seam glide uses, so taming the
        // glide (t_8170d4b5) tames this voice too — one feel unit for both paths.
        map[Ids.GlideSway] = GlideSwayBurstVoice();

        // --- Docking request outcomes -------------------------------------------
        // GRANTED = the "good buzz": one clean, warm sine pulse. Centered on Y so it
        // reads as a confirmation in the stick, not a shove. 0.10 / 280 ms at ~18 Hz is
        // short enough to sit under the docking-approach workload and long enough to
        // register without looking.
        map[Ids.DockingConfirmed] = FromEffect("Docking Confirmed", "sine", 0.10, 280, "y", 55);

        // DENIED = the "double buzz": two identical square pulses with a real gap
        // between them, so the refusal is distinguishable from the single confirmation
        // buzz by rhythm alone (not by magnitude — the operator hears a pattern).
        map[Ids.DockingRejected] = new Voice(
            "Docking Rejected", BlockAuto,
            new[]
            {
                new VoiceTrack(new[]
                {
                    new VoiceStep("square", 0.10, 140, 70, "y"),
                    new VoiceStep("constant", 0.0, 90, 70, "y"),   // pause between the two buzzes
                    new VoiceStep("square", 0.10, 140, 70, "y"),
                }),
            });

        return map;
    }

    private static void Add(Dictionary<string, Voice> map, string id, string name,
        System.Collections.Generic.IReadOnlyList<ScoopPhase> phases)
    {
        var steps = phases
            .Select(p => new VoiceStep(p.EffectType, p.Magnitude, p.DurationMs, p.PeriodMs, p.Axis,
                p.DirectionX, p.DirectionY, p.Phase))
            .ToList();
        map[id] = new Voice(name, BlockAuto, new[] { new VoiceTrack(steps) });
    }

    private static Voice FromEffect(string name, string type, double mag,
        int durationMs, string axis, int periodMs = WaveformPeriod.DefaultPeriodMs)
        => new(name, BlockAuto, new[] { new VoiceTrack(new[] { new VoiceStep(type, mag, durationMs,
            periodMs, axis) }) });

    /// <summary>
    /// The hyperspace-tunnel sway as a named TWO-TRACK voice, each track ONE
    /// continuous sine primitive: X at frequency f (DirX 9000 lateral inward),
    /// Y at 2f (DirY 0 fwd), traced together as the sideways-8. Values come from
    /// <see cref="EffectTuning.ResolveSpaceTurbulenceSway"/> — the SAME config the
    /// engine's SpaceTurbulenceVoice uses — so an overlay-recorded sway matches 1:1.
    /// </summary>
    private static Voice SwayVoice()
    {
        var cfg = EffectTuning.ResolveSpaceTurbulenceSway();
        var x = new VoiceStep("sine", cfg.MagnitudeFor("x"), 0, cfg.PeriodFor("x"), "x",
            ThrustVector.DirX_Left, 0, cfg.PhaseFor("x"));
        var y = new VoiceStep("sine", cfg.MagnitudeFor("y"), 0, cfg.PeriodFor("y"), "y",
            0, ThrustVector.DirY_Forward, cfg.PhaseFor("y"));
        return new Voice("Hyperspace Sway", BlockAuto,
            new[] { new VoiceTrack(new[] { x }), new VoiceTrack(new[] { y }) });
    }

    /// <summary>
    /// t_8170d4b5: the GLIDE sway as a named TWO-TRACK FINITE burst — X at f (DirX left),
    /// Y at 2f (DirY fwd), traced together as the sideways-8, each track ONE 15s sine
    /// step (see <see cref="EffectTuning.ResolveGlideSway"/>). Finite (not duration-0)
    /// so the voice AUTO-RELEASES after 15s — a one-shot JetConeBoost bind must never
    /// hold a continuous block (stuck-force guard, V4). Shares the SAME resolved config
    /// as the flag-seam glide, so the t_8170d4b5 taming flows through on both paths.
    /// </summary>
    private static Voice GlideSwayBurstVoice()
    {
        var cfg = EffectTuning.ResolveGlideSway();
        var x = new VoiceStep("sine", cfg.MagnitudeFor("x"), 15000, cfg.PeriodFor("x"), "x",
            ThrustVector.DirX_Left, 0, cfg.PhaseFor("x"));
        var y = new VoiceStep("sine", cfg.MagnitudeFor("y"), 15000, cfg.PeriodFor("y"), "y",
            0, ThrustVector.DirY_Forward, cfg.PhaseFor("y"));
        return new Voice("Glide Sway", BlockAuto,
            new[] { new VoiceTrack(new[] { x }), new VoiceTrack(new[] { y }) });
    }
}
