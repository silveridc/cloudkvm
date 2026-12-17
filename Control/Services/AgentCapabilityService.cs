using Control.Interface;
using Control.Model.Requests;
using Control.Resources;
using Control.Security;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Kvm.Protos;

namespace Control.Services;

public sealed class AgentCapabilityService(ResourceStore resources, NodeRegistry registry, IClusterClientFactory clients)
{
    public async Task<AdminServiceResult<AgentCapabilitiesResponse>> GetCapabilitiesAsync(string node, CancellationToken cancellationToken)
    {
        NodeResource current = await resources.GetNodeIdentityAsync(node, cancellationToken);
        if (!clients.TryCreate(current.Name, current.Id, null, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<AgentCapabilitiesResponse>.NotFound();
        }

        try
        {
            AgentCapabilitiesReply reply = await client.GetAgentCapabilitiesAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: cancellationToken);
            return AdminServiceResult<AgentCapabilitiesResponse>.Ok(new AgentCapabilitiesResponse(
                current.Id,
                reply.AgentId,
                current.AgentId,
                current.AgentId is not null && current.AgentId == reply.AgentId,
                reply.ProtocolVersion,
                reply.ProvisioningReceipts,
                reply.ExpectedUuidDelete,
                reply.ImageTransfer));
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<AgentCapabilitiesResponse>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<NodeResource>> BindAgentAsync(string id, AgentBindingInput input, AdminActor actor, string correlation, CancellationToken cancellationToken)
    {
        if (!actor.IsSuperAdministrator)
        {
            return AdminServiceResult<NodeResource>.Fail("Only the built-in administrator can bind agent identities.", ResponseCode.Forbidden, StatusCodes.Status403Forbidden);
        }

        NodeResource current = (await resources.NodesAsync(cancellationToken)).SingleOrDefault(item => item.Id == id)
            ?? throw new ResourceException("The node was not found.", StatusCodes.Status404NotFound);
        if (input.Revision != current.Revision)
        {
            throw new ResourceException("The node changed; reload and confirm its agent identity again.", StatusCodes.Status409Conflict);
        }

        if (!clients.TryCreate(current.Name, current.Id, null, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<NodeResource>.NotFound();
        }

        try
        {
            AgentCapabilitiesReply discovered = await client.GetAgentCapabilitiesAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: cancellationToken);
            if (!Guid.TryParseExact(input.AgentId, "D", out Guid expected) || expected == Guid.Empty
                || discovered.AgentId != expected.ToString("D") || discovered.ProtocolVersion != 1
                || !discovered.ProvisioningReceipts || !discovered.ExpectedUuidDelete || !discovered.ImageTransfer)
            {
                throw new ResourceException("The reported agent identity or protocol does not match the confirmation.", StatusCodes.Status409Conflict);
            }

            NodeResource updated = await resources.BindAgentAsync(id, input.Revision, discovered.AgentId, actor, correlation, cancellationToken);
            await registry.RefreshAsync(cancellationToken);
            return AdminServiceResult<NodeResource>.Ok(updated);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<NodeResource>.ClusterError(exception);
        }
    }
}
