using Control.Interface;
using Control.Resources;
using Grpc.Core;
using Kvm.Protos;

namespace Control.Services;

public sealed class MetricsHistoryService(ResourceStore resources, IClusterClientFactory clients, MetricsHistoryStore history)
{
    public async Task<AdminServiceResult<MetricsHistoryResponse>> GetHistoryAsync(
        string node,
        string name,
        string? uuid,
        int uuidCount,
        int hours,
        int hoursCount,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(uuid, "D", out Guid expected) || expected == Guid.Empty || uuidCount > 1)
        {
            return AdminServiceResult<MetricsHistoryResponse>.ValidationError("uuid", Resources.Localization.API.invalid_value);
        }

        if (!MetricsHistoryStore.IsSupportedWindow(hours) || hoursCount > 1)
        {
            return AdminServiceResult<MetricsHistoryResponse>.ValidationError("hours", Resources.Localization.API.invalid_value);
        }

        NodeResource nodeIdentity = await resources.GetNodeIdentityAsync(node, cancellationToken);
        if (!nodeIdentity.Enabled || !clients.TryCreate(nodeIdentity.Name, nodeIdentity.Id, nodeIdentity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<MetricsHistoryResponse>.NotFound();
        }

        try
        {
            VirtualMachineReply reply = await client.GetVirtualMachineAsync(
                new VirtualMachineRequest { Name = name },
                deadline: DateTime.UtcNow.AddSeconds(10),
                cancellationToken: cancellationToken);
            if (reply.VirtualMachine is not { } vm || vm.Name != name || !Guid.TryParseExact(vm.Uuid, "D", out Guid actual) || actual != expected)
            {
                return AdminServiceResult<MetricsHistoryResponse>.NotFound();
            }
        }
        catch (RpcException exception) when (exception.StatusCode is Grpc.Core.StatusCode.NotFound or Grpc.Core.StatusCode.FailedPrecondition)
        {
            return AdminServiceResult<MetricsHistoryResponse>.NotFound();
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return AdminServiceResult<MetricsHistoryResponse>.ValidationError("name", Resources.Localization.API.invalid_value);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<MetricsHistoryResponse>.ClusterError(exception);
        }

        MetricsHistoryResponse result = await history.ReadAsync(nodeIdentity.Id, expected, hours, DateTimeOffset.UtcNow, cancellationToken);
        NodeResource current = await resources.GetNodeIdentityAsync(node, cancellationToken);
        if (current.Id != nodeIdentity.Id || current.AgentId != nodeIdentity.AgentId || !current.Enabled)
        {
            return AdminServiceResult<MetricsHistoryResponse>.NotFound();
        }

        return AdminServiceResult<MetricsHistoryResponse>.Ok(result);
    }
}
