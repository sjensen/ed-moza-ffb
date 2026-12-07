// t_d06f1838 — the runtime recovery scanner must be ANCHORED against a live
// process, not at "process base address 0".
//
// Root-cause model: a real OS process mapper has NO memory at virtual address 0 —
// on Windows ReadProcessMemory(h, 0L, ...) fails and on Unix a /proc/<pid>/mem
// read at offset 0 fails too, so `MemoryView.ReadPointer(0)` returns 0. The old
// MotionPatternScanner.ScanSpeedField anchored on `view.ReadPointer(0)` and bailed
// on `scanBase <= 0`, so runtime recovery could NEVER run against a live attach —
// it only "worked" in buffer tests whose fake views returned a base at address 0.
// A live flight with a stale offset therefore read NaN forever (the "sample surge"
// that kept getting logged), because recovery was impossible by construction.
//
// WHAT IS FIXED: with ScanConfig.AnchorAddress set to a working field's resolved
// float address (SmartOffsetLoader now computes it via ChainWalker.FloatAddress),
// the scan anchors there — no deref needed — and can re-derive the struct. With no
// anchor it still cannot and must not guess: it returns null, the honest
// "no recovery" that falls back to the stale bundled set. A sanity gate still
// rejects any out-of-domain or NaN anchor read, so garbage is never fabricated.

using System;
using Xunit;

namespace EdMoza.Memory.Tests;

public class LiveRecoveryScannerTests
{
    // A REAL-process-shaped view: virtual address 0 is the unmapped null page
    // (reads 0 / 0.0f — NOT the process base), and the motion struct lives at a
    // high base. Out-of-range reads return 0, the stale-pointer marker.
    public sealed class RealProcessView : EdMoza.Memory.Offsets.MemoryView
    {
        private readonly float[] _valueMemory;
        private readonly long _base;

        public RealProcessView(float[] valueMemory, long baseAddress)
        {
            _valueMemory = valueMemory;
            _base = baseAddress;
        }

        public long ReadPointer(long address)
        {
            if (address == 0) return 0L;                          // null page, NOT the base
            if (address < _base || address >= _base + _valueMemory.Length) return 0L;
            var offset = (int)(address - _base);
            if (offset >= _valueMemory.Length) return 0L;
            var v = _valueMemory[offset];
            return (long)BitConverter.ToUInt64(BitConverter.GetBytes((ulong)v), 0);
        }

        public float ReadFloat(long address)
        {
            if (address == 0) return 0.0f;                        // null page reads nothing
            if (address < _base || address >= _base + _valueMemory.Length) return 0.0f;
            var offset = (int)(address - _base);
            if (offset >= _valueMemory.Length) return 0.0f;
            return _valueMemory[offset];
        }
    }

    private static RealProcessView FlightStruct()
    {
        // Live in-flight layout at a high base. The struct's six deltas are
        // measured FROM the Speed float per the XML-relative layout the anchored
        // scanner re-derives (FinalFieldOffset - SpeedOffset 0x150): Surge at
        // 0x3C0-0x150=0x270, Roll at 0x3E0-0x150=0x290, Pitch at 0x3D8-0x150=0x288.
        var m = new float[2048];
        m[0] = 800.0f;      // Speed (at the base = the anchor)
        m[0x290] = 2.1f;    // Roll
        m[0x288] = 0.4f;    // Pitch
        m[0x270] = 0.05f;   // Surge reference
        return new RealProcessView(m, 0x7F45_0000_0000L);
    }

    [Fact]
    public void No_Anchor_On_A_Null_Page_View_Is_Honest_No_Recovery()
    {
        // A real process has no base at address 0. With no anchor the scanner MUST
        // honestly return null (the live path falls back to the stale bundled set)
        // rather than guess. This documents the pre-fix dead path: recovery was
        // impossible even when a working field made an anchor knowable.
        var view = FlightStruct();

        var result = EdMoza.Memory.Offsets
            .MotionPatternScanner.ScanForFields(view: view, config: new EdMoza.Memory.Offsets
                .ScanConfig(expectedSpeed: 800.0f, surgeRef: 0.05f));

        Assert.Null(result);
    }

    [Fact]
    public void Anchored_Scan_On_Real_Memory_Recovers_The_Motion_Struct()
    {
        // With a real anchor (a working field's resolved float address) the scan is
        // bounded to the anchored region and re-derives the struct — the path a null
        // -page address-0 read could never reach.
        var view = FlightStruct();
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800.0f, surgeRef: 0.05f);
        config.AnchorAddress = 0x7F45_0000_0000L;   // the Speed float address

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view: view, config: config);

        Assert.NotNull(result);
        var speedField = result.Find("Speed");
        Assert.NotNull(speedField);
        var speed = EdMoza.Memory.Offsets.ChainWalker.Read(speedField, view);
        Assert.False(double.IsNaN(speed));
        Assert.True(speed > 0.0);

        var surgeField = result.Find("Surge");
        Assert.NotNull(surgeField);
        var surge = EdMoza.Memory.Offsets.ChainWalker.Read(surgeField, view);
        Assert.True(Math.Abs(surge - 0.05) < 1e-3);
    }

    [Fact]
    public void Anchored_Scan_Rejects_An_Anchor_That_Reads_NaN()
    {
        // An anchor whose read is NaN (a dead / out-of-struct slot) must not be
        // trusted — the scan refuses rather than re-derive from garbage, so it
        // never fabricates a table from a dead anchor.
        var m = new float[2048];
        m[0] = 800.0f;
        m[0x40] = float.NaN;                 // the anchor slot reads NaN
        var view = new RealProcessView(m, 0x7F45_0000_0000L);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800.0f, surgeRef: 0.05f);
        config.AnchorAddress = 0x7F45_0000_0000L + 0x40;

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view: view, config: config);

        Assert.Null(result);
    }

    [Fact]
    public void FloatAddress_Resolves_The_Final_Float_Address()
    {
        // ChainWalker.FloatAddress is the primitive SmartOffsetLoader uses to pick a
        // live anchor: the absolute float address a chain derefs to, or 0 when the
        // chain collapses (empty / deref into the null page) — never garbage.
        var view = FlightStruct();
        long baseAddress = 0x7F45_0000_0000L;

        Assert.Equal(baseAddress, EdMoza.Memory.Offsets.ChainWalker
            .FloatAddress(new EdMoza.Memory.Offsets.OffsetField("Speed", new long[] { 0 }, baseAddress), view));

        // A chain that derefs into the null page collapses to 0 (unreliable).
        Assert.Equal(0L, EdMoza.Memory.Offsets.ChainWalker
            .FloatAddress(new EdMoza.Memory.Offsets.OffsetField("Speed", System.Array.Empty<long>(), baseAddress), view));
        Assert.Equal(0L, EdMoza.Memory.Offsets.ChainWalker
            .FloatAddress(new EdMoza.Memory.Offsets.OffsetField("Speed", new long[] { 0x8, 0x10 }, baseAddress), view));
    }

    // ---- Loader-level E2E: a stale (NaN) Surge, with Speed still working, is
    // recovered through the anchored SmartOffsetLoader, not just in the scanner.

    [Fact]
    public void Loader_Reads_A_Real_Surge_At_The_XML_Relative_Slot()
    {
        // t_3ff243e9 + corrected deltas: the struct's Surge sits at SpeedFloat+0x270
        // (XML offset 0x3C0 on the shared base D minus Speed's own 0x150). When the
        // bundled pointer tree resolves (Speed works at D+0x150), the SAME tree already
        // points Surge at D+0x3C0 — so a working tree reads the REAL Surge through the
        // loader, at the genuine XML-relative slot. This is the corrected-layout proof:
        // a real (non-NaN, positive) Surge is read, not NaN (the R2 bar). (The old test
        // modeled a Surge "moved to a different slot than the bundled one", which is
        // impossible for a working tree under the correct deltas — the anchored scanner
        // can only re-derive a field to the SAME slot the tree already resolves.)
        long loadRoot = 0x04206C48L;
        long dataBase = loadRoot + 0x2000L;           // live game-data base D
        long speedFloat = dataBase + 0x150L;          // Speed chain's final float address
        long surgeSlot = dataBase + 0x3C0L;           // Surge = SpeedFloat+0x270 = D+0x3C0

        var bytes = new byte[0x2800];

        // Bundled chain derefs: Offset_0 at ROOT, then 8 / 368 / 4B8, all pointing
        // back at the live data base D (the classic self-pointing game struct root).
        WriteLe64(bytes, 0x0000, dataBase);
        WriteLe64(bytes, 0x2008, dataBase);
        WriteLe64(bytes, 0x2368, dataBase);
        WriteLe64(bytes, 0x24B8, dataBase);

        var view = new EdMoza.Memory.Offsets
            .ByteArrayMemoryView(bytes, loadRoot);

        // Speed reads 800 at D+0x150; Surge reads a real in-flight accel at D+0x3C0.
        EdMoza.Memory.Offsets.Float32.EncodeLe(bytes, (int)(speedFloat - loadRoot), 800.0f);
        EdMoza.Memory.Offsets.Float32.EncodeLe(bytes, (int)(surgeSlot - loadRoot), 0.05f);

        // The bundled Horizons table reads the real, non-NaN Surge through the live tree.
        var bundled = EdMoza.Memory.Offsets.OffsetDataCatalog.LoadWagnard();
        Assert.Equal("Horizons", bundled[0].Section);
        var speedF = bundled[0].Find("Speed");
        Assert.NotNull(speedF);
        var surgeF = bundled[0].Find("Surge");
        Assert.NotNull(surgeF);
        Assert.Equal(0x3C0L, surgeF!.Offsets[surgeF.Offsets.Length - 1]); // XML Surge offset
        var surgeRead = EdMoza.Memory.Offsets.ChainWalker.Read(surgeF!, view);
        Assert.False(double.IsNaN(surgeRead));   // not NaN — the R2 bar
        Assert.True(surgeRead > 0.0);
        Assert.True(Math.Abs(surgeRead - 0.05) < 1e-3);

        // Loader-level: with Speed and Surge both real, the loader serves the bundled
        // set unchanged (no false refresh / no fabrication) and Surge stays real.
        var loaderResult = EdMoza.Memory.Offsets.SmartOffsetLoader.LoadWithValidation(view: view);
        var surgeInLoader = loaderResult[0].Find("Surge");
        Assert.NotNull(surgeInLoader);
        var v = EdMoza.Memory.Offsets.ChainWalker.Read(surgeInLoader!, view);
        Assert.False(double.IsNaN(v));
        Assert.True(Math.Abs(v - 0.05) < 1e-3);
    }

    // ---- t_434fc24d hardening: the anchored scan relabels the anchor field
    // "Speed" and re-derives every other field as a delta FROM it, so a non-Speed
    // anchor must be impossible, not merely rare.

    [Fact]
    public void Anchored_Scan_Rejects_An_Anchor_Whose_Value_Is_Not_Speed_Like()
    {
        // Defense in depth (t_434fc24d): whatever address ScanSpeedField is told to
        // treat as Speed must read like a LIVE Speed — finite, plausible magnitude, and
        // a positive forward speed (the same bar the legacy search and the loader's
        // final validation apply) — not merely "some finite float". A zero / non-forward
        // anchor value is refused outright, so the scanner never re-labels a non-Speed
        // slot as "Speed" and starts deriving shifted deltas from it. (The scanner cannot
        // tell Field-Roll from Field-Speed by value alone — that identity guarantee is
        // SmartOffsetLoader.ResolveAnchor's, which only ever supplies a genuine Speed
        // anchor; this is the scanner's own floor on top.)
        var m = new float[2048];
        m[0] = 0.0f;   // the anchor slot reads a finite but NOT live-Speed value
        var view = new RealProcessView(m, 0x7F45_0000_0000L);
        var config = new EdMoza.Memory.Offsets.ScanConfig(expectedSpeed: 800.0f, surgeRef: 0.05f);
        config.AnchorAddress = 0x7F45_0000_0000L;

        var result = EdMoza.Memory.Offsets.MotionPatternScanner.ScanForFields(view: view, config: config);

        Assert.Null(result);
    }

    [Fact]
    public void Loader_Refuses_To_Mislabel_A_Non_Speed_Anchor_As_Speed_When_Speed_Is_Stale()
    {
        // t_434fc24d regression: ResolveAnchor returns ONLY the address of the first
        // candidate field that reads finite — it does not say WHICH field won. If
        // Speed itself went stale (reads NaN) while a later field (Roll) still read
        // finite, the old loader anchored the scan on Roll's address and
        // ScanSpeedField relabelled it "Speed", re-deriving every field from a
        // (Roll-Speed) shift: silently wrong-but-finite motion — arguably worse than
        // an honest no-recovery. The anchored scan roots the WHOLE struct on the
        // anchor, so only a genuine Speed anchor is valid; a stale Speed must yield
        // honest no-recovery (fall back to the bundled table).
        long loadRoot = 0x04206C48L;
        long dataBase = loadRoot + 0x2000L;      // live game-data base D
        long speedFloat = dataBase + 0x150L;     // Speed chain's final float address
        long rollFloat = dataBase + 0x3E0L;      // Roll chain's final float address

        var bytes = new byte[0x2800];
        WriteLe64(bytes, 0x0000, dataBase);
        WriteLe64(bytes, 0x2008, dataBase);
        WriteLe64(bytes, 0x2368, dataBase);
        WriteLe64(bytes, 0x24B8, dataBase);

        var view = new EdMoza.Memory.Offsets.ByteArrayMemoryView(bytes, loadRoot);

        // Speed slot is STALE (reads NaN) — the misread that triggers refresh.
        EdMoza.Memory.Offsets.Float32.EncodeLe(bytes, (int)(speedFloat - loadRoot), float.NaN);
        // Roll slot still reads a finite value — a sibling that stays alive, the exact
        // precondition that used to make the anchor fall back onto Roll.
        EdMoza.Memory.Offsets.Float32.EncodeLe(bytes, (int)(rollFloat - loadRoot), 2.1f);

        // Preconditions of the scenario: Speed reads NaN (stale => not usable as the
        // anchor), and Roll's float address is a DIFFERENT live slot that reads finite
        // (so the OLD ResolveAnchor would have selected Roll over Speed).
        var speedField = new EdMoza.Memory.Offsets.OffsetField("Speed", new long[] { 0 }, speedFloat);
        var rollField = new EdMoza.Memory.Offsets.OffsetField("Roll", new long[] { 0 }, rollFloat);
        Assert.True(double.IsNaN(EdMoza.Memory.Offsets.ChainWalker.Read(speedField, view)));
        Assert.True(double.IsFinite(EdMoza.Memory.Offsets.ChainWalker.Read(rollField, view)));
        Assert.NotEqual(speedFloat, rollFloat);

        var loaderResult = EdMoza.Memory.Offsets.SmartOffsetLoader.LoadWithValidation(view: view);

        // Honest no-recovery: the loader MUST NOT return a recovered table whose
        // "Speed" is really Roll. It falls back to the bundled pair unchanged.
        Assert.Equal(2, loaderResult.Count);
        var bundledSpeed = loaderResult[0].Find("Speed");
        Assert.NotNull(bundledSpeed);
        Assert.Equal("Horizons", loaderResult[0].Section);
        // Speed is untouched — still the bundled chain, still stale. Nothing was
        // fabricated / relabelled as a Roll-as-Speed "recovery".
        Assert.True(double.IsNaN(EdMoza.Memory.Offsets.ChainWalker.Read(bundledSpeed, view)));
    }

    private static void WriteLe64(byte[] bytes, int offset, long value)
    {
        for (var i = 0; i < 8; i++) bytes[offset + i] = (byte)((value >> (8 * i)) & 0xFF);
    }
}