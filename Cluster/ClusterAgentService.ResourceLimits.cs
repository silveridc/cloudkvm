using Cluster.Services;
using Grpc.Core;
using Kvm.Protos;

namespace Cluster;

public sealed partial class ClusterAgentService
{
    public override Task<VirtualMachineResourceLimitsReply> GetVirtualMachineResourceLimits(GetVirtualMachineResourceLimitsRequest request, ServerCallContext context)
    {
        return ExecuteResourceLimitRpcAsync(
            request.ExpectedAgentId,
            async () =>
            {
                VmResourceLimitSnapshot limits = await vmResourceLimits!.GetAsync(request.Name, request.ExpectedUuid, context.CancellationToken);
                return ToResourceLimitContract(limits, agentIdentity!.AgentId);
            },
            context);
    }

    public override Task<UpdateVirtualMachineResourceLimitsReply> UpdateVirtualMachineResourceLimits(UpdateVirtualMachineResourceLimitsRequest request, ServerCallContext context)
    {
        return ExecuteResourceLimitRpcAsync(
            request.ExpectedAgentId,
            async () =>
            {
                VmResourceLimitUpdate update = new(
                    request.Revision,
                    string.IsNullOrEmpty(request.InterfaceMac) ? null : request.InterfaceMac,
                    string.IsNullOrEmpty(request.DiskTarget) ? null : request.DiskTarget,
                    request.HasInboundMbps ? request.InboundMbps : null,
                    request.HasOutboundMbps ? request.OutboundMbps : null,
                    request.HasTotalBytesPerSecond ? request.TotalBytesPerSecond : null,
                    request.HasReadBytesPerSecond ? request.ReadBytesPerSecond : null,
                    request.HasWriteBytesPerSecond ? request.WriteBytesPerSecond : null,
                    request.HasTotalIops ? request.TotalIops : null,
                    request.HasReadIops ? request.ReadIops : null,
                    request.HasWriteIops ? request.WriteIops : null,
                    request.ApplyLive);
                VmResourceLimitResult result = await vmResourceLimits!.UpdateAsync(request.Name, request.ExpectedUuid, update, context.CancellationToken);
                return new UpdateVirtualMachineResourceLimitsReply
                {
                    Limits = ToResourceLimitContract(result.Limits, agentIdentity!.AgentId),
                    PersistentApplied = result.PersistentApplied,
                    LiveApplied = result.LiveApplied,
                    LiveMessage = result.LiveMessage,
                };
            },
            context);
    }

    private async Task<T> ExecuteResourceLimitRpcAsync<T>(string expectedAgentId, Func<Task<T>> action, ServerCallContext context)
    {
        if (agentIdentity is null || vmResourceLimits is null)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Resource limit management is unavailable."));
        }

        try
        {
            agentIdentity.RequireExpectedAgent(expectedAgentId);
            return await action();
        }
        catch (VirtualMachineNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "The managed virtual machine was not found."));
        }
        catch (ArgumentException)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The resource limit request is invalid."));
        }
        catch (Exception exception) when (exception is InvalidOperationException or VirshCommandException or NotSupportedException)
        {
            logger.LogWarning(exception, "Resource limit preconditions or verification failed.");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The agent, managed identity, revision or device limits could not be verified."));
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Resource limit management failed.");
            throw new RpcException(new Status(StatusCode.Unavailable, "Resource limit management failed."));
        }
    }

    private static VirtualMachineResourceLimitsReply ToResourceLimitContract(VmResourceLimitSnapshot snapshot, string agentId)
    {
        VirtualMachineResourceLimitsReply reply = new()
        {
            Name = snapshot.Name,
            Uuid = snapshot.Uuid,
            AgentId = agentId,
            Revision = snapshot.Revision,
            ConfigOnly = snapshot.ConfigOnly,
        };
        reply.Interfaces.AddRange(snapshot.Interfaces.Select(item => new VmInterfaceResourceLimits
        {
            InterfaceMac = item.InterfaceMac,
            InboundKibPerSecond = item.InboundKiBPerSecond,
            OutboundKibPerSecond = item.OutboundKiBPerSecond,
        }));
        reply.Disks.AddRange(snapshot.Disks.Select(item => new VmDiskResourceLimits
        {
            DiskTarget = item.DiskTarget,
            TotalBytesPerSecond = item.TotalBytesPerSecond,
            ReadBytesPerSecond = item.ReadBytesPerSecond,
            WriteBytesPerSecond = item.WriteBytesPerSecond,
            TotalIops = item.TotalIops,
            ReadIops = item.ReadIops,
            WriteIops = item.WriteIops,
        }));
        return reply;
    }
}
