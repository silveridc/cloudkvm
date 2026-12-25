using Control.Data.Entity;
using Control.Interface;
using Control.Model.Requests;
using Control.Model.Response;
using Control.Resources;
using Control.Security;
using Grpc.Core;
using Kvm.Protos;
using System.Net;
using System.Text.RegularExpressions;

namespace Control.Services;

public sealed class AdvancedFeatureService(
    IClusterClientFactory clusterClientFactory,
    ResourceStore resourceStore,
    OperationSubmissionService submissions,
    AdvancedFeatureStore store,
    AuditWriter auditWriter)
{
    private static readonly Regex _pciPattern = new("^[0-9a-fA-F]{4}:[0-9a-fA-F]{2}:[0-9a-fA-F]{2}\\.[0-7]$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex _hex4Pattern = new("^[0-9a-fA-F]{4}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<AdminServiceResult<IReadOnlyList<VmFirewallRuleResponse>>> ListFirewallRulesAsync(string node, string name, string? expectedUuid, CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<IReadOnlyList<VmFirewallRuleResponse>>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        return AdminServiceResult<IReadOnlyList<VmFirewallRuleResponse>>.Ok(await store.ListFirewallRulesAsync(identity.Id, uuid, cancellationToken));
    }

    public async Task<AdminServiceResult<VmFirewallRuleResponse>> AddFirewallRuleAsync(string node, string name, CreateVmFirewallRuleRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid))
        {
            return AdminServiceResult<VmFirewallRuleResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        string direction = request.Direction.Trim().ToLowerInvariant();
        string protocol = request.Protocol.Trim().ToLowerInvariant();
        string action = request.Action.Trim().ToLowerInvariant();
        if (direction is not ("in" or "out") || protocol is not ("tcp" or "udp" or "icmp" or "any") || action is not ("accept" or "drop") || request.Priority is < 1 or > 10000)
        {
            return AdminServiceResult<VmFirewallRuleResponse>.ValidationError("firewall", "Invalid firewall rule parameters.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        VmFirewallRuleRow row = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            NodeId = identity.Id,
            VmUuid = uuid,
            VmName = name,
            Direction = direction,
            Protocol = protocol,
            PortRange = (request.PortRange ?? string.Empty).Trim(),
            Cidr = (request.Cidr ?? string.Empty).Trim(),
            Action = action,
            Priority = request.Priority,
            Enabled = request.Enabled,
            Notes = (request.Notes ?? string.Empty).Trim(),
            UpdatedAt = DateTime.UtcNow,
        };
        VmFirewallRuleResponse created = await store.AddFirewallRuleAsync(row, cancellationToken);
        await SyncFirewallBestEffortAsync(identity, name, uuid, cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.firewall.create", OperationAuditMetadata.Target(identity.Name, name), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<VmFirewallRuleResponse>.Ok(created);
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteFirewallRuleAsync(string node, string name, string ruleId, string? expectedUuid, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<DeletedResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        bool deleted = await store.DeleteFirewallRuleAsync(identity.Id, uuid, ruleId, cancellationToken);
        if (!deleted)
        {
            return AdminServiceResult<DeletedResponse>.NotFound();
        }

        await SyncFirewallBestEffortAsync(identity, name, uuid, cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.firewall.delete", OperationAuditMetadata.Target(identity.Name, name), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<IReadOnlyList<FloatingIpResponse>>> ListFloatingIpsAsync(string node, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        return AdminServiceResult<IReadOnlyList<FloatingIpResponse>>.Ok(await store.ListFloatingIpsAsync(identity.Id, cancellationToken));
    }

    public async Task<AdminServiceResult<FloatingIpResponse>> CreateFloatingIpAsync(string node, CreateFloatingIpRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || !IPAddress.TryParse(request.Address.Trim(), out IPAddress? parsed))
        {
            return AdminServiceResult<FloatingIpResponse>.ValidationError("address", "A valid IPv4 or IPv6 address is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        FloatingIpRow row = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            NodeId = identity.Id,
            Address = parsed.ToString(),
            State = "available",
            Notes = (request.Notes ?? string.Empty).Trim(),
            UpdatedAt = DateTime.UtcNow,
        };
        FloatingIpResponse created = await store.AddFloatingIpAsync(row, cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "floatingip.create", OperationAuditMetadata.Target(identity.Name, row.Address), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<FloatingIpResponse>.Ok(created);
    }

    public async Task<AdminServiceResult<FloatingIpResponse>> BindFloatingIpAsync(string node, string id, BindFloatingIpRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.VmUuid, out string uuid) || string.IsNullOrWhiteSpace(request.VmName))
        {
            return AdminServiceResult<FloatingIpResponse>.ValidationError("vmUuid", "A valid vmUuid and vmName are required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        FloatingIpResponse? updated = await store.BindFloatingIpAsync(identity.Id, id, uuid, request.VmName.Trim(), DateTime.UtcNow, cancellationToken);
        if (updated is null)
        {
            return AdminServiceResult<FloatingIpResponse>.NotFound();
        }

        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "floatingip.bind", OperationAuditMetadata.Target(identity.Name, updated.Address), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<FloatingIpResponse>.Ok(updated);
    }

    public async Task<AdminServiceResult<FloatingIpResponse>> UnbindFloatingIpAsync(string node, string id, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        FloatingIpResponse? updated = await store.UnbindFloatingIpAsync(identity.Id, id, DateTime.UtcNow, cancellationToken);
        if (updated is null)
        {
            return AdminServiceResult<FloatingIpResponse>.NotFound();
        }

        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "floatingip.unbind", OperationAuditMetadata.Target(identity.Name, updated.Address), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<FloatingIpResponse>.Ok(updated);
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteFloatingIpAsync(string node, string id, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        bool deleted = await store.DeleteFloatingIpAsync(identity.Id, id, cancellationToken);
        if (!deleted)
        {
            return AdminServiceResult<DeletedResponse>.Fail("Floating IP not found or still bound.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "floatingip.delete", OperationAuditMetadata.Target(identity.Name, id), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<IReadOnlyList<BandwidthTemplateResponse>>> ListBandwidthTemplatesAsync(string node, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        return AdminServiceResult<IReadOnlyList<BandwidthTemplateResponse>>.Ok(await store.ListBandwidthTemplatesAsync(identity.Id, cancellationToken));
    }

    public async Task<AdminServiceResult<BandwidthTemplateResponse>> CreateBandwidthTemplateAsync(string node, CreateBandwidthTemplateRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 64)
        {
            return AdminServiceResult<BandwidthTemplateResponse>.ValidationError("name", "Template name is required (max 64 chars).");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        BandwidthTemplateRow row = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            NodeId = identity.Id,
            Name = request.Name.Trim(),
            InboundMbps = request.InboundMbps,
            OutboundMbps = request.OutboundMbps,
            TotalBytesPerSecond = request.TotalBytesPerSecond,
            TotalIops = request.TotalIops,
            UpdatedAt = DateTime.UtcNow,
        };
        BandwidthTemplateResponse created = await store.AddBandwidthTemplateAsync(row, cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "bandwidth.template.create", OperationAuditMetadata.Target(identity.Name, row.Name), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<BandwidthTemplateResponse>.Ok(created);
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteBandwidthTemplateAsync(string node, string id, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (!await store.DeleteBandwidthTemplateAsync(identity.Id, id, cancellationToken))
        {
            return AdminServiceResult<DeletedResponse>.NotFound();
        }

        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "bandwidth.template.delete", OperationAuditMetadata.Target(identity.Name, id), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<MigrationPreflightResponse>> PreflightMigrationAsync(string node, string name, string? expectedUuid, string? targetUri, bool live, CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<MigrationPreflightResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<MigrationPreflightResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            MigrationPreflightReply reply = await client.PreflightVirtualMachineMigrationAsync(
                new MigrationPreflightRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = identity.AgentId, TargetUri = (targetUri ?? string.Empty).Trim(), Live = live },
                deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: cancellationToken);
            return AdminServiceResult<MigrationPreflightResponse>.Ok(new MigrationPreflightResponse(reply.Name, reply.Uuid, reply.Allowed, reply.Blockers.ToArray(), reply.PassthroughDeviceCount));
        }
        catch (RpcException exception)
        {
            return AdvancedError<MigrationPreflightResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> MigrateAsync(string node, string name, ExecuteMigrationRequest? request, string? idempotencyKey, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid) || string.IsNullOrWhiteSpace(request.TargetUri))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("migration", "expectedUuid and targetUri are required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        string targetUri = request.TargetUri.Trim();
        MigrationPayload payload = new(name, uuid, targetUri, request.Live, request.CopyStorageAll);
        return await submissions.EnqueueAsync(
            "vm.migrate",
            identity.Name,
            payload,
            idempotencyKey,
            actor,
            traceIdentifier,
            name,
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                MigrateVmReply reply = await client.MigrateVirtualMachineAsync(
                    new MigrateVmRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = agentId, TargetUri = targetUri, Live = request.Live, CopyStorageAll = request.CopyStorageAll },
                    deadline: DateTime.UtcNow.AddMinutes(15),
                    cancellationToken: ct);
                return new MigrationExecutionResponse(reply.Name, reply.Uuid, reply.TargetUri, reply.Live, reply.Completed);
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<IReadOnlyList<HaPolicyResponse>>> ListHaPoliciesAsync(string node, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        return AdminServiceResult<IReadOnlyList<HaPolicyResponse>>.Ok(await store.ListHaPoliciesAsync(identity.Id, cancellationToken));
    }

    public async Task<AdminServiceResult<HaPolicyResponse>> UpsertHaPolicyAsync(string node, string name, UpsertHaPolicyRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid) || request.Priority is < 1 or > 1000 || request.MaxRestarts is < 0 or > 10)
        {
            return AdminServiceResult<HaPolicyResponse>.ValidationError("ha", "Invalid HA policy parameters.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        HaPolicyResponse saved = await store.UpsertHaPolicyAsync(identity.Id, uuid, name, request.Enabled, request.Priority, request.MaxRestarts, request.RequireQuorum, DateTime.UtcNow, cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.ha.upsert", OperationAuditMetadata.Target(identity.Name, name), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<HaPolicyResponse>.Ok(saved);
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteHaPolicyAsync(string node, string name, string? expectedUuid, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<DeletedResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (!await store.DeleteHaPolicyAsync(identity.Id, uuid, cancellationToken))
        {
            return AdminServiceResult<DeletedResponse>.NotFound();
        }

        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.ha.delete", OperationAuditMetadata.Target(identity.Name, name), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<IReadOnlyList<ReplicationJobResponse>>> ListReplicationsAsync(string node, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        return AdminServiceResult<IReadOnlyList<ReplicationJobResponse>>.Ok(await store.ListReplicationJobsAsync(identity.Id, cancellationToken));
    }

    public async Task<AdminServiceResult<ReplicationJobResponse>> CreateReplicationAsync(string node, string name, CreateReplicationJobRequest? request, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid) || string.IsNullOrWhiteSpace(request.TargetNode) || request.IntervalHours is < 1 or > 720)
        {
            return AdminServiceResult<ReplicationJobResponse>.ValidationError("replication", "Invalid replication job parameters.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        DateTime now = DateTime.UtcNow;
        ReplicationJobRow row = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            NodeId = identity.Id,
            VmUuid = uuid,
            VmName = name,
            TargetNode = request.TargetNode.Trim(),
            IntervalHours = request.IntervalHours,
            Enabled = request.Enabled,
            LastStatus = "scheduled",
            NextRunAt = now.AddHours(request.IntervalHours),
            UpdatedAt = now,
        };
        ReplicationJobResponse created = await store.AddReplicationJobAsync(row, cancellationToken);
        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.replication.create", OperationAuditMetadata.Target(identity.Name, name), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<ReplicationJobResponse>.Ok(created);
    }

    public async Task<AdminServiceResult<DeletedResponse>> DeleteReplicationAsync(string node, string id, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (!await store.DeleteReplicationJobAsync(identity.Id, id, cancellationToken))
        {
            return AdminServiceResult<DeletedResponse>.NotFound();
        }

        await auditWriter.WriteAsync(new AuditEntry(actor.Id, actor.UserName, "vm.replication.delete", OperationAuditMetadata.Target(identity.Name, id), "succeeded", identity.Name, CorrelationId: OperationAuditMetadata.Correlation(traceIdentifier)), CancellationToken.None);
        return AdminServiceResult<DeletedResponse>.Ok(new DeletedResponse());
    }

    public async Task<AdminServiceResult<IReadOnlyList<HostPciDeviceResponse>>> ListPciDevicesAsync(string node, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IReadOnlyList<HostPciDeviceResponse>>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            ListHostPciDevicesReply reply = await client.ListHostPciDevicesAsync(new ListHostDevicesRequest { ExpectedAgentId = identity.AgentId }, deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: cancellationToken);
            return AdminServiceResult<IReadOnlyList<HostPciDeviceResponse>>.Ok(reply.Devices.Select(item => new HostPciDeviceResponse(item.Address, item.VendorId, item.DeviceId, item.PciClass, item.IommuGroup, item.Driver, item.IsVgpuOrMdev, item.AssignedVmName)).ToArray());
        }
        catch (RpcException exception)
        {
            return AdvancedError<IReadOnlyList<HostPciDeviceResponse>>(exception);
        }
    }

    public async Task<AdminServiceResult<IReadOnlyList<HostUsbDeviceResponse>>> ListUsbDevicesAsync(string node, CancellationToken cancellationToken)
    {
        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<IReadOnlyList<HostUsbDeviceResponse>>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            ListHostUsbDevicesReply reply = await client.ListHostUsbDevicesAsync(new ListHostDevicesRequest { ExpectedAgentId = identity.AgentId }, deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: cancellationToken);
            return AdminServiceResult<IReadOnlyList<HostUsbDeviceResponse>>.Ok(reply.Devices.Select(item => new HostUsbDeviceResponse(item.VendorId, item.ProductId, item.BusNum, item.DevNum, item.ProductName, item.AssignedVmName)).ToArray());
        }
        catch (RpcException exception)
        {
            return AdvancedError<IReadOnlyList<HostUsbDeviceResponse>>(exception);
        }
    }

    public async Task<AdminServiceResult<VmPassthroughResponse>> GetVmPassthroughAsync(string node, string name, string? expectedUuid, CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid))
        {
            return AdminServiceResult<VmPassthroughResponse>.ValidationError("expectedUuid", "A valid expectedUuid is required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return AdminServiceResult<VmPassthroughResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        try
        {
            VmPassthroughReply reply = await client.GetVirtualMachinePassthroughAsync(new GetVmPassthroughRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = identity.AgentId }, deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: cancellationToken);
            return AdminServiceResult<VmPassthroughResponse>.Ok(new VmPassthroughResponse(reply.Name, reply.Uuid, reply.PciAddresses.ToArray(), reply.UsbVendorProducts.ToArray()));
        }
        catch (RpcException exception)
        {
            return AdvancedError<VmPassthroughResponse>(exception);
        }
    }

    public async Task<AdminServiceResult<OperationResponse>> AttachPciAsync(string node, string name, AttachPciDeviceRequest? request, string? idempotencyKey, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid) || !_pciPattern.IsMatch(request.PciAddress.Trim()))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("pciAddress", "Valid expectedUuid and PCI address (DDDD:BB:SS.F) are required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        string address = request.PciAddress.Trim().ToLowerInvariant();
        return await submissions.EnqueueAsync(
            "vm.pci.attach",
            identity.Name,
            new PciPayload(name, uuid, address),
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/pci/{address}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmPassthroughReply reply = await client.AttachVmPciDeviceAsync(new VmPciActionRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = agentId, PciAddress = address }, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: ct);
                return new VmPassthroughResponse(reply.Name, reply.Uuid, reply.PciAddresses.ToArray(), reply.UsbVendorProducts.ToArray());
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> DetachPciAsync(string node, string name, string address, string? expectedUuid, string? idempotencyKey, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (!TryParseUuid(expectedUuid, out string uuid) || !_pciPattern.IsMatch(address.Trim()))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("pciAddress", "Valid expectedUuid and PCI address are required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        string normalized = address.Trim().ToLowerInvariant();
        return await submissions.EnqueueAsync(
            "vm.pci.detach",
            identity.Name,
            new PciPayload(name, uuid, normalized),
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/pci/{normalized}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmPassthroughReply reply = await client.DetachVmPciDeviceAsync(new VmPciActionRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = agentId, PciAddress = normalized }, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: ct);
                return new VmPassthroughResponse(reply.Name, reply.Uuid, reply.PciAddresses.ToArray(), reply.UsbVendorProducts.ToArray());
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> AttachUsbAsync(string node, string name, AttachUsbDeviceRequest? request, string? idempotencyKey, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        if (request is null || !TryParseUuid(request.ExpectedUuid, out string uuid) || !_hex4Pattern.IsMatch(request.VendorId.Trim()) || !_hex4Pattern.IsMatch(request.ProductId.Trim()))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("usb", "Valid expectedUuid, vendorId, and productId are required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        string vendor = request.VendorId.Trim().ToLowerInvariant();
        string product = request.ProductId.Trim().ToLowerInvariant();
        return await submissions.EnqueueAsync(
            "vm.usb.attach",
            identity.Name,
            new UsbPayload(name, uuid, vendor, product),
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/usb/{vendor}:{product}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmPassthroughReply reply = await client.AttachVmUsbDeviceAsync(new VmUsbActionRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = agentId, VendorId = vendor, ProductId = product }, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: ct);
                return new VmPassthroughResponse(reply.Name, reply.Uuid, reply.PciAddresses.ToArray(), reply.UsbVendorProducts.ToArray());
            },
            cancellationToken);
    }

    public async Task<AdminServiceResult<OperationResponse>> DetachUsbAsync(string node, string name, string vendorProduct, string? expectedUuid, string? idempotencyKey, AdminActor actor, string? traceIdentifier, CancellationToken cancellationToken)
    {
        string[] parts = vendorProduct.Split(':', 2);
        if (!TryParseUuid(expectedUuid, out string uuid) || parts.Length != 2 || !_hex4Pattern.IsMatch(parts[0]) || !_hex4Pattern.IsMatch(parts[1]))
        {
            return AdminServiceResult<OperationResponse>.ValidationError("vendorProduct", "Valid expectedUuid and vendor:product are required.");
        }

        NodeResource identity = await resourceStore.GetNodeIdentityAsync(node, cancellationToken);
        if (identity.AgentId is null)
        {
            return AdminServiceResult<OperationResponse>.Fail("Node agent identity is unavailable.", ResponseCode.Conflict, StatusCodes.Status409Conflict);
        }

        string agentId = identity.AgentId;
        string vendor = parts[0].ToLowerInvariant();
        string product = parts[1].ToLowerInvariant();
        return await submissions.EnqueueAsync(
            "vm.usb.detach",
            identity.Name,
            new UsbPayload(name, uuid, vendor, product),
            idempotencyKey,
            actor,
            traceIdentifier,
            $"{name}/usb/{vendor}:{product}",
            async ct =>
            {
                ClusterAgent.ClusterAgentClient client = RequireClient(identity.Name, identity.Id, agentId);
                VmPassthroughReply reply = await client.DetachVmUsbDeviceAsync(new VmUsbActionRequest { Name = name, ExpectedUuid = uuid, ExpectedAgentId = agentId, VendorId = vendor, ProductId = product }, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: ct);
                return new VmPassthroughResponse(reply.Name, reply.Uuid, reply.PciAddresses.ToArray(), reply.UsbVendorProducts.ToArray());
            },
            cancellationToken);
    }

    private async Task SyncFirewallBestEffortAsync(NodeResource identity, string name, string uuid, CancellationToken cancellationToken)
    {
        if (identity.AgentId is null || !clusterClientFactory.TryCreate(identity.Name, identity.Id, identity.AgentId, out ClusterAgent.ClusterAgentClient? client) || client is null)
        {
            return;
        }

        try
        {
            IReadOnlyList<VmFirewallRuleResponse> rules = await store.ListFirewallRulesAsync(identity.Id, uuid, cancellationToken);
            ApplyVmFirewallRulesRequest rpc = new() { Name = name, ExpectedUuid = uuid, ExpectedAgentId = identity.AgentId };
            rpc.Rules.AddRange(rules.Select(item => new VmFirewallRuleEntry
            {
                RuleId = item.Id,
                Direction = item.Direction,
                Protocol = item.Protocol,
                PortRange = item.PortRange,
                Cidr = item.Cidr,
                Action = item.Action,
                Priority = item.Priority,
                Enabled = item.Enabled,
            }));
            await client.ApplyVmFirewallRulesAsync(rpc, deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: cancellationToken);
        }
        catch
        {
            // Keep persisted DB rule set even when host nft apply is disabled or offline.
        }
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

    private static AdminServiceResult<T> AdvancedError<T>(RpcException exception)
    {
        return exception.StatusCode switch
        {
            StatusCode.NotFound => AdminServiceResult<T>.NotFound(),
            StatusCode.InvalidArgument => AdminServiceResult<T>.ValidationError("request", "Invalid request parameters."),
            StatusCode.FailedPrecondition => AdminServiceResult<T>.Fail("Operation precondition was not met.", ResponseCode.Conflict, StatusCodes.Status409Conflict),
            StatusCode.Unavailable => AdminServiceResult<T>.Fail("Cluster agent service is unavailable.", ResponseCode.ServiceUnavailable, StatusCodes.Status503ServiceUnavailable),
            _ => AdminServiceResult<T>.ClusterError(exception),
        };
    }

    private sealed record MigrationPayload(string Name, string ExpectedUuid, string TargetUri, bool Live, bool CopyStorageAll);

    private sealed record PciPayload(string Name, string ExpectedUuid, string Address);

    private sealed record UsbPayload(string Name, string ExpectedUuid, string VendorId, string ProductId);
}
