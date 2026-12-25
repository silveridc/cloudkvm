using Control.Interface;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;

namespace Control.Services;

public sealed class VirtualMachineMetadataService(ResourceStore store, IClusterClientFactory clusterClientFactory)
{
    public async Task<AdminServiceResult<VirtualMachineMetadata>> SaveAsync(
        string node,
        string name,
        VirtualMachineMetadataInput? input,
        AdminActor? actor,
        string correlation,
        CancellationToken cancellationToken)
    {
        if (input is null || !Guid.TryParseExact(input.NodeId, "N", out Guid nodeId) || nodeId == Guid.Empty
            || !Guid.TryParseExact(input.Uuid, "D", out Guid uuid) || uuid == Guid.Empty)
        {
            return AdminServiceResult<VirtualMachineMetadata>.ValidationError("metadata", "Provide the current node directory ID and virtual machine UUID before editing notes.");
        }

        AdminActor currentActor = actor ?? throw new InvalidOperationException("An authenticated administrator identity is required.");

        NodeResource identity = await store.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.Id != nodeId.ToString("N"))
        {
            return IdentityConflict();
        }

        if (!clusterClientFactory.TryCreate(node, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return IdentityConflict();
        }

        try
        {
            // Metadata only needs the existing managed-VM read; host maintenance and adoption mode do not prohibit notes.
            VirtualMachineReply reply = await client.GetVirtualMachineAsync(new VirtualMachineRequest { Name = name }, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: cancellationToken);
            if (reply.VirtualMachine is null || !Guid.TryParseExact(reply.VirtualMachine.Uuid, "D", out Guid currentUuid) || currentUuid != uuid)
            {
                return IdentityConflict();
            }

            VirtualMachineMetadata metadata = await store.SaveVmMetadataAsync(identity.Id, identity.Name, currentUuid.ToString("D"), input, currentActor, correlation, cancellationToken);
            return AdminServiceResult<VirtualMachineMetadata>.Ok(metadata);
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.NotFound)
        {
            return AdminServiceResult<VirtualMachineMetadata>.NotFound();
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return AdminServiceResult<VirtualMachineMetadata>.ValidationError("name", Resources.Localization.API.invalid_value);
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.FailedPrecondition)
        {
            return IdentityConflict();
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<VirtualMachineMetadata>.ClusterError(exception);
        }
    }

    private static AdminServiceResult<VirtualMachineMetadata> IdentityConflict()
    {
        return AdminServiceResult<VirtualMachineMetadata>.Fail("Node or virtual machine identity changed, or the current connection could not be verified. Reload before editing notes.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
    }
}
