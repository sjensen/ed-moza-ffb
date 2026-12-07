// Telemetry is PRODUCTION (t_c1fa8a90) — the memory-telem label/name must NOT
// carry the 'prototype' marker any more. Render-and-assert on the REAL Configure
// view: the Memory Telemetry / Memory Force section headers must read as plain
// production names, and NO rendered text may contain a prototype/proto marker.
//
// This is the R2 render gate for the same boundary as the VM contract tests in
// TelemetryProductionTests: it mounts the actual ConfigureView and inspects the
// realized TextBlocks, not the .axaml source.
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;

namespace EdMoza.AvaloniaUI.Tests;

public class ProductionLabelRenderTests
{
    [AvaloniaFact]
    public async Task Configure_Memory_Sections_Use_Production_Names_Not_Prototype()
    {
        // t_5663d1d8: the memory-telemetry section STAYS on ConfigureView while the
        // Thrust Vectors section MOVED to the Voices & FFB tab. Mount both real views
        // (same shared ConfigureViewModel) and inspect the combined realized text.
        var vm = new ConfigureViewModel();
        var configureView = new ConfigureView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(configureView);
        var voicesView = new VoicesFfbView { DataContext = vm };
        await HeadlessUiHarness.MountInWindowAsync(voicesView);

        var texts = new List<string>();
        foreach (var tb in HeadlessUiHarness.Descendants(configureView).OfType<TextBlock>())
            if (tb.Text is not null && tb.Text.Length > 0)
                texts.Add(tb.Text);
        foreach (var tb in HeadlessUiHarness.Descendants(voicesView).OfType<TextBlock>())
            if (tb.Text is not null && tb.Text.Length > 0)
                texts.Add(tb.Text);

        // The two memory/thrust section headers read as plain production names.
        Assert.Contains(texts, t => t == "Memory Telemetry");
        Assert.Contains(texts, t => t == "Thrust Vectors");

        // No rendered text may carry a prototype/proto marker anywhere.
        var offenders = texts.Where(t =>
                t.Contains("PROTO") || t.Contains("prototype") || t.Contains("Prototype"))
            .ToList();
        Assert.True(offenders.Count == 0,
            "telemetry UI must not render any prototype marker; found: [" + string.Join(" | ", offenders) + "]");

        // The helper text must describe it as the production default, not opt-in.
        Assert.DoesNotContain(texts, t => t.Contains("Opt-in"));
    }
}