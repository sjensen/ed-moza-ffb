// W4 §R3.8 (t_cf045e18): the twelve-state machine.
//
// The machine derives exactly one reported state (or none) from observations ONLY. These tests pin
// the three acceptance clauses of the card:
//   * every one of the twelve states is reproducible on demand;
//   * no state reports Running without a heartbeat;
//   * no state reports a cause it did not observe (empty input => no state, not a default).

using EdMoza.Install;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Install.Tests;

public class TapStateMachineTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private static TapRingHeader Ring(DateTime? heartbeat, uint magic = 0x454D5450u, ushort version = 2) =>
        new(TapRingHeaderStatus.Read, @"C:\Users\pilot\AppData\Local\EDMozaTap\tap.bin",
            magic, version, 64, 1, heartbeat, 16448);

    // ---- every one of the twelve states is reproducible on demand -------------------------

    public static TheoryData<string> TwelveStates()
    {
        var data = new TheoryData<string>();
        foreach (var tag in TapStates.InstallStateTags) data.Add(tag);
        return data;
    }

    [Theory]
    [MemberData(nameof(TwelveStates))]
    public void Every_Install_State_Is_Reproducible_And_Derived_From_Its_Own_Inputs(string tag)
    {
        var decision = TapStateMachine.Derive(TapStateMachine.InputsFor(tag), Now);

        Assert.Equal(tag, decision.State);
        Assert.True(TapStates.TryGet(tag, out var info));
        Assert.Equal(info!.Severity, decision.Severity);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason), $"{tag}: needs a reason");

        // The rendered readout carries the state's own copy — never a generic fallback.
        var reading = TapStateReadout.Read(new TapStateFacts(ReportedState: decision.State), Now);
        Assert.Equal(tag, reading.Tag);
        Assert.True(reading.IsReported);
        Assert.Equal(info.Description, reading.Description);
        Assert.Equal(info.Action, reading.Action);
    }

    [Fact]
    public void InputsFor_Rejects_A_State_This_Build_Does_Not_Know()
    {
        Assert.Throws<ArgumentException>(() => TapStateMachine.InputsFor("SomeFutureState"));
    }

    [Fact]
    public void The_Twelve_Reproduced_States_Are_All_Distinct()
    {
        var states = TapStates.InstallStateTags
            .Select(tag => TapStateMachine.Derive(TapStateMachine.InputsFor(tag), Now).State)
            .ToArray();

        Assert.Equal(12, states.Length);
        Assert.Equal(12, states.Distinct().Count());
    }

    // ---- Running requires a heartbeat ------------------------------------------------------

    [Fact]
    public void Running_Is_Never_Reported_Without_A_Fresh_Heartbeat()
    {
        // Installed, a ring exists, but the tap never published a heartbeat.
        var neverBeated = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(heartbeat: null), Hooks: TapHookProbe.FullyResolved()), Now);
        Assert.NotEqual(TapStates.Running, neverBeated.State);

        // Installed, heartbeat stale beyond 2 s.
        var stale = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddSeconds(-10)), Hooks: TapHookProbe.FullyResolved()), Now);
        Assert.NotEqual(TapStates.Running, stale.State);

        // Fresh heartbeat is the only way to Running.
        var fresh = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddMilliseconds(-400)), Hooks: TapHookProbe.FullyResolved()), Now);
        Assert.Equal(TapStates.Running, fresh.State);
    }

    [Fact]
    public void A_Heartbeat_Exactly_Two_Seconds_Old_Is_Stale_Not_Running()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddSeconds(-2)), Hooks: TapHookProbe.FullyResolved()), Now);

        Assert.Equal(TapStates.Stale, decision.State);
    }

    [Fact]
    public void Running_Alone_Is_The_Only_Healthy_State()
    {
        foreach (var tag in TapStates.InstallStateTags)
        {
            var decision = TapStateMachine.Derive(TapStateMachine.InputsFor(tag), Now);
            if (tag == TapStates.Running) Assert.Equal(DiagnosticsSeverity.Ok, decision.Severity);
            else Assert.NotEqual(DiagnosticsSeverity.Ok, decision.Severity);
        }
    }

    // ---- no cause without an observation --------------------------------------------------

    [Fact]
    public void Nothing_Observed_Produces_No_State_At_All()
    {
        var decision = TapStateMachine.Derive(new TapStateInputs(), Now);

        Assert.Null(decision.State);
        Assert.Equal(DiagnosticsSeverity.Unknown, decision.Severity);
        Assert.Contains("no observation", decision.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(decision.Warnings);
    }

    [Fact]
    public void Bypassed_Is_Reported_Only_When_The_Tap_Log_Says_Zero_Hooks_Resolved()
    {
        var withHooks = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddSeconds(-30)),
                Hooks: TapHookProbe.FullyResolved()), Now);
        var bypassed = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddSeconds(-30)),
                Hooks: TapHookProbe.NoneResolved("PostEvent", "SetPosition")), Now);

        Assert.NotEqual(TapStates.Bypassed, withHooks.State);
        Assert.Equal(TapStates.Bypassed, bypassed.State);
        Assert.Contains("PostEvent", bypassed.Reason);
        Assert.Equal(DiagnosticsSeverity.Error, bypassed.Severity);
    }

    [Fact]
    public void A_Partially_Hooked_Tap_Is_Not_Reported_As_Bypassed()
    {
        var partial = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddMilliseconds(-200)),
                Hooks: TapHookProbe.PartiallyResolved(3, 1, "ExecuteActionOnEvent")), Now);

        Assert.Equal(TapStates.Running, partial.State);
        Assert.Contains(partial.Warnings, w => w.Contains("ExecuteActionOnEvent", StringComparison.Ordinal));
    }

    [Fact]
    public void ProtocolMismatch_Requires_A_Ring_That_Actually_Disagrees()
    {
        var wrongVersion = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddMilliseconds(-100), version: 3),
                Hooks: TapHookProbe.FullyResolved()), Now);
        var wrongMagic = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddMilliseconds(-100), magic: 0xDEADBEEF),
                Hooks: TapHookProbe.FullyResolved()), Now);
        var matching = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddMilliseconds(-100)),
                Hooks: TapHookProbe.FullyResolved()), Now);

        Assert.Equal(TapStates.ProtocolMismatch, wrongVersion.State);
        Assert.Equal(TapStates.ProtocolMismatch, wrongMagic.State);
        Assert.Equal(TapStates.Running, matching.State);
    }

    [Fact]
    public void An_Unreadable_Ring_Does_Not_Become_Any_State_It_Did_Not_Observe()
    {
        var unreadable = new TapRingHeader(TapRingHeaderStatus.Unreadable, "x", Reason: "short header (8 of 64 bytes)");

        var decision = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: unreadable, Hooks: TapHookProbe.FullyResolved()), Now);

        Assert.NotEqual(TapStates.ProtocolMismatch, decision.State);
        Assert.NotEqual(TapStates.Running, decision.State);
        Assert.Equal(TapStates.InstalledNotLoaded, decision.State);
        Assert.Contains(decision.Evidence, e => e.Contains("short header", StringComparison.Ordinal));
    }

    // ---- precedence -----------------------------------------------------------------------

    [Fact]
    public void An_Install_Access_Denial_Outranks_Everything_Else()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(InstallState: TapStates.AccessDenied, Installed: false,
                SecondInstance: true, MapStale: true, GameVersionUnknown: true), Now);

        Assert.Equal(TapStates.AccessDenied, decision.State);
    }

    [Fact]
    public void A_Foreign_Dll_In_The_Slot_Is_ProxyConflict_Even_When_A_Ring_Is_Beating()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(OccupiedByForeignDll: true, Installed: false,
                Ring: Ring(Now.AddMilliseconds(-100))), Now);

        Assert.Equal(TapStates.ProxyConflict, decision.State);
    }

    [Fact]
    public void Absence_Of_Our_Tap_Is_NotInstalled_Even_If_A_Ring_Exists()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(Installed: false, Ring: Ring(Now.AddMilliseconds(-100))), Now);

        Assert.Equal(TapStates.NotInstalled, decision.State);
        Assert.Contains("install", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_Second_Bridge_Instance_Outranks_A_Running_Tap()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddMilliseconds(-100)),
                Hooks: TapHookProbe.FullyResolved(), SecondInstance: true), Now);

        Assert.Equal(TapStates.SecondInstance, decision.State);
    }

    [Fact]
    public void AttributionUnavailable_Outranks_A_Running_Tap_Because_Haptics_Are_Off()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddMilliseconds(-100)),
                Hooks: TapHookProbe.FullyResolved(), ListenerObserved: false), Now);

        Assert.Equal(TapStates.AttributionUnavailable, decision.State);
        Assert.Equal(DiagnosticsSeverity.Error, decision.Severity);
        Assert.Contains("listener", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Listener_Not_Yet_Observed_On_A_Stale_Tap_Is_Stale_Because_That_Is_The_Observed_Cause()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddSeconds(-30)),
                Hooks: TapHookProbe.FullyResolved(), ListenerObserved: false), Now);

        Assert.Equal(TapStates.Stale, decision.State);
    }

    // ---- warning states -------------------------------------------------------------------

    [Fact]
    public void MapStale_Is_A_Warning_That_Still_Reports_Haptics_Run()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddMilliseconds(-100)),
                Hooks: TapHookProbe.FullyResolved(), MapStale: true), Now);

        Assert.Equal(TapStates.MapStale, decision.State);
        Assert.Equal(DiagnosticsSeverity.Warn, decision.Severity);
        Assert.True(TapStates.TryGet(decision.State!, out var info));
        Assert.Contains("warning", info!.Action, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("run", info.Action, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GameVersionUnknown_Is_Reported_As_A_Warning_State()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddMilliseconds(-100)),
                Hooks: TapHookProbe.FullyResolved(), GameVersionUnknown: true), Now);

        Assert.Equal(TapStates.GameVersionUnknown, decision.State);
        Assert.Equal(DiagnosticsSeverity.Warn, decision.Severity);
    }

    [Fact]
    public void A_Warning_That_Coexists_With_A_Blocking_State_Is_Reported_As_A_Warning_Not_As_The_State()
    {
        var decision = TapStateMachine.Derive(
            new TapStateInputs(Installed: true, Ring: Ring(Now.AddSeconds(-30)),
                Hooks: TapHookProbe.FullyResolved(), MapStale: true, GameVersionUnknown: true), Now);

        Assert.Equal(TapStates.Stale, decision.State);
        Assert.Contains(decision.Warnings, w => w.Contains(TapStates.MapStale, StringComparison.Ordinal));
        Assert.Contains(decision.Warnings, w => w.Contains(TapStates.GameVersionUnknown, StringComparison.Ordinal));
    }

    // ---- the harness -> facts bridge -------------------------------------------------------

    [Fact]
    public void A_Decision_Converts_To_The_Runtime_Facts_Without_Adding_A_Claim()
    {
        var decision = TapStateMachine.Derive(TapStateMachine.InputsFor(TapStates.Running), Now);

        var facts = TapStateMachine.ToFacts(decision, null, Now);

        Assert.Equal(TapStates.Running, facts.ReportedState);
        Assert.Equal(Now.AddMilliseconds(-400), facts.HeartbeatUtc);
    }

    [Fact]
    public void An_Unreported_Decision_Converts_To_Facts_With_No_Reported_State()
    {
        var decision = TapStateMachine.Derive(new TapStateInputs(), Now);

        var facts = TapStateMachine.ToFacts(decision, null, Now);

        Assert.Null(facts.ReportedState);
    }
}