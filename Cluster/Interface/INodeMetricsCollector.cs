using Kvm.Protos;

namespace Cluster.Interface;

public interface INodeMetricsCollector
{
    // Unavailable metrics remain at their defaults; do not fabricate values.
    Task<NodeMetricsReply> GetNodeMetricsAsync(CancellationToken cancellationToken);
}
