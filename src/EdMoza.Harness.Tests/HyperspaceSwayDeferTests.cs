// t_hyperspace_sway_defer (2026-10-27, operator-hit bug): the hyperspace tunnel sway
// engaged TOO EARLY — it started the instant the FSD began charging (StartJump·Hyperspace),
// several seconds before the jump actually occurred. The hyperspace ENTRY kick already
// defers StartDelayMs = FsdEntryKickDelayMs (5000) to land at witchspace entry; the tunnel
// sway was never given the same defer. Desired feel:
//   CHARGE buzz  -> starts AT StartJump (it IS the charge spool) — no delay.
//   TUNNEL sway  -> deferred ~FsdEntryKickDelayMs after StartJump, matching the entry
//                   kick, landing near/with witchspace entry.
//   RELEASE      -> unchanged, at FSDJump arrival.
//
// These tests lock the deterministic deferred-fire seam (fake clock + no background
// timer, driven via TickDelayedOneShots, exactly like the FsdKickStartDelay seam).

using System.Collections.Generic;
using System.Linq;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using Xunit;

namespace EdMoza.Harness.Tests
{
    public class HyperspaceSwayDeferTests
    {
        private const string ChargeName = "__fsd_charge";
        private const string TurbulenceXName = "__space_turbulence_x";
        private const string TurbulenceYName = "__space_turbulence_y";
        private const string EntryKickName = "__hyperspace_entry";

        private static IReadOnlyDictionary<string, object> Jump(string type)
            => new Dictionary<string, object> { ["JumpType"] = type };

        // Deterministic engine: fake clock we advance + no background delay timer
        // (landfall driven manually via TickDelayedOneShots). Returns (engine, now,
        // signals).
        private static (EffectEngine engine, List<Signal> signals, double now, Advance adv) Rig()
        {
            double now = 0.0;
            var engine = new EffectEngine(() => now, oneShotDelayCadence: TimeSpan.Zero);
            var signals = new List<Signal>();
            engine.Subscribe(signals.Add);
            return (engine, signals, now, (double s) => now += s);
        }
        private delegate void Advance(double seconds);

        [Fact]
        public void Hyperspace_Sway_And_Entry_Kick_Are_Deferred_To_Entry_Time()
        {
            // (a) BOTH the tunnel sway (X + Y) and the entry kick carry the SAME ~5s defer
            // ON a StartJump(Hyperspace): neither emits at t=0; both land at FsdEntryKickDelayMs.
            var (engine, signals, _, adv) = Rig();

            engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Hyperspace"));

            // Charge buzz engages immediately (3 signals); the sway + entry are silent.
            Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == ChargeName);
            Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceXName);
            Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceYName);
            Assert.DoesNotContain(signals, s => s.EffectName == EntryKickName);

            // Mid-delay: still nothing pending lands.
            adv(2.0);
            engine.TickDelayedOneShots();
            Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceXName);
            Assert.DoesNotContain(signals, s => s.EffectName == TurbulenceYName);
            Assert.DoesNotContain(signals, s => s.EffectName == EntryKickName);

            // At the entry-time landfall BOTH the sway axes AND the entry kick land together.
            adv(3.0);   // now at 5.0 == FsdEntryKickDelayMs
            engine.TickDelayedOneShots();
            var x = signals.Where(s => s.Operation == "send" && s.EffectName == TurbulenceXName).ToList();
            var y = signals.Where(s => s.Operation == "send" && s.EffectName == TurbulenceYName).ToList();
            Assert.Single(x);
            Assert.Single(y);
            Assert.Equal("x", x[0].Axis);
            Assert.Equal("y", y[0].Axis);
            Assert.Contains(signals, s => s.Operation == "send" && s.EffectName == EntryKickName);

            // The deferred engage carries the LANDFALL clock, not the schedule time.
            Assert.True(x[0].EmittedAtSec >= EffectTuning.FsdEntryKickDelayMs / 1000.0 - 0.0001);
        }

        [Fact]
        public void Charge_Buzz_Still_Engages_Immediately_On_StartJump()
        {
            // (b) The defer must NOT leak to the charge buzz (or any other voice): the
            // charge IS the spool feel and declares itself the instant StartJump lands.
            var (engine, signals, _, _) = Rig();

            engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Hyperspace"));

            // Exactly the 3 charge signals (register + send + start), ALL immediate.
            Assert.Equal(3, signals.Count);
            Assert.All(signals, s => Assert.Equal(ChargeName, s.EffectName));
            Assert.Contains(engine.ActiveBlocks(), kv => kv.Key == ChargeName);

            // A SUPERCRUISE start engages ONLY the charge too (no sway, ever).
            var (eng2, sig2, _, _) = Rig();
            eng2.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Supercruise"));
            Assert.Equal(3, sig2.Count);
            Assert.DoesNotContain(sig2, s => s.EffectName == TurbulenceXName);
            Assert.DoesNotContain(sig2, s => s.EffectName == TurbulenceYName);
        }

        [Fact]
        public void Sway_Still_Releases_At_FSDJump_Arrival()
        {
            // (c) Unchanged release: once engaged, the tunnel sway releases BOTH axes at
            // FSDJump arrival — the figure releases whole, no stuck single-axis force.
            var (engine, signals, _, adv) = Rig();

            engine.HandleJournalEvent("StartJump", observedAt: 0.0, extra: Jump("Hyperspace"));
            adv(EffectTuning.FsdEntryKickDelayMs / 1000.0);
            engine.TickDelayedOneShots();   // land the deferred tunnel sway
            int xBlock = engine.ActiveBlocks()[TurbulenceXName];
            int yBlock = engine.ActiveBlocks()[TurbulenceYName];
            signals.Clear();

            engine.HandleJournalEvent("FSDJump", observedAt: 5.0);

            var releases = signals.Where(s => s.Operation == "release").ToList();
            Assert.Contains(releases, r => r.EffectName == TurbulenceXName && r.EffectBlock == xBlock);
            Assert.Contains(releases, r => r.EffectName == TurbulenceYName && r.EffectBlock == yBlock);
            Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceXName));
            Assert.False(engine.ActiveBlocks().ContainsKey(TurbulenceYName));
        }
    }
}