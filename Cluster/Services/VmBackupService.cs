using Cluster.Interface;
using Cluster.Models.Options;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cluster.Services;

public sealed record VmBackupEntryInfo(
    string BackupId,
    string VmName,
    string VmUuid,
    string Description,
    long SizeBytes,
    string DiskSha256,
    long CreatedAtUnixSeconds,
    string OwnershipKind);

public sealed record VmBackupListResult(
    string Name,
    string Uuid,
    IReadOnlyList<VmBackupEntryInfo> Backups);

public sealed record VmBackupMutationResult(
    string Name,
    string Uuid,
    VmBackupEntryInfo Backup);

internal sealed record VmBackupManifest(
    string BackupId,
    string VmName,
    string VmUuid,
    string Description,
    long SizeBytes,
    string DiskSha256,
    long CreatedAtUnixSeconds,
    string OwnershipKind);

// Manages standalone qcow2 backups beneath BackupDirectory/<uuid>/<backupId>.
// Enforces marker verification, SHA-256 integrity, delete protection on restore, and exact-file deletion.
public sealed class VmBackupService(
    IOptions<BackupOptions> backupOptions,
    IOptions<ProvisioningOptions> provisioningOptions,
    IVirshClient virshClient,
    IVirtualMachineLockManager lockManager,
    Func<ProcessStartInfo, CancellationToken, Task<ExternalCommandResult>>? runner = null)
{
    private const string _markerFileName = ".managed-by-kvmcontrol";
    private const string _manifestFileName = "manifest.json";
    private const string _diskFileName = "disk.qcow2";
    private const string _domainXmlFileName = "domain.xml";
    private const int _commandTimeoutSeconds = 600;
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly Regex _backupIdPattern = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<VmBackupListResult> ListAsync(string name, string expectedUuid, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        EnsureEnabled();
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireManagedVmAsync(name, canonicalUuid, token);
                string vmBackupRoot = GetVmBackupRoot(canonicalUuid);
                if (!Directory.Exists(vmBackupRoot))
                {
                    return new VmBackupListResult(vm.Name, vm.Uuid, []);
                }

                EnsureNoReparsePoint(vmBackupRoot, GetBackupBaseRoot());
                List<VmBackupEntryInfo> entries = [];
                foreach (string directory in Directory.EnumerateDirectories(vmBackupRoot))
                {
                    string folderName = Path.GetFileName(directory);
                    if (!_backupIdPattern.IsMatch(folderName))
                    {
                        continue;
                    }

                    try
                    {
                        VmBackupManifest manifest = LoadVerifiedManifest(directory, canonicalUuid, folderName);
                        entries.Add(ToEntry(manifest));
                    }
                    catch (Exception exception) when (exception is InvalidOperationException or IOException or JsonException)
                    {
                        // Skip unreadable or unverified directories instead of claiming ownership.
                    }
                }

                VmBackupEntryInfo[] ordered = entries
                    .OrderByDescending(item => item.CreatedAtUnixSeconds)
                    .ThenBy(item => item.BackupId, StringComparer.Ordinal)
                    .ToArray();
                return new VmBackupListResult(vm.Name, vm.Uuid, ordered);
            },
            cancellationToken);
    }

    public async Task<VmBackupMutationResult> CreateAsync(string name, string expectedUuid, string backupId, string description, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateBackupId(backupId);
        string sanitizedDescription = VmSnapshotService.ValidateDescription(description);
        EnsureEnabled();
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireFullOwnershipVmAsync(name, canonicalUuid, token);
                string vmBackupRoot = GetVmBackupRoot(canonicalUuid);
                string targetDir = ResolveBackupDirectory(canonicalUuid, backupId);
                if (Directory.Exists(targetDir))
                {
                    throw new InvalidOperationException($"Backup '{backupId}' already exists.");
                }

                int maxBackups = Math.Clamp(backupOptions.Value.MaxBackupsPerVm, 1, 500);
                if (Directory.Exists(vmBackupRoot))
                {
                    EnsureNoReparsePoint(vmBackupRoot, GetBackupBaseRoot());
                    int existingCount = Directory.EnumerateDirectories(vmBackupRoot)
                        .Count(path => File.Exists(Path.Combine(path, _manifestFileName)));
                    if (existingCount >= maxBackups)
                    {
                        throw new InvalidOperationException($"Maximum backup count ({maxBackups}) reached for this virtual machine.");
                    }
                }

                string sourceDiskPath = ResolveManagedVmDiskPath(name, canonicalUuid);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                if (VmTemplateMetadata.Read(inactive.Xml, canonicalUuid).IsTemplate)
                {
                    throw new InvalidOperationException("Template virtual machines cannot be backed up directly.");
                }

                Directory.CreateDirectory(vmBackupRoot);
                EnsureNoReparsePoint(vmBackupRoot, GetBackupBaseRoot());
                string tempDir = Path.Combine(vmBackupRoot, $".tmp-{backupId}-{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempDir);
                try
                {
                    string tempDisk = Path.Combine(tempDir, _diskFileName);
                    List<string> args = ["convert", "-f", "qcow2", "-O", "qcow2"];
                    if (vm.State is VirshVirtualMachineState.Running or VirshVirtualMachineState.Blocked or VirshVirtualMachineState.Paused)
                    {
                        args.Add("--force-share");
                    }

                    args.Add(sourceDiskPath);
                    args.Add(tempDisk);

                    ExternalCommandResult convertResult = await RunQemuImgAsync(args, token);
                    if (convertResult.ExitCode != 0)
                    {
                        throw new InvalidOperationException("Failed to export virtual machine disk backup.");
                    }

                    string diskSha256 = await ComputeSha256Async(tempDisk, token);
                    long sizeBytes = new FileInfo(tempDisk).Length;
                    long createdAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                    await File.WriteAllTextAsync(Path.Combine(tempDir, _domainXmlFileName), inactive.Xml, new UTF8Encoding(false), token);
                    await File.WriteAllTextAsync(Path.Combine(tempDir, _markerFileName), canonicalUuid, new UTF8Encoding(false), token);
                    VmBackupManifest manifest = new(backupId, vm.Name, canonicalUuid, sanitizedDescription, sizeBytes, diskSha256, createdAt, "full");
                    await File.WriteAllTextAsync(Path.Combine(tempDir, _manifestFileName), JsonSerializer.Serialize(manifest, _jsonOptions), new UTF8Encoding(false), token);

                    Directory.Move(tempDir, targetDir);
                    return new VmBackupMutationResult(vm.Name, vm.Uuid, ToEntry(manifest));
                }
                catch
                {
                    TryDeleteTempDirectory(tempDir);
                    throw;
                }
            },
            cancellationToken);
    }

    public async Task<VirshVirtualMachine> RestoreAsync(string name, string expectedUuid, string backupId, bool force, bool start, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateBackupId(backupId);
        EnsureEnabled();
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        return await lockManager.RunAsync(
            name,
            async token =>
            {
                VirshVirtualMachine vm = await RequireFullOwnershipVmAsync(name, canonicalUuid, token);
                VirshDomainXml inactive = await virshClient.DumpXmlAsync(canonicalUuid, inactive: true, token);
                if (VmTemplateMetadata.Read(inactive.Xml, canonicalUuid).IsTemplate)
                {
                    throw new InvalidOperationException("Template virtual machines cannot be restored from backup.");
                }

                VmPolicySnapshot policySnapshot = VmOperationsPolicy.Read(inactive.Xml, vm.Name, canonicalUuid);
                if (policySnapshot.Policy.DeleteProtection)
                {
                    throw new InvalidOperationException("Delete protection prevents overwriting this virtual machine from a backup.");
                }

                string backupDir = ResolveBackupDirectory(canonicalUuid, backupId);
                VmBackupManifest manifest = LoadVerifiedManifest(backupDir, canonicalUuid, backupId);
                string backupDiskPath = Path.Combine(backupDir, _diskFileName);
                EnsureRegularNonReparseFile(backupDiskPath);
                string actualSha = await ComputeSha256Async(backupDiskPath, token);
                if (!string.Equals(actualSha, manifest.DiskSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Backup disk checksum does not match manifest.");
                }

                if (vm.State != VirshVirtualMachineState.Shutoff)
                {
                    if (!force)
                    {
                        throw new InvalidOperationException("Virtual machine must be shut off before restoring from backup.");
                    }

                    await virshClient.ChangePowerStateAsync(name, VirshPowerAction.ForceOff, token);
                }

                string targetDiskPath = ResolveManagedVmDiskPath(name, canonicalUuid);
                string vmDir = Path.GetDirectoryName(targetDiskPath)!;
                string tempRestorePath = Path.Combine(vmDir, $"{_diskFileName}.restore.{backupId}");
                try
                {
                    ExternalCommandResult convertResult = await RunQemuImgAsync(
                        ["convert", "-f", "qcow2", "-O", "qcow2", backupDiskPath, tempRestorePath],
                        token);
                    if (convertResult.ExitCode != 0)
                    {
                        throw new InvalidOperationException("Failed to restore virtual machine disk image.");
                    }

                    File.Move(tempRestorePath, targetDiskPath, overwrite: true);
                }
                finally
                {
                    if (File.Exists(tempRestorePath))
                    {
                        File.Delete(tempRestorePath);
                    }
                }

                if (start)
                {
                    return await virshClient.ChangePowerStateAsync(name, VirshPowerAction.Start, token);
                }

                return await virshClient.GetVirtualMachineAsync(name, token) ?? vm;
            },
            cancellationToken);
    }

    public async Task DeleteAsync(string name, string expectedUuid, string backupId, CancellationToken cancellationToken)
    {
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ValidateBackupId(backupId);
        EnsureEnabled();
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");

        await lockManager.RunAsync(
            name,
            token =>
            {
                string backupDir = ResolveBackupDirectory(canonicalUuid, backupId);
                if (!Directory.Exists(backupDir))
                {
                    return Task.FromResult(true);
                }

                // Verify ownership marker and manifest before removing known exact files only.
                LoadVerifiedManifest(backupDir, canonicalUuid, backupId);
                string[] allowedFiles = [_diskFileName, _domainXmlFileName, _manifestFileName, _markerFileName];
                foreach (string fileName in allowedFiles)
                {
                    string filePath = Path.Combine(backupDir, fileName);
                    if (File.Exists(filePath))
                    {
                        EnsureRegularNonReparseFile(filePath);
                        File.Delete(filePath);
                    }
                }

                if (!Directory.EnumerateFileSystemEntries(backupDir).Any())
                {
                    Directory.Delete(backupDir, recursive: false);
                }

                return Task.FromResult(true);
            },
            cancellationToken);
    }

    internal static void ValidateBackupId(string backupId)
    {
        if (string.IsNullOrWhiteSpace(backupId) || !_backupIdPattern.IsMatch(backupId))
        {
            throw new ArgumentException("Backup ID is invalid.", nameof(backupId));
        }
    }

    internal string ResolveBackupDirectory(string canonicalUuid, string backupId)
    {
        ValidateBackupId(backupId);
        string baseRoot = GetBackupBaseRoot();
        string vmRoot = GetVmBackupRoot(canonicalUuid);
        string target = Path.GetFullPath(Path.Combine(vmRoot, backupId));
        string prefix = vmRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!target.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Backup directory escapes the configured backup root.");
        }

        if (Directory.Exists(baseRoot))
        {
            EnsureNoReparsePoint(baseRoot, baseRoot);
        }

        if (Directory.Exists(vmRoot))
        {
            EnsureNoReparsePoint(vmRoot, baseRoot);
        }

        if (Directory.Exists(target))
        {
            EnsureNoReparsePoint(target, baseRoot);
        }

        return target;
    }

    internal static VmBackupManifest LoadVerifiedManifest(string backupDir, string canonicalUuid, string expectedBackupId)
    {
        string markerPath = Path.Combine(backupDir, _markerFileName);
        string manifestPath = Path.Combine(backupDir, _manifestFileName);
        string diskPath = Path.Combine(backupDir, _diskFileName);
        if (!File.Exists(markerPath) || !File.Exists(manifestPath) || !File.Exists(diskPath))
        {
            throw new InvalidOperationException("Backup directory is missing required ownership or data files.");
        }

        EnsureRegularNonReparseFile(markerPath);
        EnsureRegularNonReparseFile(manifestPath);
        EnsureRegularNonReparseFile(diskPath);

        string markerUuid = File.ReadAllText(markerPath, Encoding.UTF8).Trim();
        if (!string.Equals(markerUuid, canonicalUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Backup ownership marker does not match virtual machine UUID.");
        }

        VmBackupManifest manifest = JsonSerializer.Deserialize<VmBackupManifest>(
            File.ReadAllText(manifestPath, Encoding.UTF8),
            _jsonOptions) ?? throw new InvalidOperationException("Backup manifest could not be parsed.");
        if (!string.Equals(manifest.BackupId, expectedBackupId, StringComparison.Ordinal)
            || !string.Equals(manifest.VmUuid, canonicalUuid, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(manifest.DiskSha256)
            || manifest.SizeBytes < 0)
        {
            throw new InvalidOperationException("Backup manifest does not match expected identity.");
        }

        return manifest;
    }

    private void EnsureEnabled()
    {
        if (!backupOptions.Value.Enabled)
        {
            throw new InvalidOperationException("VM backup service is disabled on this node.");
        }
    }

    private string GetBackupBaseRoot()
    {
        string configured = backupOptions.Value.BackupDirectory;
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException("Backup directory is not configured.");
        }

        return Path.GetFullPath(configured);
    }

    private string GetVmBackupRoot(string canonicalUuid)
    {
        string baseRoot = GetBackupBaseRoot();
        string vmRoot = Path.GetFullPath(Path.Combine(baseRoot, canonicalUuid));
        string prefix = baseRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!vmRoot.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Backup VM directory escapes the configured backup root.");
        }

        return vmRoot;
    }

    private string ResolveManagedVmDiskPath(string name, string canonicalUuid)
    {
        string vmBase = Path.GetFullPath(provisioningOptions.Value.VirtualMachineDirectory);
        string vmDir = Path.GetFullPath(Path.Combine(vmBase, name));
        string prefix = vmBase.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!vmDir.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Virtual machine storage path escapes managed root.");
        }

        EnsureNoReparsePoint(vmDir, vmBase);
        string markerPath = Path.Combine(vmDir, VirtualMachineProvisioner.ManagedMarkerFileName);
        string diskPath = Path.Combine(vmDir, _diskFileName);
        if (!File.Exists(markerPath) || !File.Exists(diskPath))
        {
            throw new InvalidOperationException("Managed virtual machine storage marker or disk is missing.");
        }

        EnsureRegularNonReparseFile(markerPath);
        EnsureRegularNonReparseFile(diskPath);
        string recordedUuid = File.ReadAllText(markerPath, Encoding.UTF8).Trim();
        if (!string.Equals(recordedUuid, canonicalUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Virtual machine storage marker does not match UUID.");
        }

        return diskPath;
    }

    private async Task<VirshVirtualMachine> RequireManagedVmAsync(string name, string canonicalUuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine vm = await virshClient.GetVirtualMachineAsync(name, cancellationToken)
            ?? throw new VirtualMachineNotFoundException(name);
        if (!string.Equals(vm.Uuid, canonicalUuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The virtual machine UUID does not match.");
        }

        return vm;
    }

    private async Task<VirshVirtualMachine> RequireFullOwnershipVmAsync(string name, string canonicalUuid, CancellationToken cancellationToken)
    {
        VirshVirtualMachine vm = await RequireManagedVmAsync(name, canonicalUuid, cancellationToken);
        VirtualMachineOwnership ownership = await virshClient.GetOwnershipAsync(canonicalUuid, cancellationToken);
        if (ownership != VirtualMachineOwnership.Full)
        {
            throw new InvalidOperationException("Only natively managed virtual machines support backup operations.");
        }

        return vm;
    }

    private static void EnsureNoReparsePoint(string path, string stopAtRoot)
    {
        string normalizedStop = Path.GetFullPath(stopAtRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current))
            {
                FileAttributes attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException("Backup path must not traverse symlinks or reparse points.");
                }
            }

            string trimmed = current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(trimmed, normalizedStop, StringComparison.Ordinal))
            {
                break;
            }

            current = Path.GetDirectoryName(trimmed);
        }
    }

    private static void EnsureRegularNonReparseFile(string filePath)
    {
        FileAttributes attributes = File.GetAttributes(filePath);
        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
        {
            throw new InvalidOperationException("Backup file must be a regular non-symlink file.");
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using FileStream stream = File.OpenRead(filePath);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }

    private static VmBackupEntryInfo ToEntry(VmBackupManifest manifest)
    {
        return new VmBackupEntryInfo(
            manifest.BackupId,
            manifest.VmName,
            manifest.VmUuid,
            manifest.Description,
            manifest.SizeBytes,
            manifest.DiskSha256,
            manifest.CreatedAtUnixSeconds,
            manifest.OwnershipKind);
    }

    private static void TryDeleteTempDirectory(string tempDir)
    {
        try
        {
            if (!Directory.Exists(tempDir))
            {
                return;
            }

            foreach (string file in Directory.EnumerateFiles(tempDir))
            {
                File.Delete(file);
            }

            if (!Directory.EnumerateFileSystemEntries(tempDir).Any())
            {
                Directory.Delete(tempDir, recursive: false);
            }
        }
        catch
        {
            // Best-effort cleanup of staging directory.
        }
    }

    private async Task<ExternalCommandResult> RunQemuImgAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new("qemu-img")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (runner is not null)
        {
            return await runner(startInfo, cancellationToken);
        }

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start qemu-img.");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(_commandTimeoutSeconds));
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(linked.Token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(linked.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }

            throw;
        }

        return new ExternalCommandResult(process.ExitCode, await stdoutTask, await stderrTask);
    }
}
