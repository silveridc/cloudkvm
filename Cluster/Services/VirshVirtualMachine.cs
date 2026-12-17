namespace Cluster.Services;

public sealed record VirshVirtualMachine(
    string Name,
    string Uuid,
    int Id,
    VirshVirtualMachineState State,
    ulong MemoryMiB,
    uint VirtualCpuCount,
    bool Persistent,
    ulong UsedMemoryMiB = 0,
    bool ConfigOnly = false,
    bool FullAdopted = false);
