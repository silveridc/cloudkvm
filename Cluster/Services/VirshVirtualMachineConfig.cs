namespace Cluster.Services;

// Exposes only a relative file name, never the host path.
public sealed record VirshVirtualMachineSystemDisk(string File, ulong SizeGiB, string Target = "vda", bool CanResize = true, string ResizeReason = "", bool Adopted = false);

public sealed record VirshVirtualMachineConfig(
    string Name,
    VirshVirtualMachineState State,
    bool Running,
    uint PersistentVirtualCpuCount,
    ulong PersistentMemoryMiB,
    uint LiveVirtualCpuCount,
    ulong LiveMemoryMiB,
    VirshVirtualMachineSystemDisk? SystemDisk,
    bool ConfigOnly = false,
    bool FullAdopted = false);

// Persistent and live changes report success independently.
public sealed record VirshVirtualMachineConfigUpdate(
    bool PersistentApplied,
    bool LiveApplied,
    string LiveMessage,
    uint PersistentVirtualCpuCount,
    ulong PersistentMemoryMiB,
    uint LiveVirtualCpuCount,
    ulong LiveMemoryMiB);
