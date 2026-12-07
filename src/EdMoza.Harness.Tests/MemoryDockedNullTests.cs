// t_f8ea1ddd (defect, live-test obs t_033d19d9 #13): when the ship is DOCKED/LANDED the
// game stops updating some motion leaves, so they FREEZE at their last non-zero value
// instead of settling to 0. That frozen non-zero is a plausible float (passes the sanity
// gate) and is constant (which the liveness re-gate deliberately does NOT reject, t_96bd1749),
// so today it would drive a CONSTANT non-zero FFB force while docked — a correctness + FFB
// safety bug. Acceptance: when no motion updates are being produced (docked/landed/no-session),
// the motion output MUST null to 0 (never hold a stale non-zero).
//
// The fix rides the existing game-state evidence: GameStateReader.Read() derives
// FlightRegime.AtRest from Status.json (Flags:0 / Docked / Landed) or the journal tail.
// A CachedGameStateReader wraps that pure read with a short TTL so the 30 Hz memory tick
// does not hammer the filesystem, and the MemoryBridge nulls the motion sample to 0
// whenever the game state is AtRest — before conditioning, so the engine sees silence.

using System;
using System.Collections.Generic;
using System.IO;
using EdMoza.Harness.Diagnostics;
using EdMoza.Harness.Engine;
using EdMoza.Harness.LiveConnect;
using EdMoza.Memory.Models;
using Xunit;

namespace EdMoza.Harness.Tests;

/// <summary>A monotonic clock whose current time can be advanced in tests.</summary>
public sealed class SettableClock
{
    public double T { get; private set; }
    public double Next() => T;
    public void Advance(double sec) => T += sec;
    public Func<double> Get() => () => T;
}

public class MemorySampleNulledTests
{
    [Fact]
    public void Nulled_Zeroes_All_Channels_Preserves_Stamp_And_Mode()
    {
        var s = new MemorySample(12.5, VehicleMode.Ship, 221.0, 0.5, -0.4, 0.3, 0.2, 0.1, 0.6);
        var n = s.Nulled();
        Assert.Equal(12.5, n.EmittedAtSec);
        Assert.Equal(VehicleMode.Ship, n.Mode);
        Assert.Equal(new double[] { 0, 0, 0, 0, 0, 0, 0 }, n.Values());
    }

    [Fact]
    public void Nulled_Does_Not_Mutate_The_Original()
    {
        var s = new MemorySample(1.0, VehicleMode.Srv, 9.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0);
        var _ = s.Nulled();
        Assert.Equal(9.0, s.Speed);
        Assert.Equal(2.0, s.Surge);
    }
}

public class CachedGameStateReaderTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(),
        "edmoza-cached-gamestate-" + Guid.NewGuid().ToString("N"));

    public CachedGameStateReaderTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { /* best effort */ }
    }

    private void WriteStatus(string json) => File.WriteAllText(Path.Combine(_tmp, "Status.json"), json);

    private static long Bit(string flagName) => 1L << FlagBits.NameToBit(flagName);

    [Fact]
    public void Missing_Dir_Is_Unknown_Not_AtRest()
    {
        var clock = new SettableClock();
        var gone = Path.Combine(Path.GetTempPath(), "edmoza-cached-missing-" + Guid.NewGuid().ToString("N"));
        var r = new CachedGameStateReader(gone, clock.Get());
        Assert.Equal(FlightRegime.Unknown, r.Current());
    }

    [Fact]
    public void Reads_AtRest_When_Docked_Flag()
    {
        var clock = new SettableClock();
        WriteStatus($"{{\"event\":\"Status\",\"Flags\":{Bit("Docked")}}}");
        var r = new CachedGameStateReader(_tmp, clock.Get(), ttlSec: 1.0);
        Assert.Equal(FlightRegime.AtRest, r.Current());
    }

    [Fact]
    public void Caches_Within_Ttl_Then_Refreshes_After()
    {
        var clock = new SettableClock();
        // Start docked -> AtRest.
        WriteStatus($"{{\"event\":\"Status\",\"Flags\":{Bit("Docked")}}}");
        var r = new CachedGameStateReader(_tmp, clock.Get(), ttlSec: 5.0);
        Assert.Equal(FlightRegime.AtRest, r.Current());

        // Flight begins (journal would tell us normally), but the reader must still
        // serve the CACHED AtRest verdict until the TTL elapses — never a fresh read.
        WriteStatus($"{{\"event\":\"Status\",\"Flags\":{Bit("Shields")}}}");
        for (var i = 0; i < 100; i++) Assert.Equal(FlightRegime.AtRest, r.Current());

        // Advance past the TTL: the next read must see the new state.
        clock.Advance(6.0);
        Assert.Equal(FlightRegime.NormalSpace, r.Current());
    }

    [Fact]
    public void Caches_Unknown_Until_Ttl_Elapses()
    {
        var clock = new SettableClock();
        var r = new CachedGameStateReader(_tmp, clock.Get(), ttlSec: 5.0);
        Assert.Equal(FlightRegime.Unknown, r.Current());   // empty dir -> Unknown

        WriteStatus($"{{\"event\":\"Status\",\"Flags\":{Bit("Docked")}}}");
        Assert.Equal(FlightRegime.Unknown, r.Current());   // cached Unknown
        clock.Advance(6.0);
        Assert.Equal(FlightRegime.AtRest, r.Current());    // fresh read after TTL
    }
}

public class MemoryBridgeDockedNullTests
{
    private static MemoryRuntimeConfig Cfg() => new MemoryRuntimeConfig(true, "EliteDangerous64",
        "wagnard-xml", "", 30,
        new MemoryForceConfig(true, "Surge", "both", 0.0, 0.5, 0.8, 1.0, 80, 120));

    /// <summary>Feed N ticks of a strong (surge=1.0, way over threshold) sample on an
    /// ADVANCING clock (the envelope needs real dt to ramp; a constant clock yields dt=0).</summary>
    private static (MemoryBridge bridge, EffectEngine engine, EventLog log) Drive(
        Func<FlightRegime>? gameState, int ticks = 8)
    {
        var cfg = Cfg();
        var engine = new EffectEngine(() => 100.0);
        var step = 0.016;
        double now = 0.0;
        var samples = new List<MemorySample>();
        for (var i = 0; i < 40; i++) samples.Add(MemoryWireFixtures.Sample((double)i, 1.0));
        var src = new ReplayMotionSource(samples);
        var log = new EventLog();
        var bridge = new MemoryBridge(engine, log, src, cfg, () => now, gameState: gameState);
        for (var i = 0; i < ticks; i++) { bridge.Tick(); now += step; }
        return (bridge, engine, log);
    }

    [Fact]
    public void Docked_GameState_Nulls_NonZero_Motion_To_Silence()
    {
        var (bridge, engine, _) = Drive(() => FlightRegime.AtRest);
        // The strong constant motion must NOT reach the engine while docked: no signals
        // and a silent force (the t_f8ea1ddd FFB-safety contract). But the retained RAW
        // sample — the Diagnostics "Live Values" feed — must reflect what the reader READ
        // (the strong raw surge is preserved), never an all-zero snapshot (t_0b1a25e5).
        Assert.True(bridge.LastForce.IsSilent);
        Assert.Equal("idle", bridge.State);
        Assert.Equal(0, bridge.Signals);
        Assert.Equal(0, engine.TotalSignals);
        Assert.Equal(1.0, bridge.LastSample!.Surge);
        Assert.Equal(0.0, bridge.LastSample!.Speed);   // fixture raw speed is 0.0
    }

    // t_6c263c07 SRV chain-switching integration seam: driving an SRV keeps the parent
    // ship Landed, so the game-state gate reports AtRest the whole time. The docked-null
    // gate must NOT silence SRV motion — it is SHIP-CENTRIC (the parked ship is stationary,
    // the SRV is not). Only Ship-mode samples are candidates for the docked null; an SRV
    // settles to its OWN at-rest floor (its HUD reads 0 on stop), never the parked ship's flag.
    [Fact]
    public void AtRest_GameState_Does_Not_Null_SRV_Motion_While_Ship_Is_Parked()
    {
        // An SRV sample with strong surge (1.0), fed under an AtRest (parked ship) verdict.
        var cfg = Cfg();
        var engine = new EffectEngine(() => 100.0);
        var step = 0.016;
        double now = 0.0;
        var samples = new List<MemorySample>();
        for (var i = 0; i < 40; i++)
            samples.Add(new MemorySample((double)i, VehicleMode.Srv, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 0.0));
        var src = new ReplayMotionSource(samples);
        var log = new EventLog();
        var bridge = new MemoryBridge(engine, log, src, cfg, () => now,
            gameState: () => FlightRegime.AtRest);
        for (var i = 0; i < 8; i++) { bridge.Tick(); now += step; }

        // SRV motion must survive the parked-ship AtRest: force engaged, sample not nulled.
        Assert.True(bridge.LastForce.Magnitude > 0.0);
        Assert.True(bridge.LastSample!.Mode == VehicleMode.Srv);
        Assert.Equal(1.0, bridge.LastSample!.Surge, 6);
    }

    [Fact]
    public void AtRest_GameState_Still_Nulls_Ship_Motion_Not_SRV_Together()
    {
        // Same parked-ship AtRest, but a SHIP-mode sample: the ship is stationary, so the
        // docked-null gate must still silence it — the gate is vehicle-aware, not disabled.
        var cfg = Cfg();
        var engine = new EffectEngine(() => 100.0);
        var step = 0.016;
        double now = 0.0;
        var samples = new List<MemorySample>();
        for (var i = 0; i < 40; i++) samples.Add(MemoryWireFixtures.Sample((double)i, 1.0));
        var src = new ReplayMotionSource(samples);
        var log = new EventLog();
        var bridge = new MemoryBridge(engine, log, src, cfg, () => now,
            gameState: () => FlightRegime.AtRest);
        for (var i = 0; i < 8; i++) { bridge.Tick(); now += step; }

        Assert.True(bridge.LastForce.IsSilent);
        Assert.Equal(1.0, bridge.LastSample!.Surge);   // t_0b1a25e5 raw retained for the panel
    }

    [Fact]
    public void NormalSpace_GameState_Keeps_Motion()
    {
        var (bridge, _, _) = Drive(() => FlightRegime.NormalSpace);
        Assert.True(bridge.LastForce.Magnitude > 0.0);
        Assert.True(bridge.Signals >= 2, "engage must emit register+start");
        Assert.Equal(1.0, bridge.LastSample!.Surge, 6);
    }

    [Fact]
    public void Unknown_GameState_Does_Not_Guess_Nulls_Are_Not_Fabricated()
    {
        // No telemetry readable -> Unknown: we have no evidence the ship is stationary, so we
        // MUST NOT silently null real motion (honest "did not read the files -> no verdict").
        var (bridge, _, _) = Drive(() => FlightRegime.Unknown);
        Assert.True(bridge.LastForce.Magnitude > 0.0);
        Assert.True(bridge.Signals >= 2);
    }

    [Fact]
    public void Null_GameState_Provider_Is_BackCompat_Keeps_Motion()
    {
        var (bridge, _, _) = Drive(gameState: null);
        Assert.True(bridge.LastForce.Magnitude > 0.0);
        Assert.True(bridge.Signals >= 2);
    }

    [Fact]
    public void Engaged_Then_Docked_Decays_To_Silence_Not_Constant_Force()
    {
        // Fly first (motion engages), then the game state flips to Docked. The bridge must
        // null the motion to 0 so the force decays to silence — never a frozen constant force.
        var cfg = Cfg();
        var engine = new EffectEngine(() => 100.0);
        var step = 0.016;
        double now = 0.0;
        var samples = new List<MemorySample>();
        for (var i = 0; i < 40; i++) samples.Add(MemoryWireFixtures.Sample((double)i, 1.0));
        var src = new ReplayMotionSource(samples);
        var log = new EventLog();

        FlightRegime regime = FlightRegime.NormalSpace;
        var bridge = new MemoryBridge(engine, log, src, cfg, () => now, gameState: () => regime);

        for (var i = 0; i < 15; i++) { bridge.Tick(); now += step; }   // engaged while flying
        Assert.True(bridge.LastForce.Engaged);

        regime = FlightRegime.AtRest;                 // dock
        for (var i = 0; i < 20; i++) { bridge.Tick(); now += step; }   // nulled motion -> decays
        Assert.True(bridge.LastForce.IsSilent);
        Assert.Equal(1.0, bridge.LastSample!.Surge);   // t_0b1a25e5 raw retained for the panel
    }

    // t_0b1a25e5 (REPRO: "Live Values show 0 after engine restart"): the always-on
    // Diagnostics "Live Values" panel is fed from the bridge's retained sample, and that
    // panel's contract is to show what the READER read. The docked-null gate must silence
    // the ENGINE force (t_f8ea1ddd FFB safety) but must NOT erase the diagnostic readout:
    // while AtRest the panel must still reflect the real values the memory reader produced,
    // never an all-zero snapshot. This is exactly the operator's Stop→Start-on-a-running-
    // engine scenario (parked/docked at restart): the raw read is preserved for the panel
    // while the engine still gets silence.
    [Fact]
    public void Docked_Keeps_Raw_Readout_For_Live_Values_Panel_While_Engine_Is_Silenced()
    {
        var cfg = Cfg();
        var engine = new EffectEngine(() => 100.0);
        double now = 0.0;
        // A rich real-looking read (every channel distinct and non-zero, speed alive).
        var raw = new MemorySample(0.0, VehicleMode.Ship, 221.0, 1.2, -0.6, 0.4, 8.0, -5.0, 12.0);
        var src = new ReplayMotionSource(new[] { raw });
        var log = new EventLog();
        var bridge = new MemoryBridge(engine, log, src, cfg, () => now,
            gameState: () => FlightRegime.AtRest);
        try
        {
            bridge.Tick();

            // The engine must see silence (the t_f8ea1ddd safety contract is untouched).
            Assert.True(bridge.LastForce.IsSilent);
            Assert.Equal("idle", bridge.State);
            Assert.Equal(0, bridge.Signals);

            // The Live Values readout must reflect the REAL raw read, not a zeroed snapshot.
            var last = bridge.LastSample;
            Assert.NotNull(last);
            Assert.Equal(1.2, last!.Surge, 6);
            Assert.Equal(-0.6, last!.Sway, 6);
            Assert.Equal(0.4, last!.Heave, 6);
            Assert.Equal(12.0, last!.Yaw, 6);
            Assert.Equal(-5.0, last!.Pitch, 6);
            Assert.Equal(8.0, last!.Roll, 6);
            Assert.Equal(221.0, last!.Speed, 6);
        }
        finally { bridge.Dispose(); }
    }
}