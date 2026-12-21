// t_43f966d9: the Diagnostics WEAPONS block's tap-state readout.
//
// The twelve install states from the re-scoped W4 (R3.8) had no UI surface; the panel showed only
// a tap-age string, so Bypassed / AccessDenied / ProtocolMismatch looked identical to a healthy
// tap. These tests pin the readout contract:
//   * every one of the twelve states has its own copy, severity and operator action (R3.8);
//   * the accessor is the SINGLE seam: a reported state wins, and when nothing was reported the
//     readout says so explicitly (no state is ever invented from a default);
//   * tap age / heartbeat are surfaced as OBSERVED evidence, never as a guessed state;
//   * Bypassed / AccessDenied / ProtocolMismatch are visually distinct from a healthy tap.

using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Weapons.Tests;

public class TapStateReadoutTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    // ---- the vocabulary ------------------------------------------------------------------

    [Fact]
    public void Vocabulary_Contains_All_Twelve_W4_Install_States()
    {
        string[] twelve =
        {
            TapStates.NotInstalled, TapStates.InstalledNotLoaded, TapStates.Running, TapStates.Stale,
            TapStates.InstallFailed, TapStates.AccessDenied, TapStates.ProxyConflict,
            TapStates.ProtocolMismatch, TapStates.MapStale, TapStates.AttributionUnavailable,
            TapStates.GameVersionUnknown, TapStates.SecondInstance,
        };

        Assert.Equal(12, twelve.Length);
        Assert.Equal(12, twelve.Distinct().Count());
        foreach (var tag in twelve)
        {
            Assert.True(TapStates.TryGet(tag, out var info), $"'{tag}' must be in the vocabulary");
            Assert.Equal(tag, info!.Tag);
            Assert.False(string.IsNullOrWhiteSpace(info.Description), $"{tag}: needs its own copy");
            Assert.False(string.IsNullOrWhiteSpace(info.Action), $"{tag}: needs its own operator action");
        }
    }

    [Fact]
    public void Every_State_Has_Its_Own_Copy_And_Action()
    {
        var infos = TapStates.All;
        Assert.Equal(infos.Count, infos.Select(i => i.Tag).Distinct().Count());
        Assert.Equal(infos.Count, infos.Select(i => i.Description).Distinct().Count());
        Assert.Equal(infos.Count, infos.Select(i => i.Action).Distinct().Count());
    }

    [Fact]
    public void Bypassed_Is_A_Known_Reported_Status()
    {
        // R3.8 §6: where the hooks cannot resolve, the tap installs nothing and writes a
        // machine-readable "Bypassed" status. It must never look like a working tap.
        Assert.True(TapStates.TryGet("Bypassed", out var info));
        Assert.Equal(DiagnosticsSeverity.Error, info!.Severity);
    }

    [Theory]
    [InlineData(TapStates.Bypassed)]
    [InlineData(TapStates.AccessDenied)]
    [InlineData(TapStates.ProtocolMismatch)]
    public void Unhealthy_States_Are_Distinct_From_A_Healthy_Tap(string tag)
    {
        var reading = TapStateReadout.Read(new TapStateFacts(ReportedState: tag), Now);
        var healthy = TapStateReadout.Read(new TapStateFacts(ReportedState: TapStates.Running), Now);

        Assert.True(reading.IsReported);
        Assert.False(reading.IsHealthy);
        Assert.NotEqual(DiagnosticsSeverity.Ok, reading.Severity);
        Assert.NotEqual(healthy.Tag, reading.Tag);
        Assert.NotEqual(healthy.Description, reading.Description);
        Assert.NotEqual(healthy.Severity, reading.Severity);
    }

    [Fact]
    public void Running_Is_The_Only_Healthy_Reported_State()
    {
        var healthy = TapStateReadout.Read(new TapStateFacts(ReportedState: TapStates.Running), Now);
        Assert.True(healthy.IsHealthy);
        Assert.Equal(DiagnosticsSeverity.Ok, healthy.Severity);

        foreach (var info in TapStates.All.Where(i => i.Tag != TapStates.Running))
        {
            var reading = TapStateReadout.Read(new TapStateFacts(ReportedState: info.Tag), Now);
            Assert.False(reading.IsHealthy, $"'{info.Tag}' must never read as a healthy tap");
        }
    }

    // ---- the single accessor: reported vs not reported ------------------------------------

    [Fact]
    public void Reported_State_Wins_And_Is_Marked_From_The_State_Machine()
    {
        var reading = TapStateReadout.Read(
            new TapStateFacts(ReportedState: TapStates.AccessDenied, TapLogLastWriteUtc: Now.AddSeconds(-1)), Now);

        Assert.Equal(TapStates.AccessDenied, reading.Tag);
        Assert.True(reading.IsReported);
        Assert.Equal(TapStateReadout.SourceStateMachine, reading.Source);
    }

    [Fact]
    public void Nothing_Observed_Reads_As_Not_Reported_Not_As_A_Default_State()
    {
        var reading = TapStateReadout.Read(new TapStateFacts(), Now);

        Assert.Equal(TapStates.NotReported, reading.Tag);
        Assert.False(reading.IsReported);
        Assert.False(reading.IsHealthy);
        Assert.Equal(DiagnosticsSeverity.Unknown, reading.Severity);
        Assert.Equal(TapStateReadout.SourceNotReported, reading.Source);
        Assert.Contains("not reported", reading.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("not observed", reading.TapAgeText);
        Assert.Equal("not reported", reading.HeartbeatText);
    }

    [Fact]
    public void Null_Facts_Read_As_Not_Reported()
    {
        var reading = TapStateReadout.Read(null, Now);
        Assert.Equal(TapStates.NotReported, reading.Tag);
        Assert.False(reading.IsReported);
    }

    [Fact]
    public void Observed_Tap_Age_Is_Surfaced_But_Never_Become_A_Guessed_State()
    {
        // Until W4's state machine lands the readout shows the OBSERVED tap age. That evidence
        // must not be promoted into a "Running"/"Stale" claim the runtime never made.
        var reading = TapStateReadout.Read(
            new TapStateFacts(TapLogPresent: true, TapLogLastWriteUtc: Now.AddSeconds(-3)), Now);

        Assert.Equal(TapStates.NotReported, reading.Tag);
        Assert.False(reading.IsReported);
        Assert.Equal(TimeSpan.FromSeconds(3), reading.TapAge);
        Assert.Equal("3.0 s ago", reading.TapAgeText);
        Assert.Contains("tap log", reading.Evidence);
    }

    [Fact]
    public void Missing_Tap_Log_Is_Stated_As_Evidence_Not_As_NotInstalled()
    {
        var reading = TapStateReadout.Read(new TapStateFacts(TapLogPresent: false), Now);

        Assert.Equal(TapStates.NotReported, reading.Tag);
        Assert.Contains("no tap log", reading.Evidence);
        Assert.DoesNotContain(TapStates.NotInstalled, reading.Evidence);
    }

    [Fact]
    public void Reported_Heartbeat_Age_Is_Surfaced_And_Not_Reported_When_Absent()
    {
        var withBeat = TapStateReadout.Read(
            new TapStateFacts(ReportedState: TapStates.Running, HeartbeatUtc: Now.AddMilliseconds(-400)), Now);
        Assert.Equal(TimeSpan.FromMilliseconds(400), withBeat.HeartbeatAge);
        Assert.Equal("0.4 s ago", withBeat.HeartbeatText);

        var without = TapStateReadout.Read(new TapStateFacts(ReportedState: TapStates.Running), Now);
        Assert.Null(without.HeartbeatAge);
        Assert.Equal("not reported", without.HeartbeatText);
    }

    [Fact]
    public void An_Unrecognised_Reported_Tag_Is_Never_Mapped_To_A_Healthy_State()
    {
        var reading = TapStateReadout.Read(new TapStateFacts(ReportedState: "SomeFutureState"), Now);

        Assert.Equal("SomeFutureState", reading.Tag);  // surfaced verbatim, never silently dropped
        Assert.False(reading.IsReported);              // this build does not know it
        Assert.False(reading.IsHealthy);
        Assert.NotEqual(DiagnosticsSeverity.Ok, reading.Severity);
        Assert.Contains("unrecognised", reading.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Blank_Reported_State_Is_Treated_As_Not_Reported()
    {
        var reading = TapStateReadout.Read(new TapStateFacts(ReportedState: "   "), Now);
        Assert.Equal(TapStates.NotReported, reading.Tag);
        Assert.False(reading.IsReported);
    }
}
