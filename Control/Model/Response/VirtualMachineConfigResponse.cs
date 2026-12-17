namespace Control.Model.Response;

// Persistent values come from dumpxml --inactive; live values come from dominfo.
// Offline changes take effect on the next boot. Disk files are relative names, never host paths.
public sealed record VirtualMachineConfigResponse(
    string Name,
    VirtualMachineState State,
    bool Running,
    uint PersistentVirtualCpuCount,
    ulong PersistentMemoryMiB,
    uint LiveVirtualCpuCount,
    ulong LiveMemoryMiB,
    VirtualMachineSystemDiskResponse? SystemDisk,
    bool ConfigOnly = false,
    bool FullAdopted = false);
