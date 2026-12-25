using Control.Interface;
using Control.Ipam;
using Control.Model;
using Control.Model.Requests;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using CreateVmHttpRequest = Control.Model.Requests.CreateVirtualMachineRequest;
using ResizeDiskHttpRequest = Control.Model.Requests.ResizeVirtualMachineDiskRequest;
using UpdateConfigHttpRequest = Control.Model.Requests.UpdateVirtualMachineConfigRequest;

namespace Control.Services;

public sealed class ClusterManagementService(
    IClusterClientFactory clusterClientFactory,
    OperationQueue operationQueue,
    OperationSubmissionService submissions,
    VncConsoleTicketStore vncConsoleTicketStore,
    MetricsStore metricsStore,
    INodeRegistry nodeRegistry,
    IOptionsMonitor<ClusterMetricsOptions> metricsOptions,
    ResourceStore? resourceStore = null,
    VmCreationCoordinator? creationCoordinator = null,
    IpamStore? ipamStore = null)
{
    public AdminServiceResult<IReadOnlyList<ClusterNodeSummaryResponse>> ListClusters(AdminActor actor)
    {
        // Read background samples only; do not issue live node requests here.
        ClusterMetricsOptions options = metricsOptions.CurrentValue;
        TimeSpan pollInterval = TimeSpan.FromSeconds(options.PollIntervalSeconds);
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        List<ClusterNodeSummaryResponse> nodes = nodeRegistry.GetNodes()
            .Where(connection => actor.Can("nodes.read", connection.Name))
            .Select(connection =>
            {
                NodeMetricsEntry? entry = metricsStore.TryGet(connection.Name, connection.Id, connection.AgentId);
                return new ClusterNodeSummaryResponse(
                    connection.Name,
                    MetricsOnlineEvaluator.IsOnline(entry?.LastSeenUtc, nowUtc, pollInterval, options.OfflineAfterMissedPolls),
                    entry?.LastSeenUtc,
                    ToHostMetricsResponse(entry),
                    ClusterMetricsAggregator.Summarize(entry?.Snapshot));
            })
            .ToList();
        return AdminServiceResult<IReadOnlyList<ClusterNodeSummaryResponse>>.Ok(nodes);
    }

    public async Task<AdminServiceResult<ClusterHostStatusResponse>> GetHostStatusAsync(string node, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<ClusterHostStatusResponse>.NotFound();
        }

        try
        {
            HostStatusReply reply = await client.GetHostStatusAsync(new HostStatusRequest(), cancellationToken: cancellationToken);
            return AdminServiceResult<ClusterHostStatusResponse>.Ok(new ClusterHostStatusResponse(node, reply.HostName, reply.LibvirtUri, reply.HypervisorType, reply.HypervisorVersion)
            {
                Metrics = nodeRegistry.TryGetNode(node, out NodeConnection? connection) && connection is not null
                    ? ToHostMetricsResponse(metricsStore.TryGet(node, connection.Id, connection.AgentId))
                    : null,
            });
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<ClusterHostStatusResponse>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<NodeInventoryResource>> GetInventoryAsync(string node, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<NodeInventoryResource>.NotFound();
        }

        try
        {
            NodeInventoryReply reply = await client.GetNodeInventoryAsync(new NodeInventoryRequest(), deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: cancellationToken);
            return AdminServiceResult<NodeInventoryResource>.Ok(NodeInventoryResource.FromReply(reply));
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<NodeInventoryResource>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<IReadOnlyList<VirtualMachineResponse>>> ListVirtualMachinesAsync(string node, AdminActor actor, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IReadOnlyList<VirtualMachineResponse>>.NotFound();
        }

        try
        {
            NodeResource? identity = resourceStore is null ? null : await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
            if (identity is not null)
            {
                if (!clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? pinned) || pinned is null)
                {
                    throw new ResourceException("The node directory identity changed; refresh the virtual machine list.", StatusCodes.Status409Conflict);
                }

                client = pinned;
            }

            ListVirtualMachinesReply reply = await client.ListVirtualMachinesAsync(new ListVirtualMachinesRequest(), cancellationToken: cancellationToken);
            IReadOnlyList<VirtualMachineResponse> responses = await WithMetadataAsync(identity, reply.VirtualMachines.Select(ToResponse).ToArray(), cancellationToken);
            NodeMetricsEntry? entry = metricsStore.TryGet(node, identity?.Id, identity?.AgentId);
            IReadOnlyDictionary<string, string>? primaryIps = identity is null || ipamStore is null
                ? null
                : await ipamStore.ReadPrimaryIpsAsync(identity, responses, actor, cancellationToken);
            return AdminServiceResult<IReadOnlyList<VirtualMachineResponse>>.Ok(responses.Select(vm => vm with
            {
                Metrics = entry?.Find(vm),
                PrimaryIp = primaryIps?.GetValueOrDefault(vm.Uuid),
            }).ToArray());
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<IReadOnlyList<VirtualMachineResponse>>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<VirtualMachineAdoptionCandidatesResponse>> ListAdoptionCandidatesAsync(string node, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VirtualMachineAdoptionCandidatesResponse>.NotFound();
        }

        try
        {
            AdoptionCandidatesReply reply = await client.ListAdoptionCandidatesAsync(new AdoptionCandidatesRequest(), deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: cancellationToken);
            return AdminServiceResult<VirtualMachineAdoptionCandidatesResponse>.Ok(
                new VirtualMachineAdoptionCandidatesResponse(reply.Enabled, reply.Candidates.Select(ToAdoptionCandidateResponse).ToArray()));
        }
        catch (RpcException exception)
        {
            return AdoptionError<VirtualMachineAdoptionCandidatesResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<VirtualMachineAdoptionPreviewResponse>> GetAdoptionPreviewAsync(string node, string name, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VirtualMachineAdoptionPreviewResponse>.NotFound();
        }

        try
        {
            AdoptionPreviewReply reply = await client.GetVirtualMachineAdoptionPreviewAsync(new VirtualMachineRequest { Name = name }, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: cancellationToken);
            return AdminServiceResult<VirtualMachineAdoptionPreviewResponse>.Ok(new VirtualMachineAdoptionPreviewResponse(
                ToAdoptionCandidateResponse(reply.Candidate),
                reply.ConfigurationFingerprint,
                reply.PersistentVirtualCpuCount,
                reply.PersistentMemoryMib,
                reply.FullEligible,
                reply.FullReason,
                reply.StorageFingerprint,
                reply.Storage.Select(resource => new VirtualMachineAdoptionStorageResponse(resource.Target, resource.File, resource.Kind, resource.Managed, resource.CanResize, resource.Reason)).ToArray()));
        }
        catch (RpcException exception)
        {
            return AdoptionError<VirtualMachineAdoptionPreviewResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> AdoptExistingVirtualMachineAsync(
        string node,
        string name,
        AdoptExistingVirtualMachineRequest? request,
        string? rawIdempotencyKey,
        AdminActor? actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.Uuid, "D", out Guid uuid) || uuid == Guid.Empty || request.ConfigurationFingerprint is not { Length: 64 } fingerprint
            || !fingerprint.All(char.IsAsciiHexDigit))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("adoption", "Load the VM adoption preview first to confirm its UUID and configuration revision.");
        }

        if (request.Full && (request.StorageFingerprint is not { Length: 64 } storageFingerprint || !storageFingerprint.All(char.IsAsciiHexDigit)))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("storageFingerprint", "Full adoption requires the current storage preview fingerprint. Refresh the preview and confirm the storage scope.");
        }

        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        AdoptVirtualMachineRequest clusterRequest = new()
        {
            Name = name,
            Uuid = uuid.ToString("D"),
            ConfigurationFingerprint = fingerprint.ToLowerInvariant(),
            Full = request.Full,
            StorageFingerprint = request.Full ? request.StorageFingerprint!.ToLowerInvariant() : string.Empty,
        };
        return await submissions.EnqueueAsync(
            "vm.adopt",
            node,
            new AdoptOperationPayload(name, clusterRequest.Uuid, clusterRequest.ConfigurationFingerprint, clusterRequest.Full, clusterRequest.StorageFingerprint),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            name,
            async token =>
            {
                VirtualMachineReply reply = await client.AdoptVirtualMachineAsync(clusterRequest, cancellationToken: token);
                return ToResponse(reply.VirtualMachine);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<VirtualMachineResponse>> GetVirtualMachineAsync(string node, string name, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VirtualMachineResponse>.NotFound();
        }

        try
        {
            NodeResource? identity = resourceStore is null ? null : await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
            if (identity is not null)
            {
                if (!clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? pinned) || pinned is null)
                {
                    throw new ResourceException("The node directory identity changed; refresh the virtual machine detail.", StatusCodes.Status409Conflict);
                }

                client = pinned;
            }

            VirtualMachineReply reply = await client.GetVirtualMachineAsync(new VirtualMachineRequest { Name = name }, cancellationToken: cancellationToken);
            IReadOnlyList<VirtualMachineResponse> responses = await WithMetadataAsync(identity, [ToResponse(reply.VirtualMachine)], cancellationToken);
            NodeMetricsEntry? entry = metricsStore.TryGet(node, identity?.Id, identity?.AgentId);
            return AdminServiceResult<VirtualMachineResponse>.Ok(responses[0] with { Metrics = entry?.Find(responses[0]) });
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.NotFound)
        {
            return AdminServiceResult<VirtualMachineResponse>.NotFound();
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return AdminServiceResult<VirtualMachineResponse>.ValidationError("name", Resources.Localization.API.invalid_value);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<VirtualMachineResponse>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> ChangePowerStateAsync(
        string node,
        string name,
        ChangeVirtualMachinePowerStateRequest request,
        string? rawIdempotencyKey,
        AdminActor? actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!TryGetPowerAction(request.Action, out VirtualMachinePowerAction action))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("action", Resources.Localization.API.invalid_power_action);
        }

        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        return await submissions.EnqueueAsync(
            "vm.power",
            node,
            new PowerOperationPayload(name, request),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            name,
            async token =>
            {
                ChangePowerStateReply reply = await client.ChangeVirtualMachinePowerStateAsync(
                    new ChangePowerStateRequest { Name = name, Action = action },
                    cancellationToken: token);
                return ToResponse(reply.VirtualMachine);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> CreateVirtualMachineAsync(
        string node,
        CreateVmHttpRequest? request,
        string? rawIdempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name) || request.MemoryMiB < 512 || request.VirtualCpuCount == 0 || request.CloudInit is null)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("virtualMachine", Resources.Localization.API.invalid_value);
        }

        if (creationCoordinator is null || ipamStore is null)
        {
            throw new ResourceException("Durable virtual machine creation is unavailable.", StatusCodes.Status503ServiceUnavailable);
        }

        if (!OperationSubmissionService.TryValidateIdempotencyKey(rawIdempotencyKey, out string key, out string errorMessage))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("Idempotency-Key", errorMessage);
        }

        string correlation = OperationAuditMetadata.Correlation(traceIdentifier);
        IpamCreationIntent intent = await creationCoordinator.PrepareAsync(node, request, key, actor, correlation, cancellationToken);
        if (intent.State != "reserved")
        {
            ControlOperation? prior = intent.OperationId is null ? null : await operationQueue.GetAsync(intent.OperationId, cancellationToken, intent.NodeName);
            if (prior is not null)
            {
                return AdminServiceResult<OperationResponse>.Accepted(prior, intent.Id);
            }

            return AdminServiceResult<OperationResponse>.Fail(
                "This creation was already dispatched. Query its durable provisioning intent; it will not be replayed.",
                new ProvisioningIntentReferenceResponse(intent.Id),
                ResponseCode.Conflict,
                StatusCodes.Status409Conflict,
                intent.Id);
        }

        OperationReservation reservation = await operationQueue.EnqueueAsync(
            intent.Id,
            intent.RequestFingerprint,
            "vm.provision",
            intent.NodeName,
            async token => await creationCoordinator.ExecuteAsync(intent.Id, token),
            cancellationToken,
            OperationActorMetadata.From(actor),
            intent.CorrelationId,
            OperationAuditMetadata.Target(intent.NodeName, intent.Name));
        if (reservation.Operation is not null && reservation.Result is OperationEnqueueResult.Created or OperationEnqueueResult.Existing)
        {
            await ipamStore.AttachOperationAsync(intent.Id, reservation.Operation.Id, actor, correlation, cancellationToken);
            return AdminServiceResult<OperationResponse>.Accepted(reservation.Operation, intent.Id);
        }

        return AdminServiceResult<OperationResponse>.Fail(
            "The execution queue is full. The durable reservation is retained; retry with the original key or terminate its provisioning intent.",
            new ProvisioningIntentReferenceResponse(intent.Id),
            ResponseCode.ServiceUnavailable,
            StatusCodes.Status503ServiceUnavailable,
            intent.Id);
    }

    public async Task<AdminServiceResult<OperationResponse>> DeleteVirtualMachineAsync(
        string node,
        string name,
        bool force,
        bool deleteStorage,
        string? expectedUuid,
        string? rawIdempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(expectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "Deletion requires the virtual machine UUID from the current detail view.");
        }

        if (resourceStore is null || ipamStore is null || creationCoordinator is null)
        {
            throw new ResourceException("Identity-protected deletion is unavailable.", StatusCodes.Status503ServiceUnavailable);
        }

        if (!OperationSubmissionService.TryValidateIdempotencyKey(rawIdempotencyKey, out string key, out string errorMessage))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("Idempotency-Key", errorMessage);
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            throw new ResourceException("The original confirmed agent identity is unavailable.", StatusCodes.Status409Conflict);
        }

        string uuid = parsedUuid.ToString("D");
        IpamCreationIntent? tracked = await ipamStore.FindByVmAsync(identity.Id, uuid, cancellationToken);
        if (tracked is not null)
        {
            await creationCoordinator.ValidateDeleteAsync(tracked, name, uuid, actor, cancellationToken);
        }

        string deleteId = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{actor.Id}\n{identity.Id}\n{uuid}\n{key}")))[..32];
        return await submissions.EnqueueAsync(
            "vm.delete",
            identity.Name,
            new DeleteVmOperationPayload(name, uuid, force, deleteStorage, tracked?.CreationId),
            key,
            actor,
            traceIdentifier,
            name,
            async token =>
            {
                if (tracked is not null)
                {
                    await creationCoordinator.DeleteAsync(tracked, name, uuid, force, deleteStorage, actor, deleteId, token);
                    return new DeletedResponse();
                }

                await client.DeleteVirtualMachineAsync(
                    new Kvm.Protos.DeleteVirtualMachineRequest
                    {
                        Name = name,
                        Force = force,
                        DeleteStorage = deleteStorage,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = identity.AgentId,
                        DeleteId = deleteId,
                    },
                    cancellationToken: token);
                return null;
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<VirtualMachineConfigResponse>> GetVirtualMachineConfigAsync(string node, string name, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VirtualMachineConfigResponse>.NotFound();
        }

        try
        {
            VirtualMachineConfigReply reply = await client.GetVirtualMachineConfigAsync(new VirtualMachineRequest { Name = name }, cancellationToken: cancellationToken);
            return AdminServiceResult<VirtualMachineConfigResponse>.Ok(ToConfigResponse(reply.Config));
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.NotFound)
        {
            return AdminServiceResult<VirtualMachineConfigResponse>.NotFound();
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.InvalidArgument)
        {
            return AdminServiceResult<VirtualMachineConfigResponse>.ValidationError("name", Resources.Localization.API.invalid_value);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<VirtualMachineConfigResponse>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<UpdateVirtualMachineConfigResponse>> UpdateVirtualMachineConfigAsync(
        string node,
        string name,
        UpdateConfigHttpRequest request,
        CancellationToken cancellationToken)
    {
        if (request.VirtualCpuCount is null && request.MemoryMiB is null)
        {
            return AdminServiceResult<UpdateVirtualMachineConfigResponse>.ValidationError("virtualMachine", Resources.Localization.API.invalid_value);
        }

        if (request.VirtualCpuCount is 0)
        {
            return AdminServiceResult<UpdateVirtualMachineConfigResponse>.ValidationError("virtualCpuCount", Resources.Localization.API.invalid_value);
        }

        if (request.MemoryMiB is < 512)
        {
            return AdminServiceResult<UpdateVirtualMachineConfigResponse>.ValidationError("memoryMiB", Resources.Localization.API.invalid_value);
        }

        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<UpdateVirtualMachineConfigResponse>.NotFound();
        }

        // Small updates run synchronously; the agent's per-VM lock serializes them with create/delete/resize.
        Kvm.Protos.UpdateVirtualMachineConfigRequest clusterRequest = new()
        {
            Name = name,
            ApplyLive = request.ApplyLive,
        };
        if (request.VirtualCpuCount is { } virtualCpuCount)
        {
            clusterRequest.VirtualCpuCount = virtualCpuCount;
        }

        if (request.MemoryMiB is { } memoryMiB)
        {
            clusterRequest.MemoryMib = memoryMiB;
        }

        try
        {
            UpdateVirtualMachineConfigReply reply = await client.UpdateVirtualMachineConfigAsync(clusterRequest, cancellationToken: cancellationToken);
            return AdminServiceResult<UpdateVirtualMachineConfigResponse>.Ok(new UpdateVirtualMachineConfigResponse(
                reply.PersistentApplied,
                reply.LiveApplied,
                reply.LiveMessage,
                reply.PersistentVirtualCpuCount,
                reply.PersistentMemoryMib,
                reply.LiveVirtualCpuCount,
                reply.LiveMemoryMib));
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.NotFound)
        {
            return AdminServiceResult<UpdateVirtualMachineConfigResponse>.NotFound();
        }
        catch (RpcException exception) when (exception.StatusCode is Grpc.Core.StatusCode.InvalidArgument or Grpc.Core.StatusCode.FailedPrecondition)
        {
            return AdminServiceResult<UpdateVirtualMachineConfigResponse>.ValidationError("virtualMachine", Resources.Localization.API.invalid_value);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<UpdateVirtualMachineConfigResponse>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<VirtualMachineSystemDiskResponse>> ResizeVirtualMachineDiskAsync(
        string node,
        string name,
        ResizeDiskHttpRequest request,
        CancellationToken cancellationToken)
    {
        if (request.SizeGiB < 1)
        {
            return AdminServiceResult<VirtualMachineSystemDiskResponse>.ValidationError("sizeGiB", Resources.Localization.API.invalid_value);
        }

        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VirtualMachineSystemDiskResponse>.NotFound();
        }

        try
        {
            ResizeVirtualMachineDiskReply reply = await client.ResizeVirtualMachineDiskAsync(
                new Kvm.Protos.ResizeVirtualMachineDiskRequest { Name = name, SizeGib = request.SizeGiB },
                cancellationToken: cancellationToken);
            return AdminServiceResult<VirtualMachineSystemDiskResponse>.Ok(ToSystemDiskResponse(reply.SystemDisk));
        }
        catch (RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.NotFound)
        {
            return AdminServiceResult<VirtualMachineSystemDiskResponse>.NotFound();
        }
        catch (RpcException exception) when (exception.StatusCode is Grpc.Core.StatusCode.InvalidArgument or Grpc.Core.StatusCode.FailedPrecondition)
        {
            return AdminServiceResult<VirtualMachineSystemDiskResponse>.ValidationError("sizeGiB", Resources.Localization.API.invalid_value);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<VirtualMachineSystemDiskResponse>.ClusterError(exception);
        }
    }

    public async Task<AdminServiceResult<VncConsoleSessionResult>> OpenVncConsoleAsync(string node, string name, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(node, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VncConsoleSessionResult>.NotFound();
        }

        try
        {
            OpenVncConsoleReply reply = await client.OpenVncConsoleAsync(new OpenVncConsoleRequest { Name = name }, cancellationToken: cancellationToken);
            VncTicketCreation ticket = await vncConsoleTicketStore.CreateAsync(node, name, reply.SessionId, reply.Password, cancellationToken);
            string fragment = $"password={Uri.EscapeDataString(ticket.Password)}";
            VncConsoleResponse response = new($"/noVNC/vnc_lite.html?scale=true#{fragment}", ticket.ExpiresAt);
            return AdminServiceResult<VncConsoleSessionResult>.Ok(new VncConsoleSessionResult(response, ticket));
        }
        catch (RpcException exception) when (exception.StatusCode is Grpc.Core.StatusCode.InvalidArgument or Grpc.Core.StatusCode.FailedPrecondition)
        {
            return AdminServiceResult<VncConsoleSessionResult>.ValidationError("console", Resources.Localization.API.invalid_value);
        }
        catch (RpcException exception)
        {
            return AdminServiceResult<VncConsoleSessionResult>.ClusterError(exception);
        }
    }

    private static VirtualMachineAdoptionCandidateResponse ToAdoptionCandidateResponse(AdoptionCandidate candidate)
    {
        return new(candidate.Name, candidate.Uuid, ToResponseState(candidate.State), candidate.Persistent, candidate.Eligible, candidate.Reason, candidate.ConfigOnly);
    }

    private static AdminServiceResult<T> AdoptionError<T>(RpcException exception)
    {
        return exception.StatusCode switch
        {
            Grpc.Core.StatusCode.NotFound => AdminServiceResult<T>.NotFound(),
            Grpc.Core.StatusCode.InvalidArgument => AdminServiceResult<T>.ValidationError("adoption", "Virtual machine name or adoption preview data is invalid."),
            Grpc.Core.StatusCode.FailedPrecondition or Grpc.Core.StatusCode.Aborted => AdminServiceResult<T>.Fail("Adoption is disabled on the node or the VM configuration changed. Refresh the preview and confirm again.", ResponseCode.Conflict, StatusCodes.Status409Conflict),
            Grpc.Core.StatusCode.PermissionDenied => AdminServiceResult<T>.Fail("The node rejected adopting this virtual machine configuration.", ResponseCode.Forbidden, StatusCodes.Status403Forbidden),
            Grpc.Core.StatusCode.Unimplemented => AdminServiceResult<T>.Fail("The node agent does not support VM adoption yet. Upgrade the agent first.", ResponseCode.ServiceUnavailable, StatusCodes.Status501NotImplemented),
            _ => AdminServiceResult<T>.ClusterError(exception),
        };
    }

    private static bool TryGetPowerAction(string action, out VirtualMachinePowerAction powerAction)
    {
        powerAction = action.ToLowerInvariant() switch
        {
            "start" => VirtualMachinePowerAction.Start,
            "shutdown" => VirtualMachinePowerAction.Shutdown,
            "reboot" => VirtualMachinePowerAction.Reboot,
            "force-off" => VirtualMachinePowerAction.ForceOff,
            "reset" => VirtualMachinePowerAction.Reset,
            "pause" => VirtualMachinePowerAction.Pause,
            "resume" => VirtualMachinePowerAction.Resume,
            _ => VirtualMachinePowerAction.Unspecified,
        };
        return powerAction != VirtualMachinePowerAction.Unspecified;
    }

    private static ClusterHostMetricsResponse? ToHostMetricsResponse(NodeMetricsEntry? entry)
    {
        if (entry?.Snapshot?.Host is not { } host)
        {
            return null;
        }

        return new ClusterHostMetricsResponse(
            host.HasCpuUsageRatio ? host.CpuUsageRatio : null,
            host.HasLogicalCpuCount ? host.LogicalCpuCount : null,
            host.HasMemoryTotalBytes ? host.MemoryTotalBytes : null,
            host.HasMemoryAvailableBytes ? host.MemoryAvailableBytes : null,
            host.VirtualMachineDirectory,
            host.HasDiskTotalBytes ? host.DiskTotalBytes : null,
            host.HasDiskAvailableBytes ? host.DiskAvailableBytes : null,
            host.HasUptimeSeconds ? host.UptimeSeconds : null);
    }

    private async Task<IReadOnlyList<VirtualMachineResponse>> WithMetadataAsync(NodeResource? identity, IReadOnlyList<VirtualMachineResponse> virtualMachines, CancellationToken cancellationToken)
    {
        if (identity is null || resourceStore is null)
        {
            // Direct controller fixtures remain source-compatible; production always has the resource store.
            return virtualMachines;
        }

        NodeResource current = await resourceStore.GetNodeIdentityAsync(identity.Name, cancellationToken);
        if (current.Id != identity.Id || current.AgentId != identity.AgentId)
        {
            throw new ResourceException("The node directory identity changed during the virtual machine query.", StatusCodes.Status409Conflict);
        }

        IReadOnlyDictionary<string, VirtualMachineMetadata> metadata = await resourceStore.ReadVmMetadataAsync(identity.Id, virtualMachines.Select(vm => vm.Uuid).ToArray(), cancellationToken);
        return virtualMachines.Select(vm => vm with
        {
            NodeId = identity.Id,
            Metadata = metadata.TryGetValue(vm.Uuid, out VirtualMachineMetadata? value) ? value : new VirtualMachineMetadata(string.Empty, string.Empty, 0),
        }).ToArray();
    }

    private static VirtualMachineResponse ToResponse(VirtualMachine source)
    {
        return new(
            source.Name,
            source.Uuid,
            source.Id,
            ToResponseState(source.State),
            source.MemoryMib,
            source.VirtualCpuCount,
            source.Persistent,
            source.ConfigOnly,
            source.FullAdopted);
    }

    private static VirtualMachineConfigResponse ToConfigResponse(VirtualMachineConfig source)
    {
        return new(
            source.Name,
            ToResponseState(source.State),
            source.Running,
            source.PersistentVirtualCpuCount,
            source.PersistentMemoryMib,
            source.LiveVirtualCpuCount,
            source.LiveMemoryMib,
            source.SystemDisk is null ? null : ToSystemDiskResponse(source.SystemDisk),
            source.ConfigOnly,
            source.FullAdopted);
    }

    private static VirtualMachineSystemDiskResponse ToSystemDiskResponse(VirtualMachineSystemDisk disk)
    {
        return new(disk.File, disk.SizeGib, string.IsNullOrEmpty(disk.Target) ? "vda" : disk.Target, !disk.Adopted || disk.CanResize, disk.ResizeReason, disk.Adopted);
    }

    private static Model.Response.VirtualMachineState ToResponseState(Kvm.Protos.VirtualMachineState state)
    {
        return state switch
        {
            Kvm.Protos.VirtualMachineState.Running => Model.Response.VirtualMachineState.Running,
            Kvm.Protos.VirtualMachineState.Blocked => Model.Response.VirtualMachineState.Blocked,
            Kvm.Protos.VirtualMachineState.Paused => Model.Response.VirtualMachineState.Paused,
            Kvm.Protos.VirtualMachineState.Shutdown => Model.Response.VirtualMachineState.Shutdown,
            Kvm.Protos.VirtualMachineState.Shutoff => Model.Response.VirtualMachineState.Shutoff,
            Kvm.Protos.VirtualMachineState.Crashed => Model.Response.VirtualMachineState.Crashed,
            Kvm.Protos.VirtualMachineState.Pmsuspended => Model.Response.VirtualMachineState.PowerManagementSuspended,
            _ => Model.Response.VirtualMachineState.Unspecified,
        };
    }

    private sealed record AdoptOperationPayload(string Name, string Uuid, string ConfigurationFingerprint, bool Full, string StorageFingerprint);

    private sealed record PowerOperationPayload(string Name, ChangeVirtualMachinePowerStateRequest Request);

    private sealed record DeleteVmOperationPayload(string Name, string ExpectedUuid, bool Force, bool DeleteStorage, string? CreationId);
}
