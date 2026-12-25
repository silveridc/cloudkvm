namespace Control.Model.Requests;

// Network rates use decimal Mbps; disk throughput uses bytes/s and IOPS uses operations/s.
// Null keeps the current value; zero removes the corresponding base limit.
public sealed record VmResourceLimitsUpdateRequest(
    string ExpectedUuid,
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
    bool ApplyLive = false);
