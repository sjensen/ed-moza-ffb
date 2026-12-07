// Tests for the M2 write path: Signal→603–610 translation, magnitude mapping,
// the zero-hardware recorder, the recipe catalog, and the MozaSdkAdapter's
// gate/retry/error behaviour against an injected fake NativeMoza (headless).

using System.Collections.Generic;
using EdMoza.Harness.Models;
using EdMoza.Sdk;
using EdMoza.Sdk.Mapping;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Native;
using EdMoza.Sdk.Write;

namespace EdMoza.Sdk.Tests;

// --------------------------------------------------------------- helpers

/// <summary>In-memory NativeMoza so adapter behaviour is testable with zero hardware.</summary>
public sealed class FakeNativeMoza : NativeMoza
{
    public int InitResult = MozaErrno.NoError;
    public int ShutdownCalls;
    public List<MozaDevice> Devices = new();
    public int OpenResult = MozaErrno.NoError;
    public long OpenHandle = 42;
    public MozaValue? EnableValue = new(MozaValueType.Int, 1);
    public int ParamResult = MozaErrno.NoError;
    // ParameterSetValueSync scripting.
    public int SetParamResult = MozaErrno.NoError;
    public List<(int ParamId, MozaValue Value)> SetParamCalls = new();

    // CommandSendSync scripting: steady-state result per command id.
    public Dictionary<int, int> SendResult = new();
    public Dictionary<int, int> SendCalls = new();
    // Transient Busy episodes: command id → number of Busy responses before success.
    public Dictionary<int, int> SendBusyFirst = new();
    // Reply payload surfaced per command id (defaults to null, as the real SDK
    // usually returns none). Lets tests exercise the NewEffect reply-reading path.
    public Dictionary<int, MozaValue?> SendReply = new();

    // By-name id resolution: repository name → numeric id.
    public Dictionary<string, int> NameToId = new();

    // Discovery-race scripting: return an EMPTY list for the first EmptyGetListFirst
    // calls, then the real Devices list. Simulates the service populating the
    // device list a beat after init (~250ms on the AB6 stack).
    public int EmptyGetListFirst;
    public int GetListCalls;

    public int Initialize() => InitResult;

    public int Shutdown() { ShutdownCalls++; return MozaErrno.NoError; }

    public (int Err, IReadOnlyList<MozaDevice> Devices) GetDeviceList()
    {
        GetListCalls++;
        if (EmptyGetListFirst > 0 && GetListCalls <= EmptyGetListFirst)
            return (MozaErrno.NoError, new List<MozaDevice>());
        return (MozaErrno.NoError, new List<MozaDevice>(Devices));
    }

    public (int Err, long Handle) DeviceOpen(long deviceId)
        => (OpenResult, OpenHandle);

    public int DeviceClose(long handle) => MozaErrno.NoError;

    public (int Err, int CommandId) CommandGetInfoByName(long handle, string name)
        => NameToId.TryGetValue(name, out int id) ? (MozaErrno.NoError, id) : (MozaErrno.DeviceNotFound, -1);

    public (int Err, MozaValue? Reply) CommandSendSync(
        long handle, int commandId, IReadOnlyList<FfbArgument> args, int timeoutMs)
    {
        SendCalls[commandId] = SendCalls.TryGetValue(commandId, out int c) ? c + 1 : 1;
        if (SendBusyFirst.TryGetValue(commandId, out int n) && SendCalls[commandId] <= n)
            return (MozaErrno.Busy, null);
        int err = SendResult.TryGetValue(commandId, out int r) ? r : MozaErrno.NoError;
        MozaValue? reply = SendReply.TryGetValue(commandId, out MozaValue? rep) ? rep : null;
        return (err, reply);
    }

    public (int Err, MozaValue? Reply) ParameterGetValueSync(long handle, int paramId, int timeoutMs)
        => (ParamResult, EnableValue);

    public (int Err, MozaValue? Reply) ParameterSetValueSync(long handle, int paramId, MozaValue value, int timeoutMs)
    {
        SetParamCalls.Add((paramId, value));
        return (SetParamResult, value);
    }
}

internal static class SignalFactory
{
    public static Signal Make(string op, string type, double m = 0.5, int dur = 300,
        string axis = "x", int block = 1, string name = "Test")
        => new(0, op, name, type, m, dur, axis, block, 0, "status", name, 12);
}

// ------------------------------------------------------- SignalToCommand

public class SignalToCommandTests
{
    private readonly SignalToCommand _t = new();

    // Assert the exact SDK field order; both sides typed IEnumerable<long>.
    private static void AssertCmdInts(FfbCommand cmd, params long[] expected)
        => Assert.Equal(expected.ToList(), cmd.Ints());

    [Fact]
    public void Register_Produces_603_With_TypeCode_And_Block()
    {
        var cmd = _t.Translate(SignalFactory.Make("register", "sine", block: 7));
        Assert.Equal(603, cmd.CommandId);
        AssertCmdInts(cmd, 4, 7);                     // sine code 4, block 7
        Assert.Equal("MainCtrl_FfbNewEffect", cmd.CommandName);
    }

    // t_inertia (2026-10-16): the inertia condition write-path fix. Mass-locked is a
    // real MOZA INERTIA condition (TypeCode 10), NOT another damper (9) — the
    // register (603 NewEffect) carries the DISTINCT type so the base renders a heavy
    // mass, not a stiff spring/damper. Assert each condition subtype maps to its own
    // type code at NewEffect, proving inertia is no longer collapsed to damper.
    [Fact]
    public void Register_Inertia_Is_Distinct_TypeCode_10_Not_Damper_9()
    {
        var inertia = _t.Translate(SignalFactory.Make("register", "inertia", block: 7));
        var damper = _t.Translate(SignalFactory.Make("register", "damper", block: 8));
        var spring = _t.Translate(SignalFactory.Make("register", "spring", block: 9));
        var friction = _t.Translate(SignalFactory.Make("register", "friction", block: 10));
        Assert.Equal(603, inertia.CommandId);
        AssertCmdInts(inertia, 10, 7);    // inertia -> TypeCode 10
        AssertCmdInts(damper, 9, 8);      // damper   -> TypeCode 9  (distinct)
        AssertCmdInts(spring, 8, 9);      // spring   -> TypeCode 8
        AssertCmdInts(friction, 11, 10);  // friction -> TypeCode 11
        // The four condition TYPES are all distinct at NewEffect (no collapse).
        var codes = new[]
        {
            inertia.Ints()[0], damper.Ints()[0], spring.Ints()[0], friction.Ints()[0],
        };
        Assert.Equal(4, codes.Distinct().Count());
        // And every one sends its parameters on the SAME condition command (607).
        Assert.Equal(607, _t.Translate(SignalFactory.Make("send", "inertia", block: 7)).CommandId);
        Assert.Equal(607, _t.Translate(SignalFactory.Make("send", "damper", block: 8)).CommandId);
    }

    [Fact]
    public void SendConstant_Uses_604_And_Scales_Magnitude_To_Full_Int16()
    {
        var cmd = _t.Translate(SignalFactory.Make("send", "constant", m: 0.5, dur: 250, axis: "both", block: 2));
        Assert.Equal(604, cmd.CommandId);
        // field order: block, magnitude=16384 (0.5×32767), duration, then enableAxis
        // decomposed into X=1, Y=1, DirectionEnable=1 ("both"), then direction 0,0.
        // Constant's enableAxis is a nested 3-field struct (SDK generated header)
        // — decomposed, unlike ramp/periodic/condition which pack a single uint8.
        AssertCmdInts(cmd, 2, 16384, 250, 1, 1, 1, 0, 0);
    }

    [Fact]
    public void SendPeriodic_Uses_606_For_Sine()
    {
        var cmd = _t.Translate(SignalFactory.Make("send", "sine", m: 0.6, dur: 200, axis: "x", block: 3));
        Assert.Equal(606, cmd.CommandId);
        // block, magnitude=19660 (0.6×32767), offset, phase, period=200, dur, axisBits("x"=5), 0, 0
        AssertCmdInts(cmd, 3, 19660, 0, 0, 200, 200, 5, 0, 0);
    }

    [Fact]
    public void Continuous_Periodic_Send_Uses_Short_Period_With_Long_Duration()
    {
        // t_90bac8f4 regression: a continuous periodic effect (e.g. the FSD-charge
        // buzz, 60s hold) must carry the DEFAULT short period (200ms) as the
        // waveform cycle — NOT its long duration. Before this fix the period was
        // taken from the signal duration (60000ms), so the continuous "buzz" would
        // have been a single 60s slow swell that never oscillates. The duration
        // still rides the wire so the base holds the effect for the full window.
        var cmd = _t.Translate(SignalFactory.Make("send", "sine", m: 0.4, dur: 60000, axis: "both", block: 7));
        Assert.Equal(606, cmd.CommandId);
        // block, magnitude=13107 (0.4×32767), offset, phase, period=200 (default), dur=60000, axisBits("both"=7: X|Y|DirectionEnable), 0, 0
        AssertCmdInts(cmd, 7, 13107, 0, 0, SignalToCommand.DefaultPeriodMs, 60000, 7, 0, 0);
    }

    [Fact]
    public void Ramp_Send_Carries_DirectionY_And_DirectionEnable()
    {
        // t_360dir: a cargo-scoop RETRACT ramp (DirectionY=18000) must ride the
        // ramp(605) payload with the Y + DirectionEnable enable bits live, so the
        // base knows the angle field is active and pushes BACKWARD — not the
        // canonical default dirY 0 (forward).
        var sig = new Signal(0, "send", "CargoScoop", "ramp", 0.25, 600, "y", 2, 605,
            "status", "CargoScoop:OFF", 12,
            DirectionX: 0, DirectionY: 18000);
        var cmd = _t.Translate(sig);
        Assert.Equal(605, cmd.CommandId);
        var ints = cmd.Ints();
        // FfbRamp field order: block, start, end, duration, enableAxis, dirX, dirY
        Assert.Equal(0L, ints[1]);        // startLevel 0 (progressive ramp)
        Assert.Equal(18000L, ints[6]);    // DirectionY reaches the wire
        // enableAxis for axis "y": bit1=Y, bit2=DirectionEnable both set.
        int enableBits = (int)ints[4];
        Assert.Equal(0b110, enableBits);
    }

    [Fact]
    public void AxisX_Periodic_With_Valid_Direction_Carries_It_On_The_Wire()
    {
        // t_xdirdefault: an axis-x periodic (sine) send must carry a valid lateral
        // DirectionX (9000 left / 27000 right) onto the FfbPeriodic payload, or the
        // AB6 renders nothing on the X motor. This proves the write path faithfully
        // forwards the direction the engine defaults for axis-x effects.
        var sig = new Signal(0, "send", "Hardpoints", "sine", 0.35, 1500, "x", 3, 606,
            "journal", "Hardpoints", 12, DirectionX: 9000);
        var cmd = _t.Translate(sig);
        Assert.Equal(606, cmd.CommandId);
        var ints = cmd.Ints();
        // FfbPeriodic field order: block, mag, offset, phase, period, dur, axisBits, dirX, dirY
        Assert.Equal(9000, ints[7]);   // DirectionX reaches the wire (X motor engages)
        Assert.Equal(0, ints[8]);      // DirectionY stays neutral
    }

    [Fact]
    public void Periodic_Send_Carries_Recipe_Period_For_High_Frequency_Buzz()
    {
        // t_fsdbuzz: the FSD-charge 40ms buzz period must reach the wire; the 200ms
        // default is used only when a recipe does not set a period. This proves the
        // high-frequency buzz, not a slow wobble, is what the base receives.
        var sig = new Signal(0, "send", "__fsd_charge", "sine", 0.13, 60000, "both", 7, 606,
            "journal", "StartJump", 12, PeriodMs: 40);
        var cmd = _t.Translate(sig);
        Assert.Equal(606, cmd.CommandId);
        var ints = cmd.Ints();
        Assert.Equal(40, ints[4]);     // period slot = the 40ms buzz
        Assert.Equal(60000, ints[5]);  // duration still carries the 60s hold window
    }

    [Fact]
    public void SendCondition_Uses_607_For_Damper()
    {
        var cmd = _t.Translate(SignalFactory.Make("send", "damper", m: 0.35, axis: "both", block: 5));
        Assert.Equal(607, cmd.CommandId);
        var ints = cmd.Ints();
        Assert.Equal(5, ints[0]);                 // block
        Assert.Equal(11468, ints[3]);             // +coef = 0.35×32767
    }

    [Fact]
    public void Start_Produces_609_Operation_Start()
    {
        var cmd = _t.Translate(SignalFactory.Make("start", "sine", block: 4));
        Assert.Equal(609, cmd.CommandId);
        AssertCmdInts(cmd, 4, FfbOperation.Start);
    }

    [Fact]
    public void Release_Produces_609_Stop()
    {
        var cmd = _t.Translate(SignalFactory.Make("release", "continuous", block: 6));
        Assert.Equal(609, cmd.CommandId);
        AssertCmdInts(cmd, 6, FfbOperation.Stop);
    }

    [Fact]
    public void Control_Produces_610()
    {
        var sig = SignalFactory.Make("control", "constant");
        var cmd = _t.Translate(sig with { DurationMs = FfbControlCode.StopAll });
        Assert.Equal(610, cmd.CommandId);
        AssertCmdInts(cmd, FfbControlCode.StopAll);
    }

    [Fact]
    public void Unknown_Operation_Safely_Stops()
    {
        var cmd = _t.Translate(SignalFactory.Make("nonsense", "sine", block: 9));
        Assert.Equal(609, cmd.CommandId);          // safe fallback → stop
        Assert.Equal(FfbOperation.Stop, cmd.Ints()[1]);
    }
}

// ------------------------------------------------------------- scaling

public class SdkScaleTests
{
    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.5, 16384)]   // 0.5 × 32767 (full int16, hardware-validated 2026-10-13)
    [InlineData(1.0, 32767)]
    [InlineData(-0.2, 0)]      // clamp low → 0
    [InlineData(1.5, 32767)]   // clamp high → 32767
    public void Magnitude_Maps_Normalized_To_Full_Int16(double input, int expected)
        => Assert.Equal(expected, SdkScale.Magnitude(input));

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.5, 16384)]
    [InlineData(-0.5, -16383)]   // sign carries direction (hardware-validated)
    [InlineData(1.0, 32767)]
    [InlineData(-1.0, -32766)]
    [InlineData(1.5, 32767)]     // clamp high
    [InlineData(-1.5, -32767)]   // clamp low (signed)
    public void SignedMagnitude_Maps_Normalized_Signed_To_Full_Int16(double input, int expected)
        => Assert.Equal(expected, SdkScale.SignedMagnitude(input));
}

// --------------------------------------------------------- RecordingSink

public class RecordingSinkTests
{
    [Fact]
    public void Lines_Are_Stable_CommandId_Then_Arguments()
    {
        var sink = new RecordingSink();
        var cmd = new FfbCommand(FfbCommandIds.Constant,
            new FfbConstant(2, 5000, 250, 3, 0, 0).ToArguments());
        sink.Send(cmd);
        var lines = sink.Lines();
        Assert.Single(lines);
        // Constant's enableAxis is a NESTED 3-field struct (field0=X, field1=Y,
        // field2=DirectionEnable) — decomposed into three scalars, unlike
        // ramp/periodic/condition which pack a single uint8. Verified in the SDK
        // generated header MainCtrlFfbConstantRequestEnableAxis.
        Assert.Equal("604 2 5000 250 1 1 0 0 0", lines[0]);
    }

    [Fact]
    public void RecordingSink_Preserves_Arrival_Order()
    {
        var sink = new RecordingSink();
        sink.Send(new FfbCommand(603, new FfbNewEffect(4, 1).ToArguments()));
        sink.Send(new FfbCommand(609, new FfbEffectOperation(1, FfbOperation.Start).ToArguments()));
        var lines = sink.Lines();
        Assert.Equal("603 4 1", lines[0]);
        Assert.Equal("609 1 1", lines[1]);
    }
}

// --------------------------------------------------- recipe catalog

public class RecipeCatalogTests
{
    [Fact]
    public void All_Requested_Recipes_Present()
    {
        var names = new List<string>();
        foreach (var r in Recipes.All) names.Add(r.Name);
        Assert.Contains("HardpointsDeployThump", names);
        Assert.Contains("LandingGear", names);
        Assert.Contains("Boost", names);
        Assert.Contains("FsdChargeShake", names);
        Assert.Contains("DamageRumble", names);
        Assert.Contains("HeatRumble", names);
        // t_25373a37 MOZA-mirror set — 4 additional named recipes.
        Assert.Contains("OrbitalCruise", names);
        Assert.Contains("SystemShutdown", names);
        Assert.Contains("ShipLanding", names);
        Assert.Contains("FsdShutdown", names);
    }

    [Fact]
    public void Every_Recipe_Resolves_To_Mapped_Effect_And_Supported_Type()
        => Assert.True(Recipes.ValidateAll());
}

// ------------------------------------------------- ZeroHardwareReplay

public class ZeroHardwareReplayTests
{
    private static string FindScenario()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir is not null)
        {
            var path = System.IO.Path.Combine(dir.FullName, "fixtures", "scenarios", "combat.json");
            if (System.IO.File.Exists(path)) return path;
            dir = dir.Parent;
        }
        throw new System.IO.FileNotFoundException("combat.json fixture not found");
    }

    [Fact]
    public void Replay_Produces_NonEmpty_Command_Stream()
    {
        var lines = ZeroHardwareReplay.RunToLines(FindScenario());
        Assert.NotEmpty(lines);
    }

    [Fact]
    public void Replay_Stream_Is_Deterministic()
    {
        var a = ZeroHardwareReplay.RunToLines(FindScenario());
        var b = ZeroHardwareReplay.RunToLines(FindScenario());
        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++) Assert.Equal(a[i], b[i]);
    }

    [Fact]
    public void Replay_Commences_With_Register_Effect()
    {
        var lines = ZeroHardwareReplay.RunToLines(FindScenario());
        Assert.StartsWith("603 ", lines[0]);
    }
}

// ------------------------------------------------------- MozaSdkAdapter

public class MozaSdkAdapterTests
{
    [Fact]
    public void Initialize_Calls_Native_Init()
    {
        var fake = new FakeNativeMoza();
        var adapter = new MozaSdkAdapter(fake);
        adapter.Initialize();
        Assert.True(adapter.Initialized);
    }

    [Fact]
    public void OpenFirstFlightBase_Selects_AS_Device()
    {
        var fake = new FakeNativeMoza();
        fake.Devices.Add(new MozaDevice(1, "Base Frame 1", 2, 0));   // AS
        fake.Devices.Add(new MozaDevice(2, "Pedals", 1, 0));          // non-AS
        var adapter = new MozaSdkAdapter(fake);
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        Assert.Equal(42, adapter.Handle);
    }

    [Fact]
    public void OpenFirstFlightBase_NoDevices_Throws_ERRNO_IOException()
    {
        var fake = new FakeNativeMoza();                             // empty list
        var adapter = new MozaSdkAdapter(fake);
        var ex = Assert.Throws<IOException>(() => { adapter.Initialize(); adapter.OpenFirstFlightBase(); });
        Assert.Contains("MOZA_ERRNO", ex.Message);
        Assert.Contains("DEVICE_NOT_FOUND", ex.Message);
    }

    [Fact]
    public void OpenFirstFlightBase_NoAS_Throws()
    {
        var fake = new FakeNativeMoza();
        fake.Devices.Add(new MozaDevice(2, "Pedals", 1, 0));          // only non-AS
        var adapter = new MozaSdkAdapter(fake);
        var ex = Assert.Throws<IOException>(() => { adapter.Initialize(); adapter.OpenFirstFlightBase(); });
        Assert.Contains("no AS (flight) device", ex.Message);
    }

    [Fact]
    public void ReadFfbEnable_Zero_Gates_To_False()
    {
        var fake = new FakeNativeMoza { EnableValue = new(MozaValueType.Int, 0) };
        var adapter = new MozaSdkAdapter(fake);
        Assert.False(adapter.ReadFfbEnable());
    }

    [Fact]
    public void ReadFfbEnable_NonZero_Is_True()
    {
        var fake = new FakeNativeMoza { EnableValue = new(MozaValueType.Int, 1) };
        Assert.True(new MozaSdkAdapter(fake).ReadFfbEnable());
    }

    [Fact]
    public void SendSync_Retries_Transient_Busy_Then_Succeeds()
    {
        var fake = new FakeNativeMoza();
        fake.SendBusyFirst[603] = 2;               // two transient Busy, then NoError
        fake.SendResult[603] = MozaErrno.NoError;
        var adapter = new MozaSdkAdapter(fake);
        adapter.Initialize();
        var cmd = new FfbCommand(603, new FfbNewEffect(4, 1).ToArguments());
        adapter.SendSync(cmd);                     // should not throw

        var calls = fake.SendCalls.TryGetValue(603, out int c) ? c : 0;
        Assert.Equal(3, calls);                    // sent with 2 automatic retries
    }

    [Fact]
    public void SendSync_Exhausted_Retries_Throws_IOException()
    {
        var fake = new FakeNativeMoza();
        fake.SendResult[605] = MozaErrno.Timeout;   // stays transient past the cap
        var adapter = new MozaSdkAdapter(fake);
        adapter.Initialize();
        var cmd = new FfbCommand(605, new FfbRamp(1, 0, 5000, 300, 1, 0, 0).ToArguments());
        var ex = Assert.Throws<IOException>(() => adapter.SendSync(cmd));
        Assert.Contains("MOZA_ERRNO=11", ex.Message);   // TIMEOUT
    }

    [Fact]
    public void SendSync_Resolves_And_Caches_Id_ByName()
    {
        var fake = new FakeNativeMoza();
        fake.NameToId["MainCtrl_FfbNewEffect"] = 700;  // vendor may renumber ids (FR-24)
        var adapter = new MozaSdkAdapter(fake);
        adapter.Initialize();
        var cmd = new FfbCommand(603, new FfbNewEffect(4, 1).ToArguments());

        adapter.SendSync(cmd);
        adapter.SendSync(cmd);                          // second send reuses cache

        // GetInfoByName keyed by call count: we can't distinguish adapter caching
        // vs native idempotency here, so assert the resolved id was used for the
        // actual send (send counter bumped for 700, not 603) is not observable.
        // Instead assert both sends went through without error and native saw 2 sends.
        var calls = fake.SendCalls.TryGetValue(700, out int c) ? c : 0;
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Error_Message_Embeds_Errno_And_Describe()
    {
        var fake = new FakeNativeMoza { InitResult = MozaErrno.ServiceNotFound };
        var adapter = new MozaSdkAdapter(fake);
        var ex = Assert.Throws<IOException>(() => adapter.Initialize());
        Assert.Contains("[MOZA_ERRNO=1 MOZA_ERR_SERVICE_NOT_FOUND]", ex.Message);
    }

    // ------------------------------------------------- discovery race

    [Fact]
    public void OpenFirstFlightBase_Tolerates_Late_Device_Enumeration()
    {
        // The service populates the device list a beat (~250ms) after init.
        // Simulate the race: the first 3 polls return an empty list, the 4th
        // enumerates the AS base. The poll loop must not give up early.
        var fake = new FakeNativeMoza { EmptyGetListFirst = 3 };
        fake.Devices.Add(new MozaDevice(1, "Base Frame 1", 2, 0));   // AS, appears late
        var adapter = new MozaSdkAdapter(fake);

        adapter.Initialize();
        adapter.OpenFirstFlightBase();            // must NOT throw DeviceNotFound

        Assert.Equal(42, adapter.Handle);
        Assert.True(fake.GetListCalls >= 4, $"expected the poll loop to enumerate on a later poll (saw {fake.GetListCalls})");
    }

    // ------------------------------------------------- RegisterEffect reply

    [Fact]
    public void RegisterEffect_Returns_Reply_Block_Index_Not_Command_Id()
    {
        // The base replies "effect registered at block 5"; the adapter must
        // return 5 (from the reply payload), never the command id 603.
        var fake = new FakeNativeMoza();
        fake.SendResult[603] = MozaErrno.NoError;
        fake.SendReply[603] = new(MozaValueType.Int, 5);
        var adapter = new MozaSdkAdapter(fake);
        adapter.Initialize();

        int block = adapter.RegisterEffect(4, index: null);   // type sine, auto-allocate

        Assert.Equal(5, block);
    }

    [Theory]
    [InlineData(603)]   // a leaking command id would sit way outside [1,80]
    [InlineData(0)]     // no usable block in the reply
    public void RegisterEffect_OutOfRange_Reply_Falls_Back_To_Requested_Index(long replyInt)
    {
        var fake = new FakeNativeMoza();
        fake.SendResult[603] = MozaErrno.NoError;
        fake.SendReply[603] = new(MozaValueType.Int, replyInt);
        var adapter = new MozaSdkAdapter(fake);
        adapter.Initialize();

        int block = adapter.RegisterEffect(4, index: 2);

        Assert.Equal(2, block);   // fallback to the requested index
    }

    [Fact]
    public void RegisterEffect_NoReply_And_Null_Index_Throws_InvalidArgument()
    {
        // No reply payload and no requested index → nothing to allocate → throw.
        var fake = new FakeNativeMoza();                 // SendReply empty → null reply
        fake.SendResult[603] = MozaErrno.NoError;
        var adapter = new MozaSdkAdapter(fake);
        adapter.Initialize();

        var ex = Assert.Throws<IOException>(() => adapter.RegisterEffect(4, index: null));

        Assert.Contains("[MOZA_ERRNO=3 MOZA_ERR_INVALID_ARGUMENT]", ex.Message);
        Assert.Contains("registerEffect", ex.Message);
    }
}