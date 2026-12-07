// HEADLESS UI VALIDATION HARNESS bootstrap (2026-09-25).
//
// This assembly attribute + builder configure the Avalonia.Headless test session:
// [AvaloniaFact] tests run against the REAL App (real FluentTheme, real compiled
// XAML, real bindings) on the headless platform — no display, no Windows, works on
// a bare Linux/WSL CI box. Tests mount the actual MainWindow/DiagnosticsView/
// ConfigureView and assert on the RENDERED element tree, which is exactly where the
// VM-contract-only suite (the old tests) could not see the shipping bugs.
//
// The test assembly pins Avalonia.Headless.XUnit 11.0.10 to match the app's pinned
// Avalonia 11.0.10 (see EdMoza.AvaloniaUI.Tests.csproj). Version drift here breaks
// the whole point — the harness must render the same control/theme versions the app ships.
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using EdMoza.AvaloniaUI;

[assembly: AvaloniaTestApplication(typeof(EdMoza.AvaloniaUI.Tests.TestAppBuilder))]

namespace EdMoza.AvaloniaUI.Tests
{
    /// <summary>
    /// Builds the Avalonia application used for every headless test. Configures the
    /// real <see cref="App"/> on the headless platform + Inter font so measurements
    /// (widths, scroll extents) reflect the shipped theme.
    /// </summary>
    public class TestAppBuilder
    {
        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions())
                .WithInterFont();
    }
}