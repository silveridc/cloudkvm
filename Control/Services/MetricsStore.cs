using Kvm.Protos;
using System.Collections.Concurrent;

namespace Control.Services;

// LastSeenUtc advances only on success; snapshot age determines online status.
public sealed record NodeMetricsEntry(DateTimeOffset? LastSeenUtc, NodeMetricsReply? Snapshot, string? LastError)
{
    public string? NodeId { get; init; }

    public string? AgentId { get; init; }

    public IReadOnlyDictionary<Guid, VirtualMachineMetrics>? ByUuid { get; init; }

    public ClusterVirtualMachineMetricsResponse? Find(VirtualMachineResponse vm)
    {
        if (vm.Id < 0 || vm.State == Model.Response.VirtualMachineState.Shutoff || !Guid.TryParseExact(vm.Uuid, "D", out Guid uuid)
            || ByUuid is null || !ByUuid.TryGetValue(uuid, out VirtualMachineMetrics? metrics)
            || metrics.Name != vm.Name || (metrics.HasDomainId && metrics.DomainId != vm.Id))
        {
            return null;
        }

        return ClusterMetricsAggregator.ToResponse(metrics);
    }
}

public sealed class MetricsStore
{
    private readonly ConcurrentDictionary<string, NodeMetricsEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public void RecordSuccess(string node, NodeMetricsReply snapshot, DateTimeOffset timestampUtc)
    {
        RecordSuccess(node, snapshot, timestampUtc, null, null);
    }

    public NodeMetricsEntry RecordSuccess(string node, NodeMetricsReply snapshot, DateTimeOffset timestampUtc, string? nodeId, string? agentId = null)
    {
        NodeMetricsEntry entry = new(timestampUtc, snapshot, null)
        {
            NodeId = nodeId,
            AgentId = agentId,
            ByUuid = ClusterMetricsAggregator.IndexByUuid(snapshot),
        };
        _entries[node] = entry;
        return entry;
    }

    // Keep the last-good snapshot and timestamp when a poll fails.
    public void RecordFailure(string node, string error)
    {
        _entries.AddOrUpdate(node, new NodeMetricsEntry(null, null, error), (_, existing) => existing with { LastError = error });
    }

    public NodeMetricsEntry? TryGet(string node)
    {
        return _entries.TryGetValue(node, out NodeMetricsEntry? entry) ? entry : null;
    }

    public NodeMetricsEntry? TryGet(string node, string? nodeId, string? agentId)
    {
        NodeMetricsEntry? entry = TryGet(node);
        return entry?.NodeId == nodeId && entry?.AgentId == agentId ? entry : null;
    }
}
