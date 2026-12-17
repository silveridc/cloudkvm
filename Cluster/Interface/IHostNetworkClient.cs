using Cluster.Services;

namespace Cluster.Interface;

// Mutations are restricted to managed resources and configured allowlists.
public interface IHostNetworkClient
{
    // Missing tools or managed bridges yield an empty list.
    Task<IReadOnlyList<HostBridge>> ListBridgesAsync(CancellationToken cancellationToken);

    // Names and ports must satisfy the configured allowlists; failures roll back new resources.
    Task<HostBridge> CreateBridgeAsync(string name, HostBridgeType type, IReadOnlyList<string> ports, CancellationToken cancellationToken);

    Task DeleteBridgeAsync(string name, HostBridgeType type, CancellationToken cancellationToken);

    // Deduplicates equivalent entries in the managed table; a missing table yields an empty list.
    Task<IReadOnlyList<HostNatRule>> ListNatRulesAsync(CancellationToken cancellationToken);

    // IPv4 tcp/udp only, within the configured listen and target networks.
    // Adds DNAT, forwarding and return masquerade entries; partial failure rolls them back.
    Task<HostNatRule> CreateNatRuleAsync(string protocol, string listenAddress, ushort listenPort, string targetAddress, ushort targetPort, CancellationToken cancellationToken);

    // Removes every managed nft entry for the 32-character lowercase hexadecimal ID.
    Task DeleteNatRuleAsync(string id, CancellationToken cancellationToken);
}
