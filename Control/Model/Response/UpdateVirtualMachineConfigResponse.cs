namespace Control.Model.Response;

// Persistent changes can succeed even when live application fails; inspect both flags and LiveMessage.
public sealed record UpdateVirtualMachineConfigResponse(
    bool PersistentApplied,
    bool LiveApplied,
    string LiveMessage,
    uint PersistentVirtualCpuCount,
    ulong PersistentMemoryMiB,
    uint LiveVirtualCpuCount,
    ulong LiveMemoryMiB);
