using Control.Images;
using Control.Interface;
using Control.Ipam;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CreateRequest = Control.Model.Requests.CreateVirtualMachineRequest;
using RpcCreateRequest = Kvm.Protos.CreateVirtualMachineRequest;
using Stage = Control.Model.OperationStage;

namespace Control.Services;

// SQL intents own the identities. Channel/Redis operations only schedule and display them.
public sealed class VmCreationCoordinator(
    IpamStore ipam,
    ImageArtifactStore images,
    ResourceStore resources,
    AccessStore access,
    IClusterClientFactory clients,
    AuditWriter audit,
    ILogger<VmCreationCoordinator> logger)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan _evidenceTimeout = TimeSpan.FromMinutes(2);

    public async Task<IpamCreationIntent> PrepareAsync(string node, CreateRequest request, string key, AdminActor actor, string? correlation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        string idempotency = key.Trim();
        if (idempotency.Length is < 1 or > 128)
        {
            throw Invalid("A bounded Idempotency-Key is required.");
        }

        AdminActor current = await RequireActorAsync(actor.Id, cancellationToken);
        if (!current.Can("vm.create", node))
        {
            throw Forbidden();
        }

        NodeResource identity = await resources.GetNodeIdentityAsync(node, cancellationToken);
        RequireNode(identity);
        ImageCreationSource source = await images.ResolveForCreationAsync(request.ImageVersionId, request.BaseImage, identity.Id, current, cancellationToken);
        if (source.Architecture != "x86_64")
        {
            throw Invalid("Virtual machine creation currently supports only x86_64 image versions.");
        }

        if (source.AgentId != identity.AgentId || source.NodeId != identity.Id)
        {
            throw Conflict("The image replica and confirmed node identity do not match.");
        }

        bool poolMode = !string.IsNullOrWhiteSpace(request.IpPoolId);
        string address = request.CloudInit.Ipv4Address?.Trim() ?? string.Empty;
        bool staticAddress = address.Length > 0 && !address.Equals("dhcp", StringComparison.OrdinalIgnoreCase);
        if (poolMode && (request.AllowUnmanagedStaticAddress || staticAddress || !string.IsNullOrWhiteSpace(request.CloudInit.Ipv4Gateway)
            || request.CloudInit.DnsServers is { Count: > 0 } || !string.IsNullOrWhiteSpace(request.CloudInit.SearchDomain)))
        {
            throw Invalid("Pool allocation cannot be combined with unmanaged-static opt-in, client-supplied static address, gateway, DNS or search domains.");
        }

        if (staticAddress && !request.AllowUnmanagedStaticAddress)
        {
            throw Invalid("Unmanaged static networking requires explicit AllowUnmanagedStaticAddress=true and builtin administrator authorization.");
        }

        if (request.AllowUnmanagedStaticAddress && !current.IsSuperAdministrator)
        {
            throw Forbidden();
        }

        if (poolMode && !current.CanIpPool("ipam.allocate", request.IpPoolId!, identity.Name))
        {
            throw Forbidden();
        }

        // The fingerprint excludes generated identities, but binds the immutable image selection.
        CreateRequest canonical = request with
        {
            ImageVersionId = source.VersionId,
            BaseImage = source.FileName,
            IpPoolId = poolMode ? request.IpPoolId!.ToLowerInvariant() : null,
            MacAddress = request.MacAddress?.ToLowerInvariant() ?? string.Empty,
            CloudInit = request.CloudInit with { Ipv4Address = staticAddress ? address : "dhcp" },
        };
        string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new CreationFingerprintPayload(canonical, source.Sha256), _json)))).ToLowerInvariant();
        string mac = string.IsNullOrWhiteSpace(canonical.MacAddress) ? GeneratedMac(current.Id, identity.Id, idempotency, fingerprint) : canonical.MacAddress;
        CreateRequest finalRequest = canonical with { MacAddress = mac };
        IpamCreateReservation reservation = new(
            identity.Id,
            identity.Name,
            identity.AgentId!,
            finalRequest.Name,
            source.VersionId,
            source.Sha256,
            mac,
            fingerprint,
            idempotency,
            JsonSerializer.Serialize(finalRequest, _json),
            finalRequest.IpPoolId,
            finalRequest.BridgeName)
        {
            UnmanagedAddress = !poolMode && staticAddress ? address : null,
        };
        return await ipam.ReserveCreationAsync(reservation, current, SafeCorrelation(correlation), cancellationToken);
    }

    public async Task<VirtualMachineResponse> ExecuteAsync(string intentId, CancellationToken cancellationToken = default)
    {
        IpamCreationIntent intent = await RequireIntentAsync(intentId, cancellationToken);
        if (intent.State != "reserved")
        {
            // A previous dispatch, even a failed/unknown one, is never automatically replayed.
            throw Conflict("This creation already left its initial reservation. Query or reconcile its durable evidence; do not execute it again.");
        }

        AdminActor actor = await RequireActorAsync(intent.ActorId, cancellationToken);
        RequireCreate(actor, intent);
        IpamCreationEnvelope envelope = await ipam.ReadCreationEnvelopeAsync(intent, cancellationToken);
        CreateRequest request = ReadRequest(envelope);
        NodeResource node = await RequireNodeAsync(intent, cancellationToken);
        ImageCreationSource source = await images.ResolveForCreationAsync(intent.ImageVersionId, request.BaseImage, node.Id, actor, cancellationToken);
        if (source.Architecture != "x86_64")
        {
            throw Conflict("The reserved image architecture is unsupported; virtual machine creation currently requires x86_64.");
        }

        if (source.Sha256 != intent.ImageHash || source.AgentId != intent.AgentId || source.NodeId != intent.NodeId || source.FileName != request.BaseImage)
        {
            throw Conflict("The immutable image source changed before dispatch.");
        }

        await OperationProgress.BeginAsync(intent.Id, Stage.AgentCheck);
        ClusterAgent.ClusterAgentClient client = Client(intent);
        await RequireCapabilitiesAsync(client, intent.AgentId, cancellationToken);
        await OperationProgress.BeginAsync(intent.Id, Stage.Dispatch);
        await AuditStartAsync(actor, "provisioning.create", intent, intent.CreationId, cancellationToken);
        if (!await ipam.MarkDispatchedAsync(intent.Id, cancellationToken))
        {
            throw Conflict("Another worker already dispatched or terminated this creation; it will not be replayed.");
        }

        try
        {
            await OperationProgress.BeginAsync(intent.Id, Stage.CreateRequest);
            await client.CreateVirtualMachineAsync(BuildRequest(intent, envelope, request), cancellationToken: cancellationToken);
            await OperationProgress.BeginAsync(intent.Id, Stage.ReadEvidence);
            ProvisioningEvidenceReply evidence = await client.GetProvisioningEvidenceAsync(ReceiptRequest(intent), cancellationToken: cancellationToken);
            await OperationProgress.BeginAsync(intent.Id, Stage.VerifyAndBind);
            VirtualMachineResponse result = await ApplyCreatedEvidenceAsync(intent, evidence, cancellationToken);
            await AuditCompletionAsync(actor, "provisioning.create", intent, "succeeded", cancellationToken);
            return result;
        }
        catch
        {
            await QuarantineBestEffortAsync(intent);
            throw;
        }
    }

    public async Task<IpamCreationIntent> ReconcileAsync(string intentId, AdminActor actor, CancellationToken cancellationToken = default)
    {
        IpamCreationIntent intent = await RequireIntentAsync(intentId, cancellationToken);
        AdminActor current = await RequireActorAsync(actor.Id, cancellationToken);
        RequireRead(current, intent);
        if (intent.State == "released")
        {
            return intent;
        }

        if (intent.State == "reserved")
        {
            // Observation must not fence an undispatched reservation or authorize replay.
            // Re-read without writing so a stale reservation cannot regress a concurrent dispatch.
            return await RequireIntentAsync(intent.Id, cancellationToken);
        }

        ClusterAgent.ClusterAgentClient client = Client(intent);
        try
        {
            ProvisioningEvidenceReply evidence = await client.GetProvisioningEvidenceAsync(ReceiptRequest(intent), cancellationToken: cancellationToken);
            RequireReceipt(intent, evidence.Receipt);
            if (IsReleasedReceipt(evidence.Receipt))
            {
                RequireRelease(current, intent);
                await ApplyReleaseAsync(intent, evidence.Receipt, cancellationToken);
            }
            else if (evidence.Receipt.State.Equals("Created", StringComparison.OrdinalIgnoreCase))
            {
                await ApplyCreatedEvidenceAsync(intent, evidence, cancellationToken);
            }
            else
            {
                await ipam.QuarantineAsync(intent.Id, cancellationToken);
            }
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.NotFound)
        {
            // A missing receipt cannot fence a late create RPC or prove domain/storage absence.
            await ipam.QuarantineAsync(intent.Id, cancellationToken);
        }
        catch
        {
            await QuarantineBestEffortAsync(intent);
            throw;
        }

        return await RequireIntentAsync(intent.Id, cancellationToken);
    }

    public async Task<IpamCreationIntent> TerminateAsync(string intentId, AdminActor actor, CancellationToken cancellationToken = default)
    {
        IpamCreationIntent intent = await RequireIntentAsync(intentId, cancellationToken);
        AdminActor current = await RequireActorAsync(actor.Id, cancellationToken);
        RequireTerminate(current, intent);
        if (intent.State == "released")
        {
            return intent;
        }

        await AuditStartAsync(current, "provisioning.terminate", intent, intent.CreationId, cancellationToken);

        // This transition fences an undispatched SQL reservation before asking the agent to fence RPCs.
        await ipam.QuarantineAsync(intent.Id, cancellationToken);
        try
        {
            ProvisioningReceiptReply receipt = await Client(intent).TerminateCreationAsync(
                new TerminateCreationRequest
                {
                    CreationId = intent.CreationId,
                    ExpectedAgentId = intent.AgentId,
                    Name = intent.Name,
                    ExpectedUuid = intent.PlannedUuid,
                    RequestFingerprint = intent.RequestFingerprint,
                },
                cancellationToken: cancellationToken);
            RequireReceipt(intent, receipt);
            if (IsReleasedReceipt(receipt))
            {
                await ApplyReleaseAsync(intent, receipt, cancellationToken);
            }

            await AuditCompletionAsync(current, "provisioning.terminate", intent, receipt.CanRelease ? "succeeded" : "quarantined", cancellationToken);
        }
        catch
        {
            await QuarantineBestEffortAsync(intent);
            throw;
        }

        return await RequireIntentAsync(intent.Id, cancellationToken);
    }

    public async Task ValidateDeleteAsync(IpamCreationIntent intent, string name, string expectedUuid, AdminActor actor, CancellationToken cancellationToken = default)
    {
        await ValidateDeleteCoreAsync(intent, name, expectedUuid, actor, cancellationToken);
    }

    public async Task<IpamCreationIntent> DeleteAsync(IpamCreationIntent intent, string name, string expectedUuid, bool force, bool deleteStorage, AdminActor actor, string deleteId, CancellationToken cancellationToken = default)
    {
        ValidatedDeleteContext validated = await ValidateDeleteCoreAsync(intent, name, expectedUuid, actor, cancellationToken);
        IpamCreationIntent durable = validated.Intent;
        AdminActor current = validated.Actor;
        if (!Guid.TryParseExact(deleteId, "N", out Guid deletion) || deletion == Guid.Empty)
        {
            throw Invalid("A server-generated durable deletion ID is required.");
        }

        if (durable.State == "released")
        {
            return durable;
        }

        await RequireNodeAsync(durable, cancellationToken);
        ClusterAgent.ClusterAgentClient client = Client(durable);
        await RequireCapabilitiesAsync(client, durable.AgentId, cancellationToken);
        await AuditStartAsync(current, "provisioning.delete", durable, deleteId, cancellationToken);
        await ipam.QuarantineAsync(durable.Id, cancellationToken);
        try
        {
            ProvisioningReceiptReply receipt = await client.DeleteVirtualMachineWithReceiptAsync(
                new Kvm.Protos.DeleteVirtualMachineRequest
                {
                    Name = name,
                    ExpectedUuid = expectedUuid,
                    CreationId = durable.CreationId,
                    ExpectedAgentId = durable.AgentId,
                    DeleteId = deleteId,
                    Force = force,
                    DeleteStorage = deleteStorage,
                },
                cancellationToken: cancellationToken);
            RequireReceipt(durable, receipt);
            if (receipt.DeleteId != deleteId)
            {
                throw Conflict("The durable delete receipt belongs to a different attempt.");
            }

            if (!receipt.State.Equals("Deleted", StringComparison.OrdinalIgnoreCase))
            {
                await AuditCompletionAsync(current, "provisioning.delete", durable, "quarantined", cancellationToken);
                throw Conflict("Deletion is not proven by the durable receipt. The creation remains quarantined; reconcile it instead of reporting success or replaying the deletion.");
            }

            if (IsReleasedReceipt(receipt))
            {
                await ApplyReleaseAsync(durable, receipt, cancellationToken);
            }

            // Deleted proves domain removal; retained storage still prevents releasing the binding.
            await AuditCompletionAsync(current, "provisioning.delete", durable, "succeeded", cancellationToken);
        }
        catch
        {
            await QuarantineBestEffortAsync(durable);
            throw;
        }

        return await RequireIntentAsync(durable.Id, cancellationToken);
    }

    private async Task<ValidatedDeleteContext> ValidateDeleteCoreAsync(IpamCreationIntent intent, string name, string expectedUuid, AdminActor actor, CancellationToken cancellationToken)
    {
        IpamCreationIntent durable = await RequireIntentAsync(intent.Id, cancellationToken);
        if (intent.CreationId != durable.CreationId || intent.NodeId != durable.NodeId || intent.AgentId != durable.AgentId
            || !intent.NodeName.Equals(durable.NodeName, StringComparison.OrdinalIgnoreCase)
            || name != durable.Name || expectedUuid != durable.PlannedUuid)
        {
            throw Conflict("Deletion must identify the exact durable creation, node, agent and planned virtual machine UUID.");
        }

        AdminActor current = await RequireActorAsync(actor.Id, cancellationToken);
        if (!current.Can("vm.delete", durable.NodeName) || !current.CanImage("images.use", durable.ImageVersionId, durable.NodeName)
            || (!current.IsSuperAdministrator && current.Id != durable.ActorId))
        {
            throw Forbidden();
        }

        RequireRelease(current, durable);
        await RequireNodeAsync(durable, cancellationToken);
        return new ValidatedDeleteContext(durable, current);
    }

    private async Task<VirtualMachineResponse> ApplyCreatedEvidenceAsync(IpamCreationIntent intent, ProvisioningEvidenceReply evidence, CancellationToken cancellationToken)
    {
        RequireReceipt(intent, evidence.Receipt);
        VirtualMachine? vm = evidence.VirtualMachine;
        if (!evidence.Receipt.State.Equals("Created", StringComparison.OrdinalIgnoreCase) || evidence.Receipt.CanRelease || evidence.Receipt.Attempt != 1
            || vm is null || vm.Name != intent.Name || vm.Uuid != intent.PlannedUuid || vm.ConfigOnly
            || !evidence.ManagedDomainVerified || !evidence.CreationMarkerVerified || evidence.Mac != intent.Mac
            || (intent.Network is not null && (evidence.Bridge != intent.Network.Bridge || evidence.Address != intent.Network.Address)))
        {
            throw Conflict("The agent evidence does not verify the exact managed domain, creation marker, image identity and reserved NIC.");
        }

        CreateRequest request = ReadRequest(await ipam.ReadCreationEnvelopeAsync(intent, cancellationToken));
        string expectedBridge = intent.Network?.Bridge ?? request.BridgeName;
        if (evidence.Bridge != expectedBridge || (intent.UnmanagedAddress is not null && evidence.Address != intent.UnmanagedAddress)
            || (intent.Network is null && intent.UnmanagedAddress is null && !string.IsNullOrEmpty(evidence.Address) && !evidence.Address.Equals("dhcp", StringComparison.OrdinalIgnoreCase)))
        {
            throw Conflict("The actual attached NIC bridge or Cloud-init address does not match the protected creation request.");
        }

        IpamCreationProof proof = new(intent.CreationId, intent.PlannedUuid, intent.AgentId, evidence.Mac, intent.ImageHash, intent.Network is null ? null : evidence.Address, evidence.ManagedDomainVerified, evidence.CreationMarkerVerified, evidence.Bridge);
        await ipam.BindAsync(intent.Id, proof, cancellationToken);
        return ToResponse(vm, intent.NodeId);
    }

    private async Task ApplyReleaseAsync(IpamCreationIntent intent, ProvisioningReceiptReply receipt, CancellationToken cancellationToken)
    {
        RequireReceipt(intent, receipt);
        if (!IsReleasedReceipt(receipt))
        {
            throw Conflict("Only the fixed agent's terminal cleanup receipt can release this creation.");
        }

        // CanRelease is the agent's durable conjunction: fenced generation, raw domain absence and exact storage cleanup.
        IpamReleaseProof proof = new(intent.CreationId, intent.PlannedUuid, intent.AgentId, true, true, true);
        await ipam.TerminateConfirmedAsync(intent.Id, proof, cancellationToken);
    }

    private static RpcCreateRequest BuildRequest(IpamCreationIntent intent, IpamCreationEnvelope envelope, CreateRequest request)
    {
        IpamNetworkSnapshot? network = envelope.Network;
        RpcCreateRequest rpc = new()
        {
            Name = intent.Name,
            MemoryMib = request.MemoryMiB,
            VirtualCpuCount = request.VirtualCpuCount,
            BaseImage = request.BaseImage,
            BridgeName = network?.Bridge ?? request.BridgeName,
            MacAddress = envelope.Mac,
            Start = request.Start,
            CreationId = envelope.CreationId,
            PlannedUuid = envelope.PlannedUuid,
            ExpectedAgentId = envelope.AgentId,
            RequestFingerprint = intent.RequestFingerprint,
            ImageVersionId = envelope.ImageVersionId,
            ImageSha256 = envelope.ImageHash,
            IpBindingId = intent.BindingId ?? string.Empty,
            Attempt = 1,
            CloudInit = new CloudInitConfig
            {
                UserName = request.CloudInit.UserName,
                Ipv4Address = network is null ? request.CloudInit.Ipv4Address : $"{network.Address}/{network.PrefixLength}",
                Ipv4Gateway = network?.Gateway ?? request.CloudInit.Ipv4Gateway ?? string.Empty,
                SearchDomain = network is null ? request.CloudInit.SearchDomain ?? string.Empty : string.Join(' ', network.SearchDomains),
            },
        };
        rpc.CloudInit.SshAuthorizedKeys.AddRange(request.CloudInit.SshAuthorizedKeys);
        rpc.CloudInit.DnsServers.AddRange(network?.DnsServers ?? request.CloudInit.DnsServers ?? []);
        return rpc;
    }

    private static CreateRequest ReadRequest(IpamCreationEnvelope envelope)
    {
        CreateRequest request = JsonSerializer.Deserialize<CreateRequest>(envelope.FinalRequestJson, _json) ?? throw Conflict("The protected creation request is unavailable.");
        ValidateRequest(request);
        if (request.ImageVersionId != envelope.ImageVersionId || request.MacAddress != envelope.Mac
            || (envelope.UnmanagedAddress is not null && !request.AllowUnmanagedStaticAddress)
            || (envelope.Network is not null && request.AllowUnmanagedStaticAddress))
        {
            throw Conflict("The protected host request and creation identity differ.");
        }

        return request;
    }

    private static void ValidateRequest(CreateRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.MemoryMiB < 512 || request.VirtualCpuCount == 0
            || request.CloudInit is null || request.CloudInit.SshAuthorizedKeys is null || string.IsNullOrWhiteSpace(request.CloudInit.UserName)
            || string.IsNullOrWhiteSpace(request.BridgeName))
        {
            throw Invalid("A valid name, memory, CPU, bridge and Cloud-init configuration are required.");
        }
    }

    private async Task<IpamCreationIntent> RequireIntentAsync(string id, CancellationToken cancellationToken)
    {
        return await ipam.GetIntentAsync(id, cancellationToken) ?? throw new ResourceException("Creation intent not found.", StatusCodes.Status404NotFound);
    }

    private async Task<AdminActor> RequireActorAsync(string id, CancellationToken cancellationToken)
    {
        return await access.GetActorAsync(id, cancellationToken) ?? throw Forbidden();
    }

    private async Task<NodeResource> RequireNodeAsync(IpamCreationIntent intent, CancellationToken cancellationToken)
    {
        NodeResource node = await resources.GetNodeIdentityAsync(intent.NodeName, cancellationToken);
        RequireNode(node);
        if (node.Id != intent.NodeId || node.AgentId != intent.AgentId)
        {
            throw Conflict("The node directory or confirmed agent identity changed; keep this creation quarantined.");
        }

        return node;
    }

    private static void RequireNode(NodeResource node)
    {
        if (!node.Enabled || node.Maintenance || string.IsNullOrWhiteSpace(node.AgentId))
        {
            throw Conflict("The node must be enabled, outside maintenance and explicitly bound to a capable agent.");
        }
    }

    private ClusterAgent.ClusterAgentClient Client(IpamCreationIntent intent)
    {
        if (!clients.TryCreate(intent.NodeName, intent.NodeId, intent.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            throw Conflict("The original node and agent binding is unavailable; no fallback endpoint is allowed.");
        }

        return client;
    }

    private static async Task RequireCapabilitiesAsync(ClusterAgent.ClusterAgentClient client, string agentId, CancellationToken cancellationToken)
    {
        AgentCapabilitiesReply capabilities = await client.GetAgentCapabilitiesAsync(new Google.Protobuf.WellKnownTypes.Empty(), cancellationToken: cancellationToken);
        if (capabilities.AgentId != agentId || capabilities.ProtocolVersion < 1 || !capabilities.ProvisioningReceipts || !capabilities.ExpectedUuidDelete)
        {
            throw Conflict("The confirmed agent does not support the required durable creation and UUID deletion protocol.");
        }
    }

    private static ProvisioningReceiptRequest ReceiptRequest(IpamCreationIntent intent)
    {
        return new ProvisioningReceiptRequest { CreationId = intent.CreationId, ExpectedAgentId = intent.AgentId };
    }

    private static void RequireReceipt(IpamCreationIntent intent, ProvisioningReceiptReply? receipt)
    {
        if (receipt is null || receipt.CreationId != intent.CreationId || receipt.Uuid != intent.PlannedUuid || receipt.Name != intent.Name
            || receipt.RequestFingerprint != intent.RequestFingerprint || receipt.AgentId != intent.AgentId || receipt.Attempt > 1)
        {
            throw Conflict("The receipt does not match this exact creation, UUID, fingerprint and fixed agent.");
        }
    }

    private static bool IsReleasedReceipt(ProvisioningReceiptReply receipt)
    {
        return receipt.CanRelease && (receipt.State.Equals("Terminated", StringComparison.OrdinalIgnoreCase) || receipt.State.Equals("Deleted", StringComparison.OrdinalIgnoreCase));
    }

    private static void RequireCreate(AdminActor actor, IpamCreationIntent intent)
    {
        if (!actor.Can("vm.create", intent.NodeName) || !actor.CanImage("images.use", intent.ImageVersionId, intent.NodeName)
            || (intent.Network is not null && !actor.CanIpPool("ipam.allocate", intent.Network.PoolId, intent.NodeName)))
        {
            throw Forbidden();
        }
    }

    private static void RequireRead(AdminActor actor, IpamCreationIntent intent)
    {
        if (!actor.Can("vm.read", intent.NodeName) || !actor.CanImage("images.read", intent.ImageVersionId, intent.NodeName)
            || (!actor.IsSuperAdministrator && actor.Id != intent.ActorId)
            || (intent.UnmanagedAddress is not null && !actor.IsSuperAdministrator)
            || (intent.Network is not null && !actor.CanIpPool("ipam.read", intent.Network.PoolId, intent.NodeName)))
        {
            throw Forbidden();
        }
    }

    private static void RequireRelease(AdminActor actor, IpamCreationIntent intent)
    {
        if ((!actor.IsSuperAdministrator && actor.Id != intent.ActorId) || (intent.UnmanagedAddress is not null && !actor.IsSuperAdministrator)
            || (intent.Network is not null && !actor.CanIpPool("ipam.release", intent.Network.PoolId, intent.NodeName)))
        {
            throw Forbidden();
        }
    }

    private static void RequireTerminate(AdminActor actor, IpamCreationIntent intent)
    {
        if (!actor.Can("vm.create", intent.NodeName) || !actor.CanImage("images.use", intent.ImageVersionId, intent.NodeName)
            || (!actor.IsSuperAdministrator && actor.Id != intent.ActorId))
        {
            throw Forbidden();
        }

        RequireRelease(actor, intent);
    }

    private Task AuditStartAsync(AdminActor actor, string action, IpamCreationIntent intent, string attemptId, CancellationToken cancellationToken)
    {
        string changes = JsonSerializer.Serialize(
            new CreationStartAuditPayload(intent.Id, intent.CreationId, intent.PlannedUuid, intent.ImageVersionId, intent.ImageHash, intent.BindingId, attemptId),
            _json);
        return audit.WriteAsync(new AuditEntry(actor.Id, actor.UserName, action, intent.Name, "started", intent.NodeName, intent.OperationId, intent.CorrelationId, changes), cancellationToken);
    }

    private sealed record CreationFingerprintPayload(CreateRequest Request, string Sha256);

    private sealed record ValidatedDeleteContext(IpamCreationIntent Intent, AdminActor Actor);

    private sealed record CreationStartAuditPayload(
        string IntentId,
        string CreationId,
        string PlannedUuid,
        string ImageVersionId,
        string ImageHash,
        string? BindingId,
        string AttemptId);

    private async Task AuditCompletionAsync(AdminActor actor, string action, IpamCreationIntent intent, string outcome, CancellationToken cancellationToken)
    {
        try
        {
            await audit.WriteAsync(new AuditEntry(actor.Id, actor.UserName, action, intent.Name, outcome, intent.NodeName, intent.OperationId, intent.CorrelationId), cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unable to persist terminal audit for creation {IntentId}; durable lifecycle state remains authoritative.", intent.Id);
        }
    }

    private async Task QuarantineBestEffortAsync(IpamCreationIntent intent)
    {
        try
        {
            using CancellationTokenSource timeout = new(_evidenceTimeout);
            await ipam.QuarantineAsync(intent.Id, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unable to persist quarantine for creation {IntentId}; no release or replay is authorized.", intent.Id);
        }
    }

    private static string GeneratedMac(string actorId, string nodeId, string key, string fingerprint)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{actorId}\n{nodeId}\n{key}\n{fingerprint}"));
        bytes[0] = (byte)((bytes[0] | 2) & 254);
        return string.Join(':', bytes.Take(6).Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static string SafeCorrelation(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? Guid.NewGuid().ToString("N") : value.Length > 128 ? value[..128] : value;
    }

    private static VirtualMachineResponse ToResponse(VirtualMachine vm, string nodeId)
    {
        Control.Model.Response.VirtualMachineState state = vm.State switch
        {
            Kvm.Protos.VirtualMachineState.Running => Control.Model.Response.VirtualMachineState.Running,
            Kvm.Protos.VirtualMachineState.Blocked => Control.Model.Response.VirtualMachineState.Blocked,
            Kvm.Protos.VirtualMachineState.Paused => Control.Model.Response.VirtualMachineState.Paused,
            Kvm.Protos.VirtualMachineState.Shutdown => Control.Model.Response.VirtualMachineState.Shutdown,
            Kvm.Protos.VirtualMachineState.Shutoff => Control.Model.Response.VirtualMachineState.Shutoff,
            Kvm.Protos.VirtualMachineState.Crashed => Control.Model.Response.VirtualMachineState.Crashed,
            Kvm.Protos.VirtualMachineState.Pmsuspended => Control.Model.Response.VirtualMachineState.PowerManagementSuspended,
            _ => Control.Model.Response.VirtualMachineState.Unspecified,
        };
        return new VirtualMachineResponse(vm.Name, vm.Uuid, vm.Id, state, vm.MemoryMib, vm.VirtualCpuCount, vm.Persistent, vm.ConfigOnly, vm.FullAdopted) { NodeId = nodeId };
    }

    private static ResourceException Invalid(string message)
    {
        return new ResourceException(message, StatusCodes.Status400BadRequest);
    }

    private static ResourceException Conflict(string message)
    {
        return new ResourceException(message, StatusCodes.Status409Conflict);
    }

    private static ResourceException Forbidden()
    {
        return new ResourceException("Permission denied.", StatusCodes.Status403Forbidden);
    }
}
