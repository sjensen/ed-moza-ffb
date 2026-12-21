// t_9f673a05: READ the live tap/ring state instead of guessing it.
//
// The tap (src/EdMoza.Tap/tap.c) publishes a 64-byte TapHeader at the front of
// %LOCALAPPDATA%\EDMozaTap\tap.bin and refreshes heartbeat_ms on every event and on its own tick
// thread. That header is the ONLY honest source for "is the tap installed, loaded, running, stale,
// or speaking a different protocol" — nothing in the bridge opened it before this file.
//
// Everything here is read-only and total: a missing, empty, short, foreign or IO-blocked file is
// OBSERVED and reported (as a state or as not-reported-with-reason), never guessed into a healthy
// state and never thrown out of.
//
// The mapping this file encodes (design §R3.8 / R2):
//   no file                                   -> NotInstalled
//   file present, header magic/version differ -> ProtocolMismatch
//   file present, header read, heartbeat 0    -> InstalledNotLoaded (never loaded)
//   file present, header read, beat >= 2 s old-> Stale
//   file present, header read, beat <  2 s    -> Running
//   file present, header unreadable           -> not reported, reason in the evidence

using System.Buffers.Binary;
using System.IO;

namespace EdMoza.Weapons.Diagnostics;

/// <summary>What the probe could establish about the ring file. Absent is a fact, not an error.</summary>
public enum TapRingHeaderStatus
{
    /// <summary>No ring file at all — the tap is not installed in this location.</summary>
    Absent = 0,

    /// <summary>A file is there but no honest header could be read (torn, short, IO error).</summary>
    Unreadable = 1,

    /// <summary>A full header was read and parsed.</summary>
    Read = 2,
}

/// <summary>
/// One observation of the tap ring header. <see cref="Status"/> says what could be established;
/// every other member is only meaningful when the status says so (0 / null otherwise) — nothing is
/// filled in with a plausible value.
/// </summary>
public sealed record TapRingHeader(
    TapRingHeaderStatus Status,
    string Path,
    uint Magic = 0,
    ushort Version = 0,
    ushort HeaderBytes = 0,
    ushort Flags = 0,
    DateTime? HeartbeatUtc = null,
    long LengthBytes = 0,
    string? Reason = null)
{
    public bool MagicMatches => Status == TapRingHeaderStatus.Read && Magic == TapRingProbe.Magic;

    public bool VersionMatches => Status == TapRingHeaderStatus.Read && Version == TapRingProbe.SupportedVersion;

    /// <summary>True when the ring is present AND self-describes as this bridge's protocol.</summary>
    public bool IsOurProtocol => MagicMatches && VersionMatches;

    /// <summary>The heartbeat was never published (the tap has opened the ring but never run).</summary>
    public bool NeverBeated => HeartbeatUtc is null;
}

/// <summary>Reads and maps the tap ring header. See the file header for the exact mapping.</summary>
public static class TapRingProbe
{
    /// <summary>"EMTP" — the tap's RING_MAGIC (src/EdMoza.Tap/tap.c).</summary>
    public const uint Magic = 0x454D5450u;

    /// <summary>The protocol version this bridge understands (the tap's RING_VERSION).</summary>
    public const ushort SupportedVersion = 2;

    /// <summary>sizeof(TapHeader) — the header the tap writes before its first slot.</summary>
    public const int HeaderBytes = 64;

    /// <summary>Byte offset of heartbeat_ms inside the header (unix ms, 0 = never).</summary>
    public const int HeartbeatOffset = 32;

    /// <summary>A heartbeat younger than this means the tap is running right now.</summary>
    public static readonly TimeSpan FreshHeartbeat = TimeSpan.FromSeconds(2);

    /// <summary>Any heartbeat before the tap existed is a torn/garbage header (2000-01-01Z).</summary>
    private const ulong MinHeartbeatMs = 946_684_800_000UL;

    private const int MagicOffset = 0;
    private const int VersionOffset = 4;
    private const int HeaderBytesOffset = 6;
    private const int FlagsOffset = 42;

    /// <summary>
    /// Read the ring header at <paramref name="path"/>. Never throws: absent, empty, short and
    /// IO-blocked files all come back as an observation with a reason.
    /// </summary>
    public static TapRingHeader Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new TapRingHeader(TapRingHeaderStatus.Unreadable, path ?? "", Reason: "no ring path resolved");

        long length;
        try
        {
            // A directory sitting where the ring should be is NOT "absent" — something occupies the
            // path and no header can be read from it. Report that instead of guessing a state.
            if (Directory.Exists(path))
                return new TapRingHeader(TapRingHeaderStatus.Unreadable, path,
                    Reason: "path exists but is a directory, not a file");
            var info = new FileInfo(path);
            if (!info.Exists)
                return new TapRingHeader(TapRingHeaderStatus.Absent, path);
            length = info.Length;
        }
        catch (Exception ex)
        {
            return new TapRingHeader(TapRingHeaderStatus.Unreadable, path, Reason: $"ring file stat failed: {ex.Message}");
        }

        // A zero-length file is the tap's CreateFile/SetEndOfFile window: the ring exists but no
        // header has been published, which is exactly "installed, never loaded".
        if (length == 0)
            return new TapRingHeader(TapRingHeaderStatus.Read, path, LengthBytes: 0, Reason: "header not yet published");

        var buf = new byte[HeaderBytes];
        int read;
        try
        {
            // The tap keeps the file mapped and its log handle open, so share everything: this is a
            // read-only peek and must never block the tap or fail because the tap holds the file.
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.None);
            read = fs.Read(buf, 0, HeaderBytes);
        }
        catch (Exception ex)
        {
            return new TapRingHeader(TapRingHeaderStatus.Unreadable, path, LengthBytes: length,
                Reason: $"ring header unreadable: {ex.Message}");
        }

        if (read < HeaderBytes)
            return new TapRingHeader(TapRingHeaderStatus.Unreadable, path, LengthBytes: length,
                Reason: $"short header ({read} of {HeaderBytes} bytes)");

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(MagicOffset));
        var version = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(VersionOffset));
        var headerBytes = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(HeaderBytesOffset));
        var heartbeatMs = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(HeartbeatOffset));
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(FlagsOffset));

        DateTime? heartbeatUtc = null;
        if (heartbeatMs != 0)
        {
            // A torn/garbage header can carry an implausible value (a u64 that does not fit, or one
            // from before the tap existed). That is an observation we may not make, so it is
            // reported as unreadable instead of being rendered as a stale running tap.
            if (heartbeatMs > long.MaxValue || heartbeatMs < MinHeartbeatMs)
                return new TapRingHeader(TapRingHeaderStatus.Unreadable, path, LengthBytes: length,
                    Reason: $"header heartbeat {heartbeatMs} ms is not a valid timestamp");
            heartbeatUtc = DateTimeOffset.FromUnixTimeMilliseconds((long)heartbeatMs).UtcDateTime;
        }

        return new TapRingHeader(TapRingHeaderStatus.Read, path, magic, version, headerBytes, flags,
            heartbeatUtc, length);
    }

    /// <summary>
    /// Map an observed header onto the runtime's tap facts — the single place a tap state is decided.
    /// <paramref name="nowUtc"/> is passed in (never read from the clock here) so the state and the
    /// rendered heartbeat age are computed from the same instant.
    /// </summary>
    public static TapStateFacts ToFacts(TapRingHeader header, DateTime nowUtc)
    {
        var evidence = Evidence(header);

        switch (header.Status)
        {
            case TapRingHeaderStatus.Absent:
                return new TapStateFacts(ReportedState: TapStates.NotInstalled, RingEvidence: evidence);

            case TapRingHeaderStatus.Unreadable:
                // Never guessed into a state: not reported, and the reason travels in the evidence.
                return new TapStateFacts(ReportedState: null, RingEvidence: evidence);

            default:
                // An empty file is the tap's create-then-publish window: installed, never loaded.
                // It must be decided BEFORE the magic check (there is no header to compare).
                if (header.LengthBytes == 0)
                    return new TapStateFacts(ReportedState: TapStates.InstalledNotLoaded, RingEvidence: evidence);
                if (!header.MagicMatches)
                    return new TapStateFacts(ReportedState: TapStates.ProtocolMismatch, RingEvidence: evidence);
                if (!header.VersionMatches)
                    return new TapStateFacts(ReportedState: TapStates.ProtocolMismatch, RingEvidence: evidence);
                if (header.HeartbeatUtc is null)
                    return new TapStateFacts(ReportedState: TapStates.InstalledNotLoaded, RingEvidence: evidence);

                var age = nowUtc - header.HeartbeatUtc.Value;
                var state = age < FreshHeartbeat ? TapStates.Running : TapStates.Stale;
                return new TapStateFacts(ReportedState: state, HeartbeatUtc: header.HeartbeatUtc,
                    RingEvidence: evidence);
        }
    }

    /// <summary>
    /// The observed evidence line for the UI: what the probe saw, in plain words. Never a claim the
    /// probe could not make (an unreadable header says so, with its reason).
    /// </summary>
    public static string Evidence(TapRingHeader header)
    {
        var file = $"ring '{header.Path}'";
        switch (header.Status)
        {
            case TapRingHeaderStatus.Absent:
                return $"{file} absent - the tap has not installed its ring here";
            case TapRingHeaderStatus.Unreadable:
                return $"{file} unreadable: {header.Reason ?? "no reason reported"} - state not guessed";
        }

        if (header.LengthBytes == 0)
            return $"{file} present but empty - the tap has never published a header";

        if (!header.MagicMatches)
            return $"{file} has magic 0x{header.Magic:X8}, expected 0x{Magic:X8} - foreign ring";

        if (!header.VersionMatches)
            return $"{file} is protocol version {header.Version}, this bridge expects {SupportedVersion}";

        return header.HeartbeatUtc is null
            ? $"{file} header v{header.Version} read; heartbeat never published (the tap has not run)"
            : $"{file} header v{header.Version} read; heartbeat {header.HeartbeatUtc.Value:yyyy-MM-ddTHH:mm:ssZ}";
    }
}
