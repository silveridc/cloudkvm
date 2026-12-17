namespace Control.Model.Response;

public sealed record AgentCapabilitiesResponse(
    string NodeId,
    string AgentId,
    string? BoundAgentId,
    bool IdentityMatches,
    uint ProtocolVersion,
    bool ProvisioningReceipts,
    bool ExpectedUuidDelete,
    bool ImageTransfer);
