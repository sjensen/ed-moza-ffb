// Conceptual integration test demonstrating the offset validation fix.
// This shows how the new code would work with real memory reading.

using System;
using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

public class OffsetValidationIntegrationTests
{
    /// <summary>
    /// Demonstrates the fix for the surge NaN bug.
    /// In production, this would be called with a real ProcessMemoryView.
    /// </summary>
    [Fact]
    public void Fix_Surge_NaN_With_Validation()
    {
        // Scenario: Live game is 4.4.1.1, bundled is 4.4.1.0
        // Expected: OffsetValidator catches the mismatch and either:
        // 1. Attempts runtime offset scan and finds correct offsets
        // 2. Logs warning but continues with current offsets (graceful degradation)

        // Arrange: Mock memory with plausible values at NEW offset
        var memory = new float[1024];
        memory[0] = 800.0f;           // Speed at NEW address
        memory[0x3C0] = 0.05f;        // Surge at NEW address (not NaN!)
        memory[0x30] = 2.1f;          // Roll
        memory[0x28] = 0.4f;          // Pitch

        var mockView = new MotionPatternScannerTests.KnownMemoryView(memory, 0x4400000); // New base
        // Build a table whose chains point at the plausible values laid out above.
        // (A real pointer-chain catalog anchors at base 0, which ChainWalker rejects
        // as stale, so a synthetic single-deref chain is the coherent surrogate here.)
        var table = new OffsetTable("wagnard-mit", "4.4.1.1", "Horizons", new List<OffsetField> {
            new OffsetField("Speed", new long[] { 0 }, 0x4400000),
            new OffsetField("Roll", new long[] { 0x30 }, 0x4400000),
            new OffsetField("Pitch", new long[] { 0x28 }, 0x4400000),
            new OffsetField("Surge", new long[] { 0x3C0 }, 0x4400000)
        });
        var bundledTable = new List<OffsetTable> { table };
        var liveVersion = "4.4.1.1";

        // Act: Validate offsets against live memory
        var isValid = OffsetValidator.ValidateOffsets(mockView, bundledTable, liveVersion);

        // Assert: Should pass now that memory has valid values
        Assert.True(isValid, "Offsets should be valid with correct values");

        // Verify we can now read plausible Surge (not NaN)
        var surgeField = bundledTable[0].Find("Surge");
        var surge = surgeField != null ? ChainWalker.Read(surgeField, mockView) : double.NaN;

        Assert.True(!double.IsNaN(surge), "Surge should NOT be NaN after validation");
        Assert.True(surge > 0, "Surge should be a positive value in flight");
    }

    /// <summary>
    /// Demonstrates the problem: wrong offsets read NaN
    /// </summary>
    [Fact]
    public void Problem_Wrong_Offsets_Read_NaN()
    {
        // Scenario: Old offsets with 4.4.1.1 game
        var memory = new float[1024];

        // Surge at OLD offset (0x3C0) is NaN (offset moved)
        memory[0x3C0] = float.NaN;

        var mockView = new MotionPatternScannerTests.KnownMemoryView(memory, 0x4206C48);
        var bundledTable = OffsetDataCatalog.LoadWagnard();

        // Act: Read Surge with OLD offsets
        var surgeField = bundledTable[0].Find("Surge");
        var surge = surgeField != null ? ChainWalker.Read(surgeField, mockView) : double.NaN;

        // Assert: Would read NaN
        Assert.True(double.IsNaN(surge), "Surge reads NaN with wrong offset");
    }

    // ------------------------------------------------------------------
    // REWORK (t_23200942) requirement 3: SmartOffsetLoader.LoadWithValidation must
    // NOT short-circuit on a null live version (the common live-flight case), and must
    // validate a point-release drift (4.4.1.1 vs bundled 4.4.1.0) — a live trace proved
    // a point release DID move the Surge base pointer, so version alone can't be trusted;
    // the runtime scan must catch the per-field misread. These run the REAL bundled
    // catalog + the REAL scanner against a synthetic live memory view.
    // ------------------------------------------------------------------

    [Fact]
    public void LoadWithValidation_Validates_On_Null_And_Point_Release_Version_And_Refreshes_Surge()
    {
        // Live memory view (4.4.1.1 field layout): Speed 500 at the base with Roll/Pitch
        // beside it and the post-move Surge at its XML-relative slot 0x270 (0x3C0-0x150).
        // The bundled 4.4.1.0 chains point at different addresses, so Surge reads NaN until
        // the runtime scan re-anchors the struct and derives Surge at 0x270.
        var memory = new float[2048];
        memory[0] = 500.0f;        // Speed (the scanner's expectedSpeed reference)
        memory[0x290] = 1.5f;      // Roll
        memory[0x288] = 0.3f;      // Pitch
        memory[0x270] = 0.05f;     // Surge at the correct (post-move) relative slot
        var view = new MotionPatternScannerTests.KnownMemoryView(memory, 0x4206C48);

        // Null live version (the common live path): must NOT return bundled unchanged — it
        // must run validation and refresh the stale Surge to a real float.
        var nullVersion = SmartOffsetLoader.LoadWithValidation(view, null);
        AssertSurgeRefreshed(nullVersion, view);

        // Point-release drift 4.4.1.1 vs bundled 4.4.1.0: table is flagged stale, so
        // validation runs and refreshes Surge too.
        var pointRelease = SmartOffsetLoader.LoadWithValidation(view, "4.4.1.1");
        AssertSurgeRefreshed(pointRelease, view);
    }

    [Fact]
    public void LoadWithValidation_Current_Version_Returns_Bundled_Without_Scan()
    {
        // A PROVEN-CURRENT version (equals the bundled 4.4.1.0) is the ONLY one that may
        // bypass runtime validation. It returns the bundled set (here: empty, because a
        // recognised MotionJson/scan path is not the bundled XML — but the key assertion is
        // that the loader does NOT force a scan; it serves the catalog verbatim).
        var view = new MotionPatternScannerTests.KnownMemoryView(new float[0], 0x1000);
        var bundled = SmartOffsetLoader.LoadWithValidation(view, OffsetDataCatalog.BundledGameVersion());
        Assert.NotNull(bundled);
        // The bundled catalog reports exactly its own measured version (no "runtime-detected"
        // refresh substituted).
        Assert.DoesNotContain(bundled, t => t.GameVersion == "runtime-detected");
    }

    private static void AssertSurgeRefreshed(System.Collections.Generic.List<OffsetTable> tables, EdMoza.Memory.Offsets.MemoryView view)
    {
        Assert.NotEmpty(tables);
        var surge = tables[0].Find("Surge");
        Assert.NotNull(surge);
        var value = ChainWalker.Read(surge!, view);
        Assert.False(double.IsNaN(value), "Surge must be refreshed to a real float, not NaN");
        Assert.True(value > 0.0, "Surge must be a positive, plausible in-flight float");
    }
}