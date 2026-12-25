namespace Control.Model.Response;

public sealed record VmResourceLimitsResponse(
    string Name,
    string Uuid,
    string NodeId,
    string AgentId,
    string Revision,
    IReadOnlyList<VmInterfaceResourceLimitsResponse> Interfaces,
    IReadOnlyList<VmDiskResourceLimitsResponse> Disks,
    bool ConfigOnly);

public sealed record VmInterfaceResourceLimitsResponse(
    string InterfaceMac,
    decimal InboundMbps,
    decimal OutboundMbps,
    ulong InboundKiBPerSecond,
    ulong OutboundKiBPerSecond);

public sealed record VmDiskResourceLimitsResponse(
    string DiskTarget,
    ulong TotalBytesPerSecond,
    ulong ReadBytesPerSecond,
    ulong WriteBytesPerSecond,
    ulong TotalIops,
    ulong ReadIops,
    ulong WriteIops);

public sealed record VmResourceLimitsUpdateResponse(
    VmResourceLimitsResponse Limits,
    bool PersistentApplied,
    bool LiveApplied,
    string LiveMessage);
