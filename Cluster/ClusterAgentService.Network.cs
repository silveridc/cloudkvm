using Cluster.Services;
using Grpc.Core;
using Kvm.Protos;

namespace Cluster;

public sealed partial class ClusterAgentService
{
    public override async Task<VirtualMachineNetworkReply> GetVirtualMachineNetwork(VirtualMachineNetworkRequest request, ServerCallContext context)
    {
        ValidateName(request.Name);
        if (!Guid.TryParseExact(request.ExpectedUuid, "D", out Guid uuid) || uuid == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "A virtual machine UUID is required."));
        }

        if (agentIdentity is null || networkLibvirt is null)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Network observation is unavailable."));
        }

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            agentIdentity.RequireExpectedAgent(request.ExpectedAgentId);
            GuestNetworkReader reader = new(virshClient, networkLibvirt.Value.Uri);
            VirtualMachineNetworkReply reply = await reader.ReadAsync(request.Name, uuid, deadline.Token);
            reply.AgentId = agentIdentity.AgentId;
            return reply;
        }
        catch (VirtualMachineNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Virtual machine was not found."));
        }
        catch (InvalidOperationException)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The agent or domain identity could not be confirmed."));
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Network observation failed."));
        }
    }
}
