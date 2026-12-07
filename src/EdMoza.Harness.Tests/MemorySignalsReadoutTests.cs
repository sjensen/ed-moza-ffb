// BUG FIX (t_e64dfc4b): the Diagnostics "Signals counted" for the memory path
// showed the static ED process PID (HarnessHost had stuffed it into the Signals
// slot) instead of the real count of memory-motion signals. Fixed: the live
// MemoryStatus reads the bridge's real signal counter (MemoryBridge.Signals)
// into the Signals field and surfaces the PID separately as AttachedPid. These
// tests pin the fix so the PID never regresses back into the Signals slot.

using System;
using System.IO;
using System.Threading;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Host;
using EdMoza.Harness.Models;
using EdMoza.Memory.Offsets;

namespace EdMoza.Harness.Tests;

public class MemorySignalsReadoutTests
{
    private static MemoryRuntimeConfig Mem(string channel)
        => new MemoryRuntimeConfig(true, "EliteDangerous64", "wagnard-xml",
            OffsetDataCatalog.BundledGameVersion(), 30,
            new MemoryForceConfig(true, channel, "both", 0.0, 0.5, 0.8, 1.0, 80, 120));

    private static EngineRuntimeConfig Cfg(MemoryRuntimeConfig mem)
    {
        var dir = Path.Combine(Path.GetTempPath(), "edmoza-sig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new EngineRuntimeConfig(dir, 1.0, new EffectSpec[0], mem);
    }

    [Fact]
    public void AttachedPid_Defaults_To_Null_When_Not_Set()
    {
        // The pre-existing 4-arg form must keep working (backward compatible).
        var status = new MemoryStatus(true, "on", "live", 12);
        Assert.Equal(12, status.Signals);
        Assert.Null(status.AttachedPid);
        Assert.Null(MemoryStatus.Off().AttachedPid);
    }

    [Fact]
    public void AttachedPid_Is_Preserved_As_Its_Own_Field()
    {
        var status = new MemoryStatus(true, "on", "live", 3, 4242);
        Assert.Equal(3, status.Signals);
        Assert.True(status.AttachedPid == 4242);
    }

    [Fact]
    public void Live_Attached_Signals_Reflect_The_Bridge_Not_The_Pid()
    {
        // The DEAD case Scott saw: a static PID (13680) shown in "Signals counted".
        // With the process present the retrying source attaches, the bridge goes
        // live, and the getter must read the real signal counter — never repurpose
        // the PID as the signal count.
        var host = new HarnessHost(viewProvider: new FlakyProcessProvider { ProcessPresent = true });
        try
        {
            var err = host.StartLive(Cfg(Mem("Surge")));
            Assert.Null(err);
            var status = WaitForLive(host);

            Assert.Equal("on", status.State);
            Assert.Equal("live", status.Source);

            // The PID still surfaces, but as its OWN field (still useful for diag).
            Assert.True(status.AttachedPid == 4242,
                "the process PID must be surfaced as AttachedPid, not as the signal count");

            // REGRESSION: Signals must be the live bridge count, never the PID.
            Assert.NotEqual(4242, status.Signals);
            Assert.True(status.Signals >= 0 && status.Signals < 100,
                $"Signals must be a small live bridge emit count, not a big static PID (was {status.Signals})");

            // The manifold is attached but the sampled motion is silent, so the
            // bridge has emitted 0 signals — that exact (not PID-sized) count must
            // surface here, proving the readout follows MemoryBridge.Signals.
            Assert.Equal(0, status.Signals);
        }
        finally { host.Stop(); }
    }

    /// <summary>Poll until the retrying source flips the live rung to on/live
    /// (ED-booted-after-engine attach is asynchronous). Fails fast on timeout.</summary>
    private static MemoryStatus WaitForLive(HarnessHost host, int timeoutMs = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var ms = host.MemoryStatus;
            if (ms.State == "on") return ms;
            Thread.Sleep(10);
        }
        throw new Xunit.Sdk.XunitException(
            "memory never reached on/live: state=" + host.MemoryStatus.State +
            " source=" + host.MemoryStatus.Source);
    }
}
