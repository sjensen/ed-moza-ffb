// RELEASE v1.0 test-gap closures (judge gap analysis t_76e94dde → t_696fca00):
//   G5) MainViewModel.SaveDiagnostics (writes diagnostics.json) was untested, and
//       ExportTo's write-FAILURE catch path was untested (success was covered).
//   G6) ConfigMapper.ToMemory's force-config clamping/defaults were untested —
//       TelemetryProductionTests exercised enabled/disabled routing only.
//       Out-of-range force fields must clamp to bounds; blank channel/axis must
//       fall back to "Surge"/"both".
using System.Text.Json;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;

namespace EdMoza.AvaloniaUI.Tests;

public class ConfigDiagnosticsPersistenceTests
{
    [Fact]
    public void SaveDiagnostics_Writes_A_Parseable_Json_File()
    {
        HeadlessUiHarness.InIsolatedCwd(() =>
        {
            var vm = new MainViewModel(new HarnessHost());

            vm.SaveDiagnostics();

            Assert.True(System.IO.File.Exists("diagnostics.json"), "SaveDiagnostics must write diagnostics.json");
            var json = System.IO.File.ReadAllText("diagnostics.json");
            using var doc = JsonDocument.Parse(json);   // throws if the file is not valid JSON
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        });
    }

    [Fact]
    public void ExportTo_Unwritable_Path_Sets_Error_And_Does_Not_Throw()
    {
        var vm = new MainViewModel(new HarnessHost());

        // A path whose parent directory does not exist cannot be written; the VM must
        // catch that and surface an explicit error instead of throwing out of the handler.
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "edmoza-expfail-" + System.Guid.NewGuid().ToString("N"));
        var bad = System.IO.Path.Combine(dir, "missing", "sub", "x.json");

        vm.ExportTo(bad);

        Assert.True(vm.HasError, "an unwritable export path must set the error banner");
        Assert.Contains("export", vm.ErrorMessage, System.StringComparison.OrdinalIgnoreCase);
        Assert.False(System.IO.File.Exists(bad));
    }
}

public class ConfigMapperToMemoryClampTests
{
    private static Config MemoryConfig(MemoryForceConfig force)
        => new()
        {
            MemoryTelemetry = new MemoryTelemetryConfig(true, "EliteDangerous64", 30, "", "wagnard-xml", ""),
            MemoryForces = force,
        };

    private static EdMoza.Harness.Engine.MemoryForceConfig Fold(Config c)
    {
        var mem = ConfigMapper.ToRuntime(c).Memory;
        Assert.NotNull(mem);
        Assert.NotNull(mem!.Force);
        return mem.Force;
    }

    [Fact]
    public void Out_Of_Range_Force_Fields_Clamp_To_Bounds()
    {
        // threshold[-5->0], scale[99->10], maxForce[5->1], damping[-1->0],
        // attack[-100->0], decay[-50->0]; blank channel/axis -> Surge/both.
        var force = new MemoryForceConfig(
            Enabled: true, Channel: "   ", Axis: "", Threshold: -5, Scale: 99,
            MaxForce: 5, Damping: -1, AttackMs: -100, DecayMs: -50);

        var folded = Fold(MemoryConfig(force));

        Assert.Equal("Surge", folded.Channel);       // blank channel falls back to default
        Assert.Equal("both", folded.Axis);           // blank axis falls back to default
        Assert.Equal(0.0, folded.Threshold);         // -5 clamped up to 0 (engage floor)
        Assert.Equal(10.0, folded.MagnitudeScale);   // 99 clamped down to 10
        Assert.Equal(1.0, folded.MaxForce);          // 5 clamped down to 1 (output cap)
        Assert.Equal(0.0, folded.DampingAlpha);      // -1 clamped up to 0
        Assert.Equal(0, folded.AttackMs);            // -100 -> 0
        Assert.Equal(0, folded.DecayMs);             // -50 -> 0
    }

    [Fact]
    public void In_Range_Force_Fields_Pass_Through_And_Idioms_Trimmed()
    {
        var force = new MemoryForceConfig(
            Enabled: true, Channel: "  Pitch  ", Axis: " X ", Threshold: 0.5, Scale: 0.4,
            MaxForce: 0.3, Damping: 0.2, AttackMs: 10, DecayMs: 20);

        var folded = Fold(MemoryConfig(force));

        Assert.True(folded.Enabled);
        Assert.Equal("Pitch", folded.Channel);       // trimmed
        Assert.Equal("x", folded.Axis);              // trimmed + lower-cased
        Assert.Equal(0.5, folded.Threshold);
        Assert.Equal(0.4, folded.MagnitudeScale);
        Assert.Equal(0.3, folded.MaxForce);
        Assert.Equal(0.2, folded.DampingAlpha);
        Assert.Equal(10, folded.AttackMs);
        Assert.Equal(20, folded.DecayMs);
    }

    [Fact]
    public void Null_Force_Surface_Defaults_To_MemoryForceConfig_Defaults()
    {
        var c = MemoryConfig(null!);
        var folded = Fold(c);

        Assert.Equal("Surge", folded.Channel);
        Assert.Equal("both", folded.Axis);
        Assert.True(folded.Enabled);   // MemoryForceConfig.Defaults() is enabled
    }
}