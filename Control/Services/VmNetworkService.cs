using Control.Interface;
using Control.Ipam;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using RpcStatus = Grpc.Core.StatusCode;

namespace Control.Services;

public sealed class VmNetworkService(ResourceStore resources, IClusterClientFactory clients, IpamStore ipam)
{
    public async Task<AdminServiceResult<VmNetworkResponse>> GetAsync(string node, string name, string? uuid, AdminActor? actor, CancellationToken cancellationToken)
    {
        if (uuid?.Length != 36 || !Guid.TryParseExact(uuid, "D", out Guid expected) || expected == Guid.Empty)
        {
            return AdminServiceResult<VmNetworkResponse>.ValidationError("uuid", Resources.Localization.API.invalid_value);
        }

        AdminActor currentActor = actor ?? throw new InvalidOperationException("An authenticated administrator identity is required.");

        NodeResource identity = await resources.GetNodeIdentityAsync(node, cancellationToken);
        if (!identity.Enabled || identity.AgentId is null || !clients.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return IdentityConflict();
        }

        try
        {
            VirtualMachineNetworkRequest request = new() { Name = name, ExpectedUuid = expected.ToString("D"), ExpectedAgentId = identity.AgentId };
            VirtualMachineNetworkReply reply = await client.GetVirtualMachineNetworkAsync(request, deadline: DateTime.UtcNow.AddSeconds(12), cancellationToken: cancellationToken);
            if (reply.AgentId != identity.AgentId || reply.Name != name || !request.ExpectedUuid.Equals(reply.Uuid, StringComparison.OrdinalIgnoreCase))
            {
                return IdentityConflict();
            }

            NodeResource current = await resources.GetNodeIdentityAsync(identity.Name, cancellationToken);
            if (!current.Enabled || current.Id != identity.Id || current.AgentId != identity.AgentId)
            {
                return IdentityConflict();
            }

            VmNetworkPlan? plan = await ipam.ReadNetworkPlanAsync(current, name, request.ExpectedUuid, currentActor, cancellationToken);
            return AdminServiceResult<VmNetworkResponse>.Ok(ToResponse(reply, plan));
        }
        catch (RpcException exception) when (exception.StatusCode == RpcStatus.NotFound)
        {
            return AdminServiceResult<VmNetworkResponse>.NotFound();
        }
        catch (RpcException exception) when (exception.StatusCode == RpcStatus.FailedPrecondition)
        {
            return IdentityConflict();
        }
        catch (RpcException exception) when (exception.StatusCode == RpcStatus.InvalidArgument)
        {
            return AdminServiceResult<VmNetworkResponse>.ValidationError("name", Resources.Localization.API.invalid_value);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<VmNetworkResponse>.ClusterError(exception);
        }
    }

    internal static VmNetworkResponse ToResponse(VirtualMachineNetworkReply reply, VmNetworkPlan? plan)
    {
        string state = reply.GuestAgent is "online" or "notConfigured" or "offline" ? reply.GuestAgent : "unavailable";
        IReadOnlyList<VmNetworkInterfaceResponse> interfaces = state == "online"
            ? reply.Interfaces.Select(nic => new VmNetworkInterfaceResponse(nic.Name, nic.Mac, nic.Addresses.ToArray())).ToArray()
            : [];
        return new VmNetworkResponse(
            reply.Uuid,
            plan?.Mac ?? reply.Mac,
            plan?.Bridge ?? reply.Bridge,
            plan?.Source ?? "unknown",
            plan?.Address,
            plan?.Gateway,
            plan?.DnsServers ?? [],
            state,
            interfaces,
            DateTimeOffset.FromUnixTimeMilliseconds(reply.ObservedAtUnixMs));
    }

    private static AdminServiceResult<VmNetworkResponse> IdentityConflict()
    {
        return AdminServiceResult<VmNetworkResponse>.Fail("Node or virtual machine identity changed, or the current connection could not be verified. Reload and try again.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
    }
}
