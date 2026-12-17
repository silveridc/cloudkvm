namespace Control.Interface;

public interface IClusterClientFactory
{
    // Node names are case-insensitive; non-HTTPS endpoints or missing RPC tokens are unavailable.
    bool TryCreate(string node, out Kvm.Protos.ClusterAgent.ClusterAgentClient? client);

    // Identity-sensitive clients must recheck the directory binding at each RPC invocation.
    bool TryCreate(string node, string expectedNodeId, string? expectedAgentId, out Kvm.Protos.ClusterAgent.ClusterAgentClient? client)
    {
        client = null;
        return false;
    }
}
