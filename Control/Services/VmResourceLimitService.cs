using Control.Interface;
using Control.Model.Requests;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using System.Globalization;
using System.Text.RegularExpressions;
using RpcStatus = Grpc.Core.StatusCode;

namespace Control.Services;

public sealed class VmResourceLimitService(ResourceStore resources, IClusterClientFactory clients)
{
    public async Task<AdminServiceResult<VmResourceLimitsResponse>> GetAsync(string node, string name, string? uuid, AdminActor? actor, CancellationToken cancellationToken)
    {
        if (!TryUuid(uuid, out string expected))
        {
            return Invalid<VmResourceLimitsResponse>();
        }

        if (actor?.Can("vm.read", node) != true)
        {
            return Forbidden<VmResourceLimitsResponse>();
        }

        NodeResource identity = await resources.GetNodeIdentityAsync(node, cancellationToken);
        if (!identity.Enabled || !TryUuid(identity.AgentId, out _)
            || !clients.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return Conflict<VmResourceLimitsResponse>();
        }

        try
        {
            VirtualMachineResourceLimitsReply reply = await client.GetVirtualMachineResourceLimitsAsync(
                new GetVirtualMachineResourceLimitsRequest
                {
                    Name = name,
                    ExpectedUuid = expected,
                    ExpectedAgentId = identity.AgentId,
                },
                deadline: DateTime.UtcNow.AddSeconds(30),
                cancellationToken: cancellationToken);
            if (!Matches(reply, name, expected, identity) || !await IsCurrentAsync(identity, write: false, cancellationToken))
            {
                return Conflict<VmResourceLimitsResponse>();
            }

            return AdminServiceResult<VmResourceLimitsResponse>.Ok(ToResponse(reply, identity.Id));
        }
        catch (RpcException exception)
        {
            return RpcFailure<VmResourceLimitsResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<VmResourceLimitsUpdateResponse>> UpdateAsync(string node, string name, string? uuid, VmResourceLimitsUpdateRequest? input, AdminActor? actor, CancellationToken cancellationToken)
    {
        if (!TryUuid(uuid, out string expected) || input is null || !TryUuid(input.ExpectedUuid, out string bodyUuid) || bodyUuid != expected || !ValidInput(input))
        {
            return Invalid<VmResourceLimitsUpdateResponse>();
        }

        if (actor?.Can("vm.configure", node) != true)
        {
            return Forbidden<VmResourceLimitsUpdateResponse>();
        }

        NodeResource identity = await resources.GetNodeIdentityAsync(node, cancellationToken);
        if (!identity.Enabled || identity.Maintenance || !TryUuid(identity.AgentId, out _)
            || !clients.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return Conflict<VmResourceLimitsUpdateResponse>();
        }

        UpdateVirtualMachineResourceLimitsRequest request = new()
        {
            Name = name,
            ExpectedUuid = expected,
            ExpectedAgentId = identity.AgentId,
            Revision = input.Revision,
            InterfaceMac = input.InterfaceMac ?? string.Empty,
            DiskTarget = input.DiskTarget ?? string.Empty,
            ApplyLive = input.ApplyLive,
        };
        if (input.InboundMbps is { } inbound)
        {
            request.InboundMbps = inbound;
        }

        if (input.OutboundMbps is { } outbound)
        {
            request.OutboundMbps = outbound;
        }

        if (input.TotalBytesPerSecond is { } totalBytes)
        {
            request.TotalBytesPerSecond = totalBytes;
        }

        if (input.ReadBytesPerSecond is { } readBytes)
        {
            request.ReadBytesPerSecond = readBytes;
        }

        if (input.WriteBytesPerSecond is { } writeBytes)
        {
            request.WriteBytesPerSecond = writeBytes;
        }

        if (input.TotalIops is { } totalIops)
        {
            request.TotalIops = totalIops;
        }

        if (input.ReadIops is { } readIops)
        {
            request.ReadIops = readIops;
        }

        if (input.WriteIops is { } writeIops)
        {
            request.WriteIops = writeIops;
        }

        try
        {
            if (!await IsCurrentAsync(identity, write: true, cancellationToken))
            {
                return Conflict<VmResourceLimitsUpdateResponse>();
            }

            UpdateVirtualMachineResourceLimitsReply reply = await client.UpdateVirtualMachineResourceLimitsAsync(request, deadline: DateTime.UtcNow.AddSeconds(120), cancellationToken: cancellationToken);
            if (reply.Limits is null || !Matches(reply.Limits, name, expected, identity) || !await IsCurrentAsync(identity, write: false, cancellationToken))
            {
                return Conflict<VmResourceLimitsUpdateResponse>();
            }

            return AdminServiceResult<VmResourceLimitsUpdateResponse>.Ok(new VmResourceLimitsUpdateResponse(
                    ToResponse(reply.Limits, identity.Id),
                    reply.PersistentApplied,
                    reply.LiveApplied,
                    reply.LiveMessage));
        }
        catch (RpcException exception)
        {
            return RpcFailure<VmResourceLimitsUpdateResponse>(exception);
        }
    }

    private async Task<bool> IsCurrentAsync(NodeResource expected, bool write, CancellationToken token)
    {
        NodeResource current = await resources.GetNodeIdentityAsync(expected.Name, token);
        return current.Id == expected.Id && current.AgentId == expected.AgentId && current.Enabled && (!write || !current.Maintenance);
    }

    private static bool Matches(VirtualMachineResourceLimitsReply reply, string name, string uuid, NodeResource identity)
    {
        return reply.Name == name && reply.Uuid.Equals(uuid, StringComparison.OrdinalIgnoreCase) && reply.AgentId == identity.AgentId
            && reply.Revision.Length == 64 && reply.Revision.All(Uri.IsHexDigit);
    }

    private static VmResourceLimitsResponse ToResponse(VirtualMachineResourceLimitsReply reply, string nodeId)
    {
        return new VmResourceLimitsResponse(
            reply.Name,
            reply.Uuid,
            nodeId,
            reply.AgentId,
            reply.Revision,
            reply.Interfaces.Select(item => new VmInterfaceResourceLimitsResponse(
                    item.InterfaceMac,
                    item.InboundKibPerSecond * 8192m / 1_000_000,
                    item.OutboundKibPerSecond * 8192m / 1_000_000,
                    item.InboundKibPerSecond,
                    item.OutboundKibPerSecond)).ToArray(),
            reply.Disks.Select(item => new VmDiskResourceLimitsResponse(
                    item.DiskTarget,
                    item.TotalBytesPerSecond,
                    item.ReadBytesPerSecond,
                    item.WriteBytesPerSecond,
                    item.TotalIops,
                    item.ReadIops,
                    item.WriteIops)).ToArray(),
            reply.ConfigOnly);
    }

    private static bool TryUuid(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (input?.Length != 36 || !Guid.TryParseExact(input, "D", out Guid uuid) || uuid == Guid.Empty)
        {
            return false;
        }

        normalized = uuid.ToString("D");
        return true;
    }

    private static bool ValidInput(VmResourceLimitsUpdateRequest input)
    {
        bool network = input.InboundMbps.HasValue || input.OutboundMbps.HasValue;
        bool disk = input.TotalBytesPerSecond.HasValue || input.ReadBytesPerSecond.HasValue || input.WriteBytesPerSecond.HasValue
            || input.TotalIops.HasValue || input.ReadIops.HasValue || input.WriteIops.HasValue;
        return input.Revision is { Length: 64 } && input.Revision.All(Uri.IsHexDigit) && (network || disk)
            && network == (input.InterfaceMac is not null) && disk == (input.DiskTarget is not null)
            && (input.InterfaceMac is null || (Regex.IsMatch(input.InterfaceMac, "\\A[0-9a-fA-F]{2}(:[0-9a-fA-F]{2}){5}\\z", RegexOptions.CultureInvariant)
                && (byte.Parse(input.InterfaceMac.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) & 1) == 0 && input.InterfaceMac != "00:00:00:00:00:00"))
            && (input.DiskTarget is null || Regex.IsMatch(input.DiskTarget, "\\A[a-z][a-z0-9]{0,31}\\z", RegexOptions.CultureInvariant))
            && !(input.InboundMbps > 1_000_000 || input.OutboundMbps > 1_000_000
                || input.TotalBytesPerSecond > 1_125_899_906_842_624 || input.ReadBytesPerSecond > 1_125_899_906_842_624 || input.WriteBytesPerSecond > 1_125_899_906_842_624
                || input.TotalIops > 1_000_000_000 || input.ReadIops > 1_000_000_000 || input.WriteIops > 1_000_000_000)
            && !(input.TotalBytesPerSecond > 0 && (input.ReadBytesPerSecond > 0 || input.WriteBytesPerSecond > 0))
            && !(input.TotalIops > 0 && (input.ReadIops > 0 || input.WriteIops > 0));
    }

    private static AdminServiceResult<T> RpcFailure<T>(RpcException exception)
    {
        return exception.StatusCode switch
        {
            RpcStatus.NotFound => AdminServiceResult<T>.NotFound(),
            RpcStatus.InvalidArgument => Invalid<T>(),
            RpcStatus.FailedPrecondition or RpcStatus.Aborted => Conflict<T>(),
            _ => AdminServiceResult<T>.ClusterError(exception),
        };
    }

    private static AdminServiceResult<T> Invalid<T>()
    {
        return AdminServiceResult<T>.ValidationError("limits", Resources.Localization.API.invalid_value);
    }

    private static AdminServiceResult<T> Conflict<T>()
    {
        return AdminServiceResult<T>.Fail("Node, virtual machine, configuration revision, or device state changed. Reload and confirm again.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
    }

    private static AdminServiceResult<T> Forbidden<T>()
    {
        return AdminServiceResult<T>.Fail("The current account is not authorized to access this node or perform this operation.", ResponseCode.Forbidden, StatusCodes.Status403Forbidden);
    }
}
