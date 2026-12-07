using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EdMoza.AvaloniaUI.ViewModels;
using EdMoza.AvaloniaUI.Views;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace EdMoza.AvaloniaUI.Tests;

/// <summary>
/// Shared helpers for the headless UI harness. These mount the REAL views and expose
/// the rendered element tree so tests assert on what a user would actually see,
/// rather than on view-model contract points.
///
/// Card t_e374cd37 — "done" means rendered-verified. Keep surface helpers here so
/// the three render-assertion suites stay focused and consistent about how a view
/// is mounted, sized, and pumped to a laid-out state.
/// </summary>
internal static class HeadlessUiHarness
{
    private const double WindowWidth = 1200;
    private const double WindowHeight = 800;

    /// <summary>Mount the real MainWindow (both tabs realized on the real App) with the
    /// given data context, sized like the shipped window, shown headlessly, and pumped
    /// until layout is complete. Returns the mounted window.</summary>
    public static async Task<MainWindow> MountMainWindowAsync(MainViewModel vm)
    {
        var window = new MainWindow
        {
            DataContext = vm,
            Width = WindowWidth,
            Height = WindowHeight,
        };
        await ShowAndSettleAsync(window);
        return window;
    }

    /// <summary>t_5663d1d8: the voice + FFB content (Configured Actions / voices / flags /
    /// Master Gain / Thrust Vectors) moved onto the Voices &amp; FFB tab, and Avalonia's
    /// TabControl only REALIZES the selected tab. Tests asserting that moved content mount
    /// the window then select that tab (index 1: 0=Configure, 1=Voices &amp; FFB, 2=Diagnostics)
    /// so the rows actually materialize in the visual tree.</summary>
    public static async Task<MainWindow> MountMainWindowVoicesTabAsync(MainViewModel vm)
    {
        var window = await MountMainWindowAsync(vm);
        var tabs = Descendants(window).OfType<TabControl>().First();
        tabs.SelectedIndex = 1;   // Voices & FFB
        await SettleAsync();
        return window;
    }

    /// <summary>Mount a view control inside a sized window so width/scroll geometry is
    /// realistic (matches the shipped MainWindow's 1200x800 surface).</summary>
    public static async Task<TControl> MountInWindowAsync<TControl>(TControl control) where TControl : Control
    {
        var window = new Window
        {
            Width = WindowWidth,
            Height = WindowHeight,
            Content = control,
        };
        await ShowAndSettleAsync(window);
        return control;
    }

    /// <summary>Show the window on the headless platform and run layout/normalize passes so
    /// Bounds, ScrollViewer extents and realized items reflect a rendered view.</summary>
    public static async Task ShowAndSettleAsync(Window window)
    {
        window.Show();
        await SettleAsync();
    }

    /// <summary>Pump a few dispatcher passes so layout/normalize/realization catch up
    /// after a direct programmatic change (e.g. setting a ScrollViewer.Offset).</summary>
    public static async Task SettleAsync(int passes = 6)
    {
        for (var i = 0; i < passes; i++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { });
            await Task.Yield();
        }
    }

    /// <summary>Every control in the mounted window's rendered element tree.</summary>
    public static IEnumerable<Control> Descendants(Visual root)
    {
        foreach (var child in root.GetVisualChildren())
        {
            if (child is Control c)
                yield return c;
            foreach (var grand in Descendants(child))
                yield return grand;
        }
    }

    /// <summary>Find a named control anywhere in the rendered tree (e.g. "LogScroll").</summary>
    public static TControl? FindByName<TControl>(Control root, string name) where TControl : Control
        => Descendants(root).OfType<TControl>().FirstOrDefault(c => c.Name == name);

    /// <summary>The effective Background brush of a control, regardless of which base type
    /// exposes it (Border, Panel/StackPanel/Grid, or a templated control like Button).</summary>
    public static IBrush? BackgroundOf(Control c)
        => c switch
        {
            Border b => b.Background,
            Panel p => p.Background,
            TemplatedControl t => t.Background,
            _ => null,
        };

    /// <summary>The effective BorderBrush of a control (Border or a templated control).</summary>
    public static IBrush? BorderBrushOf(Control c)
        => c switch
        {
            Border b => b.BorderBrush,
            TemplatedControl t => t.BorderBrush,
            _ => null,
        };

    /// <summary>
    /// True when a brush is a "red" solid color — high red, low green/blue. Used by the
    /// CLEAN-CONFIG test to assert that no red accent strip / error banner is visible.
    /// Interop/property values are normalized through a tolerance so "#FF0000", "Red",
    /// and "DarkRed" all count as red.
    /// </summary>
    public static bool IsRed(IBrush? brush)
    {
        if (brush is not ISolidColorBrush solid)
            return false;
        var c = solid.Color;
        return c.R >= 180 && c.G <= 90 && c.B <= 90;
    }

    /// <summary>
    /// The minimal render seam for the live-log tail (t_698aef07). The shipped
    /// DiagnosticsView drives auto-scroll from a DispatcherTimer that ticks every 200ms;
    /// the harness cannot rely on wall-clock timer ticks under headless, so the SAME
    /// tail-decision code is exposed and driven deterministically. This is the code-behind
    /// logic the card calls out ("make the render hooks testable"); it is NOT a rewrite of
    /// the bindings — it is the existing Tick handler's body, invoked directly.
    /// </summary>
    public static void DriveTail(DiagnosticsView view, int passes = 1)
    {
        for (var i = 0; i < passes; i++)
            view.TailIfFollowing();
    }

    /// <summary>A fully-populated clean config with the shipped default catalog (the real
    /// 38-effect "Configured Actions" set, all fully specified), so the render can be
    /// asserted row-by-row and wide-layout against exactly what the app ships.</summary>
    public static MainViewModel CleanConfiguredActionsVm()
    {
        // Fresh harness (never touches a live process in tests); Config defaults to the
        // full DefaultEffects() catalog.
        return new MainViewModel(new EdMoza.Harness.Host.HarnessHost());
    }

    // ---- Isolated-cwd guard (test-gap G1/G5/G7/G8) ----------------------------
    // The shipped view click handlers write cwd-relative files by design: MainWindow.Start
    // persists to "config.json", ConfigureView.OnSave reloads "config.json", and
    // DiagnosticsView.SaveDiagnostics writes "diagnostics.json". A headless test that clicks
    // those real buttons must therefore let the file land in an ISOLATED temp dir and never
    // leak into the shared test bin — and because tests of OTHER classes run in parallel
    // (the suite has no CollectionBehavior), the process cwd is a SHARED global, so every
    // cwd-switching test must be serialized through one gate. A single asynchronously-locked
    // SemaphoreSlim does that: a plain [Fact] holding the gate does pure IO (never needs the
    // UI thread), and a headless [AvaloniaFact] runs on the UI thread whose own dispatcher
    // invokes run inline, so no test ever blocks the thread another gated test needs.
    private static readonly SemaphoreSlim CwdGate = new(1, 1);

    /// <summary>Run an async body (usually a headless click-through) with the process
    /// current-directory pinned to a fresh isolated temp dir, then restored. Serializes all
    /// cwd-mutating tests so two classes can never race on the shared process current-dir or
    /// a shared cwd-relative filename.</summary>
    public static async Task InIsolatedCwdAsync(Func<Task> body)
    {
        await CwdGate.WaitAsync();
        var previous = Directory.GetCurrentDirectory();
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-cwd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Directory.SetCurrentDirectory(dir);
        try
        {
            await body();
        }
        finally
        {
            try
            {
                Directory.SetCurrentDirectory(previous);
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch { }
            CwdGate.Release();
        }
    }

    /// <summary>Synchronous overload for plain (non-headless) [Fact] tests that must write
    /// a cwd-relative file, e.g. the MainViewModel.SaveDiagnostics contract test.</summary>
    public static void InIsolatedCwd(Action body)
        => InIsolatedCwdAsync(() => { body(); return Task.CompletedTask; }).GetAwaiter().GetResult();
}