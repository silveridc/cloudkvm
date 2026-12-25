using Control.Data.Entity;
using Control.Images;
using Control.Interface;
using Control.Ipam;
using Control.Model.Options;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Control.Services;

public sealed class VmLifecycleService(
    IClusterClientFactory clusterClientFactory,
    ResourceStore resourceStore,
    OperationSubmissionService submissions,
    VmRecycleBinStore recycleBinStore,
    AuditWriter auditWriter,
    IOptionsMonitor<RecycleBinOptions> recycleBinOptions,
    IpamStore? ipamStore = null,
    ImageArtifactStore? imageStore = null)
{
    private static readonly Regex _userNamePattern = new("^[a-z_][a-z0-9_-]{0,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<AdminServiceResult<VmCredentialsResetResponse>> ResetCredentialsAsync(
        string node,
        string name,
        ResetVmCredentialsRequest? request,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.ExpectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty)
        {
            return AdminServiceResult<VmCredentialsResetResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        string userName = request.UserName?.Trim() ?? string.Empty;
        if (!_userNamePattern.IsMatch(userName))
        {
            return AdminServiceResult<VmCredentialsResetResponse>.ValidationError("userName", "Guest username is invalid.");
        }

        bool hasPassword = !string.IsNullOrEmpty(request.Password);
        string[] keys = request.SshAuthorizedKeys?.Where(key => !string.IsNullOrWhiteSpace(key)).Select(key => key.Trim()).ToArray() ?? [];
        if (!hasPassword && keys.Length == 0)
        {
            return AdminServiceResult<VmCredentialsResetResponse>.ValidationError("credentials", "Specify a password, SSH authorized keys, or both.");
        }

        if (hasPassword && (request.Password!.Length is < 8 or > 256 || request.Password.Any(ch => ch is '\0' or '\r' or '\n')))
        {
            return AdminServiceResult<VmCredentialsResetResponse>.ValidationError("password", "Password must be 8-256 single-line characters.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VmCredentialsResetResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string uuid = parsedUuid.ToString("D");
        string correlation = OperationAuditMetadata.Correlation(traceIdentifier);
        string target = OperationAuditMetadata.Target(identity.Name, name);

        // Audit records only which fields were targeted; passwords are never stored, cached or logged.
        string auditChanges = JsonSerializer.Serialize(new CredentialsAuditPayload(userName, hasPassword, keys.Length), OperationAuditMetadata.Json);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.credentials.reset", target, "started", identity.Name, CorrelationId: correlation, Changes: auditChanges), cancellationToken);

        ResetVirtualMachineCredentialsRequest rpc = new()
        {
            Name = name,
            ExpectedUuid = uuid,
            ExpectedAgentId = identity.AgentId,
            UserName = userName,
        };
        if (hasPassword)
        {
            rpc.Password = request.Password!;
        }

        rpc.SshAuthorizedKeys.AddRange(keys);

        try
        {
            ResetVirtualMachineCredentialsReply reply = await client.ResetVirtualMachineCredentialsAsync(rpc, deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: cancellationToken);
            string outcome = (hasPassword && !reply.PasswordApplied) || (keys.Length > 0 && !reply.SshKeysApplied) ? "partial" : "succeeded";
            await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.credentials.reset", target, outcome, identity.Name, CorrelationId: correlation, Changes: auditChanges), CancellationToken.None);
            return AdminServiceResult<VmCredentialsResetResponse>.Ok(new VmCredentialsResetResponse(reply.Name, reply.Uuid, reply.GuestAgent, reply.PasswordApplied, reply.SshKeysApplied));
        }
        catch (RpcException exception)
        {
            await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.credentials.reset", target, "failed", identity.Name, CorrelationId: correlation, Changes: auditChanges), CancellationToken.None);
            return LifecycleError<VmCredentialsResetResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<VmRescueStateResponse>> GetRescueModeAsync(
        string node,
        string name,
        string? expectedUuid,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(expectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty)
        {
            return AdminServiceResult<VmRescueStateResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VmRescueStateResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            VirtualMachineRescueStateReply reply = await client.GetVirtualMachineRescueModeAsync(
                new GetVirtualMachineRescueModeRequest { Name = name, ExpectedUuid = parsedUuid.ToString("D"), ExpectedAgentId = identity.AgentId },
                deadline: DateTime.UtcNow.AddSeconds(15),
                cancellationToken: cancellationToken);
            return AdminServiceResult<VmRescueStateResponse>.Ok(ToRescueResponse(reply));
        }
        catch (RpcException exception)
        {
            return LifecycleError<VmRescueStateResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> SetRescueModeAsync(
        string node,
        string name,
        SetVmRescueModeRequest? request,
        string? rawIdempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.ExpectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string uuid = parsedUuid.ToString("D");
        return await submissions.EnqueueAsync(
            "vm.rescue",
            identity.Name,
            new RescueOperationPayload(name, uuid, request.Enable, request.Reboot),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            name,
            async token =>
            {
                VirtualMachineRescueStateReply reply = await client.SetVirtualMachineRescueModeAsync(
                    new SetVirtualMachineRescueModeRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = identity.AgentId,
                        Enable = request.Enable,
                        Reboot = request.Reboot,
                    },
                    cancellationToken: token);
                return ToRescueResponse(reply);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> ReinstallAsync(
        string node,
        string name,
        ReinstallVmRequest? request,
        string? rawIdempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.ExpectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty
            || string.IsNullOrWhiteSpace(request.ImageVersionId) || request.CloudInit is null)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("reinstall", "Expected UUID, imageVersionId, and cloudInit configuration are required.");
        }

        if (imageStore is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Image catalog is unavailable.", ResponseCode.ServiceUnavailable, StatusCodes.Status503ServiceUnavailable);
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        ImageCreationSource source = await imageStore.ResolveForCreationAsync(request.ImageVersionId, request.BaseImage, identity.Id, actor, cancellationToken);
        if (source.AgentId != identity.AgentId || source.NodeId != identity.Id)
        {
            return AdminServiceResult<OperationResponse>.Fail("The image replica and node identity do not match.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string uuid = parsedUuid.ToString("D");
        IpamCreationIntent? tracked = ipamStore is null ? null : await ipamStore.FindByVmAsync(identity.Id, uuid, cancellationToken);

        return await submissions.EnqueueAsync(
            "vm.reinstall",
            identity.Name,
            new ReinstallOperationPayload(name, uuid, source.VersionId, source.Sha256, source.FileName, request.Force, request.Start, request.ResetNvram),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            name,
            async token =>
            {
                ReinstallVirtualMachineRequest rpc = new()
                {
                    Name = name,
                    ExpectedUuid = uuid,
                    ExpectedAgentId = identity.AgentId,
                    CreationId = tracked?.CreationId ?? string.Empty,
                    ImageVersionId = source.VersionId,
                    ImageSha256 = source.Sha256,
                    BaseImage = source.FileName,
                    Force = request.Force,
                    Start = request.Start,
                    ResetNvram = request.ResetNvram,
                    CloudInit = new CloudInitConfig
                    {
                        UserName = request.CloudInit.UserName,
                        Ipv4Address = request.CloudInit.Ipv4Address ?? string.Empty,
                        Ipv4Gateway = request.CloudInit.Ipv4Gateway ?? string.Empty,
                        SearchDomain = request.CloudInit.SearchDomain ?? string.Empty,
                    },
                };
                if (request.CloudInit.SshAuthorizedKeys is not null)
                {
                    rpc.CloudInit.SshAuthorizedKeys.AddRange(request.CloudInit.SshAuthorizedKeys);
                }

                if (request.CloudInit.DnsServers is not null)
                {
                    rpc.CloudInit.DnsServers.AddRange(request.CloudInit.DnsServers);
                }

                VirtualMachineReply reply = await client.ReinstallVirtualMachineAsync(rpc, cancellationToken: token);
                return ToVmResponse(reply.VirtualMachine, identity.Id);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<IReadOnlyList<VmRecycleBinItemResponse>>> ListRecycleBinAsync(
        string node,
        bool includeHistory,
        CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        IReadOnlyList<VmRecycleBinItemResponse> items = await recycleBinStore.ListAsync(identity.Id, includeHistory, cancellationToken);
        return AdminServiceResult<IReadOnlyList<VmRecycleBinItemResponse>>.Ok(items);
    }

    public async Task<AdminServiceResult<VmRecycleBinItemResponse>> GetRecycleBinItemAsync(
        string node,
        string id,
        CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        VmRecycleBinRow? row = await recycleBinStore.GetRowAsync(id, cancellationToken);
        if (row is null || row.NodeId != identity.Id)
        {
            return AdminServiceResult<VmRecycleBinItemResponse>.NotFound();
        }

        return AdminServiceResult<VmRecycleBinItemResponse>.Ok(VmRecycleBinStore.ToResponse(row));
    }

    public async Task<AdminServiceResult<OperationResponse>> RecycleVmAsync(
        string node,
        string name,
        RecycleVmRequest? request,
        string? rawIdempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.ExpectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        int defaultDays = Math.Clamp(recycleBinOptions.CurrentValue.DefaultRetentionDays, 1, 365);
        int retentionDays = request.RetentionDays is { } supplied ? Math.Clamp(supplied, 1, 365) : defaultDays;

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        if (!OperationSubmissionService.TryValidateIdempotencyKey(rawIdempotencyKey, out string key, out _))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("Idempotency-Key", Resources.Localization.API.invalid_idempotency_key);
        }

        string uuid = parsedUuid.ToString("D");
        string deleteId = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"recycle\n{actor.Id}\n{identity.Id}\n{uuid}\n{key}")))[..32];
        string correlation = OperationAuditMetadata.Correlation(traceIdentifier);
        IpamCreationIntent? tracked = ipamStore is null ? null : await ipamStore.FindByVmAsync(identity.Id, uuid, cancellationToken);

        return await submissions.EnqueueAsync(
            "vm.recycle",
            identity.Name,
            new RecycleOperationPayload(name, uuid, request.Force, retentionDays),
            key,
            actor,
            traceIdentifier,
            name,
            async token =>
            {
                // Move to host recycle bin while keeping IPAM binding occupied so restore is conflict-free.
                RecycleVirtualMachineReply reply = await client.MoveVirtualMachineToRecycleBinAsync(
                    new RecycleVirtualMachineRequest
                    {
                        Name = name,
                        ExpectedUuid = uuid,
                        ExpectedAgentId = identity.AgentId,
                        DeleteId = deleteId,
                        Force = request.Force,
                    },
                    cancellationToken: token);
                DateTime now = DateTime.UtcNow;
                VmRecycleBinRow row = new()
                {
                    Id = deleteId,
                    NodeId = identity.Id,
                    NodeName = identity.Name,
                    AgentId = identity.AgentId,
                    VmName = reply.Name,
                    VmUuid = reply.Uuid,
                    CreationId = tracked?.CreationId,
                    IntentId = tracked?.Id,
                    IpBindingId = tracked?.BindingId,
                    PrimaryIp = tracked?.Network?.Address ?? tracked?.UnmanagedAddress,
                    OwnershipKind = reply.OwnershipKind,
                    State = "recycled",
                    RetentionDays = retentionDays,
                    RecycledAt = now,
                    ExpiresAt = now.AddDays(retentionDays),
                    ActorId = actor.Id,
                    ActorName = actor.UserName,
                    CorrelationId = correlation,
                    ManifestSha256 = reply.ManifestSha256,
                    Revision = 1,
                    UpdatedAt = now,
                };
                return await recycleBinStore.AddAsync(row, token);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> RestoreVmAsync(
        string node,
        string id,
        RestoreRecycledVmRequest? request,
        string? rawIdempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        VmRecycleBinRow? row = await recycleBinStore.GetRowAsync(id, cancellationToken);
        if (row is null || row.NodeId != identity.Id)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        if (row.State != "recycled")
        {
            return AdminServiceResult<OperationResponse>.Fail("Only recycled virtual machines can be restored.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        bool start = request?.Start ?? false;
        return await submissions.EnqueueAsync(
            "vm.restore",
            identity.Name,
            new RestoreOperationPayload(row.Id, row.VmName, row.VmUuid, start),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            row.VmName,
            async token =>
            {
                if (!await recycleBinStore.TryTransitionAsync(row.Id, "recycled", "restoring", DateTime.UtcNow, cancellationToken: token))
                {
                    throw new ResourceException("Recycle bin entry state changed concurrently.", StatusCodes.Status409Conflict);
                }

                try
                {
                    VirtualMachineReply reply = await client.RestoreVirtualMachineFromRecycleBinAsync(
                        new RestoreVirtualMachineRequest
                        {
                            Name = row.VmName,
                            ExpectedUuid = row.VmUuid,
                            ExpectedAgentId = row.AgentId,
                            DeleteId = row.Id,
                            Start = start,
                        },
                        cancellationToken: token);
                    DateTime now = DateTime.UtcNow;
                    await recycleBinStore.TryTransitionAsync(row.Id, "restoring", "restored", now, restoredAt: now, cancellationToken: CancellationToken.None);
                    return ToVmResponse(reply.VirtualMachine, identity.Id);
                }
                catch
                {
                    await recycleBinStore.TryTransitionAsync(row.Id, "restoring", "recycled", DateTime.UtcNow, cancellationToken: CancellationToken.None);
                    throw;
                }
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> PurgeVmAsync(
        string node,
        string id,
        bool deleteStorage,
        string? rawIdempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        VmRecycleBinRow? row = await recycleBinStore.GetRowAsync(id, cancellationToken);
        if (row is null || row.NodeId != identity.Id)
        {
            return AdminServiceResult<OperationResponse>.NotFound();
        }

        if (row.State != "recycled")
        {
            return AdminServiceResult<OperationResponse>.Fail("Only recycled virtual machines can be permanently purged.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        return await submissions.EnqueueAsync(
            "vm.purge",
            identity.Name,
            new PurgeOperationPayload(row.Id, row.VmName, row.VmUuid, deleteStorage),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            row.VmName,
            async token => await ExecutePurgeAsync(row, deleteStorage, token),
            cancellationToken);
    }

    internal async Task<VmRecycleBinPurgeResponse> ExecutePurgeAsync(VmRecycleBinRow row, bool deleteStorage, CancellationToken cancellationToken)
    {
        if (!clusterClientFactory.TryCreate(row.NodeName, row.NodeId, row.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            throw new ResourceException("The original agent identity is unavailable for purge.", StatusCodes.Status409Conflict);
        }

        if (!await recycleBinStore.TryTransitionAsync(row.Id, "recycled", "purging", DateTime.UtcNow, cancellationToken: cancellationToken))
        {
            throw new ResourceException("Recycle bin entry state changed concurrently.", StatusCodes.Status409Conflict);
        }

        try
        {
            PurgeRecycledVirtualMachineReply reply = await client.PurgeRecycledVirtualMachineAsync(
                new PurgeRecycledVirtualMachineRequest
                {
                    Name = row.VmName,
                    ExpectedUuid = row.VmUuid,
                    ExpectedAgentId = row.AgentId,
                    DeleteId = row.Id,
                    CreationId = row.CreationId ?? string.Empty,
                    DeleteStorage = deleteStorage,
                },
                cancellationToken: cancellationToken);

            bool ipReleased = false;
            if (reply.CanRelease && ipamStore is not null && !string.IsNullOrWhiteSpace(row.IntentId) && !string.IsNullOrWhiteSpace(row.CreationId))
            {
                IpamReleaseProof proof = new(row.CreationId, row.VmUuid, row.AgentId, true, true, true);
                await ipamStore.TerminateConfirmedAsync(row.IntentId, proof, cancellationToken);
                ipReleased = true;
            }

            DateTime now = DateTime.UtcNow;
            await recycleBinStore.TryTransitionAsync(row.Id, "purging", "purged", now, purgedAt: now, cancellationToken: CancellationToken.None);
            return new VmRecycleBinPurgeResponse(row.Id, row.VmName, row.VmUuid, reply.StorageRemoved, ipReleased);
        }
        catch
        {
            await recycleBinStore.TryTransitionAsync(row.Id, "purging", "failed", DateTime.UtcNow, cancellationToken: CancellationToken.None);
            throw;
        }
    }

    private static VmRescueStateResponse ToRescueResponse(VirtualMachineRescueStateReply reply)
    {
        return new VmRescueStateResponse(reply.Name, reply.Uuid, reply.Enabled, reply.IsoPath, reply.Rebooted);
    }

    public async Task<AdminServiceResult<OperationResponse>> ConvertToTemplateAsync(
        string node,
        string name,
        Control.Model.Requests.ConvertVmToTemplateRequest? request,
        string? rawIdempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.ExpectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string uuid = parsedUuid.ToString("D");
        return await submissions.EnqueueAsync(
            "vm.template",
            identity.Name,
            new TemplateOperationPayload(name, uuid),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            name,
            async token =>
            {
                VirtualMachineTemplateReply reply = await client.ConvertVirtualMachineToTemplateAsync(
                    new Kvm.Protos.ConvertVmToTemplateRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = identity.AgentId },
                    cancellationToken: token);
                return new VmTemplateResponse(reply.Name, reply.Uuid, reply.IsTemplate, reply.MarkedAt);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> CloneAsync(
        string node,
        string sourceName,
        CloneVmRequest? request,
        string? rawIdempotencyKey,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.SourceExpectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty
            || string.IsNullOrWhiteSpace(request.TargetName) || request.CloudInit is null)
        {
            return AdminServiceResult<OperationResponse>.ValidationError("clone", "sourceExpectedUuid, targetName and cloudInit are required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string sourceUuid = parsedUuid.ToString("D");
        return await submissions.EnqueueAsync(
            "vm.clone",
            identity.Name,
            new CloneOperationPayload(sourceName, sourceUuid, request.TargetName, request.Linked, request.BridgeName, request.MemoryMiB, request.VirtualCpuCount, request.Start),
            rawIdempotencyKey,
            actor,
            traceIdentifier,
            request.TargetName,
            async token =>
            {
                CloneVirtualMachineRequest rpc = new()
                {
                    SourceName = sourceName,
                    SourceExpectedUuid = sourceUuid,
                    ExpectedAgentId = identity.AgentId,
                    TargetName = request.TargetName.Trim(),
                    Linked = request.Linked,
                    BridgeName = request.BridgeName?.Trim() ?? string.Empty,
                    MacAddress = request.MacAddress?.Trim() ?? string.Empty,
                    MemoryMib = request.MemoryMiB,
                    VirtualCpuCount = request.VirtualCpuCount,
                    Start = request.Start,
                    CloudInit = ToCloudInitProto(request.CloudInit),
                };
                VirtualMachineReply reply = await client.CloneVirtualMachineAsync(rpc, cancellationToken: token);
                return ToVmResponse(reply.VirtualMachine, identity.Id);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<VmHardwareOptionsResponse>> GetHardwareOptionsAsync(
        string node,
        string name,
        string? expectedUuid,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(expectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty)
        {
            return AdminServiceResult<VmHardwareOptionsResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VmHardwareOptionsResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            VmHardwareOptionsReply reply = await client.GetVirtualMachineHardwareOptionsAsync(
                new VmHardwareOptionsRequest { Name = name, ExpectedUuid = parsedUuid.ToString("D"), ExpectedAgentId = identity.AgentId },
                deadline: DateTime.UtcNow.AddSeconds(15),
                cancellationToken: cancellationToken);
            return AdminServiceResult<VmHardwareOptionsResponse>.Ok(ToHardwareResponse(reply));
        }
        catch (RpcException exception)
        {
            return LifecycleError<VmHardwareOptionsResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<VmHardwareOptionsResponse>> UpdateHardwareOptionsAsync(
        string node,
        string name,
        Control.Model.Requests.UpdateVmHardwareOptionsRequest? request,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.ExpectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty
            || string.IsNullOrWhiteSpace(request.ExpectedRevision))
        {
            return AdminServiceResult<VmHardwareOptionsResponse>.ValidationError("hardware", "expectedUuid and expectedRevision are required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VmHardwareOptionsResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string uuid = parsedUuid.ToString("D");
        string correlation = OperationAuditMetadata.Correlation(traceIdentifier);
        string target = OperationAuditMetadata.Target(identity.Name, name);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.hardware.update", target, "started", identity.Name, CorrelationId: correlation), cancellationToken);

        Kvm.Protos.UpdateVmHardwareOptionsRequest rpc = new()
        {
            Name = name,
            ExpectedUuid = uuid,
            ExpectedAgentId = identity.AgentId,
            ExpectedRevision = request.ExpectedRevision.Trim(),
            UpdateBootOrder = request.BootOrder is not null,
        };
        if (request.BootOrder is not null)
        {
            rpc.BootOrder.AddRange(request.BootOrder);
        }

        if (request.MachineType is not null)
        {
            rpc.MachineType = request.MachineType;
        }

        if (request.Bios is not null)
        {
            rpc.Bios = request.Bios;
        }

        if (request.CpuMode is not null)
        {
            rpc.CpuMode = request.CpuMode;
        }

        if (request.CpuModel is not null)
        {
            rpc.CpuModel = request.CpuModel;
        }

        try
        {
            VmHardwareOptionsReply reply = await client.UpdateVirtualMachineHardwareOptionsAsync(rpc, deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: cancellationToken);
            await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.hardware.update", target, "succeeded", identity.Name, CorrelationId: correlation), CancellationToken.None);
            return AdminServiceResult<VmHardwareOptionsResponse>.Ok(ToHardwareResponse(reply));
        }
        catch (RpcException exception)
        {
            await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.hardware.update", target, "failed", identity.Name, CorrelationId: correlation), CancellationToken.None);
            return LifecycleError<VmHardwareOptionsResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<VmCloudInitResponse>> UpdateCloudInitAsync(
        string node,
        string name,
        Control.Model.Requests.UpdateVmCloudInitRequest? request,
        AdminActor actor,
        string? traceIdentifier,
        CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.ExpectedUuid, "D", out Guid parsedUuid) || parsedUuid == Guid.Empty || request.CloudInit is null)
        {
            return AdminServiceResult<VmCloudInitResponse>.ValidationError("cloudInit", "expectedUuid and cloudInit are required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VmCloudInitResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string uuid = parsedUuid.ToString("D");
        string correlation = OperationAuditMetadata.Correlation(traceIdentifier);
        string target = OperationAuditMetadata.Target(identity.Name, name);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.cloudinit.update", target, "started", identity.Name, CorrelationId: correlation), cancellationToken);

        try
        {
            VmCloudInitReply reply = await client.UpdateVirtualMachineCloudInitAsync(
                new Kvm.Protos.UpdateVmCloudInitRequest
                {
                    Name = name,
                    ExpectedUuid = uuid,
                    ExpectedAgentId = identity.AgentId,
                    CloudInit = ToCloudInitProto(request.CloudInit),
                },
                deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: cancellationToken);
            await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.cloudinit.update", target, "succeeded", identity.Name, CorrelationId: correlation), CancellationToken.None);
            return AdminServiceResult<VmCloudInitResponse>.Ok(new VmCloudInitResponse(reply.Name, reply.Uuid, reply.UserName, reply.Ipv4Address, reply.NetworkSha256));
        }
        catch (RpcException exception)
        {
            await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.cloudinit.update", target, "failed", identity.Name, CorrelationId: correlation), CancellationToken.None);
            return LifecycleError<VmCloudInitResponse>(exception);
        }
    }

    private static VmHardwareOptionsResponse ToHardwareResponse(VmHardwareOptionsReply reply)
    {
        return new VmHardwareOptionsResponse(
            reply.Name,
            reply.Uuid,
            reply.Revision,
            reply.BootOrder.ToArray(),
            reply.MachineType,
            reply.Bios,
            reply.CpuMode,
            reply.CpuModel,
            reply.IsTemplate,
            reply.ConfigOnly);
    }

    private static CloudInitConfig ToCloudInitProto(CloudInitRequest source)
    {
        CloudInitConfig proto = new()
        {
            UserName = source.UserName,
            Ipv4Address = source.Ipv4Address ?? string.Empty,
            Ipv4Gateway = source.Ipv4Gateway ?? string.Empty,
            SearchDomain = source.SearchDomain ?? string.Empty,
        };
        if (source.SshAuthorizedKeys is not null)
        {
            proto.SshAuthorizedKeys.AddRange(source.SshAuthorizedKeys);
        }

        if (source.DnsServers is not null)
        {
            proto.DnsServers.AddRange(source.DnsServers);
        }

        return proto;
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

    private static AdminServiceResult<T> LifecycleError<T>(RpcException exception)
    {
        return exception.StatusCode switch
        {
            Grpc.Core.StatusCode.NotFound => AdminServiceResult<T>.NotFound(),
            Grpc.Core.StatusCode.InvalidArgument => AdminServiceResult<T>.ValidationError("lifecycle", "Invalid VM lifecycle request."),
            Grpc.Core.StatusCode.FailedPrecondition => AdminServiceResult<T>.Fail("VM lifecycle precondition was not met.", ResponseCode.Conflict, StatusCodes.Status409Conflict),
            Grpc.Core.StatusCode.Unavailable => AdminServiceResult<T>.Fail("VM lifecycle service is unavailable on this node.", ResponseCode.ServiceUnavailable, StatusCodes.Status503ServiceUnavailable),
            _ => AdminServiceResult<T>.ClusterError(exception),
        };
    }

    private sealed record CredentialsAuditPayload(string UserName, bool PasswordTargeted, int SshKeyCount);

    private sealed record RescueOperationPayload(string Name, string ExpectedUuid, bool Enable, bool Reboot);

    private sealed record ReinstallOperationPayload(string Name, string ExpectedUuid, string ImageVersionId, string ImageSha256, string BaseImage, bool Force, bool Start, bool ResetNvram);

    private sealed record RecycleOperationPayload(string Name, string ExpectedUuid, bool Force, int RetentionDays);

    private sealed record RestoreOperationPayload(string Id, string Name, string ExpectedUuid, bool Start);

    private sealed record PurgeOperationPayload(string Id, string Name, string ExpectedUuid, bool DeleteStorage);

    private sealed record TemplateOperationPayload(string Name, string ExpectedUuid);

    private sealed record CloneOperationPayload(string SourceName, string SourceExpectedUuid, string TargetName, bool Linked, string BridgeName, ulong MemoryMiB, uint VirtualCpuCount, bool Start);
}
