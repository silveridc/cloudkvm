namespace Cluster.Services;

// Null keeps a value; zero removes its base limit. Network inputs use decimal Mbps.
public sealed record VmResourceLimitUpdate(
    string Revision,
    string? InterfaceMac = null,
    string? DiskTarget = null,
    ulong? InboundMbps = null,
    ulong? OutboundMbps = null,
    ulong? TotalBytesPerSecond = null,
    ulong? ReadBytesPerSecond = null,
    ulong? WriteBytesPerSecond = null,
    ulong? TotalIops = null,
    ulong? ReadIops = null,
    ulong? WriteIops = null,
    bool ApplyLive = false)
{
    public bool HasNetworkChange => InboundMbps.HasValue || OutboundMbps.HasValue;

    public bool HasDiskChange => TotalBytesPerSecond.HasValue || ReadBytesPerSecond.HasValue || WriteBytesPerSecond.HasValue
        || TotalIops.HasValue || ReadIops.HasValue || WriteIops.HasValue;
}

public sealed record VmInterfaceResourceLimit(string InterfaceMac, ulong InboundKiBPerSecond, ulong OutboundKiBPerSecond);

public sealed record VmDiskResourceLimit(
    string DiskTarget,
    ulong TotalBytesPerSecond,
    ulong ReadBytesPerSecond,
    ulong WriteBytesPerSecond,
    ulong TotalIops,
    ulong ReadIops,
    ulong WriteIops);

public sealed record VmResourceLimitSnapshot(
    string Name,
    string Uuid,
    string Revision,
    IReadOnlyList<VmInterfaceResourceLimit> Interfaces,
    IReadOnlyList<VmDiskResourceLimit> Disks,
    bool ConfigOnly);

public sealed record VmResourceLimitResult(VmResourceLimitSnapshot Limits, bool PersistentApplied, bool LiveApplied, string LiveMessage);

public sealed record VmResourceLimitNetworkRate(ulong Average, ulong Peak, ulong Burst);

// A narrow, typed live surface; it cannot execute arbitrary virsh commands.
public interface IVmResourceLimitCommands
{
    Task SetInterfaceResourceLimitsLiveAsync(string uuid, string mac, VmResourceLimitNetworkRate? inbound, VmResourceLimitNetworkRate? outbound, CancellationToken cancellationToken);

    Task SetDiskResourceLimitsLiveAsync(string uuid, VmDiskResourceLimit limits, CancellationToken cancellationToken);
}
