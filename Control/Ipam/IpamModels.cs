using System.Text.Json.Serialization;

namespace Control.Ipam;

public sealed record IpamPage<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed record IpamNodeBindingInput(string NodeId, string Bridge);

public sealed record IpamNodeBinding(string NodeId, string NodeName, string Bridge);

public sealed record IpamPoolInput(string Name, string Cidr, string? Gateway, IReadOnlyList<string> DnsServers, IReadOnlyList<string> SearchDomains, bool Enabled, IReadOnlyList<IpamNodeBindingInput> NodeBindings, long Revision = 0);

public sealed record IpamPool(string Id, string Name, string Cidr, string? Gateway, IReadOnlyList<string> DnsServers, IReadOnlyList<string> SearchDomains, bool Enabled, IReadOnlyList<IpamNodeBinding> NodeBindings, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int RegisteredAddresses, int AvailableAddresses, int OccupiedAddresses);

public sealed record IpamAddressRegistration(IReadOnlyList<string> Addresses, long Revision);

public sealed record IpamAddress(string Id, string PoolId, string Address, string State, string? BindingId, long Revision);

public sealed record IpamNetworkSnapshot(string PoolId, string Address, int PrefixLength, string? Gateway, IReadOnlyList<string> DnsServers, IReadOnlyList<string> SearchDomains, string Bridge);

public sealed record IpamBinding(string Id, string IntentId, string CreationId, string PoolId, string AddressId, string Address, string NodeId, string NodeName, string AgentId, string Name, string PlannedUuid, string Mac, string ActorId, string? OperationId, string ImageVersionId, string ImageHash, string State, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

// The final host request is encrypted inside the store. Generated identities and network data are authoritative.
public sealed record IpamCreateReservation(string NodeId, string NodeName, string AgentId, string Name, string ImageVersionId, string ImageHash, string Mac, string RequestFingerprint, string IdempotencyKey, string FinalRequestJson, string? IpPoolId = null, string? Bridge = null, string? OperationId = null)
{
    public string? UnmanagedAddress { get; init; }
}

public sealed record IpamCreationIntent(string Id, string CreationId, string PlannedUuid, string NodeId, string NodeName, string AgentId, string Name, string ActorId, string ActorName, string ImageVersionId, string ImageHash, string Mac, string? BindingId, IpamNetworkSnapshot? Network, string RequestFingerprint, string State, string? OperationId, string CorrelationId, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public string? UnmanagedAddress { get; init; }

    // Ciphertext never belongs in HTTP responses, audit events or general purpose logging.
    [JsonIgnore]
    public string? ProtectedRequest { get; init; }
}

public sealed record IpamCreationEnvelope(string CreationId, string PlannedUuid, string AgentId, string Mac, string ImageVersionId, string ImageHash, IpamNetworkSnapshot? Network, string FinalRequestJson)
{
    public string? UnmanagedAddress { get; init; }
}

public sealed record IpamCreationProof(string CreationId, string PlannedUuid, string AgentId, string Mac, string ImageHash, string? Address, bool ManagedDomainVerified, bool CreationMarkerVerified, string? Bridge = null);

public sealed record IpamReleaseProof(string CreationId, string PlannedUuid, string AgentId, bool GenerationTerminated, bool DomainAbsent, bool StaticConfigurationRemoved);
