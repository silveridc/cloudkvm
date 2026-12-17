using System.Text.Json.Serialization;

namespace Control.Model.Response;

// Unavailable measurements stay null rather than being reported as zero.
public sealed record ClusterHostMetricsResponse(
    double? CpuUsageRatio,
    uint? LogicalCpuCount,
    ulong? MemoryTotalBytes,
    ulong? MemoryAvailableBytes,
    string VirtualMachineDirectory,
    ulong? DiskTotalBytes,
    ulong? DiskAvailableBytes,
    ulong? UptimeSeconds);

// Unavailable measurements stay null rather than being reported as zero.
public sealed record ClusterVirtualMachineMetricsResponse(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? CpuUsageRatio,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] ulong? MemoryUsedBytes,
    uint? AllocatedVirtualCpuCount,
    ulong? AllocatedMemoryBytes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? RxBytesPerSecond { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? TxBytesPerSecond { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? ReadBytesPerSecond { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? WriteBytesPerSecond { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? ReadIops { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? WriteIops { get; init; }
}

public sealed record MetricsHistoryPoint(
    DateTimeOffset At,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? CpuUsageRatio,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] ulong? MemoryUsedBytes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? RxBytesPerSecond,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? TxBytesPerSecond,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? ReadBytesPerSecond,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? WriteBytesPerSecond,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? ReadIops,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? WriteIops);

public sealed record MetricsHistoryResponse(IReadOnlyList<MetricsHistoryPoint> Points);

public sealed record ClusterVirtualMachineSummaryResponse(
    int Count,
    ulong? AllocatedVirtualCpuCount,
    ulong? AllocatedMemoryMiB)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? ManagedCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? ActiveCount { get; init; } = Count;
}

// LastSeen is the most recent successful sample time.
public sealed record ClusterNodeSummaryResponse(
    string Node,
    bool Online,
    DateTimeOffset? LastSeen,
    ClusterHostMetricsResponse? Host,
    ClusterVirtualMachineSummaryResponse VirtualMachines);
