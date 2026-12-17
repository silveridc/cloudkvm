using Cluster.Services;

namespace Cluster.Interface;

public interface IVirtualMachineConfigurationManager
{
    // Includes persistent and live resources, plus system disk capacity.
    Task<VirshVirtualMachineConfig> GetConfigAsync(string name, CancellationToken cancellationToken);

    // Null leaves a value unchanged; memoryMiB is in MiB.
    // Persistent changes may succeed even when the requested live update fails.
    Task<VirshVirtualMachineConfigUpdate> UpdateConfigAsync(string name, uint? virtualCpuCount, ulong? memoryMiB, bool applyLive, CancellationToken cancellationToken);

    // Growth only: sizeGiB must exceed the current managed system disk capacity.
    // Running guests use live block resize; stopped guests resize the image directly.
    Task<VirshVirtualMachineSystemDisk> ResizeSystemDiskAsync(string name, ulong sizeGiB, CancellationToken cancellationToken);
}
