using Cluster.Models.Options;
using Cluster.Persistence;
using Kvm.Protos;
using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Cluster.Services;

public sealed class NodeInventoryService(IOptions<ProvisioningOptions> options, ClusterDatabase database)
{
    private const int _maximumImageEntries = 1000;
    private static readonly Regex _imageNamePattern = new("\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,62}\\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _bridgeNamePattern = new("\\A[A-Za-z0-9_.-]{1,15}\\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly string[] _toolNames = ["virsh", "qemu-img", "ip", "bridge", "nft", "ovs-vsctl"];
    private readonly SemaphoreSlim _inventoryLock = new(1, 1);

    public async Task<NodeInventoryReply> GetAsync(CancellationToken cancellationToken)
    {
        await _inventoryLock.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProvisioningOptions configuration = options.Value;
            NodeInventoryReply inventory = new()
            {
                HostName = Environment.MachineName,
                AgentVersion = "kvm-cluster@v1.0.0-rc1",
                ObservedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                MaximumMemoryMib = Math.Clamp(configuration.MaximumMemoryMiB, 512, 1_048_576),
                MaximumVirtualCpuCount = Math.Clamp(configuration.MaximumVirtualCpuCount, 1, 256),
                MaximumVirtualMachines = (uint)Math.Clamp(configuration.MaximumVirtualMachines, 1, 4096),
                FirmwareAvailable = SafeFileExists(configuration.OvmfCodePath) && SafeFileExists(configuration.OvmfVarsTemplatePath),
            };

            // Approval comes from provisioning configuration, not the host's current network list.
            inventory.AllowedBridges.AddRange(configuration.AllowedBridges
                .Where(bridge => bridge is not null && _bridgeNamePattern.IsMatch(bridge))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal));
            foreach (string tool in _toolNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                inventory.Tools.Add(new NodeTool { Name = tool, Available = IsToolAvailable(tool) });
            }

            await CollectImagesAsync(inventory, configuration.BaseImageDirectory, cancellationToken);
            CollectStorage(inventory, configuration.VirtualMachineDirectory);
            cancellationToken.ThrowIfCancellationRequested();
            await database.SaveInventoryAsync(inventory, cancellationToken);
            return inventory;
        }
        finally
        {
            _inventoryLock.Release();
        }
    }

    private static async Task CollectImagesAsync(NodeInventoryReply inventory, string directory, CancellationToken cancellationToken)
    {
        string? root = GetSafeDirectory(directory);
        if (root is null)
        {
            return;
        }

        EnumerationOptions enumerationOptions = new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            MatchCasing = MatchCasing.CaseInsensitive,
            MatchType = MatchType.Simple,
            ReturnSpecialDirectories = false,
        };
        try
        {
            using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(root, "*.qcow2", enumerationOptions).GetEnumerator();
            int examined = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entries.MoveNext())
                {
                    break;
                }

                if (examined == _maximumImageEntries)
                {
                    inventory.ImagesTruncated = true;
                    break;
                }

                examined++;
                NodeImage? image = await ReadImageAsync(root, entries.Current, cancellationToken);
                if (image is not null)
                {
                    inventory.Images.Add(image);
                }
            }

            // Reject a root replaced by a link during collection as well.
            inventory.ImageDirectoryAvailable = GetSafeDirectory(root) is not null;
            if (!inventory.ImageDirectoryAvailable)
            {
                inventory.Images.Clear();
                inventory.ImagesTruncated = false;
            }
        }
        catch (Exception exception) when (IsFileSystemFailure(exception))
        {
            inventory.Images.Clear();
            inventory.ImagesTruncated = false;
            inventory.ImageDirectoryAvailable = false;
        }
    }

    private static async Task<NodeImage?> ReadImageAsync(string root, string entry, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fileName = Path.GetFileName(entry);
            if (!_imageNamePattern.IsMatch(fileName) || !fileName.EndsWith(".qcow2", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string path = Path.GetFullPath(Path.Combine(root, fileName));
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string boundary = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            if (!path.StartsWith(boundary, comparison)
                || !string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(root), comparison)
                || GetSafeDirectory(root) is null)
            {
                return null;
            }

            FileInfo file = new(path);
            if (!IsSafeFile(file))
            {
                return null;
            }

            DateTime modified = file.LastWriteTimeUtc;
            if (modified.Year < 1000)
            {
                return null;
            }

            await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            long length = stream.Length;
            byte[] header = new byte[32];
            int read = 0;
            while (read < header.Length)
            {
                int count = await stream.ReadAsync(header.AsMemory(read), cancellationToken);
                if (count == 0)
                {
                    break;
                }

                read += count;
            }

            file.Refresh();
            if (!IsSafeFile(file) || file.Length != length || file.LastWriteTimeUtc != modified || GetSafeDirectory(root) is null)
            {
                return null;
            }

            NodeImage image = new()
            {
                File = fileName,
                FileSizeBytes = (ulong)length,
                LastModifiedAt = new DateTimeOffset(modified).ToString("O", CultureInfo.InvariantCulture),
                Qcow2HeaderValid = read == header.Length
                    && BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4)) == 0x514649fb
                    && BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4)) is 2 or 3,
            };
            if (image.Qcow2HeaderValid)
            {
                image.VirtualSizeBytes = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(24, 8));
            }

            return image;
        }
        catch (Exception exception) when (IsFileSystemFailure(exception))
        {
            return null;
        }
    }

    private static string? GetSafeDirectory(string directory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return null;
            }

            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            DirectoryInfo? current = new(path);
            while (current is not null)
            {
                current.Refresh();
                if (!current.Exists || current.LinkTarget is not null || (current.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return null;
                }

                current = current.Parent;
            }

            return path;
        }
        catch (Exception exception) when (IsFileSystemFailure(exception))
        {
            return null;
        }
    }

    private static bool IsSafeFile(FileInfo file)
    {
        return file.Exists && file.LinkTarget is null && (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0;
    }

    private static void CollectStorage(NodeInventoryReply inventory, string directory)
    {
        string? root = GetSafeDirectory(directory);
        if (root is null)
        {
            return;
        }

        try
        {
            // Opening enumeration checks access without creating files or provisioning storage.
            using (IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(root).GetEnumerator())
            {
                entries.MoveNext();
            }

            inventory.StorageDirectoryAvailable = true;
            string? driveName = NodeMetricsParser.SelectDriveNameForDirectory(root, DriveInfo.GetDrives().Select(drive => drive.Name));
            if (driveName is null)
            {
                return;
            }

            DriveInfo drive = new(driveName);
            if (drive.IsReady && drive.TotalSize > 0 && drive.AvailableFreeSpace >= 0)
            {
                inventory.StorageTotalBytes = (ulong)drive.TotalSize;
                inventory.StorageAvailableBytes = (ulong)drive.AvailableFreeSpace;
            }
        }
        catch (Exception exception) when (IsFileSystemFailure(exception))
        {
            // Missing capacity remains absent even when the directory itself was accessible.
        }
    }

    private static bool SafeFileExists(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        }
        catch (Exception exception) when (IsFileSystemFailure(exception))
        {
            return false;
        }
    }

    private static bool IsToolAvailable(string tool)
    {
        // Presence on PATH is only a technical hint; no command is executed or authority inferred.
        string[] extensions = OperatingSystem.IsWindows() ? [string.Empty, ".exe", ".cmd", ".bat"] : [string.Empty];
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Path.IsPathFullyQualified(directory))
            {
                continue;
            }

            foreach (string extension in extensions)
            {
                try
                {
                    if (SafeFileExists(Path.Combine(directory, tool + extension)))
                    {
                        return true;
                    }
                }
                catch (Exception exception) when (IsFileSystemFailure(exception))
                {
                    // A malformed PATH segment must not invalidate the entire inventory.
                }
            }
        }

        return false;
    }

    private static bool IsFileSystemFailure(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
    }
}
