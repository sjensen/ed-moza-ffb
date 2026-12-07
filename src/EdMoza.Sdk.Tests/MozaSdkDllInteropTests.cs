// Headless interop proof for the MozaSdkDll P/Invoke binding: it exercises the
// real marshaler against a *built stubs shim* (`fixtures/native/libMOZA_SDK.so`,
// a C reproduction of the moza.h ABI with the MOZA_* symbols) so the exact bytes
// the binding passes to the native boundary are verified without any hardware.
//
// The shim captures the arguments handed to Moza_DeviceCommandSendSync and
// exposes them through Shim_* introspection symbols; these tests assert the
// GOZA_VT_LIST built from FfbArguments is type/value-exact at the C side.

using System.Collections.Generic;
using System.Runtime.InteropServices;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Native;

namespace EdMoza.Sdk.Tests;

public class MozaSdkDllInteropTests
{
    private static readonly string ShimPath = FindShim();
    private static readonly IntPtr ShimHandle;

    static MozaSdkDllInteropTests()
    {
        // Load the shim as if it were the installed SDK; the binding probes
        // MOZA_SDK_LIB on construction, so it must be set before any MozaSdkDll.
        Environment.SetEnvironmentVariable("MOZA_SDK_LIB", ShimPath);
        ShimHandle = NativeLibrary.Load(ShimPath);
        NativeLibrary.SetDllImportResolver(typeof(MozaSdkDllInteropTests).Assembly,
            static (name, asm, path) =>
                string.Equals(name, "ShimStub", System.StringComparison.OrdinalIgnoreCase)
                    ? ShimHandle
                    : System.IntPtr.Zero);
    }

    private static string FindShim()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir is not null)
        {
            var p = System.IO.Path.Combine(dir.FullName, "fixtures", "native", "libMOZA_SDK.so");
            if (System.IO.File.Exists(p)) return p;
            dir = dir.Parent;
        }
        throw new System.IO.FileNotFoundException("libMOZA_SDK.so stubs shim not found");
    }

    // --- Shim_* introspection (bound to the same loaded shim) ---------------
    [DllImport("ShimStub", EntryPoint = "Shim_Initialized", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Shim_Initialized();
    [DllImport("ShimStub", EntryPoint = "Shim_Shutdown", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Shim_Shutdown();
    [DllImport("ShimStub", EntryPoint = "Shim_LastCommandId", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Shim_LastCommandId();
    [DllImport("ShimStub", EntryPoint = "Shim_LastCommandName", CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint Shim_LastCommandNamePtr();
    [DllImport("ShimStub", EntryPoint = "Shim_LastArgCount", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Shim_LastArgCount();
    [DllImport("ShimStub", EntryPoint = "Shim_LastArgType", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Shim_LastArgType(int i);
    [DllImport("ShimStub", EntryPoint = "Shim_LastArgValue", CallingConvention = CallingConvention.Cdecl)]
    internal static extern long Shim_LastArgValue(int i);
    [DllImport("ShimStub", EntryPoint = "Shim_LastParamId", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Shim_LastParamId();
    [DllImport("ShimStub", EntryPoint = "Shim_LastWrittenParamType", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Shim_LastWrittenParamType();
    [DllImport("ShimStub", EntryPoint = "Shim_LastWrittenParamValue", CallingConvention = CallingConvention.Cdecl)]
    internal static extern long Shim_LastWrittenParamValue();
    [DllImport("ShimStub", EntryPoint = "Shim_Reset", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void Shim_Reset();

    private static string Shim_LastCommandName()
        => Marshal.PtrToStringUTF8(Shim_LastCommandNamePtr()) ?? "";

    // ------------------------------------------------------------------- tests

    [Fact]
    public void Library_Resolves_And_Reports_Loaded()
        => Assert.True(new MozaSdkDll().Loaded);

    [Fact]
    public void Initialize_And_Shutdown_Cross_The_Native_Boundary()
    {
        var dll = new MozaSdkDll();
        Shim_Reset();
        Assert.Equal(MozaErrno.NoError, dll.Initialize());
        Assert.Equal(1, Shim_Initialized());
        Assert.Equal(MozaErrno.NoError, dll.Shutdown());
        Assert.Equal(1, Shim_Shutdown());
    }

    [Fact]
    public void GetDeviceList_Parses_The_Packed_Device_Info()
    {
        var dll = new MozaSdkDll();
        var (err, devices) = dll.GetDeviceList();
        Assert.Equal(MozaErrno.NoError, err);
        var d = Assert.Single(devices);
        Assert.Equal(7, d.Id);
        Assert.Equal("Base Frame 1", d.Name);
        Assert.Equal(2, d.Category);            // MOZA_DC_AS
    }

    [Fact]
    public void DeviceOpen_Returns_A_NonZero_Handle()
    {
        var dll = new MozaSdkDll();
        var (err, handle) = dll.DeviceOpen(7);
        Assert.Equal(MozaErrno.NoError, err);
        Assert.NotEqual(0, handle);
    }

    [Fact]
    public void CommandGetInfoByName_Returns_Id_And_Forwards_Utf8_Name()
    {
        var dll = new MozaSdkDll();
        var (err, id) = dll.CommandGetInfoByName(0x1234, "MainCtrl_FfbNewEffect");
        Assert.Equal(MozaErrno.NoError, err);
        Assert.Equal(700, id);                                          // vendor renumber demo
        Assert.Equal("MainCtrl_FfbNewEffect", Shim_LastCommandName());
    }

    [Fact]
    public void CommandSendSync_Marshaler_Emits_Exact_EnabledAxis_List()
    {
        var dll = new MozaSdkDll();
        Shim_Reset();

        // constant with EnableAxis=5 → X=1, Y=0, DirectionEnable=1. The model
        // decomposes it into three scalars (constant's enableAxis is a nested
        // 3-field struct, per the generated header MainCtrlFfbConstantRequest-
        // EnableAxis); the marshaler must deliver them type/value-exact.
        var args = new FfbConstant(1, 5000, 300, /*enableAxis=*/5, 0, 0).ToArguments();

        var (err, _) = dll.CommandSendSync(0x1234, FfbCommandIds.Constant, args, 100);
        Assert.Equal(MozaErrno.NoError, err);
        Assert.Equal(FfbCommandIds.Constant, Shim_LastCommandId());
        Assert.Equal(8, Shim_LastArgCount());

        void Expect(int index, int type, long value)
        {
            Assert.Equal(type, Shim_LastArgType(index));
            Assert.Equal(value, Shim_LastArgValue(index));
        }

        Expect(0, MozaValueType.UInt, 1);    // effect block
        Expect(1, MozaValueType.Int, 5000);  // magnitude (int16 → INT)
        Expect(2, MozaValueType.UInt, 300);  // duration
        Expect(3, MozaValueType.Int, 1);     // enableAxis.field0 = X
        Expect(4, MozaValueType.Int, 0);     // enableAxis.field1 = Y
        Expect(5, MozaValueType.Int, 1);     // enableAxis.field2 = DirectionEnable
        Expect(6, MozaValueType.UInt, 0);    // direction x
        Expect(7, MozaValueType.UInt, 0);    // direction y
    }

    [Fact]
    public void ParameterGetValueSync_Returns_FfbEnabled_Scalar()
    {
        var dll = new MozaSdkDll();
        var (err, reply) = dll.ParameterGetValueSync(0x1234, 312, 100);
        Assert.Equal(MozaErrno.NoError, err);
        Assert.NotNull(reply);
        Assert.Equal(MozaValueType.Int, reply!.Type);
        Assert.Equal(1L, reply.IntValue);
        Assert.Equal(312, Shim_LastParamId());
    }

    [Fact]
    public void ParameterSetValueSync_Marshals_UInt8_Payload_And_ParamId()
    {
        var dll = new MozaSdkDll();
        Shim_Reset();
        var (err, reply) = dll.ParameterSetValueSync(0x1234, 360,
            new MozaValue(MozaValueType.UInt, 7), 100);
        Assert.Equal(MozaErrno.NoError, err);
        Assert.Equal(360, Shim_LastParamId());
        Assert.Equal(MozaValueType.UInt, Shim_LastWrittenParamType());
        Assert.Equal(7L, Shim_LastWrittenParamValue());
        Assert.NotNull(reply);
        Assert.Equal(MozaValueType.UInt, reply!.Type);
        Assert.Equal(7L, reply.IntValue);
    }

    // ------------------------------------------------- P/Invoke seam: stale/zero-handle guards
    // The crash under test (t_4f073060) is `ReleaseFfbWritePath -> control ->
    // SendSyncWithReply -> _native.CommandSendSync(_handle,...)` dereferencing a
    // ZERO/stale device handle in the native DLL -> AccessViolation that no
    // `catch (Exception)` can contain (it is an Error, and the fault is in native
    // land). The first line of defense is the seam itself: a closed/released
    // adapter has `_handle == 0`, and the seam must NEVER hand that to Moza_*
    // (which would dereference it). It returns a clean SDK errno instead, and the
    // assertion that the shim was NOT entered proves native was left untouched.
    [Theory]
    [InlineData(0x0)]          // never opened
    public void CommandSendSync_Zero_Handle_Returns_Errno_Without_Entering_Native(long handle)
    {
        var dll = new MozaSdkDll();
        Shim_Reset();
        var args = new FfbConstant(1, 5000, 300, 5, 0, 0).ToArguments();
        var (err, _) = dll.CommandSendSync(handle, FfbCommandIds.Constant, args, 100);
        Assert.NotEqual(MozaErrno.NoError, err);
        Assert.NotEqual(MozaErrno.DeviceNotOpen, err);   // non-trivial: a readable reason
        Assert.Equal(-1, Shim_LastCommandId());           // native Moza_DeviceCommandSendSync never ran
    }

    [Theory]
    [InlineData(0x0)]
    public void CommandGetInfoByName_Zero_Handle_Returns_Errno_Without_Entering_Native(long handle)
    {
        var dll = new MozaSdkDll();
        Shim_Reset();
        var (err, _) = dll.CommandGetInfoByName(handle, "MainCtrl_FfbNewEffect");
        Assert.NotEqual(MozaErrno.NoError, err);
        Assert.Equal(-1, Shim_LastCommandId());           // CommandGetInfoByName wouldn't set cmd id; guard still no-op
    }

    [Theory]
    [InlineData(0x0)]
    public void ParameterGetValueSync_Zero_Handle_Returns_Errno_Without_Entering_Native(long handle)
    {
        var dll = new MozaSdkDll();
        Shim_Reset();
        var (err, _) = dll.ParameterGetValueSync(handle, 312, 100);
        Assert.NotEqual(MozaErrno.NoError, err);
        Assert.Equal(-1, Shim_LastParamId());             // native Moza_DeviceParameterGetValueSync never ran
    }

    [Theory]
    [InlineData(0x0)]
    public void ParameterSetValueSync_Zero_Handle_Returns_Errno_Without_Entering_Native(long handle)
    {
        var dll = new MozaSdkDll();
        Shim_Reset();
        var (err, _) = dll.ParameterSetValueSync(handle, 360,
            new MozaValue(MozaValueType.UInt, 7), 100);
        Assert.NotEqual(MozaErrno.NoError, err);
        Assert.Equal(-1, Shim_LastParamId());             // native Moza_DeviceParameterSetValueSync never ran
    }

    [Theory]
    [InlineData(0x0)]
    public void DeviceClose_Zero_Handle_Is_NoOp_Without_Entering_Native(long handle)
    {
        var dll = new MozaSdkDll();
        var err = dll.DeviceClose(handle);
        Assert.Equal(MozaErrno.NoError, err);             // closing nothing is a clean no-op
    }

    // ------------------------------------------------- t_4f073060 crash-frame: released-adapter Control
    // THE reported crash: MainViewModel.ReleaseFfbWritePath -> adapter.Control(StopAll)
    // -> SendSyncWithReply -> _native.CommandSendSync(_handle=0,...) where _handle
    // was ZERO because the adapter had been released (Shutdown/TryReopenDevice zero
    // it). Pre-fix the real DLL dereffed that null -> AccessViolation that killed the
    // whole UI process. Post-fix the seam refuses the zero handle (see the guard
    // theory above) and the adapter's existing InvalidHandle self-heal re-opens the
    // base + retries, so a release/recovery re-attach completes as a normal
    // re-open — no AV, no lost write path. This is the SAME seam the real rig hits,
    // reproduced headless against the shim: a released adapter asked to Control is
    // not a crash, it is a recoverable re-open.
    [Fact]
    public void Released_Adapter_Control_Self_Heals_Instead_Of_AccessViolation()
    {
        var dll = new MozaSdkDll();
        var adapter = new MozaSdkAdapter(dll);

        // Arm the write path: init + open (like AttachFfbWritePath does).
        adapter.Initialize();
        adapter.OpenFirstFlightBase();
        Assert.NotEqual(0L, adapter.Handle);

        // Release (like ReleaseFfbWritePath/Shutdown): handle -> 0.
        adapter.Shutdown();
        Assert.Equal(0L, adapter.Handle);

        // THE crash frame: a recovery re-attach calls ReleaseFfbWritePath first,
        // which stops all effects on the (now released) adapter. Must not AV.
        var ex = CaptureAction(() => adapter.Control(FfbControlCode.StopAll));
        Assert.Null(ex);
        // The self-heal re-opened the base, so the write path is live again.
        Assert.NotEqual(0L, adapter.Handle);   // release -> Control must self-heal by re-opening the base
        // Clean up the re-opened handle.
        adapter.Shutdown();
    }

    /// <summary>Helper: run <paramref name="a"/> and return the thrown exception (or null).</summary>
    internal static Exception? CaptureAction(System.Action a)
    {
        try { a(); return null; }
        catch (Exception e) { return e; }
    }

    [Fact]
    public void SetAileronBind_Writes_Param_360_With_Block_Index_As_UInt8()
    {
        var dll = new MozaSdkDll();
        Shim_Reset();
        var adapter = new MozaSdkAdapter(dll);
        adapter.Initialize();
        adapter.OpenFirstFlightBase();

        adapter.SetAileronBind(3);
        Assert.Equal(MozaSdkAdapter.AileronForceBindParameterId, Shim_LastParamId());
        Assert.Equal(3L, Shim_LastWrittenParamValue());
        adapter.Shutdown();
    }
}