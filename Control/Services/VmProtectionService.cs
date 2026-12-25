using Control.Data.Entity;
using Control.Interface;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using System.Text.RegularExpressions;

namespace Control.Services;

public sealed class VmProtectionService(
    IClusterClientFactory clusterClientFactory,
    ResourceStore resourceStore,
    OperationSubmissionService submissions,
    VmBackupStore backupStore,
    AuditWriter auditWriter)
{
    private static readonly Regex _snapshotNamePattern = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,62}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _backupIdPattern = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<AdminServiceResult<IReadOnlyList<VmSnapshotResponse>>> ListSnapshotsAsync(
        string node,
        string name,
        string? expectedUuid,
        CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<IReadOnlyList<VmSnapshotResponse>>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IReadOnlyList<VmSnapshotResponse>>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            ListVmSnapshotsReply reply = await client.ListVirtualMachineSnapshotsAsync(
                new ListVmSnapshotsRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = identity.AgentId },
                deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: cancellationToken);
            VmSnapshotResponse[] items = reply.Snapshots.Select(ToSnapshotResponse).ToArray();
            return AdminServiceResult<IReadOnlyList<VmSnapshotResponse>>.Ok(items);
        }
        catch (RpcException exception)
        {
            return ProtectionError<IReadOnlyList<VmSnapshotResponse>>(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> CreateSnapshotAsync(
        string node,
        string name,
        Control.Model.Requests.CreateVmSnapshotRequest? request,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        string snapshotName = request.SnapshotName?.Trim() ?? string.Empty;
        if (!_snapshotNamePattern.IsMatch(snapshotName))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("snapshotName", "Snapshot name is invalid.");
        }

        string description = (request.Description ?? string.Empty).Trim();
        if (description.Length > 256 || description.Any(char.IsControl))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("description", "Snapshot description must be at most 256 single-line characters.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        SnapshotCreatePayload payload = new(name, uuid, snapshotName, description);
        return await submissions.EnqueueAsync(
            "vm.snapshot.create",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/snapshots/{snapshotName}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmSnapshotReply reply = await client.CreateVirtualMachineSnapshotAsync(
                    new Kvm.Protos.CreateVmSnapshotRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        SnapshotName = snapshotName,
                        Description = description,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(120),
                    cancellationToken: ct);
                return ToSnapshotResponse(reply.Snapshot);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> RevertSnapshotAsync(
        string node,
        string name,
        string snapshotName,
        Control.Model.Requests.VmSnapshotActionRequest? request,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        if (!_snapshotNamePattern.IsMatch(snapshotName))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("snapshotName", "Snapshot name is invalid.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        SnapshotActionPayload payload = new(name, uuid, snapshotName);
        return await submissions.EnqueueAsync(
            "vm.snapshot.revert",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/snapshots/{snapshotName}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmSnapshotReply reply = await client.RevertVirtualMachineSnapshotAsync(
                    new Kvm.Protos.VmSnapshotActionRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        SnapshotName = snapshotName,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(120),
                    cancellationToken: ct);
                return ToSnapshotResponse(reply.Snapshot);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> DeleteSnapshotAsync(
        string node,
        string name,
        string snapshotName,
        string? expectedUuid,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        if (!_snapshotNamePattern.IsMatch(snapshotName))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("snapshotName", "Snapshot name is invalid.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        SnapshotActionPayload payload = new(name, uuid, snapshotName);
        return await submissions.EnqueueAsync(
            "vm.snapshot.delete",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/snapshots/{snapshotName}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                await client.DeleteVirtualMachineSnapshotAsync(
                    new Kvm.Protos.VmSnapshotActionRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        SnapshotName = snapshotName,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(120),
                    cancellationToken: ct);
                return new DeletedResponse();
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<IReadOnlyList<VmBackupResponse>>> ListBackupsAsync(
        string node,
        string name,
        string? expectedUuid,
        CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<IReadOnlyList<VmBackupResponse>>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IReadOnlyList<VmBackupResponse>>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            ListVmBackupsReply reply = await client.ListVirtualMachineBackupsAsync(
                new ListVmBackupsRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = identity.AgentId },
                deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: cancellationToken);
            IReadOnlyList<VmBackupRecordRow> rows = await backupStore.ListBackupsAsync(identity.Id, uuid, cancellationToken);
            Dictionary<string, VmBackupRecordRow> index = rows.ToDictionary(row => row.Id, StringComparer.Ordinal);
            VmBackupResponse[] items = reply.Backups.Select(entry =>
            {
                index.TryGetValue(entry.BackupId, out VmBackupRecordRow? meta);
                return new VmBackupResponse(
                    entry.BackupId,
                    entry.VmName,
                    entry.VmUuid,
                    entry.Description,
                    meta?.State ?? "ready",
                    entry.SizeBytes,
                    entry.DiskSha256,
                    DateTimeOffset.FromUnixTimeSeconds(entry.CreatedAtUnixSeconds),
                    meta?.ExpiresAt is { } exp ? new DateTimeOffset(DateTime.SpecifyKind(exp, DateTimeKind.Utc)) : null,
                    entry.OwnershipKind,
                    meta?.PolicyId,
                    meta?.ActorName ?? "host");
            }).ToArray();
            return AdminServiceResult<IReadOnlyList<VmBackupResponse>>.Ok(items);
        }
        catch (RpcException exception)
        {
            return ProtectionError<IReadOnlyList<VmBackupResponse>>(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> CreateBackupAsync(
        string node,
        string name,
        Control.Model.Requests.CreateVmBackupRequest? request,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        string description = (request.Description ?? string.Empty).Trim();
        if (description.Length > 256 || description.Any(char.IsControl))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("description", "Backup description must be at most 256 single-line characters.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string backupId = Guid.NewGuid().ToString("N");
        string agentId = identity.AgentId;
        string correlation = OperationAuditMetadata.Correlation(traceIdentifier);
        BackupCreatePayload payload = new(name, uuid, description);
        return await submissions.EnqueueAsync(
            "vm.backup.create",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            correlation,
            $"{name}/backups/{backupId}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                return await ExecuteBackupCreateAsync(identity, agentId, client, name, uuid, backupId, description, policyId: null, retentionDays: null, actor.UserName, correlation, ct);
            },
            cancellationToken);
    }

    public async Task<VmBackupResponse> ExecuteBackupCreateAsync(
        NodeResource identity,
        string agentId,
        ClusterAgent.ClusterAgentClient client,
        string name,
        string uuid,
        string backupId,
        string description,
        string? policyId,
        int? retentionDays,
        string actorName,
        string correlation,
        CancellationToken cancellationToken)
    {
        VmBackupReply reply = await client.CreateVirtualMachineBackupAsync(
            new Kvm.Protos.CreateVmBackupRequest
            {
                Name = name,
                ExpectedUuid = uuid,
                ExpectedAgentId = agentId,
                BackupId = backupId,
                Description = description,
            },
            deadline: DateTime.UtcNow.AddMinutes(10),
            cancellationToken: cancellationToken);
        DateTime createdAt = DateTimeOffset.FromUnixTimeSeconds(reply.Backup.CreatedAtUnixSeconds).UtcDateTime;
        DateTime? expiresAt = retentionDays is > 0 ? createdAt.AddDays(retentionDays.Value) : null;
        await backupStore.AddBackupAsync(
            new VmBackupRecordRow
            {
                Id = reply.Backup.BackupId,
                NodeId = identity.Id,
                NodeName = identity.Name,
                AgentId = agentId,
                VmUuid = reply.Backup.VmUuid,
                VmName = reply.Backup.VmName,
                PolicyId = policyId,
                Description = reply.Backup.Description,
                State = "ready",
                SizeBytes = reply.Backup.SizeBytes,
                DiskSha256 = reply.Backup.DiskSha256,
                CreatedAt = createdAt,
                ExpiresAt = expiresAt,
                ActorName = actorName,
                CorrelationId = correlation,
            },
            cancellationToken);
        return new VmBackupResponse(
            reply.Backup.BackupId,
            reply.Backup.VmName,
            reply.Backup.VmUuid,
            reply.Backup.Description,
            "ready",
            reply.Backup.SizeBytes,
            reply.Backup.DiskSha256,
            new DateTimeOffset(DateTime.SpecifyKind(createdAt, DateTimeKind.Utc)),
            expiresAt is { } exp ? new DateTimeOffset(DateTime.SpecifyKind(exp, DateTimeKind.Utc)) : null,
            reply.Backup.OwnershipKind,
            policyId,
            actorName);
    }

    public async Task<AdminServiceResult<OperationResponse>> RestoreBackupAsync(
        string node,
        string name,
        string backupId,
        Control.Model.Requests.RestoreVmBackupRequest? request,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        if (!_backupIdPattern.IsMatch(backupId))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("backupId", "Backup ID is invalid.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        BackupRestorePayload payload = new(name, uuid, backupId, request.Force, request.Start);
        return await submissions.EnqueueAsync(
            "vm.backup.restore",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/backups/{backupId}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VirtualMachineReply reply = await client.RestoreVirtualMachineBackupAsync(
                    new Kvm.Protos.RestoreVmBackupRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        BackupId = backupId,
                        Force = request.Force,
                        Start = request.Start,
                    },
                    deadline: DateTime.UtcNow.AddMinutes(10),
                    cancellationToken: ct);
                return ToVmResponse(reply.VirtualMachine, identity.Id);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> DeleteBackupAsync(
        string node,
        string name,
        string backupId,
        string? expectedUuid,
        string? idempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        if (!_backupIdPattern.IsMatch(backupId))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("backupId", "Backup ID is invalid.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        BackupDeletePayload payload = new(name, uuid, backupId);
        return await submissions.EnqueueAsync(
            "vm.backup.delete",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/backups/{backupId}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                await client.DeleteVirtualMachineBackupAsync(
                    new DeleteVmBackupRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = agentId,
                        BackupId = backupId,
                    },
                    deadline: DateTime.UtcNow.AddSeconds(60),
                    cancellationToken: ct);
                await backupStore.MarkBackupDeletedAsync(backupId, ct);
                return new DeletedResponse();
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<VmBackupPolicyResponse?>> GetBackupPolicyAsync(
        string node,
        string name,
        string? expectedUuid,
        CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<VmBackupPolicyResponse?>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        VmBackupPolicyRow? row = await backupStore.GetPolicyAsync(identity.Id, uuid, cancellationToken);
        return AdminServiceResult<VmBackupPolicyResponse?>.Ok(row is null ? null : VmBackupStore.ToPolicyResponse(row));
    }

    public async Task<AdminServiceResult<VmBackupPolicyResponse>> UpsertBackupPolicyAsync(
        string node,
        string name,
        UpsertVmBackupPolicyRequest? request,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid))
        {
            return AdminServiceResult<VmBackupPolicyResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        if (request.IntervalHours is < 1 or > 720)
        {
            return AdminServiceResult<VmBackupPolicyResponse>.ValidationError("intervalHours", "Interval hours must be between 1 and 720.");
        }

        if (request.RetentionCount is < 1 or > 100)
        {
            return AdminServiceResult<VmBackupPolicyResponse>.ValidationError("retentionCount", "Retention count must be between 1 and 100.");
        }

        if (request.RetentionDays is < 1 or > 365)
        {
            return AdminServiceResult<VmBackupPolicyResponse>.ValidationError("retentionDays", "Retention days must be between 1 and 365.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        string correlation = OperationAuditMetadata.Correlation(traceIdentifier);
        VmBackupPolicyResponse policy = await backupStore.UpsertPolicyAsync(
            identity.Id,
            identity.Name,
            uuid,
            name,
            request.Enabled,
            request.IntervalHours,
            request.RetentionCount,
            request.RetentionDays,
            DateTime.UtcNow,
            cancellationToken);
        await auditWriter.WriteAsync(
            new AuditEntry(actor.Id, actor.UserName, "vm.backuppolicy.upsert", OperationAuditMetadata.Target(identity.Name, name), "succeeded", identity.Name, CorrelationId: correlation),
            CancellationToken.None);
        return AdminServiceResult<VmBackupPolicyResponse>.Ok(policy);
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteBackupPolicyAsync(
        string node,
        string name,
        string? expectedUuid,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<DeletedResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        bool deleted = await backupStore.DeletePolicyAsync(identity.Id, uuid, cancellationToken);
        if (!deleted)
        {
            return AdminServiceResult<DeletedResponse>.Fail("Backup policy was not found.", ResponseCode.NotFound, StatusCodes.Status404NotFound);
        }

        string correlation = OperationAuditMetadata.Correlation(traceIdentifier);
        await auditWriter.WriteAsync(
            new AuditEntry(actor.Id, actor.UserName, "vm.backuppolicy.delete", OperationAuditMetadata.Target(identity.Name, name), "succeeded", identity.Name, CorrelationId: correlation),
            CancellationToken.None);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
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

    private static VmSnapshotResponse ToSnapshotResponse(VmSnapshotEntry entry)
    {
        return new VmSnapshotResponse(
            entry.Name,
            entry.Description,
            entry.State,
            DateTimeOffset.FromUnixTimeSeconds(entry.CreatedAtUnixSeconds),
            entry.IsCurrent,
            entry.ParentName);
    }

    private static VirtualMachineResponse ToVmResponse(VirtualMachine source, string nodeId)
    {
        Model.Response.VirtualMachineState state = source.State switch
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
        return new VirtualMachineResponse(source.Name, source.Uuid, source.Id, state, source.MemoryMib, source.VirtualCpuCount, source.Persistent, source.ConfigOnly, source.FullAdopted)
        {
            NodeId = nodeId,
        };
    }

    private static AdminServiceResult<T> ProtectionError<T>(RpcException exception)
    {
        return exception.StatusCode switch
        {
            StatusCode.NotFound => AdminServiceResult<T>.NotFound(),
            StatusCode.InvalidArgument => AdminServiceResult<T>.ValidationError("protection", "Invalid snapshot or backup request."),
            StatusCode.FailedPrecondition => AdminServiceResult<T>.Fail("Snapshot or backup precondition was not met.", ResponseCode.Conflict, StatusCodes.Status409Conflict),
            StatusCode.Unavailable => AdminServiceResult<T>.Fail("Cluster agent protection service is unavailable.", ResponseCode.ServiceUnavailable, StatusCodes.Status503ServiceUnavailable),
            _ => AdminServiceResult<T>.ClusterError(exception),
        };
    }

    private sealed record SnapshotCreatePayload(string Name, string ExpectedUuid, string SnapshotName, string Description);

    private sealed record SnapshotActionPayload(string Name, string ExpectedUuid, string SnapshotName);

    private sealed record BackupCreatePayload(string Name, string ExpectedUuid, string Description);

    private sealed record BackupRestorePayload(string Name, string ExpectedUuid, string BackupId, bool Force, bool Start);

    private sealed record BackupDeletePayload(string Name, string ExpectedUuid, string BackupId);
}
