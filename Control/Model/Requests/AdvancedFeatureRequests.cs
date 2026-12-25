namespace Control.Model.Requests;

public sealed record CreateVmFirewallRuleRequest(
    string ExpectedUuid,
    string Direction,
    string Protocol,
    string? PortRange,
    string? Cidr,
    string Action,
    int Priority = 100,
    bool Enabled = true,
    string? Notes = null);

public sealed record CreateFloatingIpRequest(
    string Address,
    string? Notes = null);

public sealed record BindFloatingIpRequest(
    string VmUuid,
    string VmName);

public sealed record CreateBandwidthTemplateRequest(
    string Name,
    ulong? InboundMbps = null,
    ulong? OutboundMbps = null,
    ulong? TotalBytesPerSecond = null,
    ulong? TotalIops = null);

public sealed record ExecuteMigrationRequest(
    string ExpectedUuid,
    string TargetUri,
    bool Live = true,
    bool CopyStorageAll = false);

public sealed record UpsertHaPolicyRequest(
    string ExpectedUuid,
    bool Enabled,
    int Priority = 100,
    int MaxRestarts = 3,
    bool RequireQuorum = true);

public sealed record CreateReplicationJobRequest(
    string ExpectedUuid,
    string TargetNode,
    int IntervalHours = 24,
    bool Enabled = true);

public sealed record AttachPciDeviceRequest(
    string ExpectedUuid,
    string PciAddress);

public sealed record AttachUsbDeviceRequest(
    string ExpectedUuid,
    string VendorId,
    string ProductId);
