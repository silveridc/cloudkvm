using Control.Interface;
using Control.Model.Requests;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using System.Text.RegularExpressions;
using RpcStatus = Grpc.Core.StatusCode;

namespace Control.Services;

public sealed class VmOperationsService(ResourceStore resources, IClusterClientFactory clients, OperationSubmissionService submissions)
{
    public async Task<AdminServiceResult<VmPolicyResponse>> GetAsync(string node, string name, string? uuid, CancellationToken cancellationToken)
    {
        if (!ValidTarget(name, uuid))
        {
            return AdminServiceResult<VmPolicyResponse>.ValidationError("expectedUuid", "Provide the current virtual machine name and UUID.");
        }

        NodeResource identity = await resources.GetNodeIdentityAsync(node, cancellationToken);
        if (!TryClient(identity, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return Conflict<VmPolicyResponse>();
        }

        try
        {
            VmPolicyReply reply = await client.GetVmPolicyAsync(new GetVmPolicyRequest { Name = name, ExpectedUuid = uuid!, ExpectedAgentId = identity.AgentId! }, deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: cancellationToken);
            return await PolicyResultAsync(identity, name, uuid!, reply, cancellationToken);
        }
        catch (RpcException exception)
        {
            return RpcError<VmPolicyResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<VmPolicyResponse>> UpdateAsync(string node, string name, VmPolicyUpdateInput? input, CancellationToken cancellationToken)
    {
        if (input is null || !ValidTarget(name, input.ExpectedUuid) || input.Revision is not { Length: 64 } || !input.Revision.All(Uri.IsHexDigit)
            || input.StartupOrder is < 0 or > 999 || input.StartupDelaySeconds is < 0 or > 300 || input.ShutdownTimeoutSeconds is < 1 or > 600)
        {
            return AdminServiceResult<VmPolicyResponse>.ValidationError("policy", "Provide a valid UUID, current revision, and in-range policy values.");
        }

        NodeResource identity = await resources.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.Maintenance || !TryClient(identity, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return Conflict<VmPolicyResponse>();
        }

        try
        {
            UpdateVmPolicyRequest request = new()
            {
                Name = name,
                ExpectedUuid = input.ExpectedUuid,
                ExpectedAgentId = identity.AgentId!,
                Revision = input.Revision,
                DeleteProtection = input.DeleteProtection,
                AutoStart = input.AutoStart,
                StartupOrder = input.StartupOrder,
                StartupDelaySeconds = input.StartupDelaySeconds,
                ShutdownTimeoutSeconds = input.ShutdownTimeoutSeconds,
            };
            VmPolicyReply reply = await client.UpdateVmPolicyAsync(request, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: cancellationToken);
            return await PolicyResultAsync(identity, name, input.ExpectedUuid, reply, cancellationToken);
        }
        catch (RpcException exception)
        {
            return RpcError<VmPolicyResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> BatchAsync(string node, VmPowerBatchInput? input, string? idempotencyKey, AdminActor? actor, string? correlation, CancellationToken cancellationToken)
    {
        if (input is null || input.Action is not ("start" or "shutdown") || input.Targets is null || input.Targets.Count is < 1 or > 50
            || input.Targets.Any(target => target is null || !ValidTarget(target.Name, target.Uuid))
            || input.Targets.Select(target => target.Name).Distinct(StringComparer.Ordinal).Count() != input.Targets.Count
            || input.Targets.Select(target => target.Uuid).Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.Targets.Count)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("targets", "Select 1-50 unique virtual machines with valid UUIDs and specify start or shutdown.");
        }

        if (actor is null || !actor.Can("vm.power", node))
        {
            return AdminServiceResult<OperationResponse>.Fail("Missing permission for virtual machine power actions.", ResponseCode.Forbidden, StatusCodes.Status403Forbidden);
        }

        NodeResource identity = await resources.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.Maintenance || !TryClient(identity, out _))
        {
            return Conflict<OperationResponse>();
        }

        // Snapshot the selection before enqueueing; execution binds both directory ID and agent ID.
        VmPowerBatchInput selected = new(input.Action, input.Targets.Select(target => new VmPowerTargetInput(target.Name, Guid.Parse(target.Uuid).ToString("D"))).ToArray());
        return await submissions.EnqueueAsync(
            "vm.power.batch",
            identity.Name,
            selected,
            idempotencyKey,
            actor,
            correlation,
            "vms/power/batch",
            async token =>
        {
            NodeResource current = await resources.GetNodeIdentityAsync(identity.Name, token);
            if (current.Id != identity.Id || current.AgentId != identity.AgentId || current.Maintenance || !TryClient(current, out ClusterAgent.ClusterAgentClient? client) || client is null)
            {
                throw new RpcException(new Status(RpcStatus.FailedPrecondition, "The node directory or agent identity changed."));
            }

            BatchVmPowerRequest request = new() { ExpectedAgentId = identity.AgentId!, Action = selected.Action };
            request.Targets.AddRange(selected.Targets.Select(target => new VmPowerTarget { Name = target.Name, Uuid = target.Uuid }));
            BatchVmPowerReply reply = await client.BatchVmPowerAsync(request, deadline: DateTime.UtcNow.AddMinutes(31), cancellationToken: token);
            if (reply.AgentId != identity.AgentId || reply.Results.Count != selected.Targets.Count
                || reply.Results.Select(result => (result.Name, result.Uuid)).Distinct().Count() != selected.Targets.Count
                || reply.Results.Any(result => !selected.Targets.Any(target => target.Name == result.Name && string.Equals(target.Uuid, result.Uuid, StringComparison.OrdinalIgnoreCase))))
            {
                throw new RpcException(new Status(RpcStatus.FailedPrecondition, "The batch result identity could not be confirmed."));
            }

            return new VmPowerBatchResponse(selected.Action, reply.Results.Select(result => new VmPowerResultResponse(result.Name, result.Uuid, result.Status, result.Message)).ToArray());
        },
            cancellationToken);
    }

    private async Task<AdminServiceResult<VmPolicyResponse>> PolicyResultAsync(NodeResource identity, string name, string uuid, VmPolicyReply reply, CancellationToken token)
    {
        NodeResource current = await resources.GetNodeIdentityAsync(identity.Name, token);
        if (!current.Enabled || current.Id != identity.Id || current.AgentId != identity.AgentId || reply.AgentId != identity.AgentId || reply.Name != name || !string.Equals(reply.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
        {
            return Conflict<VmPolicyResponse>();
        }

        return AdminServiceResult<VmPolicyResponse>.Ok(new(reply.Name, reply.Uuid, reply.Revision, reply.DeleteProtection, reply.AutoStart, reply.StartupOrder, reply.StartupDelaySeconds, reply.ShutdownTimeoutSeconds));
    }

    private bool TryClient(NodeResource identity, out ClusterAgent.ClusterAgentClient? client)
    {
        client = null;
        return identity.Enabled && identity.AgentId is not null && clients.TryCreate(identity.Name, identity.Id, identity.AgentId, out client) && client is not null;
    }

    private static bool ValidTarget(string? name, string? uuid)
    {
        return name is not null && Regex.IsMatch(name, "\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,62}\\z", RegexOptions.CultureInvariant) && Guid.TryParseExact(uuid, "D", out Guid parsed) && parsed != Guid.Empty;
    }

    private static AdminServiceResult<T> Conflict<T>()
    {
        return AdminServiceResult<T>.Fail("Node or VM identity, policy, or revision changed, or the node cannot perform this operation. Reload and try again.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
    }

    private static AdminServiceResult<T> RpcError<T>(RpcException exception)
    {
        return exception.StatusCode switch
        {
            RpcStatus.NotFound => AdminServiceResult<T>.NotFound(),
            RpcStatus.FailedPrecondition or RpcStatus.Aborted => Conflict<T>(),
            RpcStatus.InvalidArgument => AdminServiceResult<T>.ValidationError("policy", "Invalid virtual machine operations request."),
            _ => AdminServiceResult<T>.ClusterError(exception),
        };
    }
}
