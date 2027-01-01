// epic t_20e2567c V0 — the NAMED VOICE data model + voice library + config "voices:"
// section. Contract tested here:
//   - MIGRATION (hard rule §0.1/§0.2): every seeded voice is a ONE-FOR-ONE snapshot of
//     the current source-built tuned voice. At the V0 primitive level this means the
//     seed Voice's resolved primitives are BYTE-FOR-BYTE identical to the authoritative
//     EffectTuning/EffectMap phases the engine runs (type/mag/dur/period/axis/dirX/dirY
//     per step). (V1's player card asserts the real-clock register/send/start stream.)
//   - The library covers every existing tuned voice: cargo scoop down/up, hardpoints
//     down/up, landing gear down/up, SRV deploy/retrieve, hyperspace sway (2-track),
//     cargo collect, and the FSD charge sweep seam.
//   - The hyperspace sway is a 2-TRACK voice (layered), the rest are 1-track sequences.
//   - The config "voices:" section serializes the library (single source of truth) and
//     is NON-DESTRUCTIVE: existing flat "effects:" defaults + recorded-defaults overlay
//     are untouched, and a persisted config missing "voices:" keeps the seeded library.
//   - The JSON deserializer is TOLERANT / FORWARD-COMPATIBLE: unknown fields are ignored,
//     absent optional step fields fall back to engine defaults, and it never throws.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;

namespace EdMoza.AvaloniaUI.Tests;

public class NamedVoiceModelTests
{
    // ---- the seed covers every existing tuned voice -----------------------

    [Fact]
    public void Library_Seeds_All_Existing_Tuned_Voices()
    {
        var lib = VoiceLibrary.Seed();
        var expected = new[]
        {
            VoiceLibrary.Ids.CargoScoopDown, VoiceLibrary.Ids.CargoScoopUp,
            VoiceLibrary.Ids.HardpointsDown, VoiceLibrary.Ids.HardpointsUp,
            VoiceLibrary.Ids.LandingGearDown, VoiceLibrary.Ids.LandingGearUp,
            VoiceLibrary.Ids.SrvDeploy, VoiceLibrary.Ids.SrvRetrieve,
            VoiceLibrary.Ids.HyperspaceSway, VoiceLibrary.Ids.CargoCollect,
            VoiceLibrary.Ids.FsdCharge, VoiceLibrary.Ids.GlideSway,
            VoiceLibrary.Ids.DockingConfirmed, VoiceLibrary.Ids.DockingRejected,
        };
        foreach (var id in expected)
            Assert.True(lib.ContainsKey(id), $"missing seed voice: {id}");
        Assert.Equal(expected.Length, lib.Count);
    }

    [Fact]
    public void Every_Seed_Voice_Has_Metadata_And_At_Least_One_Track()
    {
        foreach (var (id, voice) in VoiceLibrary.Seed())
        {
            Assert.False(string.IsNullOrWhiteSpace(voice.Name), id);
            Assert.False(string.IsNullOrWhiteSpace(voice.Block), id);
            Assert.NotNull(voice.Tracks);
            Assert.NotEmpty(voice.Tracks);
        }
    }

    // ---- MIGRATION: byte-for-byte primitive equivalence ------------------
    // Each seed voice, converted to ScoopPhases, must equal the source-built
    // authoritative recipe field-for-field (mag/dur/period/axis/dirX/dirY equivalently).

    [Fact]
    public void CargoScoopDown_Matches_SourceBuilt_Deploy()
        => AssertPhasesMatch(VoiceLibrary.Ids.CargoScoopDown, EffectTuning.ScoopDeployPhases());

    [Fact]
    public void CargoScoopUp_Matches_SourceBuilt_Retract()
        => AssertPhasesMatch(VoiceLibrary.Ids.CargoScoopUp, EffectTuning.ScoopRetractPhases());

    [Fact]
    public void HardpointsDown_Matches_SourceBuilt_Deploy()
        => AssertPhasesMatch(VoiceLibrary.Ids.HardpointsDown, EffectTuning.HardpointsDeployPhases());

    [Fact]
    public void HardpointsUp_Matches_SourceBuilt_Derived_Withdraw()
        => AssertPhasesMatch(VoiceLibrary.Ids.HardpointsUp,
            EffectTuning.ReverseInvert(EffectTuning.HardpointsDeployPhases()));

    [Fact]
    public void LandingGearDown_Matches_SourceBuilt_Deploy()
        => AssertPhasesMatch(VoiceLibrary.Ids.LandingGearDown, EffectTuning.GearDeployPhases());

    [Fact]
    public void LandingGearUp_Matches_SourceBuilt_Retract()
        => AssertPhasesMatch(VoiceLibrary.Ids.LandingGearUp, EffectTuning.GearRetractPhases());

    [Fact]
    public void CargoCollect_Matches_SourceBuilt_MaterialCollected()
        => AssertPhasesMatch(VoiceLibrary.Ids.CargoCollect, EffectTuning.MaterialCollectedPhases());

    [Fact]
    public void SrvDeploy_Matches_SourceBuilt_SingleEffect()
        => AssertSingleEffect(VoiceLibrary.Ids.SrvDeploy, "constant", 0.35, 200, "y");

    [Fact]
    public void SrvRetrieve_Matches_SourceBuilt_SingleEffect()
        => AssertSingleEffect(VoiceLibrary.Ids.SrvRetrieve, "constant", 0.35, 200, "y");

    [Fact]
    public void HyperspaceSway_Is_A_Two_Track_Layered_Voice()
    {
        var sway = VoiceLibrary.Seed()[VoiceLibrary.Ids.HyperspaceSway];
        Assert.Equal(2, sway.Tracks.Count);           // X at f + Y at 2f (the ∞)
        Assert.Single(sway.Tracks[0].Seq);            // one continuous step per track
        Assert.Single(sway.Tracks[1].Seq);
        // X: lateral inward corner (9000), axis x, phase 0 (slow axis carries no offset)
        Assert.Equal("x", sway.Tracks[0].Seq[0].Axis);
        Assert.Equal(ThrustVector.DirX_Left, sway.Tracks[0].Seq[0].DirX);
        Assert.Equal(0, sway.Tracks[0].Seq[0].Phase);
        // Y: fwd corner DirY_Forward (0), axis y, doubled (frequency 2x) -> shorter period
        Assert.Equal("y", sway.Tracks[1].Seq[0].Axis);
        Assert.Equal(ThrustVector.DirY_Forward, sway.Tracks[1].Seq[0].DirY);
        Assert.True(sway.Tracks[1].Seq[0].PeriodMs < sway.Tracks[0].Seq[0].PeriodMs,
            "doubled Y axis must run at 2x the X frequency (shorter period)");
    }

    [Fact]
    public void HyperspaceSway_Matches_Authoritative_Sway_Config_Values()
    {
        var cfg = EffectTuning.ResolveSpaceTurbulenceSway();
        var sway = VoiceLibrary.Seed()[VoiceLibrary.Ids.HyperspaceSway];
        var x = sway.Tracks[0].Seq[0];
        var y = sway.Tracks[1].Seq[0];
        Assert.Equal((double)cfg.MagnitudeFor("x"), x.Mag, 3);
        Assert.Equal(cfg.PeriodFor("x"), x.PeriodMs);
        Assert.Equal(cfg.PhaseFor("x"), x.Phase);
        Assert.Equal((double)cfg.MagnitudeFor("y"), y.Mag, 3);
        Assert.Equal(cfg.PeriodFor("y"), y.PeriodMs);
        Assert.Equal(cfg.PhaseFor("y"), y.Phase);
    }

    [Fact]
    public void FsdCharge_Is_Marked_As_Engine_Sweep_Seam()
    {
        var fsd = VoiceLibrary.Seed()[VoiceLibrary.Ids.FsdCharge];
        Assert.True(fsd.SweepSeam, "FSD charge is a live-frequency engine seam, not a fixed timeline");
        // Base feel carried for documentation/show==run: start period + charge magnitude.
        Assert.Equal(EffectTuning.FsdChargeMagnitude, fsd.Tracks[0].Seq[0].Mag, 3);
        Assert.Equal(EffectTuning.FsdChargePeriodMs, fsd.Tracks[0].Seq[0].PeriodMs);
    }

    // ---- composition model: sequence + pause -------------------------------

    [Fact]
    public void CargoCollect_Timeline_Includes_A_Pause_Step_And_Keeps_Order()
    {
        var collect = VoiceLibrary.Seed()[VoiceLibrary.Ids.CargoCollect];
        var phases = EffectTuning.MaterialCollectedPhases();
        Assert.Equal(phases.Count, collect.Tracks[0].Seq.Count);
        // phase 2 of the operator-approved gesture is the PAUSE (constant 0.0 / mag 0).
        Assert.Equal(0.0, phases[1].Magnitude, 3);
        var pauseStep = collect.Tracks[0].Seq[1];
        Assert.Equal("constant", pauseStep.Type);
        Assert.Equal(0.0, pauseStep.Mag, 3);
        Assert.Equal(phases[1].DurationMs, pauseStep.DurMs);
    }

    [Fact]
    public void CargoScoopDown_Has_Three_Sequenced_Phases_In_Authoritative_Order()
    {
        var down = VoiceLibrary.Seed()[VoiceLibrary.Ids.CargoScoopDown];
        var src = EffectTuning.ScoopDeployPhases();
        Assert.Equal(3, down.Tracks[0].Seq.Count);
        // phase ordering preserved: sharp pulse -> mechanical buzz -> closing thunk
        Assert.Equal(src[0].EffectType, down.Tracks[0].Seq[0].Type);
        Assert.Equal(src[2].EffectType, down.Tracks[0].Seq[2].Type);
        Assert.Equal(src[2].Magnitude, down.Tracks[0].Seq[2].Mag, 3);
    }

    // ---- model helpers: VoiceStep -> ScoopPhase round trip -----------------

    [Fact]
    public void VoiceStep_ToScoopPhase_RoundTrips_All_Primitive_Fields()
    {
        var step = new VoiceStep("triangle", 0.14, 2000, 150, "y", 0, ThrustVector.DirY_Backward);
        var phase = step.ToScoopPhase();
        Assert.Equal("triangle", phase.EffectType);
        Assert.Equal(0.14, phase.Magnitude, 3);
        Assert.Equal(2000, phase.DurationMs);
        Assert.Equal(150, phase.PeriodMs);
        Assert.Equal("y", phase.Axis);
        Assert.Equal(0, phase.DirectionX);
        Assert.Equal(ThrustVector.DirY_Backward, phase.DirectionY);
    }

    [Fact]
    public void VoiceStep_Defaults_Missing_Optional_Fields_To_Engine_Defaults()
    {
        // Tolerant deserializer fallback: a minimal step (type/mag/dur only) resolves
        // to the engine's conventional defaults for period/axis/directions.
        var step = new VoiceStep("square", 0.25, 40);
        Assert.Equal(WaveformPeriod.DefaultPeriodMs, step.PeriodMs);
        Assert.Equal("y", step.Axis);
        Assert.Equal(0, step.DirX);
        Assert.Equal(0, step.DirY);
        Assert.Equal(0, step.Phase);
    }

    // ---- config "voices:" section -----------------------------------------

    [Fact]
    public void Fresh_Config_Is_Seeded_With_The_Full_Voice_Library()
    {
        var cfg = new Config();
        Assert.NotNull(cfg.Voices);
        Assert.Equal(VoiceLibrary.Seed().Count, cfg.Voices.Count);
        foreach (var (id, voice) in VoiceLibrary.Seed())
            Assert.True(cfg.Voices.ContainsKey(id), $"config voices missing seed: {id}");
        // Seed voices carry meaningful display names (id keyed, human-named).
        Assert.Equal("Hyperspace Sway", cfg.Voices[VoiceLibrary.Ids.HyperspaceSway].Name);
    }

    [Fact]
    public void Voices_Serialize_Under_The_Voices_Json_Key()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            new Config(), new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        Assert.Contains("\"voices\"", json);
        Assert.Contains("\"cargo_scoop_down\"", json);
        Assert.Contains("\"hyperspace_sway\"", json);
        Assert.Contains("\"dir_x\"", json);
        Assert.Contains("\"dur_ms\"", json);
        Assert.Contains("\"period_ms\"", json);
    }

    [Fact]
    public void Voices_RoundTrip_Through_Config_Save_And_Load()
    {
        var cfg = new Config();
        var runtime = ConfigMapper.ToRuntime(cfg);
        Assert.NotNull(runtime);

        var json = System.Text.Json.JsonSerializer.Serialize(
            cfg, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        var loaded = Config.FromPersistedJson(json, out _);
        Assert.NotNull(loaded.Voices);
        Assert.Equal(cfg.Voices.Count, loaded.Voices.Count);
        foreach (var (id, voice) in cfg.Voices)
        {
            Assert.True(loaded.Voices.ContainsKey(id), id);
            Assert.Equal(voice.Name, loaded.Voices[id].Name);
            Assert.Equal(voice.Tracks.Count, loaded.Voices[id].Tracks.Count);
        }
    }

    [Fact]
    public void SweepSeam_Block_And_Direction_Corners_RoundTrip_Through_Config()
    {
        // V1 depends on the semantic signals surviving Save/Load: the FSD charge
        // voice must still be marked sweepSeam, its block strategy must persist, and
        // a step's direction corners (dir_x/dir_y) — e.g. cargo-collect thunk
        // dirY 18000 — must reach the wire configured as intended.
        var cfg = new Config();
        var json = System.Text.Json.JsonSerializer.Serialize(
            cfg, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        var loaded = Config.FromPersistedJson(json, out _);

        var fsd = loaded.Voices![VoiceLibrary.Ids.FsdCharge];
        Assert.True(fsd.SweepSeam, "sweepSeam must survive the config round-trip");
        Assert.Equal(VoiceLibrary.BlockAuto, fsd.Block);
        Assert.Equal("sine", fsd.Tracks[0].Seq[0].Type);

        // Cargo-collect phase 1 is the BACKWARD thunk (dirY 18000); it must persist.
        var collect = loaded.Voices[VoiceLibrary.Ids.CargoCollect];
        Assert.Equal(ThrustVector.DirY_Backward, collect.Tracks[0].Seq[0].DirY);
    }

    [Fact]
    public void Persisted_Config_Without_Voices_Key_Keeps_The_Seeded_Library()
    {
        // NON-DESTRUCTIVE / forward-compat: an older config with no "voices:" section
        // must NOT lose the library — it keeps the seed (stale-config poisoning rule).
        var json = """{ "masterGain": 1.0, "effects": [] }""";
        var cfg = Config.FromPersistedJson(json, out _);
        Assert.NotNull(cfg.Voices);
        Assert.Equal(VoiceLibrary.Seed().Count, cfg.Voices.Count);
        Assert.True(cfg.Voices.ContainsKey(VoiceLibrary.Ids.CargoScoopDown));
    }

    [Fact]
    public void NonDestructive_Existing_Flat_Effects_Untouched_When_Voices_Added()
    {
        // Adding "voices:" must never disturb the flat "effects:" catalog (defaults +
        // overrides). Round-tripping a config with voices leaves its effects rows intact.
        var cfg = new Config();
        var before = cfg.Effects.Select(e => e.Id).ToList();
        var json = System.Text.Json.JsonSerializer.Serialize(
            cfg, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        var loaded = Config.FromPersistedJson(json, out _);
        var after = loaded.Effects.Select(e => e.Id).ToList();
        Assert.Equal(before, after);
        // And the tuned feel rows are still the authoritative values.
        Assert.Contains("FSDCharge", after);
    }

    [Fact]
    public void Voice_Jwtolerates_Unknown_And_Missing_Fields_Without_Throwing()
    {
        // Forward-compat: a voices entry carrying an unknown extra field AND a step
        // missing optional fields must deserialize without throwing and preserve the
        // known fields. This guards future schema additions from breaking the loader.
        var json = """
        {
          "voices": {
            "custom_voice": {
              "name": "Custom",
              "block": "auto",
              "futureTuning": { "someNewKnob": 1 },
              "tracks": [
                { "seq": [ { "type": "square", "mag": 0.2, "dur_ms": 80, "futureField": 42 } ] }
              ]
            }
          }
        }
        """;
        var cfg = Config.FromPersistedJson(json, out _);
        Assert.True(cfg.Voices.ContainsKey("custom_voice"));
        var v = cfg.Voices["custom_voice"];
        Assert.Equal("Custom", v.Name);
        Assert.Equal("square", v.Tracks[0].Seq[0].Type);
        Assert.Equal(0.2, v.Tracks[0].Seq[0].Mag, 3);
        Assert.Equal(80, v.Tracks[0].Seq[0].DurMs);
        // Missing optionals fall back to tolerant defaults.
        Assert.Equal(WaveformPeriod.DefaultPeriodMs, v.Tracks[0].Seq[0].PeriodMs);
        Assert.Equal("y", v.Tracks[0].Seq[0].Axis);
    }

    // ---- helpers --------------------------------------------------------

    private static void AssertPhasesMatch(string voiceId,
        System.Collections.Generic.IReadOnlyList<ScoopPhase> source)
    {
        var voice = VoiceLibrary.Seed()[voiceId];
        Assert.NotNull(voice.Tracks);
        Assert.Single(voice.Tracks);                  // these are 1-track sequence voices
        var steps = voice.Tracks[0].Seq;
        Assert.Equal(source.Count, steps.Count);
        for (int i = 0; i < source.Count; i++)
        {
            var p = source[i];
            var s = steps[i];
            Assert.True(string.Equals(s.Type, p.EffectType, StringComparison.OrdinalIgnoreCase),
                $"[{voiceId}] step {i}: type {s.Type} != {p.EffectType}");
            Assert.Equal((double)p.Magnitude, s.Mag, 3);
            Assert.Equal(p.DurationMs, s.DurMs);
            Assert.Equal(p.PeriodMs, s.PeriodMs);
            Assert.True(string.Equals(s.Axis, p.Axis, StringComparison.OrdinalIgnoreCase),
                $"[{voiceId}] step {i}: axis");
            Assert.Equal(p.DirectionX, s.DirX);
            Assert.Equal(p.DirectionY, s.DirY);
        }
    }

    private static void AssertSingleEffect(string voiceId, string type, double mag,
        int durationMs, string axis)
    {
        var voice = VoiceLibrary.Seed()[voiceId];
        Assert.Single(voice.Tracks);
        Assert.Single(voice.Tracks[0].Seq);
        var s = voice.Tracks[0].Seq[0];
        Assert.Equal(type, s.Type, ignoreCase: true);
        Assert.Equal(mag, s.Mag, 3);
        Assert.Equal(durationMs, s.DurMs);
        Assert.Equal(axis, s.Axis, ignoreCase: true);
    }
}
