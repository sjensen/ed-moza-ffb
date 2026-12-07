// P/Invoke contract onto the vendor `MOZA_SDK` C ABI (moza.h).
//
// The SDK ships no C# binding by design (Developer Guide §5.1 recommends the
// C API for language bindings) — SDD §2.1 resolved this to P/Invoke. Every
// `Moza_*` symbol the write path needs is declared on NativeMoza and bound on
// `MozaNative` via [DllImport("MOZA_SDK")]; the concrete `MozaSdkDll`
// implements the seam by marshaling MOZA_VALUE payloads into native memory
// and calling those externs.
//
// Library name resolution: `MOZA_SDK` maps to `MOZA_SDK.dll` on Windows and
// `libMOZA_SDK.so` on Unix/macOS (the platform loader search path). A
// `MOZA_SDK_LIB` environment variable may point at an explicit library file
// (absolute path) — this is how the headless interop tests inject a built
// stubs shim on CI/developers' Linux boxes, and how an installed DLL can be
// pinned on Windows. When no library resolves, `MozaSdkDll.Loaded` is false
// and every call surfaces a clear IOException instead of crashing; the
// zero-hardware harness path never touches it.
//
// Structs (MOZA_VALUE, MOZA_DEVICE_INFO) are modelled as VALUE records here;
// `MozaSdkDll` owns the actual byte-level marshaling.

using System.Reflection;
using System.Runtime.InteropServices;
using EdMoza.Sdk.Models;

namespace EdMoza.Sdk.Native;

/// <summary>MOZA_ERRNO codes (moza.h) surfaced to the adapter.</summary>
public static class MozaErrno
{
    public const int Unknown                  = -1;
    public const int NoError                  = 0;
    public const int ServiceNotFound          = 1;
    public const int ServiceVersionMismatch   = 2;
    public const int InvalidArgument          = 3;
    public const int NotInitialized           = 4;
    public const int AlreadyInitialized       = 5;
    public const int BufferTooSmall           = 6;
    public const int DeviceNotFound           = 7;
    public const int DeviceNotOpen            = 8;
    public const int InvalidHandle            = 9;
    public const int Busy                     = 10;
    public const int Timeout                  = 11;
    public const int NotSupported             = 12;
    public const int ParameterReadError       = 13;
    public const int ParameterWriteError      = 14;
    public const int IndexOutOfBounds         = 15;
    public const int Pending                  = 16;

    /// <summary>Symbol name for diagnostics (moza.h).</summary>
    public static string Describe(int code) => code switch
    {
        -1 => "MOZA_ERR_UNKNOWN",
        0  => "MOZA_ERR_NO_ERROR",
        1  => "MOZA_ERR_SERVICE_NOT_FOUND",
        2  => "MOZA_ERR_SERVICE_VERSION_MISMATCH",
        3  => "MOZA_ERR_INVALID_ARGUMENT",
        4  => "MOZA_ERR_NOT_INITIALIZED",
        5  => "MOZA_ERR_ALREADY_INITIALIZED",
        6  => "MOZA_ERR_BUFFER_TOO_SMALL",
        7  => "MOZA_ERR_DEVICE_NOT_FOUND",
        8  => "MOZA_ERR_DEVICE_NOT_OPEN",
        9  => "MOZA_ERR_INVALID_HANDLE",
        10 => "MOZA_ERR_BUSY",
        11 => "MOZA_ERR_TIMEOUT",
        12 => "MOZA_ERR_NOT_SUPPORTED",
        13 => "MOZA_ERR_PARAMETER_READ_COMMAND_ERROR",
        14 => "MOZA_ERR_PARAMETER_WRITE_COMMAND_ERROR",
        15 => "MOZA_ERR_INDEX_OUT_OF_BOUNDS",
        16 => "MOZA_ERR_PENDING",
        _  => $"MOZA_ERR_?(={code})",
    };

    /// <summary>Codes that mean "not fatal — retry / back off" (SDD §7.1).</summary>
    public static bool IsRetryable(int code) =>
        code == Busy || code == Timeout || code == Pending;

    /// <summary>Codes that mean the SDK isn't ready and we should re-init once (SDD §7.1).</summary>
    public static bool IsNotInitialized(int code) => code == NotInitialized;
}

/// <summary>A discovered device (mirrors MOZA_DEVICE_INFO).</summary>
public sealed record MozaDevice(long Id, string Name, int Category, int Type);

/// <summary>A scalar MOZA_VALUE (mirrors the C variant). <param name="Type">MOZA_VT_* code.</param></summary>
public sealed record MozaValue(int Type, long IntValue);

public static class MozaValueType
{
    public const int Invalid = 0;
    public const int Null    = 1;
    public const int Int     = 2;
    public const int UInt    = 3;
    public const int Double  = 4;
    public const int Bool    = 5;
    public const int String  = 6;
    public const int Binary  = 7;
    public const int List    = 8;
}

/// <summary>Every native symbol the write path binds (the P/Invoke surface).</summary>
public interface NativeMoza
{
    /// <summary>Moza_Initialize() → MOZA_ERRNO.</summary>
    int Initialize();

    /// <summary>Moza_Shutdown().</summary>
    int Shutdown();

    /// <summary>Moza_DeviceGetList() → (errno, devices).</summary>
    (int Err, IReadOnlyList<MozaDevice> Devices) GetDeviceList();

    /// <summary>Moza_DeviceOpen(deviceId) → (errno, handle).</summary>
    (int Err, long Handle) DeviceOpen(long deviceId);

    /// <summary>Moza_DeviceClose(handle) → MOZA_ERRNO.</summary>
    int DeviceClose(long handle);

    /// <summary>Moza_DeviceCommandGetInfoByName(handle, name) → (errno, commandId).</summary>
    (int Err, int CommandId) CommandGetInfoByName(long handle, string name);

    /// <summary>Moza_DeviceCommandSendSync(handle, cmdId, args, timeoutMs) → (errno, reply).</summary>
    (int Err, MozaValue? Reply) CommandSendSync(
        long handle, int commandId, IReadOnlyList<FfbArgument> args, int timeoutMs);

    /// <summary>Moza_DeviceParameterGetValueSync(handle, paramId, timeoutMs) → (errno, value).</summary>
    (int Err, MozaValue? Reply) ParameterGetValueSync(long handle, int paramId, int timeoutMs);

    /// <summary>Moza_DeviceParameterSetValueSync(handle, paramId, value, timeoutMs) → (errno, reply).</summary>
    (int Err, MozaValue? Reply) ParameterSetValueSync(long handle, int paramId, MozaValue value, int timeoutMs);
}

/// <summary>Standard command-name fallback used when by-name lookup fails (SDD §3.4).</summary>
public static class FfbCommandNames
{
    /// <summary>Repository names (Command Guide §2) for the 603–610 ids.</summary>
    public static string ForId(int id) => id switch
    {
        603 => "MainCtrl_FfbNewEffect",
        604 => "MainCtrl_FfbConstant",
        605 => "MainCtrl_FfbRamp",
        606 => "MainCtrl_FfbPeriodic",
        607 => "MainCtrl_FfbCondition",
        608 => "MainCtrl_FfbEnvelope",
        609 => "MainCtrl_FfbEffectOperation",
        610 => "MainCtrl_FfbControl",
        _   => "",
    };
}

/// <summary>
/// The [DllImport] declarations onto the vendor C ABI. All opaque C pointers are
/// typed as <see cref="IntPtr"/>. <b>None of these are safe to call before the
/// library has been resolved</b> — use them only through <see cref="MozaSdkDll"/>,
/// which guards every entry with a "library loaded" precondition.
///
/// Offsets/sizes below mirror the <c>#pragma pack(1)</c> structs in moza.h:
///   MOZA_VALUE:        type int32@0, data union @4, size uint32@12 → 16 bytes
///   MOZA_DEVICE_INFO:  id@0, name@4(64), portName@68(256), vendor@324,
///                      product@326, category@328, type@332, state@336,
///                      hidCount@340, reserved@341(8) → 349 bytes
///   MOZA_COMMAND_INFO: id@0, name@4(64), reqCount@68, respCount@69,
///                      reserved@70(8) → 78 bytes
/// </summary>
internal static class MozaNative
{
    /// <summary>Logical library name; resolved to MOZA_SDK.dll / libMOZA_SDK.so.</summary>
    public const string Library = "MOZA_SDK";

    public const int ValueSize         = 16;
    public const int DeviceInfoSize    = 349;
    public const int DeviceInfoNameOfs = 4;
    public const int DeviceInfoCatOfs  = 328;
    public const int DeviceInfoTypeOfs = 332;
    public const int CommandInfoSize   = 78;
    public const int HandleSize        = 8;

    const CallingConvention Cc = CallingConvention.Cdecl;

    [DllImport(Library, EntryPoint = "Moza_Initialize", CallingConvention = Cc)]
    internal static extern int Initialize();

    [DllImport(Library, EntryPoint = "Moza_Shutdown", CallingConvention = Cc)]
    internal static extern void Shutdown();

    [DllImport(Library, EntryPoint = "Moza_DeviceGetList", CallingConvention = Cc)]
    internal static extern int DeviceGetList(IntPtr infos, ref uint infosSize);

    [DllImport(Library, EntryPoint = "Moza_DeviceOpen", CallingConvention = Cc)]
    internal static extern int DeviceOpen(uint deviceId, IntPtr handle);

    [DllImport(Library, EntryPoint = "Moza_DeviceClose", CallingConvention = Cc)]
    internal static extern int DeviceClose(IntPtr handle);

    [DllImport(Library, EntryPoint = "Moza_DeviceCommandGetInfoByName", CallingConvention = Cc)]
    internal static extern int CommandGetInfoByName(
        IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string commandName, IntPtr info);

    [DllImport(Library, EntryPoint = "Moza_DeviceCommandSendSync", CallingConvention = Cc)]
    internal static extern int CommandSendSync(
        IntPtr handle, int commandId, IntPtr arguments, int timeoutMs, IntPtr resultValue);

    [DllImport(Library, EntryPoint = "Moza_DeviceParameterGetValueSync", CallingConvention = Cc)]
    internal static extern int ParameterGetValueSync(
        IntPtr handle, int parameterId, int timeoutMs, IntPtr value);

    [DllImport(Library, EntryPoint = "Moza_DeviceParameterSetValueSync", CallingConvention = Cc)]
    internal static extern int ParameterSetValueSync(
        IntPtr handle, int parameterId, IntPtr value, int timeoutMs, IntPtr resultValue);
}

/// <summary>
/// Real P/Invoke bridge onto `MOZA_SDK` (Windows DLL / Unix .so). This is the
/// only place that knows the ABI; `MozaSdkAdapter` and `SignalToCommand` never
/// do. The library is resolved once at construction; when no MOZA_SDK is
/// present (e.g. a Linux CI box with no device) `Loaded` is false and calls
/// throw a clear IOException, so the zero-hardware harness path never crashes.
/// </summary>
public sealed class MozaSdkDll : NativeMoza
{
    /// <summary>Logical library name (see <see cref="MozaNative.Library"/>).</summary>
    public const string Library = MozaNative.Library;

    private readonly bool _loaded;
    private readonly string? _loadError;

    /// <summary>Enables a hermetic library path override for tests/CI.</summary>
    public static string? LibraryEnvOverride => Environment.GetEnvironmentVariable("MOZA_SDK_LIB");

    private static IntPtr _libraryHandle;
    private static string? _resolveError;

    static MozaSdkDll()
    {
        // Load the library (or the injected stubs shim) once, then teach the
        // [DllImport] resolver where it lives so every extern binds to it.
        _libraryHandle = ProbeLoadLibrary();
        NativeLibrary.SetDllImportResolver(typeof(MozaNative).Assembly, ResolveImport);
    }

    public MozaSdkDll()
    {
        _loaded = EnsureLibraryLoaded();
        _loadError = _loaded ? null : _resolveError ?? "MOZA_SDK not loaded";
    }

    public bool Loaded => _loaded;
    public string? LoadError => _loadError;

    /// <summary>Guarantee a resolved library, re-probing if the static probe
    /// didn't find one yet (allows MOZA_SDK_LIB to be set late, e.g. by a
    /// test before its first instance is constructed). Safe to call repeatedly.</summary>
    private static bool EnsureLibraryLoaded()
    {
        if (_libraryHandle != IntPtr.Zero) return true;
        _libraryHandle = ProbeLoadLibrary();
        return _libraryHandle != IntPtr.Zero;
    }

    /// <summary>
    /// Attempts to locate and load the MOZA_SDK library for real. Resolution
    /// order: the `MOZA_SDK_LIB` absolute-path override (if set and existing),
    /// then the platform-loadable name (`MOZA_SDK.dll` on Windows,
    /// `libMOZA_SDK.so` on Unix) through <see cref="NativeLibrary"/>. Any
    /// failure leaves <see cref="_libraryHandle"/> at <see cref="IntPtr.Zero"/>
    /// with a diagnostic in <see cref="_resolveError"/>.
    /// </summary>
    private static IntPtr ProbeLoadLibrary()
    {
        try
        {
            string? overridePath = LibraryEnvOverride;
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                if (File.Exists(overridePath)) return NativeLibrary.Load(overridePath);
                _resolveError = $"MOZA_SDK_LIB points at a missing file: '{overridePath}'";
                return IntPtr.Zero;
            }

            if (NativeLibrary.TryLoad(MozaNative.Library, out IntPtr handle)) return handle;
            _resolveError = $"MOZA_SDK could not be loaded (looked for '{PlatformLibraryName()}')";
            return IntPtr.Zero;
        }
        catch (Exception ex)
        {
            _resolveError = ex.Message;
            return IntPtr.Zero;
        }
    }

    private static IntPtr ResolveImport(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        => string.Equals(libraryName, MozaNative.Library, StringComparison.OrdinalIgnoreCase)
            ? _libraryHandle
            : IntPtr.Zero;

    private static string PlatformLibraryName()
        => OperatingSystem.IsWindows() ? "MOZA_SDK.dll" : "libMOZA_SDK.so";

    // ------------------------------------------------------------ lifecycle

    public int Initialize()      { RequireLoaded(); return MozaNative.Initialize(); }

    public int Shutdown()
    {
        if (!_loaded) return MozaErrno.NoError;
        MozaNative.Shutdown();
        return MozaErrno.NoError;
    }

    // ------------------------------------------------------------- devices

    public (int Err, IReadOnlyList<MozaDevice> Devices) GetDeviceList()
    {
        RequireLoaded();

        // Two-call pattern (moza.h): NULL probe yields the required count.
        uint count = 0;
        int err = MozaNative.DeviceGetList(IntPtr.Zero, ref count);
        if (err != MozaErrno.NoError && err != MozaErrno.BufferTooSmall)
            return (err, Array.Empty<MozaDevice>());
        if (count == 0) return (MozaErrno.NoError, Array.Empty<MozaDevice>());

        IntPtr buf = Marshal.AllocHGlobal(checked((int)count * MozaNative.DeviceInfoSize));
        try
        {
            uint got = count;
            err = MozaNative.DeviceGetList(buf, ref got);
            if (err != MozaErrno.NoError) return (err, Array.Empty<MozaDevice>());

            var devices = new List<MozaDevice>((int)got);
            for (int i = 0; i < (int)got; i++)
            {
                long row = (long)i * MozaNative.DeviceInfoSize;
                var rowBase = IntPtr.Add(buf, (int)row);
                uint id = unchecked((uint)Marshal.ReadInt32(rowBase, 0));
                string name = Marshal.PtrToStringUTF8(IntPtr.Add(rowBase, MozaNative.DeviceInfoNameOfs)) ?? "";
                int category = Marshal.ReadInt32(rowBase, MozaNative.DeviceInfoCatOfs);
                int type = Marshal.ReadInt32(rowBase, MozaNative.DeviceInfoTypeOfs);
                devices.Add(new MozaDevice(id, name, category, type));
            }
            return (MozaErrno.NoError, devices);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public (int Err, long Handle) DeviceOpen(long deviceId)
    {
        RequireLoaded();
        IntPtr slot = Marshal.AllocHGlobal(MozaNative.HandleSize);
        try
        {
            int err = MozaNative.DeviceOpen((uint)deviceId, slot);
            return err == MozaErrno.NoError
                ? (MozaErrno.NoError, (long)Marshal.ReadIntPtr(slot))
                : (err, 0);
        }
        finally { Marshal.FreeHGlobal(slot); }
    }

    public int DeviceClose(long handle)
    {
        if (!_loaded) return MozaErrno.NoError;
        int nonZero = RequireNonZeroHandle(handle);
        if (nonZero != MozaErrno.NoError) return MozaErrno.NoError; // closing nothing is a clean no-op
        return MozaNative.DeviceClose((IntPtr)handle);
    }

    // ------------------------------------------------------- commands / params

    public (int Err, int CommandId) CommandGetInfoByName(long handle, string name)
    {
        RequireLoaded();
        int nonZero = RequireNonZeroHandle(handle);
        if (nonZero != MozaErrno.NoError) return (nonZero, -1);

        IntPtr info = Marshal.AllocHGlobal(MozaNative.CommandInfoSize);
        try
        {
            int err = MozaNative.CommandGetInfoByName((IntPtr)handle, name, info);
            return err == MozaErrno.NoError
                ? (MozaErrno.NoError, Marshal.ReadInt32(info, 0))
                : (err, -1);
        }
        finally { Marshal.FreeHGlobal(info); }
    }

    public (int Err, MozaValue? Reply) CommandSendSync(
        long handle, int commandId, IReadOnlyList<FfbArgument> args, int timeoutMs)
    {
        RequireLoaded();
        int nonZero = RequireNonZeroHandle(handle);
        if (nonZero != MozaErrno.NoError) return (nonZero, null);
        IntPtr list = IntPtr.Zero;
        IntPtr result = Marshal.AllocHGlobal(MozaNative.ValueSize);
        try
        {
            if (args.Count > 0) list = BuildArgumentList(args);
            Marshal.WriteInt64(result, 0, 0);
            Marshal.WriteInt64(result, 8, 0);

            int err = MozaNative.CommandSendSync((IntPtr)handle, commandId, list, timeoutMs, result);
            return err == MozaErrno.NoError
                ? (MozaErrno.NoError, ReadValue(result))
                : (err, null);
        }
        finally
        {
            if (list != IntPtr.Zero) FreeArgumentList(list);
            Marshal.FreeHGlobal(result);
        }
    }

    public (int Err, MozaValue? Reply) ParameterGetValueSync(long handle, int paramId, int timeoutMs)
    {
        RequireLoaded();
        int nonZero = RequireNonZeroHandle(handle);
        if (nonZero != MozaErrno.NoError) return (nonZero, null);
        IntPtr result = Marshal.AllocHGlobal(MozaNative.ValueSize);
        try
        {
            Marshal.WriteInt64(result, 0, 0);
            Marshal.WriteInt64(result, 8, 0);
            int err = MozaNative.ParameterGetValueSync((IntPtr)handle, paramId, timeoutMs, result);
            return err == MozaErrno.NoError
                ? (MozaErrno.NoError, ReadValue(result))
                : (err, null);
        }
        finally { Marshal.FreeHGlobal(result); }
    }

    public (int Err, MozaValue? Reply) ParameterSetValueSync(long handle, int paramId, MozaValue value, int timeoutMs)
    {
        RequireLoaded();
        int nonZero = RequireNonZeroHandle(handle);
        if (nonZero != MozaErrno.NoError) return (nonZero, null);
        IntPtr input = Marshal.AllocHGlobal(MozaNative.ValueSize);
        IntPtr result = Marshal.AllocHGlobal(MozaNative.ValueSize);
        try
        {
            WriteValue(input, value);
            Marshal.WriteInt64(result, 0, 0);
            Marshal.WriteInt64(result, 8, 0);
            int err = MozaNative.ParameterSetValueSync((IntPtr)handle, paramId, input, timeoutMs, result);
            return err == MozaErrno.NoError
                ? (MozaErrno.NoError, ReadValue(result))
                : (err, null);
        }
        finally
        {
            Marshal.FreeHGlobal(input);
            Marshal.FreeHGlobal(result);
        }
    }

    // ------------------------------------------------------------- marshaling

    /// <summary>
    /// Builds a MOZA_VT_LIST container whose items are the packed scalar
    /// MOZA_VALUE records for <paramref name="args"/>. Layout (packed):
    /// container: type=LIST@0, items ptr@4, size@12; each item: type@0, value
    /// int64@4 (offset 4 doubles as the union's INT/UINT payload and the
    /// string/binary/list pointer slot). Caller frees with
    /// <see cref="FreeArgumentList"/>.
    /// </summary>
    private static IntPtr BuildArgumentList(IReadOnlyList<FfbArgument> args)
    {
        int count = args.Count;
        IntPtr items = Marshal.AllocHGlobal(checked(count * MozaNative.ValueSize));
        IntPtr container = Marshal.AllocHGlobal(MozaNative.ValueSize);
        try
        {
            for (int i = 0; i < count; i++)
            {
                var a = args[i];
                IntPtr item = IntPtr.Add(items, i * MozaNative.ValueSize);
                int type = a.Kind == ScalarKind.UInt ? MozaValueType.UInt : MozaValueType.Int;
                Marshal.WriteInt32(item, 0, type);
                Marshal.WriteInt64(item, 4, a.Value);
            }
            Marshal.WriteInt32(container, 0, MozaValueType.List);
            Marshal.WriteIntPtr(container, 4, items);
            Marshal.WriteInt32(container, 12, count);
            return container;
        }
        catch
        {
            Marshal.FreeHGlobal(items);
            Marshal.FreeHGlobal(container);
            throw;
        }
    }

    private static void FreeArgumentList(IntPtr container)
    {
        IntPtr items = Marshal.ReadIntPtr(container, 4);
        if (items != IntPtr.Zero) Marshal.FreeHGlobal(items);
        Marshal.FreeHGlobal(container);
    }

    /// <summary>Writes a scalar MOZA_VALUE record into a 16-byte native buffer (type@0, data@4).</summary>
    private static void WriteValue(IntPtr p, MozaValue value)
    {
        Marshal.WriteInt32(p, 0, value.Type);
        Marshal.WriteInt64(p, 4, value.IntValue);
    }

    /// <summary>Reads a scalar MOZA_VALUE buffer into the managed record (or null for list/complex).</summary>
    private static MozaValue? ReadValue(IntPtr p)
    {
        int type = Marshal.ReadInt32(p, 0);
        switch (type)
        {
            case MozaValueType.Int:
            case MozaValueType.UInt:
            case MozaValueType.Double:
                return new MozaValue(type, Marshal.ReadInt64(p, 4));
            case MozaValueType.Bool:
                return new MozaValue(type, Marshal.ReadByte(p, 4));
            case MozaValueType.String:
            case MozaValueType.Binary:
                // Adapter only consumes scalar payloads; skip heap-backed variants.
                return null;
            default:
                return null;
        }
    }

    private void RequireLoaded()
    {
        if (_loaded) return;
        throw new IOException(_loadError ?? "MOZA_SDK not loaded");
    }

    /// <summary>
    /// A closed/released adapter has <c>_handle == 0</c>; handing that raw
    /// IntPtr to any Moza_* symbol dereferences it in native land, which is
    /// exactly the AccessViolation reported in t_4f073060 (an Error, not an
    /// Exception, so no catch can contain it and the whole process dies). Every
    /// handle-taking seam call must refuse the zero handle FIRST and return a
    /// readable SDK errno instead of crossing the boundary. Zero is never a
    /// valid device handle (DeviceOpen hands out nonzero), so this needs no
    /// false-positive discrimination.
    /// </summary>
    private static int RequireNonZeroHandle(long handle)
        => handle == 0 ? MozaErrno.InvalidHandle : MozaErrno.NoError;
}