using Cluster.Services;
using Grpc.Core;
using Kvm.Protos;

namespace Cluster;

public sealed partial class ClusterAgentService
{
    public override async Task<VmPolicyReply> GetVmPolicy(GetVmPolicyRequest request, ServerCallContext context)
    {
        return await VmOperationsCallAsync(request.ExpectedAgentId, async () => ToPolicyReply(await vmOperations!.GetAsync(request.Name, request.ExpectedUuid, context.CancellationToken)));
    }

    public override async Task<VmPolicyReply> UpdateVmPolicy(UpdateVmPolicyRequest request, ServerCallContext context)
    {
        return await VmOperationsCallAsync(request.ExpectedAgentId, async () => ToPolicyReply(await vmOperations!.UpdateAsync(request.Name, request.ExpectedUuid, request.Revision, new VmPolicy(request.DeleteProtection, request.AutoStart, request.StartupOrder, request.StartupDelaySeconds, request.ShutdownTimeoutSeconds), context.CancellationToken)));
    }

    public override async Task<BatchVmPowerReply> BatchVmPower(BatchVmPowerRequest request, ServerCallContext context)
    {
        return await VmOperationsCallAsync(request.ExpectedAgentId, async () =>
        {
            IReadOnlyList<VmOperationResult> results = await vmOperations!.BatchAsync(request.Action, request.Targets.Select(target => new VmOperationTarget(target.Name, target.Uuid)).ToArray(), context.CancellationToken);
            BatchVmPowerReply reply = new() { AgentId = agentIdentity!.AgentId };
            reply.Results.AddRange(results.Select(result => new VmPowerResult { Name = result.Name, Uuid = result.Uuid, Status = result.Status, Message = result.Message }));
            return reply;
        });
    }

    private VmPolicyReply ToPolicyReply(VmPolicySnapshot snapshot)
    {
        return new VmPolicyReply
        {
            Name = snapshot.Name,
            Uuid = snapshot.Uuid,
            AgentId = agentIdentity!.AgentId,
            Revision = snapshot.Revision,
            DeleteProtection = snapshot.Policy.DeleteProtection,
            AutoStart = snapshot.Policy.AutoStart,
            StartupOrder = snapshot.Policy.StartupOrder,
            StartupDelaySeconds = snapshot.Policy.StartupDelaySeconds,
            ShutdownTimeoutSeconds = snapshot.Policy.ShutdownTimeoutSeconds,
        };
    }

    private async Task<T> VmOperationsCallAsync<T>(string expectedAgentId, Func<Task<T>> action)
    {
        if (vmOperations is null || agentIdentity is null)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "VM operations are unavailable."));
        }

        try
        {
            agentIdentity.RequireExpectedAgent(expectedAgentId);
            return await action();
        }
        catch (ArgumentException)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid VM operations request."));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or VirshCommandException or NotSupportedException)
        {
            logger.LogWarning(exception, "VM operations request was refused or could not be confirmed.");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "VM identity, ownership, policy or revision could not be confirmed. Reload before retrying."));
        }
    }
}
