namespace Control.Resources;

public sealed record RegionResource(string Id, string Name, string Description, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record NodeGroupResource(string Id, string? RegionId, string Name, string Description, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record NodeCheckResult(DateTimeOffset CheckedAt, bool Reachable, string Status, string Message, long? LatencyMs, string? HostName, string? AgentVersion, bool InventorySupported);

public sealed record NodeResource(string Id, string Name, string DisplayName, string Address, string? RegionId, string? GroupId, bool Enabled, bool Maintenance, bool AllowSelfSignedCertificate, bool RpcTokenConfigured, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, NodeCheckResult? LastCheck)
{
    public string? AgentId { get; init; }
}

public sealed record ImageResource(string Id, string Name, string File, string OsFamily, string Architecture, string Description, bool Enabled, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record RegionInput(string Name, string? Description, long Revision = 0);

public sealed record NodeGroupInput(string? RegionId, string Name, string? Description, long Revision = 0);

public sealed record NodeInput(string? Name, string DisplayName, string Address, string? RegionId, string? GroupId, bool Enabled, bool Maintenance, bool AllowSelfSignedCertificate, string? RpcToken, long Revision = 0);

public sealed record ImageInput(string Name, string File, string? OsFamily, string Architecture, string? Description, bool Enabled, long Revision = 0);

public sealed record VirtualMachineMetadata(string DisplayName, string Notes, long Revision);

public sealed record VirtualMachineMetadataInput(string NodeId, string Uuid, long Revision, string? DisplayName, string? Notes);

// Names remain the routing and ACL key; Id protects resources against deletion and same-name recreation.
public sealed record NodeConnection(string Name, string Address, bool AllowSelfSignedCertificate, string RpcToken, bool Maintenance = false)
{
    public string? Id { get; init; }

    // Only an explicitly confirmed binding is trusted, never a discovery response.
    public string? AgentId { get; init; }
}

public interface INodeRegistry
{
    IReadOnlyList<NodeConnection> GetNodes();

    bool TryGetNode(string name, out NodeConnection? connection);
}

public sealed class ResourceException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
