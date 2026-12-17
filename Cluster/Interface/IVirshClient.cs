using Cluster.Services;

namespace Cluster.Interface;

public interface IVirshClient
{
    Task<VirshHostStatus> GetHostStatusAsync(CancellationToken cancellationToken);

    // Lists only domains with a matching managed UUID marker.
    Task<IReadOnlyList<VirshVirtualMachine>> ListVirtualMachinesAsync(CancellationToken cancellationToken);

    // Raw domstats output for all active domains, collected in one call.
    Task<string> GetDomainStatsAsync(CancellationToken cancellationToken);

    // Missing or unmanaged domains return null.
    Task<VirshVirtualMachine?> GetVirtualMachineAsync(string name, CancellationToken cancellationToken);

    // Includes unmanaged domains.
    Task<bool> DomainExistsAsync(string name, CancellationToken cancellationToken);

    // Requires a managed domain and returns its state after the command.
    Task<VirshVirtualMachine> ChangePowerStateAsync(string name, VirshPowerAction action, CancellationToken cancellationToken);

    // Defines or replaces persistent configuration from an absolute XML file path.
    Task DefineAsync(string domainXmlPath, CancellationToken cancellationToken);

    // Also removes NVRAM; missing domains are ignored.
    Task UndefineAsync(string name, CancellationToken cancellationToken);

    // Stops and undefines only the expected UUID, protecting a replacement with the same name.
    // Returns true if absent or removed, false on a UUID mismatch.
    Task<bool> UndefineIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken);

    // Undefines the expected UUID without removing NVRAM; callers validate recorded storage first.
    Task<bool> UndefinePreservingNvramIfUuidMatchesAsync(string name, string uuid, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Safe adopted-domain undefine is unavailable.");
    }

    // TCP port is 5900 plus the VNC display number.
    Task<int> GetVncPortAsync(string name, CancellationToken cancellationToken);

    // The metadata marker UUID must match the domain UUID.
    Task<bool> IsManagedAsync(string name, CancellationToken cancellationToken);

    Task<VirtualMachineOwnership> GetOwnershipAsync(string name, CancellationToken cancellationToken);

    // Storage safety and explicit adoption discovery inspect unmanaged domains.
    Task<IReadOnlyList<string>> ListDomainNamesAsync(CancellationToken cancellationToken);

    Task<VirshVirtualMachine?> GetDomainAsync(string name, CancellationToken cancellationToken);

    // Changes only the persistent managed namespace, never the live definition.
    Task SetConfigurationOnlyMetadataAsync(string name, string uuid, CancellationToken cancellationToken);

    Task SetFullAdoptionMetadataAsync(string name, string uuid, string adoptionId, string storageFingerprint, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Full adoption metadata is unavailable.");
    }

    // inactive selects persistent XML rather than the current live definition.
    Task<VirshDomainXml> DumpXmlAsync(string name, bool inactive, CancellationToken cancellationToken);

    Task SetVirtualCpuCountLiveAsync(string name, uint virtualCpuCount, CancellationToken cancellationToken);

    // memoryKiB is in KiB.
    Task SetMemoryLiveAsync(string name, ulong memoryKiB, CancellationToken cancellationToken);

    // sizeBytes is the target capacity in bytes; targetDevice is a guest device such as vda.
    Task ResizeBlockDeviceAsync(string name, string targetDevice, ulong sizeBytes, CancellationToken cancellationToken);

    // Grows the image at an absolute diskPath to sizeBytes.
    Task ResizeDiskImageAsync(string diskPath, ulong sizeBytes, CancellationToken cancellationToken);

    Task ResizeDiskImageAsync(string diskPath, ulong sizeBytes, string format, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Format-verified adopted-image resize is unavailable.");
    }

    Task<ulong> GetDiskImageVirtualSizeBytesAsync(string diskPath, CancellationToken cancellationToken);

    // Historical snapshots, including the excluded domain's snapshots, still count as references.
    Task<bool> HasExternalDomainReferenceAsync(string diskPath, string excludingUuid, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Cross-domain storage reference checks are unavailable.");
    }

    Task<bool> HasDomainSnapshotsAsync(string uuid, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Domain snapshot inventory is unavailable.");
    }

    Task<IReadOnlyList<string>> GetDiskBackingChainAsync(string diskPath, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Disk backing-chain inspection is unavailable.");
    }

    Task<bool> GetDiskImageHasSnapshotsAsync(string diskPath, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Disk snapshot inspection is unavailable.");
    }

    Task<string> GetDiskImageFormatAsync(string diskPath, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Disk image format inspection is unavailable.");
    }

    // Requires eight base64 characters; lifetime is clamped to 1–1800 seconds.
    Task SetVncPasswordAsync(string name, string password, TimeSpan lifetime, CancellationToken cancellationToken);

    // Invalidates the password for subsequent connections.
    Task ExpireVncPasswordAsync(string name, CancellationToken cancellationToken);
}
