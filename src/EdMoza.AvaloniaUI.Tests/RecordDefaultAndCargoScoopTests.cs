// t_84d726f1 / ffb-save / operator 2026-10-16:
//  (b) record-as-default: a tuned voice recorded via EffectTuning.RecordDefault
//      becomes the effective default on the next load (shown == run == recorded).
//  (c) cargo scoop deploy/retract = a HYDRAULIC RAMP profile (not the old flat
//      150ms square). Deploy = progressive ramp toward 0.35 over ~500ms on Y;
//      retract = gentler ramp toward 0.25 over ~600ms on Y. Tunable via the
//      EffectTuning consts / overlay.

using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Mapping;
using EdMoza.Harness.Models;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class RecordDefaultAndCargoScoopTests : IDisposable
{
    private readonly string _dir;

    public RecordDefaultAndCargoScoopTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "edmoza-recorddefault-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        EffectTuning.ClearRecordedDefaults();
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ---- (b) record-as-default -------------------------------------------

    [Fact]
    public void FfbSave_RecordedVoice_Becomes_The_Effective_Default_On_Next_Load()
    {
        var tmppath = Path.Combine(_dir, "recorded-defaults.json");
        // The operator tunes FSDCharge live and records it as the new default.
        Assert.True(EffectTuning.RecordDefault("FSDCharge", "sine", 0.22, 0, "both", frequencyHz: 35));
        EffectTuning.Overlay.Save(tmppath);

        // "Next engine start": a fresh process reads the persisted overlay.
        EffectTuning.ClearRecordedDefaults();
        EffectTuning.Overlay.LoadFrom(tmppath);

        // SHOWN == recorded: a fresh default catalog row carries the recorded voice.
        var defaults = Config.DefaultEffects();
        Assert.Equal(0.22, ById(defaults, "FSDCharge").Mag, 3);

        // RUN == recorded: mapping the config to the runtime effect sets the
        // recorded voice, not the compiled 0.13.
        var cfg = new Config();
        var runtime = ConfigMapper.ToRuntime(cfg);
        var spec = Find(runtime.Effects!, "FSDCharge");
        Assert.NotNull(spec);
        Assert.Equal(0.22, spec!.Magnitude, 3);
        Assert.Equal("sine", spec.EffectType);
        // frequency 35Hz -> ~28ms period rides the wire.
        Assert.Equal(29, spec.PeriodMs);   // 1000/35 = 28.57 -> rounds to 29
    }

    [Fact]
    public void RecordedDefault_Survives_Persisted_Config_Load_And_Shown_Reconciles()
    {
        var tmppath = Path.Combine(_dir, "overlay2.json");
        EffectTuning.RecordDefault("FsdCooldown", "sine", 0.12, 0, "y", frequencyHz: 40);
        EffectTuning.Overlay.Save(tmppath);
        EffectTuning.ClearRecordedDefaults();
        EffectTuning.Overlay.LoadFrom(tmppath);

        // A persisted config that still carries the OLD value (0.35) must not win
        // once a recorded default exists — the recorded default is authoritative.
        var stale = Config.FromPersistedJson("""
            { "effects": [
                { "id": "FsdCooldown", "enabled": true, "type": 3, "mag": 0.35, "durationMs": 0, "axis": 0, "direction": [0,0], "envelope": { "attackLevel": 0, "fadeLevel": 0, "attackMs": 0, "fadeMs": 0 } }
            ] }
            """, out _);
        Assert.Equal(0.12, Row(stale, "FsdCooldown")!.Mag, 3);
    }

    // ---- (a) ffb-save persists direction ---------------------------------

    [Fact]
    public void FfbSave_With_Dir_Persists_Direction_And_Survives_Reload()
    {
        // t_360dir: `ffb-save --voice CargoScoopRetract ... --dir 0,18000` must write
        // the direction into the overlay JSON so the NEXT engine start carries it.
        var tmppath = Path.Combine(_dir, "dir-overlay.json");
        Assert.True(EffectTuning.RecordDefault("CargoScoopRetract", "ramp", 0.7, 600, "y",
            frequencyHz: 0, directionX: 0, directionY: 18000));
        EffectTuning.Overlay.Save(tmppath);

        EffectTuning.ClearRecordedDefaults();
        EffectTuning.Overlay.LoadFrom(tmppath);

        Assert.True(EffectTuning.Overlay.TryGet("CargoScoopRetract", out var voice));
        Assert.Equal(18000, voice.DirectionY);
        Assert.Equal(0, voice.DirectionX);
        Assert.Equal(0.7, voice.Mag, 3);
        Assert.Equal(600, voice.DurationMs);

        // AND the SOT spec resolves it to a wire-carrying direction.
        var retract = EffectTuning.ScoopRetractSpec();
        Assert.Equal(18000, retract.DirectionY);
    }

    [Fact]
    public void FfbSave_No_Dir_Keeps_Direction_Zero_Default()
    {
        // A record without --dir persists 0/0 (no direction) — same as the pre-360
        // wire behavior; the effect's own authoritative direction still wins at spec
        // build time.
        var tmppath = Path.Combine(_dir, "nodir-overlay.json");
        EffectTuning.RecordDefault("CargoScoopDeploy", "ramp", 0.7, 500, "y");
        EffectTuning.Overlay.Save(tmppath);
        EffectTuning.ClearRecordedDefaults();
        EffectTuning.Overlay.LoadFrom(tmppath);

        Assert.True(EffectTuning.Overlay.TryGet("CargoScoopDeploy", out var voice));
        Assert.Equal(0, voice.DirectionX);
        Assert.Equal(0, voice.DirectionY);
    }

    // ---- (c) cargo-scoop multi-phase timeline (t_scoopseq, operator-approved) --

    [Fact]
    public void CargoScoop_Deploy_Is_The_Approved_3_Phase_Timeline()
    {
        var deploy = EffectTuning.ScoopDeploySpec();
        var phases = EffectTuning.ScoopDeployPhases();
        Assert.Equal(3, phases.Count);
        Assert.Equal("square", phases[0].EffectType);
        Assert.Equal(0.30, phases[0].Magnitude, 3);
        Assert.Equal(70, phases[0].DurationMs);
        Assert.Equal("triangle", phases[1].EffectType);
        Assert.Equal(0.14, phases[1].Magnitude, 3);
        Assert.Equal(2000, phases[1].DurationMs);
        Assert.Equal(150, phases[1].PeriodMs);
        Assert.Equal("square", phases[2].EffectType);
        Assert.Equal(0.65, phases[2].Magnitude, 3);
        Assert.Equal(50, phases[2].DurationMs);
        // Base fields mirror phase 1; the spec itself carries the timeline.
        Assert.Equal(3, deploy.Phases!.Count);
        Assert.Equal(0, deploy.DirectionY);   // FORWARD
    }

    [Fact]
    public void CargoScoop_Retract_Is_The_Approved_2_Phase_Timeline_No_Thunk()
    {
        var retract = EffectTuning.ScoopRetractSpec();
        var phases = EffectTuning.ScoopRetractPhases();
        Assert.Equal(2, phases.Count);                 // NO thunk on retract
        Assert.Equal("square", phases[0].EffectType);
        Assert.Equal(0.30, phases[0].Magnitude, 3);
        Assert.Equal(70, phases[0].DurationMs);
        Assert.Equal("triangle", phases[1].EffectType);
        Assert.Equal(0.14, phases[1].Magnitude, 3);
        Assert.Equal(2000, phases[1].DurationMs);
        Assert.Equal(150, phases[1].PeriodMs);
        Assert.Equal(2, retract.Phases!.Count);
        Assert.Equal(18000, retract.DirectionY);       // BACKWARD
    }

    [Fact]
    public void CargoScoop_Flag9_Deploy_And_Retract_Carry_The_Timelines_With_Direction()
    {
        var deploy = EffectMap.ForFlag(9, on: true);
        var retract = EffectMap.ForFlag(9, on: false);
        Assert.NotNull(deploy);
        Assert.NotNull(retract);
        Assert.Equal(3, deploy!.Phases!.Count);
        Assert.Equal(0, deploy.DirectionY);            // deploy forward
        Assert.Equal(150, deploy.Phases[1].PeriodMs);  // the triangle buzz period
        Assert.Equal(2, retract!.Phases!.Count);
        Assert.Equal(18000, retract.DirectionY);       // retract backward
    }

    // ---- helpers --------------------------------------------------------

    private static Effect ById(System.Collections.ObjectModel.ObservableCollection<Effect> list, string id)
    {
        foreach (var e in list)
            if (string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) return e;
        throw new KeyNotFoundException(id);
    }

    private static Effect? Row(Config cfg, string id)
    {
        foreach (var e in cfg.Effects)
            if (string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) return e;
        return null;
    }

    private static EffectSpec? Find(IReadOnlyList<EffectSpec> specs, string id)
    {
        foreach (var s in specs)
            if (string.Equals(s.Name, id, StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }
}