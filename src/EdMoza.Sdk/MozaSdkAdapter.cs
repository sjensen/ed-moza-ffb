// MozaSdkAdapter — the ordered, hardware-touching convenience layer around the
// P/Invoke `NativeMoza` seam (SDD §3.4). It holds an open device handle,
// resolves command ids by repository name (cached, FR-24) and exposes the
// FFB-specific API the effect engine drives: registerEffect / sendConstant /
// sendRamp / sendPeriodic / setCondition / sendEnvelope / effectOperation /
// control / readFfbEnable (SDD §4.5).
//
// The adapter never runs FFB during register/send when `Main_CtrlFfbEnable`
// reads 0 (FR-21 gate). Errors are translated from MOZA_ERRNO to a typed
// `MozaFail` IOException; retryable codes are retried with backoff (SDD §7.1).

using System.Collections.Generic;
using System.Threading;
using EdMoza.Sdk.Mapping;
using EdMoza.Sdk.Models;
using EdMoza.Sdk.Native;
using EdMoza.Sdk.Write;

namespace EdMoza.Sdk;

/// <summary>Prefix a message with the MOZA_ERRNO code for diagnostics (SDD §7.1).</summary>
internal static class MozaFail
{
    internal static IOException Raise(int errno, string context)
        => new IOException($"[MOZA_ERRNO={errno} {MozaErrno.Describe(errno)}] {context}");
}

public sealed class MozaSdkAdapter
{
    public const int FfbEnableParameterId = 312;     // Main_CtrlFfbEnable
    public const int AileronForceBindParameterId = 360; // Main_DynamicConditionForceBind_Aileron
    public const int ElevatorForceBindParameterId = 363; // Main_DynamicConditionForceBind_Elevator
    public const int DefaultTimeoutMs = 100;
    public const int DirEnableX = 0x0;                // axis parsed via AxisBits

    private readonly NativeMoza _native;
    private readonly Dictionary<int, int> _commandIdByName = new();  // repo id → numeric id

    // Serializes all native-SDK calls on ONE adapter instance (t_be6c148d): the
    // recovery supervisor (background timer) and the emit thread both touch the
    // adapter — a Shutdown/DeviceOpen running concurrently with a CommandSendSync
    // on the same adapter is a native access-race that can crash the MOZA DLL.
    // One lock per adapter instance: a send can never race the release that is
    // shutting this adapter down, nor a self-heal re-open.
    private readonly object _nativeLock = new();

    private long _handle;
    private bool _initialized;

    public MozaSdkAdapter(NativeMoza? native = null) => _native = native ?? new MozaSdkDll();

    public bool Initialized => _initialized;
    public long Handle => _handle;

    // ------------------------------------------------------------- lifecycle

    /// <summary>Initialize the SDK (idempotent; re-inits after a shutdown).</summary>
    public void Initialize()
    {
        var err = _native.Initialize();
        if (err == MozaErrno.NoError || err == MozaErrno.AlreadyInitialized)
        {
            _initialized = true;
            return;
        }
        throw MozaFail.Raise(err, $"Moza_Initialize failed: {MozaErrno.Describe(err)}");
    }

    /// <summary>Close + shut the SDK down. Never throws.</summary>
    public void Shutdown()
    {
        lock (_nativeLock)
        {
            if (_handle != 0) { _native.DeviceClose(_handle); _handle = 0; }
            if (_initialized) { _native.Shutdown(); _initialized = false; }
        }
    }

    /// <summary>Open the first AS flight-base device (category AS). Throws if none.</summary>
    public void OpenFirstFlightBase()
    {
        lock (_nativeLock)
        {
            if (!_initialized) Initialize();

            // Device discovery is async: the service populates the list a beat after
            // SDK init (measured ~250ms on the AB6 stack). Poll up to ~5s before
            // giving up, otherwise a fresh init catches an empty list and wrongly
            // reports MOZA_ERR_DEVICE_NOT_FOUND.
            const int maxTicks = 20;   // 20 * 250ms
            var (errList, devices) = _native.GetDeviceList();
            for (int tick = 0; (devices.Count == 0 || errList == MozaErrno.DeviceNotFound) && tick < maxTicks; tick++)
            {
                Thread.Sleep(250);
                (errList, devices) = _native.GetDeviceList();
            }
            if (errList != MozaErrno.NoError && errList != MozaErrno.DeviceNotFound)
                throw MozaFail.Raise(errList, $"getDeviceList: {MozaErrno.Describe(errList)}");
            if (devices.Count == 0)
                throw MozaFail.Raise(MozaErrno.DeviceNotFound,
                    "no MOZA device discovered — is the MOZA service running and a base connected?");

            var target = devices.FirstOrDefault(x => IsAS(x));
            if (target is null)
                throw MozaFail.Raise(MozaErrno.DeviceNotFound,
                    "no AS (flight) device found in the device list");

            var (errOpen, handle) = _native.DeviceOpen(target.Id);
            if (errOpen != MozaErrno.NoError)
                throw MozaFail.Raise(errOpen, $"DeviceOpen({target.Id}): {MozaErrno.Describe(errOpen)}");
            _handle = handle;
        }
    }

    private static bool IsAS(MozaDevice d) => d.Category == 2;  // MOZA_DC_AS

    // ------------------------------------------------------------- FFB API

    /// <summary>Register a new effect; index 1..80 or null to auto-allocate.
    /// Returns the effect-block index (1-80) the base registered — read from the
    /// NewEffect response payload, NOT the command id.</summary>
    public int RegisterEffect(int typeCode, int? index)
    {
        var payload = new FfbNewEffect(typeCode, index);
        var (_, reply) = SendSyncWithReply(new FfbCommand(FfbCommandIds.NewEffect, payload.ToArguments()));

        // The NewEffect response carries the registered effect-block index (1-80).
        // Prefer it; fall back to the requested index when the reply is absent.
        long b = reply?.IntValue ?? 0;
        int block = (b > 0 && b <= 80) ? (int)b : (index ?? 0);
        if (block <= 0)
            throw MozaFail.Raise(MozaErrno.InvalidArgument,
                $"registerEffect: no block index in NewEffect response (reply type {reply?.Type})");
        return block;
    }

    public void SendConstant(int block, double m, int durationMs, string axis, int dirX = 0, int dirY = 0)
        => SendSync(SignalCommand.constant(block, m, durationMs, axis, dirX, dirY));

    public void SendRamp(int block, double start, double end, int durationMs, string axis, int dirX = 0, int dirY = 0)
        => SendSync(SignalCommand.ramp(block, start, end, durationMs, axis, dirX, dirY));

    public void SendPeriodic(int block, double m, long period, int durationMs, string axis, int dirX = 0, int dirY = 0)
        => SendSync(SignalCommand.periodic(block, m, period, durationMs, axis, dirX, dirY));

    public void SetCondition(int block, double coefficient, int durationMs, string axis)
        => SetCondition(block, coefficient, durationMs, axis, "damper");

    /// <summary>
    /// t_inertia subtype fix: set a condition on an effect block carrying its MOZA/
    /// DirectInput SUBTYPE (spring/damper/inertia/friction). The subtype itself is
    /// established at REGISTER time by the effect's type code (603 NewEffect type
    /// 8/9/10/11 — see <see cref="SignalCommand.condition"/>); this overload surfaces
    /// it so a caller can pair the correct register type with the 607 update and a
    /// genuine INERTIA (10) renders distinctly from a damper (9). Inertia also
    /// requires the force to be routed to a stick axis — the caller should register
    /// the effect then use <see cref="SetAileronBind"/> (roll/X) where applicable.
    /// </summary>
    public void SetCondition(int block, double coefficient, int durationMs, string axis,
        string conditionType)
        => SendSync(SignalCommand.condition(block, coefficient, durationMs, axis, conditionType));

    public void SendEnvelope(int block, double attack, double fade)
        => SendSync(SignalCommand.envelope(block, attack, fade));

    public void EffectOperation(int block, int operation)
        => SendSync(new FfbCommand(FfbCommandIds.Operation,
                                   new FfbEffectOperation(block, operation).ToArguments()));

    public void Control(int code)
        => SendSync(new FfbCommand(FfbCommandIds.Control, new FfbControl(code).ToArguments()));

    /// <summary>Lifecycle sequence: FfbControl(2) then FfbControl(1) (Command Guide §4).</summary>
    public void ResetAndStartFfb()
    {
        Control(FfbControlCode.ResetFreeAll);
        Control(FfbControlCode.StartCalculation);
    }

    /// <summary>Read Main_CtrlFfbEnable (312); 0 → FFB disabled, do not pump real-time.</summary>
    public bool ReadFfbEnable()
    {
        var (err, value) = _native.ParameterGetValueSync(_handle, FfbEnableParameterId, DefaultTimeoutMs);
        if (err != MozaErrno.NoError)
            throw MozaFail.Raise(err, $"readFfbEnable: {MozaErrno.Describe(err)}");
        return value is not null && value.IntValue != 0;
    }

    /// <summary>
    /// Write a parameter by id (uint8 payload). Used to route a condition
    /// effect's force to the roll (aileron) channel — param 360
    /// <c>Main_DynamicConditionForceBind_Aileron</c> — which the constant/
    /// condition enableAxis field0 never delivers on the AB6 (the C# wrapper
    /// previously had only the read side; this exposes the SDK parameter WRITE).
    /// Shares the send path's self-heal/`_nativeLock` discipline.
    /// </summary>
    public void SetParameterUInt8(int paramId, byte value)
    {
        lock (_nativeLock)
        {
            if (!_initialized) Initialize();
            var payload = new MozaValue(MozaValueType.UInt, value);
            var (err, _) = _native.ParameterSetValueSync(_handle, paramId, payload, DefaultTimeoutMs);

            // Retry transient codes with short backoff (SDD §7.1), and heal a stale
            // handle once before giving up — same policy as SendSyncWithReply.
            for (int attempt = 0; MozaErrno.IsRetryable(err) && attempt < 3; attempt++)
            {
                Thread.Sleep(20 * (attempt + 1));
                (err, _) = _native.ParameterSetValueSync(_handle, paramId, payload, DefaultTimeoutMs);
            }
            if (err == MozaErrno.InvalidHandle && TryReopenDevice())
                (err, _) = _native.ParameterSetValueSync(_handle, paramId, payload, DefaultTimeoutMs);

            if (err != MozaErrno.NoError)
                throw MozaFail.Raise(err, $"setParameter({paramId}): {MozaErrno.Describe(err)}");
        }
    }

    /// <summary>
    /// Route a condition effect's force to the roll (aileron) channel: writes
    /// the effect-block index to parameter 360. Without this bind a condition
    /// on axis X produces zero force on the AB6 (established 2026-10). Minimal
    /// labeling — the block index is the value the aileron force-bind expects.
    /// </summary>
    public void SetAileronBind(int blockIndex)
        => SetParameterUInt8(AileronForceBindParameterId, checked((byte)blockIndex));

    // ------------------------------------------------------------- plumbing

    /// <summary>Send a command, resolving its id by name first (FR-24), retrying as needed.</summary>
    public int SendSync(FfbCommand command) => SendSyncWithReply(command).CommandId;

    /// <summary>Send a command and return both the resolved id and the reply value.</summary>
    /// <remarks>
    /// Handle-lifetime self-heal (t_be6c148d): the 2026-10-15 rig trace showed
    /// MOZA_ERR_INVALID_HANDLE storms — a handle that the SDK/MOZA-service
    /// invalidated mid-session (device re-enumeration, MOZA Cockpit ownership
    /// contention) made EVERY subsequent send fail, so no force ever reached the
    /// base and the adapter-trace went silent. INVALID_HANDLE is not in the
    /// retryable set, so before this fix one stale handle killed the write path
    /// for the whole session with no recovery. Now a send that gets
    /// INVALID_HANDLE triggers ONE bounded re-open of the AS base + retry, so a
    /// transient handle invalidation self-heals instead of silently wedging the
    /// write path. If re-open/retry still fails, the send throws as before (and
    /// the caller's send-success seam reports the write path down).
    /// </remarks>
    private (int CommandId, MozaValue? Reply) SendSyncWithReply(FfbCommand command)
    {
        lock (_nativeLock)
        {
            if (!_initialized) Initialize();
            var id = ResolveId(command);
            var (err, reply) = _native.CommandSendSync(_handle, id, command.Arguments, DefaultTimeoutMs);

            // Retry transient codes with a short backoff (SDD §7.1); never final.
            for (int attempt = 0; MozaErrno.IsRetryable(err) && attempt < 3; attempt++)
            {
                Thread.Sleep(20 * (attempt + 1));
                (err, reply) = _native.CommandSendSync(_handle, id, command.Arguments, DefaultTimeoutMs);
            }

            // Stale-handle self-heal: the device was open but the service invalidated
            // our handle. Re-open the base once and retry the same command.
            if (err == MozaErrno.InvalidHandle && TryReopenDevice())
            {
                id = ResolveId(command);            // command ids may re-map on a fresh handle
                (err, reply) = _native.CommandSendSync(_handle, id, command.Arguments, DefaultTimeoutMs);
            }

            if (err != MozaErrno.NoError)
                throw MozaFail.Raise(err, $"{command.CommandName} ({id}): {MozaErrno.Describe(err)}");
            return (id, reply);
        }
    }

    /// <summary>
    /// Bounded device re-open after a stale handle. Intentionally lighter than
    /// <see cref="OpenFirstFlightBase"/> (no 5s discovery poll — the device was
    /// already open a moment ago, so it is still enumerated); one GetDeviceList
    /// plus one AS DeviceOpen. Clears the command-id cache for the fresh handle.
    /// Never throws. Returns true only if a fresh AS handle is installed.
    /// </summary>
    private bool TryReopenDevice()
    {
        lock (_nativeLock)
        {
            try
            {
                if (_handle != 0) { _native.DeviceClose(_handle); _handle = 0; }
                _commandIdByName.Clear();
                var (errList, devices) = _native.GetDeviceList();
                if (errList != MozaErrno.NoError && errList != MozaErrno.DeviceNotFound)
                    return false;
                var target = devices.FirstOrDefault(IsAS);
                if (target is null) return false;
                var (errOpen, handle) = _native.DeviceOpen(target.Id);
                if (errOpen != MozaErrno.NoError || handle == 0) return false;
                _handle = handle;
                return true;
            }
            catch
            {
                return false;   // recovery failure must not mask the original error path
            }
        }
    }

    private int ResolveId(FfbCommand command)
    {
        var repoName = FfbCommandNames.ForId(command.CommandId);
        if (_commandIdByName.ContainsKey(command.CommandId)) return _commandIdByName[command.CommandId];

        var (err, id) = _native.CommandGetInfoByName(_handle, repoName);
        int resolved = (err == MozaErrno.NoError && id > 0) ? id : command.CommandId;
        _commandIdByName[command.CommandId] = resolved;
        return resolved;
    }
}

/// <summary>A <see cref="CommandSink"/> that forwards each command to an adapter.</summary>
public sealed class AdapterSink : EdMoza.Sdk.Write.CommandSink
{
    private readonly MozaSdkAdapter _adapter;
    private readonly bool _traceSuccesses;
    private readonly string _tracePath;
    public int Sent { get; private set; }

    /// <summary>
    /// <paramref name="traceSuccesses"/> gates the per-command "→ OK" adapter-trace
    /// line (t_dd5ca805, operator directive 2026-10-28 — the trace saved WAY too
    /// much: 411K lines / ~28MB in one evening). Default FALSE keeps normal operation
    /// quiet — only "→ FAIL" lines land in adapter-trace.log, so write failures stay
    /// durable while every success no longer floods the file. Pass true from a
    /// diagnostics session (e.g. <c>send --trace-successes</c> / <c>live --trace-successes</c>)
    /// to record every send again. <paramref name="adapterTracePath"/> overrides the
    /// default %LOCALAPPDATA%\EDMozaBridge\adapter-trace.log (tests only; production
    /// callers omit it and get the real path).
    /// </summary>
    public AdapterSink(MozaSdkAdapter adapter, bool traceSuccesses = false, string? adapterTracePath = null)
    {
        _adapter = adapter;
        _traceSuccesses = traceSuccesses;
        _tracePath = adapterTracePath ?? DefaultAdapterTracePath();
    }

    public void Send(FfbCommand command)
    {
        var prefix = $"[{DateTime.Now:HH:mm:ss.fff}] ADC {command.CommandId} [{string.Join(" ", command.Arguments.Select(a => a.Value))}]";
        try
        {
            _adapter.SendSync(command);
            Sent++;
            if (_traceSuccesses)
                Trace($"{prefix} -> OK (#{Sent})");
            Console.Error.WriteLine($"[ADAPTER] sent #{Sent}: {command.CommandId} [{string.Join(" ", command.Arguments.Select(a => a.Value))}]");
        }
        catch (Exception ex)
        {
            Trace($"{prefix} -> FAIL {ex.Message}");
            Console.Error.WriteLine($"[ADAPTER] SEND FAILED on {command.CommandId}: {ex.Message}");
            throw;
        }
    }

    private void Trace(string line)
    {
        try { File.AppendAllText(_tracePath, line + Environment.NewLine); }
        catch { /* trace must never break the write path */ }
    }

    /// <summary>Durable per-command write-path trace (surfaces drops invisible on GUI stderr).</summary>
    private static string DefaultAdapterTracePath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EDMozaBridge", "adapter-trace.log");
}