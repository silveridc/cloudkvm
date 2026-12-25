using Control.Interface;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using System.Text.RegularExpressions;

namespace Control.Services;

public sealed class StorageManagementService(
    IClusterClientFactory clusterClientFactory,
    ResourceStore resourceStore,
    OperationSubmissionService submissions)
{
    private static readonly Regex _isoFileNamePattern = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,120}\\.iso$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex _diskIdPattern = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _targetPattern = new("^vd[b-z]$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<AdminServiceResult<IReadOnlyList<StoragePoolResponse>>> ListPoolsAsync(string node, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IReadOnlyList<StoragePoolResponse>>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            ListStoragePoolsReply reply = await client.ListStoragePoolsAsync(
                new ListStoragePoolsRequest { ExpectedAgentId = identity.AgentId },
                deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: cancellationToken);
            StoragePoolResponse[] pools = reply.Pools.Select(item => new StoragePoolResponse(
                item.Name,
                item.Kind,
                item.Path,
                item.Contents.ToArray(),
                item.HasTotalBytes ? item.TotalBytes : null,
                item.HasAvailableBytes ? item.AvailableBytes : null,
                item.Available)).ToArray();
            return AdminServiceResult<IReadOnlyList<StoragePoolResponse>>.Ok(pools);
        }
        catch (RpcException exception)
        {
            return StorageError<IReadOnlyList<StoragePoolResponse>>(exception);
        }
    }

    public async Task<AdminServiceResult<IsoLibraryResponse>> ListIsosAsync(string node, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IsoLibraryResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            ListIsoImagesReply reply = await client.ListIsoImagesAsync(
                new ListIsoImagesRequest { ExpectedAgentId = identity.AgentId },
                deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: cancellationToken);
            IsoImageResponse[] images = reply.Images.Select(item => new IsoImageResponse(
                item.FileName,
                item.SizeBytes,
                DateTimeOffset.FromUnixTimeSeconds(item.ModifiedAtUnixSeconds))).ToArray();
            return AdminServiceResult<IsoLibraryResponse>.Ok(new IsoLibraryResponse(reply.Directory, images));
        }
        catch (RpcException exception)
        {
            return StorageError<IsoLibraryResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<VmMediaResponse>> GetMediaAsync(string node, string name, string? expectedUuid, CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<VmMediaResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VmMediaResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            VmMediaReply reply = await client.GetVirtualMachineMediaAsync(
                new GetVmMediaRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = identity.AgentId },
                deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: cancellationToken);
            return AdminServiceResult<VmMediaResponse>.Ok(ToMediaResponse(reply));
        }
        catch (RpcException exception)
        {
            return StorageError<VmMediaResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> MountIsoAsync(
        string node,
        string name,
        Control.Model.Requests.MountVmIsoRequest? request,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        string isoFileName = request.IsoFileName?.Trim() ?? string.Empty;
        if (!_isoFileNamePattern.IsMatch(isoFileName))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("isoFileName", "ISO file name is invalid.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        IsoMountPayload payload = new(name, uuid, isoFileName, request.ApplyLive);
        return await submissions.EnqueueAsync(
            "vm.iso.mount",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/media",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmMediaReply reply = await client.MountVirtualMachineIsoAsync(
                    new Kvm.Protos.MountVmIsoRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        IsoFileName = isoFileName,
                        ApplyLive = request.ApplyLive,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(60),
                    cancellationToken: ct);
                return ToMediaResponse(reply);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> EjectIsoAsync(
        string node,
        string name,
        string? expectedUuid,
        bool applyLive,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        IsoEjectPayload payload = new(name, uuid, applyLive);
        return await submissions.EnqueueAsync(
            "vm.iso.eject",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/media",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmMediaReply reply = await client.EjectVirtualMachineIsoAsync(
                    new EjectVmIsoRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        ApplyLive = applyLive,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(60),
                    cancellationToken: ct);
                return ToMediaResponse(reply);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<IReadOnlyList<VmDataDiskResponse>>> ListDataDisksAsync(string node, string name, string? expectedUuid, CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<IReadOnlyList<VmDataDiskResponse>>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IReadOnlyList<VmDataDiskResponse>>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            ListVmDataDisksReply reply = await client.ListVirtualMachineDataDisksAsync(
                new ListVmDataDisksRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = identity.AgentId },
                deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: cancellationToken);
            VmDataDiskResponse[] disks = reply.Disks.Select(ToDiskResponse).ToArray();
            return AdminServiceResult<IReadOnlyList<VmDataDiskResponse>>.Ok(disks);
        }
        catch (RpcException exception)
        {
            return StorageError<IReadOnlyList<VmDataDiskResponse>>(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> CreateDataDiskAsync(
        string node,
        string name,
        Control.Model.Requests.CreateDataDiskRequest? request,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        if (request.SizeGiB is 0 or > 65536)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("sizeGiB", "Data disk size must be between 1 and 65536 GiB.");
        }

        string diskId = string.IsNullOrWhiteSpace(request.DiskId)
            ? $"d{Guid.NewGuid().ToString("N")[..10]}"
            : request.DiskId.Trim();
        if (!_diskIdPattern.IsMatch(diskId))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("diskId", "Data disk ID is invalid.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        DiskAttachPayload payload = new(name, uuid, diskId, request.SizeGiB);
        return await submissions.EnqueueAsync(
            "vm.disk.attach",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/disks/{diskId}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmDataDiskReply reply = await client.CreateAndAttachDataDiskAsync(
                    new Kvm.Protos.CreateDataDiskRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        DiskId = diskId,
                        SizeGib = request.SizeGiB,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(120),
                    cancellationToken: ct);
                return ToDiskResponse(reply.Disk);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> ResizeDataDiskAsync(
        string node,
        string name,
        string target,
        Control.Model.Requests.ResizeDataDiskRequest? request,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        if (!_targetPattern.IsMatch(target))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("target", "Data disk target must be between vdb and vdz.");
        }

        if (request.SizeGiB is 0 or > 65536)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("sizeGiB", "Data disk size must be between 1 and 65536 GiB.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        DiskResizePayload payload = new(name, uuid, target, request.SizeGiB);
        return await submissions.EnqueueAsync(
            "vm.disk.resize",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/disks/{target}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmDataDiskReply reply = await client.ResizeVirtualMachineDataDiskAsync(
                    new ResizeDataDiskRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        TargetDevice = target,
                        SizeGib = request.SizeGiB,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(120),
                    cancellationToken: ct);
                return ToDiskResponse(reply.Disk);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> DetachDataDiskAsync(
        string node,
        string name,
        string target,
        string? expectedUuid,
        bool deleteFile,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        if (!_targetPattern.IsMatch(target))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("target", "Data disk target must be between vdb and vdz.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        DiskDetachPayload payload = new(name, uuid, target, deleteFile);
        return await submissions.EnqueueAsync(
            "vm.disk.detach",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/disks/{target}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                await client.DetachAndDeleteDataDiskAsync(
                    new DetachDataDiskRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        TargetDevice = target,
                        DeleteFile = deleteFile,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(60),
                    cancellationToken: ct);
                return new DeletedResponse();
            },
            cancellationToken);
    }

    private ClusterAgent.ClusterAgentClient RequireClient(string nodeName, string nodeId, string agentId)
    {
        if (!clusterClientFactory.TryCreate(nodeName, nodeId, agentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Node agent identity is unavailable."));
        }

        return client;
    }

    private static bool TryParseUuid(string? value, out string canonicalUuid)
    {
        if (Guid.TryParseExact(value, "D", out Guid parsed) && parsed != Guid.Empty)
        {
            canonicalUuid = parsed.ToString("D");
            return true;
        }

        canonicalUuid = string.Empty;
        return false;
    }

    private static VmMediaResponse ToMediaResponse(VmMediaReply reply)
    {
        return new VmMediaResponse(
            reply.Name,
            reply.Uuid,
            reply.TargetDevice,
            reply.MountedIsoFileName,
            reply.PersistentApplied,
            reply.LiveApplied);
    }

    private static VmDataDiskResponse ToDiskResponse(VmDataDiskEntry entry)
    {
        return new VmDataDiskResponse(
            entry.TargetDevice,
            entry.DiskId,
            entry.FileName,
            entry.VirtualSizeBytes,
            entry.PhysicalSizeBytes,
            entry.Format,
            entry.Managed,
            entry.CanResize);
    }

    private static AdminServiceResult<T> StorageError<T>(RpcException exception)
    {
        return exception.StatusCode switch
        {
            StatusCode.NotFound => AdminServiceResult<T>.NotFound(),
            StatusCode.InvalidArgument => AdminServiceResult<T>.ValidationError("storage", "Invalid storage or media request."),
            StatusCode.FailedPrecondition => AdminServiceResult<T>.Fail("Storage or media precondition was not met.", ResponseCode.Conflict, StatusCodes.Status409Conflict),
            StatusCode.Unavailable => AdminServiceResult<T>.Fail("Cluster agent storage service is unavailable.", ResponseCode.ServiceUnavailable, StatusCodes.Status503ServiceUnavailable),
            _ => AdminServiceResult<T>.ClusterError(exception),
        };
    }

    private sealed record IsoMountPayload(string Name, string ExpectedUuid, string IsoFileName, bool ApplyLive);

    private sealed record IsoEjectPayload(string Name, string ExpectedUuid, bool ApplyLive);

    private sealed record DiskAttachPayload(string Name, string ExpectedUuid, string DiskId, ulong SizeGiB);

    private sealed record DiskResizePayload(string Name, string ExpectedUuid, string Target, ulong SizeGiB);

    private sealed record DiskDetachPayload(string Name, string ExpectedUuid, string Target, bool DeleteFile);
}
