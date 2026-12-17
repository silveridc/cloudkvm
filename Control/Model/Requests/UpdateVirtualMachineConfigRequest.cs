namespace Control.Model.Requests;

// Null resource values leave the corresponding setting unchanged.
public sealed record UpdateVirtualMachineConfigRequest(
    uint? VirtualCpuCount,
    ulong? MemoryMiB,
    bool ApplyLive = false);
