// W4 install/lifecycle (t_cf045e18): the tap is the only artifact this writes.
//
// The contract, in the order the code enforces it:
//   1. never touch a slot we cannot identify — a pre-existing dinput8.dll that the manifest does not
//      track is refused with ProxyConflict unless the operator explicitly adopts the slot;
//   2. write a temp file IN THE TARGET DIRECTORY, read it back and compare SHA-256, then rename onto
//      the slot — a failed verify or rename restores the previous bytes exactly;
//   3. record what landed (path, hash, timestamp, tap version, backup) in the manifest;
//   4. ask for elevation only after a write was actually denied;
//   5. uninstall deletes only a tap whose hash matches the manifest, restores the backup
//      byte-identical, verifies absence, and leaves no manifest behind.
//
// Nothing here reads or writes the registry, installs a service, or loads a driver. Uninstall is a
// file operation, so deleting the file by hand must (and does) leave a recoverable state.

using System.IO;
using EdMoza.Weapons.Diagnostics;

namespace EdMoza.Install;

/// <summary>What to do about a dinput8.dll that is already in the slot.</summary>
public enum ProxyPolicy
{
    /// <summary>Default: refuse. An untracked proxy in the slot is a conflict, not an invitation.</summary>
    Refuse = 0,

    /// <summary>Operator override: back the existing file up (manifest-tracked) and take the slot.</summary>
    Adopt = 1,
}

public sealed record TapInstallOptions(
    ProxyPolicy Proxy = ProxyPolicy.Refuse,
    bool AllowElevation = true,
    bool RefuseWhenLastLoadResolvedNothing = false);

public sealed record TapInstallRequest(
    string TapSourcePath,
    string GameDirectory,
    string? GameExePath = null,
    string? ManifestPath = null,
    string? StatusPath = null,
    string? TapLogPath = null);

public sealed record TapUninstallRequest(
    string? GameDirectory,
    string? ManifestPath = null,
    string? StatusPath = null,
    IReadOnlyList<string>? CandidateRoots = null);

public sealed record TapStatusRequest(
    string? GameDirectory,
    string? ManifestPath = null,
    string? StatusPath = null);

public enum TapInstallDisposition
{
    Installed = 0,
    Upgraded = 1,
    AlreadyInstalled = 2,
    Uninstalled = 3,
    Failed = 4,
    Denied = 5,
    Conflict = 6,
    Bypassed = 7,
}

/// <summary>The result of one install/uninstall. <see cref="State"/> is a W4 state tag.</summary>
public sealed record TapInstallOutcome(
    string State,
    TapInstallDisposition Disposition,
    bool Changed,
    string Detail,
    TapInstallManifest? Manifest,
    IReadOnlyList<string> Evidence);

/// <summary>What <see cref="TapInstaller.Status"/> observed. It never reports Running: it has no heartbeat.</summary>
public sealed record TapLifecycleStatus(
    string State,
    string Detail,
    bool TapFilePresent,
    bool BackupPresent,
    TapInstallManifest? Manifest,
    IReadOnlyList<string> Evidence);

public sealed class TapInstaller
{
    public const string SlotFileName = "dinput8.dll";

    private readonly IInstallFileSystem _fs;
    private readonly IElevationProvider? _elevation;
    private readonly Func<DateTime> _nowUtc;

    public TapInstaller(IInstallFileSystem? fileSystem = null, IElevationProvider? elevation = null,
        Func<DateTime>? nowUtc = null)
    {
        _fs = fileSystem ?? new PhysicalFileSystem();
        _elevation = elevation;
        _nowUtc = nowUtc ?? (() => DateTime.UtcNow);
    }

    // ---- install ---------------------------------------------------------------------------

    public TapInstallOutcome Install(TapInstallRequest request, TapInstallOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        options ??= new TapInstallOptions();

        var now = _nowUtc();
        var evidence = new List<string>();
        var manifestPath = request.ManifestPath ?? TapInstallManifest.DefaultPath();
        var gameDir = request.GameDirectory;
        var gameExe = request.GameExePath ?? Path.Combine(gameDir, GameInstallLocator.ExeName);
        var tapPath = Path.Combine(gameDir, SlotFileName);

        byte[] sourceBytes;
        try
        {
            sourceBytes = _fs.ReadAllBytes(request.TapSourcePath);
        }
        catch (Exception ex)
        {
            return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                TapInstallDisposition.Failed, false,
                $"the tap to install could not be read: {ex.Message}", null, evidence), now);
        }

        var sourceHash = Sha256Hex.OfBytes(sourceBytes);
        evidence.Add($"tap source '{request.TapSourcePath}' sha256 {sourceHash}");

        // §6: where the six hooks do not resolve, install NOTHING and publish Bypassed with the
        // observed reason. This is opt-in (the operator passes the tap log to check) because a log
        // from a previous game build must not silently veto a later, fixed install.
        if (options.RefuseWhenLastLoadResolvedNothing && !string.IsNullOrWhiteSpace(request.TapLogPath))
        {
            var log = TapLogProbe.Read(request.TapLogPath!);
            evidence.AddRange(log.Evidence);
            if (log.Bypassed == true)
            {
                var reason = log.BypassReason ?? "the tap resolved none of its hooks";
                if (!string.IsNullOrWhiteSpace(request.StatusPath))
                {
                    try
                    {
                        TapStatusFile.WriteBypass(request.StatusPath!, reason, now, evidence.ToArray());
                    }
                    catch (Exception ex)
                    {
                        evidence.Add($"the bypass status could not be published: {ex.Message}");
                    }
                }

                return new TapInstallOutcome(TapStates.Bypassed, TapInstallDisposition.Bypassed, false,
                    $"nothing was installed: {reason}. The game is unmodified.", null, evidence);
            }
        }

        var manifest = TapInstallManifest.Load(manifestPath, out var manifestError);
        if (manifestError is not null) evidence.Add(manifestError!);

        // Never invent the target directory: the locator resolves the game's own folder and the
        // installer writes into it. A missing directory means the resolution was wrong, not that we
        // should create a folder the game will never read.
        if (!_fs.DirectoryExists(gameDir))
        {
            return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                TapInstallDisposition.Failed, false,
                $"the game directory '{gameDir}' does not exist - resolve the game install location first",
                manifest, evidence), now);
        }

        byte[]? existingBytes = null;
        try
        {
            if (_fs.FileExists(tapPath)) existingBytes = _fs.ReadAllBytes(tapPath);
        }
        catch (Exception ex)
        {
            return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                TapInstallDisposition.Failed, false,
                $"the existing dinput8.dll could not be read, so it cannot be identified or backed up: {ex.Message}",
                manifest, evidence), now);
        }

        var existingHash = existingBytes is null ? null : Sha256Hex.OfBytes(existingBytes);

        if (existingHash == sourceHash)
        {
            // The exact tap is already in the slot. Re-record it if the manifest is missing/stale,
            // but never create a backup of our own file.
            var installedUtc = manifest?.InstalledUtc ?? now;
            var refreshed = new TapInstallManifest(gameExe, gameDir, tapPath, sourceHash,
                TapInstallManifest.CurrentTapVersion, installedUtc, manifest?.BackupPath, manifest?.BackupSha256);
            var changed = false;
            if (!ManifestEquals(manifest, refreshed))
            {
                try
                {
                    TapInstallManifest.Save(manifestPath, refreshed, _fs);
                    changed = true;
                    evidence.Add($"manifest written to '{manifestPath}'");
                }
                catch (Exception ex)
                {
                    return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                        TapInstallDisposition.Failed, false,
                        $"the tap is already in place but its manifest could not be recorded, so the install is not" +
                        $" recorded: {ex.Message}", manifest, evidence), now);
                }
            }

            return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstalledNotLoaded,
                TapInstallDisposition.AlreadyInstalled, changed,
                $"the tap is already installed at '{tapPath}' and matches the source byte for byte",
                refreshed, evidence), now);
        }

        var slotIsOurs = existingHash is not null
                         && manifest is not null
                         && PathsEqual(manifest.TapPath, tapPath)
                         && string.Equals(manifest.TapSha256, existingHash, StringComparison.OrdinalIgnoreCase);

        if (existingHash is not null && !slotIsOurs && options.Proxy != ProxyPolicy.Adopt)
        {
            evidence.Add($"slot '{tapPath}' holds a dinput8.dll this install does not track (sha256 {existingHash})");
            return Publish(request.StatusPath, new TapInstallOutcome(TapStates.ProxyConflict,
                TapInstallDisposition.Conflict, false,
                $"another dinput8.dll occupies '{tapPath}'; it was left untouched. " +
                "Remove the other proxy, or adopt the slot explicitly to back it up and replace it.",
                manifest, evidence), now);
        }

        // Only a FOREIGN dinput8.dll this install adopts is a restorable backup. Replacing a tap the
        // manifest already tracks (an upgrade) must NOT save the old tap as the "backup": uninstall
        // would then faithfully restore our own previous tap and leave a dinput8.dll behind, which is
        // exactly the residue §5 forbids. An upgrade carries the existing backup record forward
        // instead, so an originally adopted third-party dll is still restored on uninstall.
        var backup = existingHash is not null && !slotIsOurs;
        var attempt = WriteVerified(request, sourceBytes, sourceHash, tapPath, gameDir, existingBytes, existingHash,
            backup, now, evidence);

        if (!attempt.Ok && attempt.Denied)
        {
            var elevation = options.AllowElevation ? _elevation : null;
            if (elevation is null)
            {
                return Publish(request.StatusPath, new TapInstallOutcome(TapStates.AccessDenied,
                    TapInstallDisposition.Denied, false,
                    $"the write to '{gameDir}' was denied and no elevation path is available: {attempt.Detail}",
                    manifest, evidence), now);
            }

            evidence.Add("the write was denied; asking for elevation");
            var result = elevation.Elevate(
                $"writing the EdMoza tap to '{tapPath}'",
                ElevationArguments(request, manifestPath));

            switch (result)
            {
                case ElevationOutcome.Elevated:
                {
                    string? landedHash = null;
                    try { if (_fs.FileExists(tapPath)) landedHash = Sha256Hex.OfBytes(_fs.ReadAllBytes(tapPath)); }
                    catch (Exception ex) { evidence.Add($"the elevated write could not be verified: {ex.Message}"); }

                    if (landedHash != sourceHash)
                    {
                        return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                            TapInstallDisposition.Failed, false,
                            "elevation returned but no tap matching the source hash is on disk", manifest, evidence), now);
                    }

                    var elevatedManifest = TapInstallManifest.Load(manifestPath, out var elevatedError)
                                           ?? new TapInstallManifest(gameExe, gameDir, tapPath, sourceHash,
                                               TapInstallManifest.CurrentTapVersion, now);
                    if (elevatedError is not null) evidence.Add(elevatedError!);

                    return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstalledNotLoaded,
                        existingHash is null ? TapInstallDisposition.Installed : TapInstallDisposition.Upgraded,
                        true, $"the elevated install wrote and verified '{tapPath}'", elevatedManifest, evidence), now);
                }
                case ElevationOutcome.Declined:
                    return Publish(request.StatusPath, new TapInstallOutcome(TapStates.AccessDenied,
                        TapInstallDisposition.Denied, false,
                        $"the write to '{gameDir}' was denied and elevation was refused by the operator",
                        manifest, evidence), now);
                default:
                    return Publish(request.StatusPath, new TapInstallOutcome(TapStates.AccessDenied,
                        TapInstallDisposition.Denied, false,
                        $"the write to '{gameDir}' was denied and elevation is unavailable on this machine",
                        manifest, evidence), now);
            }
        }

        if (!attempt.Ok)
        {
            return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                TapInstallDisposition.Failed, false, attempt.Detail, manifest, evidence), now);
        }

        // A tap the manifest already tracked carries its original backup record forward (there is no
        // new backup: the slot held our own file). A foreign dll adopted in this install is the backup.
        var carriedBackupPath = slotIsOurs ? manifest!.BackupPath : attempt.BackupPath;
        var carriedBackupSha256 = slotIsOurs ? manifest!.BackupSha256 : attempt.PriorHash;
        var newManifest = new TapInstallManifest(gameExe, gameDir, tapPath, sourceHash,
            TapInstallManifest.CurrentTapVersion, now, carriedBackupPath, carriedBackupSha256);

        try
        {
            TapInstallManifest.Save(manifestPath, newManifest, _fs);
        }
        catch (Exception ex)
        {
            // The tap is on disk but its record could not be written. The record and the disk must not
            // disagree, so the slot is put back exactly as it was: the previous tap's bytes for an
            // upgrade, the adopted dll for an adoption, nothing for a fresh install. "Rolled back" is
            // only claimed when the restore is observed to have happened.
            var restoreEvidence = new List<string>();
            Rollback(tapPath, attempt.BackupPath, null, sourceHash, existingBytes, existingHash, restoreEvidence);
            evidence.AddRange(restoreEvidence);

            var restored = attempt.BackupPath is not null
                ? SlotMatches(tapPath, attempt.PriorHash)
                : existingBytes is null
                    ? !SafeFileExists(tapPath)
                    : SlotMatches(tapPath, existingHash);

            return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                TapInstallDisposition.Failed, !restored,
                restored
                    ? $"the tap was written but its manifest could not be recorded, so the previous state was restored: {ex.Message}"
                    : $"the tap was written but its manifest could not be recorded, and the previous state could not be restored - " +
                      $"'{tapPath}' is on disk but no manifest records it; re-run the install once the manifest path is writable: {ex.Message}",
                manifest, evidence), now);
        }

        evidence.Add($"manifest written to '{manifestPath}'");
        if (attempt.BackupPath is not null)
            evidence.Add($"previous dinput8.dll preserved at '{attempt.BackupPath}' (sha256 {attempt.PriorHash})");
        else if (slotIsOurs)
            evidence.Add(carriedBackupPath is not null
                ? $"replaced the tracked tap; the original backup record '{carriedBackupPath}' was kept, no new backup was created"
                : "replaced the tracked tap; there was no original backup to keep");

        return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstalledNotLoaded,
            slotIsOurs ? TapInstallDisposition.Upgraded : TapInstallDisposition.Installed,
            true,
            existingHash is null
                ? $"installed and verified '{tapPath}'"
                : slotIsOurs
                    ? $"replaced the tracked tap at '{tapPath}' (the previous file was an EdMoza tap, so it is not kept as a backup)"
                    : $"replaced the adopted dinput8.dll at '{tapPath}' (previous bytes preserved)",
            newManifest, evidence), now);
    }

    // ---- uninstall -------------------------------------------------------------------------

    public TapInstallOutcome Uninstall(TapUninstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = _nowUtc();
        var evidence = new List<string>();
        var manifestPath = request.ManifestPath ?? TapInstallManifest.DefaultPath();
        var manifest = TapInstallManifest.Load(manifestPath, out var manifestError);
        if (manifestError is not null) evidence.Add(manifestError!);

        var directory = request.GameDirectory ?? manifest?.GameDirectory;
        if (string.IsNullOrWhiteSpace(directory))
        {
            DeleteManifest(manifestPath, evidence);
            return Publish(request.StatusPath, new TapInstallOutcome(TapStates.NotInstalled,
                TapInstallDisposition.Uninstalled, false,
                "no game directory was found and no install is recorded: nothing to remove",
                null, evidence), now);
        }

        if (!_fs.DirectoryExists(directory))
        {
            evidence.Add($"recorded game directory '{directory}' no longer exists");
            var resolved = GameInstallLocator.Resolve(
                explicitPath: null,
                candidateRoots: request.CandidateRoots ?? GameInstallLocator.DefaultRoots(),
                environmentOverride: "",
                recordedDirectory: null);

            if (resolved.Found && _fs.DirectoryExists(resolved.Directory!))
            {
                directory = resolved.Directory!;
                evidence.Add($"resolved the game to its new location '{directory}' ({resolved.Source})");
            }
            else
            {
                if (manifest is null)
                {
                    // Nothing was ever recorded: there is no tap this installer could be responsible
                    // for and no record to lose, so say exactly that rather than claim a removal.
                    return Publish(request.StatusPath, new TapInstallOutcome(TapStates.NotInstalled,
                        TapInstallDisposition.Uninstalled, false,
                        $"the game directory '{directory}' does not exist and no install is recorded: nothing to remove",
                        null, evidence), now);
                }

                // The directory is gone AND the game was not found again, so the tap may still be on
                // disk at a location this process cannot observe. Saying "Uninstalled" and deleting
                // the manifest here would destroy the only record that could ever find it again
                // (§5: uninstall still works after the game moved). Report what was observed instead.
                return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                    TapInstallDisposition.Failed, false,
                    $"the game directory '{directory}' no longer exists and the game was not found; " +
                    "the tap was not removed and the install record was kept - pass the game directory so uninstall can finish",
                    manifest, evidence), now);
            }
        }

        var tapPath = Path.Combine(directory, SlotFileName);
        var backupPath = LocateBackup(directory, manifest, evidence);
        var slotPresent = SafeFileExists(tapPath);
        var changed = false;

        if (slotPresent)
        {
            string slotHash;
            try
            {
                slotHash = Sha256Hex.OfBytes(_fs.ReadAllBytes(tapPath));
            }
            catch (Exception ex)
            {
                return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                    TapInstallDisposition.Failed, false,
                    $"the tap at '{tapPath}' could not be read, so it was not deleted: {ex.Message}",
                    manifest, evidence), now);
            }

            var tracked = manifest is not null
                          && string.Equals(manifest.TapSha256, slotHash, StringComparison.OrdinalIgnoreCase);
            if (!tracked)
            {
                evidence.Add($"slot '{tapPath}' now holds sha256 {slotHash}, which the manifest did not write");
                return Publish(request.StatusPath, new TapInstallOutcome(TapStates.ProxyConflict,
                    TapInstallDisposition.Conflict, false,
                    $"the dinput8.dll at '{tapPath}' is not the tap this install wrote, so it was not deleted",
                    manifest, evidence), now);
            }

            try
            {
                _fs.Delete(tapPath);
            }
            catch (Exception ex)
            {
                return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                    TapInstallDisposition.Failed, false,
                    $"deleting the tap at '{tapPath}' failed: {ex.Message}", manifest, evidence), now);
            }

            if (SafeFileExists(tapPath))
            {
                return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                    TapInstallDisposition.Failed, true,
                    $"the tap at '{tapPath}' is still present after deletion", manifest, evidence), now);
            }
            evidence.Add($"deleted the tap at '{tapPath}' and verified it is absent");
            changed = true;
        }
        else
        {
            evidence.Add($"no tap file at '{tapPath}' (already removed, possibly by hand)");
        }

        var restored = false;
        if (backupPath is not null)
        {
            string backupHash;
            try
            {
                backupHash = Sha256Hex.OfBytes(_fs.ReadAllBytes(backupPath));
            }
            catch (Exception ex)
            {
                return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                    TapInstallDisposition.Failed, false,
                    $"the backup at '{backupPath}' could not be read, so it was not restored: {ex.Message}",
                    manifest, evidence), now);
            }

            var expected = manifest?.BackupSha256;
            if (expected is not null && !string.Equals(expected, backupHash, StringComparison.OrdinalIgnoreCase))
            {
                evidence.Add($"backup sha256 {backupHash} does not match the manifest's {expected}");
                return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                    TapInstallDisposition.Failed, false,
                    $"the backup at '{backupPath}' is not the file this install saved, so restoring it would not be byte-identical",
                    manifest, evidence), now);
            }

            try
            {
                if (SafeFileExists(tapPath)) _fs.Delete(tapPath);
                _fs.Move(backupPath, tapPath, overwrite: true);
                var restoredHash = Sha256Hex.OfBytes(_fs.ReadAllBytes(tapPath));
                if (!string.Equals(restoredHash, backupHash, StringComparison.OrdinalIgnoreCase))
                {
                    return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                        TapInstallDisposition.Failed, true,
                        $"the restored file at '{tapPath}' does not match the backup's hash", manifest, evidence), now);
                }

                restored = true;
                changed = true;
                evidence.Add($"restored the previous dinput8.dll from '{backupPath}' (sha256 {restoredHash}, byte-identical)");
                if (SafeFileExists(backupPath)) _fs.Delete(backupPath);
            }
            catch (Exception ex)
            {
                return Publish(request.StatusPath, new TapInstallOutcome(TapStates.InstallFailed,
                    TapInstallDisposition.Failed, false,
                    $"restoring the backup at '{backupPath}' failed: {ex.Message}", manifest, evidence), now);
            }
        }

        DeleteManifest(manifestPath, evidence);

        return Publish(request.StatusPath, new TapInstallOutcome(TapStates.NotInstalled,
            TapInstallDisposition.Uninstalled, changed,
            restored
                ? $"the tap is gone and the previous dinput8.dll was restored at '{tapPath}'"
                : $"the tap is gone from '{tapPath}' and nothing else was left behind",
            null, evidence), now);
    }

    // ---- status ----------------------------------------------------------------------------

    /// <summary>
    /// Observed lifecycle state. Deliberately never returns Running — a heartbeat is not something
    /// this method observes, and the card forbids a Running claim without one.
    /// </summary>
    public TapLifecycleStatus Status(TapStatusRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var evidence = new List<string>();
        var manifestPath = request.ManifestPath ?? TapInstallManifest.DefaultPath();
        var manifest = TapInstallManifest.Load(manifestPath, out var manifestError);
        if (manifestError is not null) evidence.Add(manifestError!);

        var directory = request.GameDirectory ?? manifest?.GameDirectory;
        if (string.IsNullOrWhiteSpace(directory))
            return new TapLifecycleStatus(TapStates.NotInstalled,
                "no game directory given and no install recorded", false, false, null, evidence);

        var tapPath = Path.Combine(directory, SlotFileName);
        if (!SafeFileExists(tapPath))
        {
            var backupWhenMissing = LocateBackup(directory, manifest, evidence);
            return new TapLifecycleStatus(TapStates.NotInstalled,
                $"the tap is not installed at '{tapPath}'", false, backupWhenMissing is not null, manifest, evidence);
        }

        string hash;
        try
        {
            hash = Sha256Hex.OfBytes(_fs.ReadAllBytes(tapPath));
        }
        catch (Exception ex)
        {
            evidence.Add($"the tap file could not be read: {ex.Message}");
            return new TapLifecycleStatus(TapStates.InstallFailed,
                $"the tap file at '{tapPath}' exists but cannot be read", true, false, manifest, evidence);
        }

        var tracked = manifest is not null
                      && string.Equals(manifest.TapSha256, hash, StringComparison.OrdinalIgnoreCase);
        var backup = LocateBackup(directory, manifest, evidence);

        if (!tracked)
        {
            evidence.Add(manifest is null
                ? $"no manifest tracks the dinput8.dll at '{tapPath}'"
                : $"the manifest records sha256 {manifest.TapSha256}; the slot holds {hash}");
            return new TapLifecycleStatus(TapStates.ProxyConflict,
                $"the dinput8.dll at '{tapPath}' is not a tap this install recorded", true, backup is not null,
                manifest, evidence);
        }

        evidence.Add($"the tap at '{tapPath}' matches the manifest (sha256 {hash})");
        return new TapLifecycleStatus(TapStates.InstalledNotLoaded,
            $"the tap is installed and verified at '{tapPath}' (no heartbeat is observed here)", true,
            backup is not null, manifest, evidence);
    }

    // ---- internals -------------------------------------------------------------------------

    private sealed record WriteAttempt(bool Ok, bool Denied, string Detail, string? BackupPath, string? PriorHash);

    private WriteAttempt WriteVerified(TapInstallRequest request, byte[] bytes, string sourceHash, string tapPath,
        string gameDir, byte[]? existingBytes, string? existingHash, bool backup, DateTime now, List<string> evidence)
    {
        string? backupPath = null;
        var temp = tapPath + ".edmoza-tmp-" + Guid.NewGuid().ToString("N");

        try
        {
            if (!_fs.DirectoryExists(gameDir)) _fs.CreateDirectory(gameDir);

            if (backup && existingHash is not null)
            {
                backupPath = Path.Combine(gameDir,
                    $"{SlotFileName}.edmoza-backup-{now:yyyyMMddTHHmmssZ}-{existingHash[..8]}");
                _fs.Move(tapPath, backupPath, overwrite: false);
                evidence.Add($"moved the existing dinput8.dll to '{backupPath}'");
            }

            _fs.WriteAllBytes(temp, bytes);

            var verifiedTemp = Sha256Hex.OfBytes(_fs.ReadAllBytes(temp));
            if (!string.Equals(verifiedTemp, sourceHash, StringComparison.OrdinalIgnoreCase))
                return Fail($"the temp write hashed to {verifiedTemp}, not the source's {sourceHash}");

            _fs.Move(temp, tapPath, overwrite: true);

            var verifiedSlot = Sha256Hex.OfBytes(_fs.ReadAllBytes(tapPath));
            if (!string.Equals(verifiedSlot, sourceHash, StringComparison.OrdinalIgnoreCase))
                return Fail($"the renamed tap hashed to {verifiedSlot}, not the source's {sourceHash}");

            return new WriteAttempt(true, false, "the tap was written and verified", backupPath, existingHash);
        }
        catch (UnauthorizedAccessException ex)
        {
            Rollback(tapPath, backupPath, temp, sourceHash, existingBytes, existingHash, evidence);
            return new WriteAttempt(false, true, ex.Message, null, existingHash);
        }
        catch (Exception ex)
        {
            Rollback(tapPath, backupPath, temp, sourceHash, existingBytes, existingHash, evidence);
            return new WriteAttempt(false, false, ex.Message, null, existingHash);
        }

        WriteAttempt Fail(string detail)
        {
            Rollback(tapPath, backupPath, temp, sourceHash, existingBytes, existingHash, evidence);
            return new WriteAttempt(false, false, detail, null, existingHash);
        }
    }

    /// <summary>
    /// Undo a half-done install: drop the temp file, then put the slot back exactly the way it was.
    /// <para>The slot is restored from the backup when one was taken (an adopted foreign dll), from the
    /// previous bytes when the slot held a tap this install tracks (an upgrade), or by deleting the file
    /// when the slot was empty (a fresh install). A restore is verified by hash, so "rolled back" is a
    /// claim the caller can only make after <see cref="SlotMatches"/> says it happened.</para>
    /// </summary>
    private void Rollback(string tapPath, string? backupPath, string? temp, string writtenHash,
        byte[]? priorBytes, string? priorHash, List<string>? evidence)
    {
        if (temp is not null)
        {
            try { if (_fs.FileExists(temp)) _fs.Delete(temp); }
            catch (Exception ex) { evidence?.Add($"could not delete the temp file '{temp}': {ex.Message}"); }
        }

        if (backupPath is not null)
        {
            try
            {
                if (_fs.FileExists(backupPath))
                {
                    if (_fs.FileExists(tapPath)) _fs.Delete(tapPath);
                    _fs.Move(backupPath, tapPath, overwrite: true);
                    evidence?.Add(SlotMatches(tapPath, priorHash)
                        ? $"restored the previous dinput8.dll from '{backupPath}' (sha256 {priorHash})"
                        : $"restored '{backupPath}' to '{tapPath}', but it does not hash to {priorHash}");
                }
                else
                {
                    evidence?.Add($"no backup at '{backupPath}': the slot was left as it was");
                }
            }
            catch (Exception ex)
            {
                evidence?.Add($"could not restore the previous dinput8.dll from '{backupPath}': {ex.Message}");
            }
            return;
        }

        if (priorBytes is null)
        {
            // The slot was empty before this install. Only remove OUR file: something else that
            // appeared in the slot while we were failing is not ours to delete.
            try
            {
                if (_fs.FileExists(tapPath))
                {
                    if (SlotMatches(tapPath, writtenHash))
                    {
                        _fs.Delete(tapPath);
                        evidence?.Add($"removed the tap this install wrote from '{tapPath}': the slot was empty before it");
                    }
                    else
                    {
                        evidence?.Add($"the slot at '{tapPath}' no longer holds the tap this install wrote, so it was left alone");
                    }
                }
            }
            catch (Exception ex)
            {
                evidence?.Add($"could not remove the tap this install wrote from '{tapPath}': {ex.Message}");
            }
            return;
        }

        // An upgrade: the previous tap's bytes were overwritten, so write them back through the same
        // temp + verify + rename path the install itself uses.
        if (SlotMatches(tapPath, priorHash))
        {
            evidence?.Add($"the slot at '{tapPath}' already holds the previous tap (sha256 {priorHash})");
            return;
        }

        var restoreTemp = tapPath + ".edmoza-restore-" + Guid.NewGuid().ToString("N");
        try
        {
            _fs.WriteAllBytes(restoreTemp, priorBytes);
            var restored = Sha256Hex.OfBytes(_fs.ReadAllBytes(restoreTemp));
            if (priorHash is not null && !string.Equals(restored, priorHash, StringComparison.OrdinalIgnoreCase))
            {
                evidence?.Add($"the previous tap could not be restored: the restore copy hashed to {restored}, not {priorHash}");
                return;
            }

            _fs.Move(restoreTemp, tapPath, overwrite: true);
            evidence?.Add($"restored the previous tap at '{tapPath}' (sha256 {priorHash})");
        }
        catch (Exception ex)
        {
            evidence?.Add($"the previous tap could not be restored at '{tapPath}': {ex.Message}");
        }
        finally
        {
            try { if (_fs.FileExists(restoreTemp)) _fs.Delete(restoreTemp); }
            catch (Exception ex) { evidence?.Add($"could not delete the restore copy '{restoreTemp}': {ex.Message}"); }
        }
    }

    /// <summary>True when the file exists and (given a hash) matches it byte for byte.</summary>
    private bool SlotMatches(string tapPath, string? hash)
    {
        try
        {
            if (!_fs.FileExists(tapPath)) return false;
            return hash is null
                   || string.Equals(Sha256Hex.OfBytes(_fs.ReadAllBytes(tapPath)), hash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private string? LocateBackup(string directory, TapInstallManifest? manifest, List<string> evidence)
    {
        if (manifest?.BackupPath is null) return null;
        if (SafeFileExists(manifest.BackupPath))
        {
            evidence.Add($"backup present at '{manifest.BackupPath}'");
            return manifest.BackupPath;
        }

        // The game may have been moved after install: the backup travels with the directory under
        // the same name, so look for it next to the slot before declaring it lost.
        var beside = Path.Combine(directory, Path.GetFileName(manifest.BackupPath));
        if (PathsEqual(beside, manifest.BackupPath)) return null;
        if (SafeFileExists(beside))
        {
            evidence.Add($"the recorded backup moved with the game: found at '{beside}'");
            return beside;
        }
        evidence.Add($"the recorded backup '{manifest.BackupPath}' is not present");
        return null;
    }

    private void DeleteManifest(string manifestPath, List<string> evidence)
    {
        try
        {
            if (_fs.FileExists(manifestPath))
            {
                _fs.Delete(manifestPath);
                evidence.Add($"removed the install manifest '{manifestPath}'");
            }
        }
        catch (Exception ex)
        {
            evidence.Add($"the install manifest '{manifestPath}' could not be removed: {ex.Message}");
        }
    }

    private bool SafeFileExists(string path)
    {
        try { return _fs.FileExists(path); }
        catch (Exception) { return false; }
    }

    private static bool PathsEqual(string a, string b)
    {
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), comparison);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool ManifestEquals(TapInstallManifest? left, TapInstallManifest right) =>
        left is not null
        && string.Equals(left.GameExePath, right.GameExePath, StringComparison.Ordinal)
        && PathsEqual(left.GameDirectory, right.GameDirectory)
        && PathsEqual(left.TapPath, right.TapPath)
        && string.Equals(left.TapSha256, right.TapSha256, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.TapVersion, right.TapVersion, StringComparison.Ordinal)
        && left.InstalledUtc == right.InstalledUtc
        && string.Equals(left.BackupPath, right.BackupPath, StringComparison.Ordinal)
        && string.Equals(left.BackupSha256, right.BackupSha256, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> ElevationArguments(TapInstallRequest request, string manifestPath) => new[]
    {
        "tap-install",
        "--tap", request.TapSourcePath,
        "--game-dir", request.GameDirectory,
        "--manifest", manifestPath,
    };

    private TapInstallOutcome Publish(string? statusPath, TapInstallOutcome outcome, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(statusPath)) return outcome;
        try
        {
            TapStatusFile.Save(statusPath!, new TapStatusRecord(
                State: outcome.State,
                Reason: outcome.Disposition is TapInstallDisposition.Failed or TapInstallDisposition.Denied
                    or TapInstallDisposition.Conflict
                    ? outcome.Detail
                    : null,
                Detail: outcome.Detail,
                Evidence: outcome.Evidence,
                AtUtc: now,
                TapPath: outcome.Manifest?.TapPath,
                TapSha256: outcome.Manifest?.TapSha256,
                GameDirectory: outcome.Manifest?.GameDirectory));
        }
        catch (Exception)
        {
            // Publishing status never changes the outcome of the operation itself.
        }
        return outcome;
    }
}