namespace Control.Model.Response;

public sealed record VmFirewallRuleResponse(
    string Id,
    string VmUuid,
    string VmName,
    string Direction,
    string Protocol,
    string PortRange,
    string Cidr,
    string Action,
    int Priority,
    bool Enabled,
    string Notes,
    DateTimeOffset UpdatedAt);

public sealed record FloatingIpResponse(
    string Id,
    string Address,
    string State,
    string? VmUuid,
    string? VmName,
    string Notes,
    DateTimeOffset UpdatedAt);

public sealed record BandwidthTemplateResponse(
    string Id,
    string Name,
    ulong? InboundMbps,
    ulong? OutboundMbps,
    ulong? TotalBytesPerSecond,
    ulong? TotalIops,
    DateTimeOffset UpdatedAt);

public sealed record MigrationPreflightResponse(
    string Name,
    string Uuid,
    bool Allowed,
    IReadOnlyList<string> Blockers,
    int PassthroughDeviceCount);

public sealed record MigrationExecutionResponse(
    string Name,
    string Uuid,
    string TargetUri,
    bool Live,
    bool Completed);

public sealed record HaPolicyResponse(
    string Id,
    string VmUuid,
    string VmName,
    bool Enabled,
    int Priority,
    int MaxRestarts,
    bool RequireQuorum,
    string State,
    DateTimeOffset UpdatedAt);

public sealed record ReplicationJobResponse(
    string Id,
    string VmUuid,
    string VmName,
    string TargetNode,
    int IntervalHours,
    bool Enabled,
    string? LastStatus,
    DateTimeOffset NextRunAt,
    DateTimeOffset UpdatedAt);

public sealed record HostPciDeviceResponse(
    string Address,
    string VendorId,
    string DeviceId,
    string PciClass,
    string IommuGroup,
    string Driver,
    bool IsVgpuOrMdev,
    string AssignedVmName);

public sealed record HostUsbDeviceResponse(
    string VendorId,
    string ProductId,
    string BusNum,
    string DevNum,
    string ProductName,
    string AssignedVmName);

public sealed record VmPassthroughResponse(
    string Name,
    string Uuid,
    IReadOnlyList<string> PciAddresses,
    IReadOnlyList<string> UsbVendorProducts);
