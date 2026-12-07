// t_0b1a25e5 (REPRO: Live Values show 0 after engine restart): the operator's
// exact repro is Stop→Start on a running engine. On Stop, DiagnosticsViewModel
// clears the Live Values panel; on the fresh Start it must re-populate from the
// newly-started stream within the normal poll cadence. This drives the full
// MainViewModel→HarnessHost→MemoryBridge seam with a live sample source to
// deterministically prove the panel repopulates after a restart (not stuck 0).

using System;
using System.Threading;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.Harness.Host;
using EdMoza.Harness.LiveConnect;
using EdMoza.Memory.Models;
using EdMoza.Sdk;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

public class LiveValuesRestartReproTests
{
    /// <summary>Always yields a live, non-zero motion sample — models the production
    /// retry source once it has (re)attached. Deterministic for the seam test.</summary>
    private sealed class AlwaysLiveSampleSource : MemorySampleSource
    {
        private long _sampleNo;
        public MemorySample? Sample(double nowSec)
        {
            _sampleNo++;
            return new MemorySample(
                nowSec, VehicleMode.Ship,
                Speed: 85.0,          // Speed
                Surge: 0.05,          // Surge
                Sway: -0.02,          // Sway
                Heave: 0.01,          // Heave
                Roll: 1.5,            // Roll
                Pitch: -3.2,          // Pitch
                Yaw: 12.4);           // Yaw
        }
    }

    private static Config BuildConfig(string telemetryDir, MemorySampleSource src)
    {
        var c = new Config
        {
            TelemetryDir = telemetryDir,
            MasterGain = 0.75,
            MemoryTelemetry = new MemoryTelemetryConfig(true, "EliteDangerous64", 60, "", "wagnard-xml", "")
        };
        c.MemoryForces = new MemoryForceConfig(true, "Surge", "both", 0.15, 0.35, 0.65, 0.6, 120, 350);
        c.Effects.Clear();
        c.Effects.Add(new Effect("FSDJump", true, EffectType.sine, 0.55, 400, EffectAxis.x,
            new[] { 0, 0 }, new EffectEnvelope(0.4, 0.2, 30, 60)));
        return c;
    }

    /// <summary>Start() is validated against the config and starts the bridge
    /// background loop; refresh the diagnostics once the bridge has sampled.</summary>
    private static void StartAndRefresh(MainViewModel vm, string cfgPath)
    {
        Assert.True(vm.Start(cfgPath));
        // The MemoryBridge background loop at 60 Hz samples the (always-live) source
        // within milliseconds, but the UI poll cadence is 500 ms. Under CI load the
        // fixed 700 ms window is not always long enough, so poll for the live sample
        // with a bounded retry (the source yields a non-zero sample on every call, so
        // this settles fast when scheduled; on a starved runner it waits instead of
        // flaking). Bounded so a genuinely broken bridge still fails loudly.
        const int maxTries = 20;
        for (var i = 0; i < maxTries && !vm.HasLiveValues; i++)
        {
            Thread.Sleep(150);
            vm.RefreshDiagnostics();
        }
    }

    [Fact]
    public void LiveValues_Repopulate_After_Stop_Start_Restart()
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "edmoza-restart-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            // Inject the live sample source so no live process attach is required.
            var vm = new MainViewModel(new HarnessHost(memorySourceOverride: new AlwaysLiveSampleSource()));
            vm.ConfigureViewModel.Config = BuildConfig(dir, new AlwaysLiveSampleSource());
            vm.ConfigureViewModel.RecordDefaults();
            var cfgPath = System.IO.Path.Combine(dir, "config.json");

            // --- FIRST cold start: Live Values populate with real non-zero values. ---
            StartAndRefresh(vm, cfgPath);
            Assert.True(vm.IsRunning);
            Assert.True(vm.HasLiveValues, "cold start must surface live values");
            Assert.Contains("Yaw", vm.LiveValuesReadout);
            Assert.Contains("85.0", vm.LiveValuesReadout);
            Assert.DoesNotContain("no live sample", vm.LiveValuesReadout);

            // --- STOP: the Diagnostics panel clears to the idle placeholder. ---
            vm.Stop();
            Assert.False(vm.IsRunning);
            Assert.False(vm.HasLiveValues, "stop must clear the live-values panel");
            Assert.Contains("no live sample", vm.LiveValuesReadout);

            // --- RESTART (Stop→Start): Live Values MUST repopulate from the fresh stream. ---
            StartAndRefresh(vm, cfgPath);
            Assert.True(vm.IsRunning);
            Assert.True(vm.HasLiveValues, "after Stop→Start live values must repopulate (not stuck 0 / placeholder)");
            Assert.Contains("Yaw", vm.LiveValuesReadout);
            Assert.Contains("85.0", vm.LiveValuesReadout);
            Assert.Contains("12.4", vm.LiveValuesReadout);
            Assert.DoesNotContain("no live sample", vm.LiveValuesReadout);

            vm.Stop();
        }
        finally
        {
            try { System.IO.Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}