using Cluster.Services;
using Grpc.Core;
using Kvm.Protos;

namespace Cluster;

public sealed partial class ClusterAgentService
{
    public override async Task<ApplyVmFirewallRulesReply> ApplyVmFirewallRules(ApplyVmFirewallRulesRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, vmFirewall is not null, "VM firewall service is unavailable.", async () =>
        {
            VmFirewallRuleSpec[] specs = request.Rules.Select(item => new VmFirewallRuleSpec(
                item.RuleId,
                item.Direction,
                item.Protocol,
                item.PortRange,
                item.Cidr,
                item.Action,
                item.Priority,
                item.Enabled)).ToArray();
            VmFirewallApplyResult result = await vmFirewall!.ApplyRulesAsync(request.Name, request.ExpectedUuid, specs, context.CancellationToken);
            return new ApplyVmFirewallRulesReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                AppliedCount = result.AppliedCount,
                NftApplied = result.NftApplied,
            };
        });
    }

    public override async Task<MigrationPreflightReply> PreflightVirtualMachineMigration(MigrationPreflightRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, vmMigration is not null, "VM migration service is unavailable.", async () =>
        {
            MigrationPreflightResult result = await vmMigration!.PreflightAsync(request.Name, request.ExpectedUuid, request.TargetUri, request.Live, context.CancellationToken);
            MigrationPreflightReply reply = new()
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                Allowed = result.Allowed,
                PassthroughDeviceCount = result.PassthroughDeviceCount,
            };
            reply.Blockers.AddRange(result.Blockers);
            return reply;
        });
    }

    public override async Task<MigrateVmReply> MigrateVirtualMachine(MigrateVmRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, vmMigration is not null, "VM migration service is unavailable.", async () =>
        {
            MigrationExecutionResult result = await vmMigration!.MigrateAsync(request.Name, request.ExpectedUuid, request.TargetUri, request.Live, request.CopyStorageAll, context.CancellationToken);
            return new MigrateVmReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                TargetUri = result.TargetUri,
                Live = result.Live,
                Completed = result.Completed,
            };
        });
    }

    public override async Task<ListHostPciDevicesReply> ListHostPciDevices(ListHostDevicesRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, hostPassthrough is not null, "Host passthrough service is unavailable.", async () =>
        {
            IReadOnlyList<HostPciDeviceInfo> devices = await hostPassthrough!.ListPciDevicesAsync(context.CancellationToken);
            ListHostPciDevicesReply reply = new() { AgentId = agentIdentity!.AgentId };
            reply.Devices.AddRange(devices.Select(item => new HostPciDeviceEntry
            {
                Address = item.Address,
                VendorId = item.VendorId,
                DeviceId = item.DeviceId,
                PciClass = item.PciClass,
                IommuGroup = item.IommuGroup,
                Driver = item.Driver,
                IsVgpuOrMdev = item.IsVgpuOrMdev,
                AssignedVmName = item.AssignedVmName,
            }));
            return reply;
        });
    }

    public override async Task<ListHostUsbDevicesReply> ListHostUsbDevices(ListHostDevicesRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, hostPassthrough is not null, "Host passthrough service is unavailable.", async () =>
        {
            IReadOnlyList<HostUsbDeviceInfo> devices = await hostPassthrough!.ListUsbDevicesAsync(context.CancellationToken);
            ListHostUsbDevicesReply reply = new() { AgentId = agentIdentity!.AgentId };
            reply.Devices.AddRange(devices.Select(item => new HostUsbDeviceEntry
            {
                VendorId = item.VendorId,
                ProductId = item.ProductId,
                BusNum = item.BusNum,
                DevNum = item.DevNum,
                ProductName = item.ProductName,
                AssignedVmName = item.AssignedVmName,
            }));
            return reply;
        });
    }

    public override async Task<VmPassthroughReply> GetVirtualMachinePassthrough(GetVmPassthroughRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, hostPassthrough is not null, "Host passthrough service is unavailable.", async () =>
        {
            VmPassthroughState state = await hostPassthrough!.GetVmPassthroughAsync(request.Name, request.ExpectedUuid, context.CancellationToken);
            return ToPassthroughReply(state);
        });
    }

    public override async Task<VmPassthroughReply> AttachVmPciDevice(VmPciActionRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, hostPassthrough is not null, "Host passthrough service is unavailable.", async () =>
        {
            VmPassthroughState state = await hostPassthrough!.AttachPciAsync(request.Name, request.ExpectedUuid, request.PciAddress, context.CancellationToken);
            return ToPassthroughReply(state);
        });
    }

    public override async Task<VmPassthroughReply> DetachVmPciDevice(VmPciActionRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, hostPassthrough is not null, "Host passthrough service is unavailable.", async () =>
        {
            VmPassthroughState state = await hostPassthrough!.DetachPciAsync(request.Name, request.ExpectedUuid, request.PciAddress, context.CancellationToken);
            return ToPassthroughReply(state);
        });
    }

    public override async Task<VmPassthroughReply> AttachVmUsbDevice(VmUsbActionRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, hostPassthrough is not null, "Host passthrough service is unavailable.", async () =>
        {
            VmPassthroughState state = await hostPassthrough!.AttachUsbAsync(request.Name, request.ExpectedUuid, request.VendorId, request.ProductId, context.CancellationToken);
            return ToPassthroughReply(state);
        });
    }

    public override async Task<VmPassthroughReply> DetachVmUsbDevice(VmUsbActionRequest request, ServerCallContext context)
    {
        return await AdvancedCallAsync(request.ExpectedAgentId, hostPassthrough is not null, "Host passthrough service is unavailable.", async () =>
        {
            VmPassthroughState state = await hostPassthrough!.DetachUsbAsync(request.Name, request.ExpectedUuid, request.VendorId, request.ProductId, context.CancellationToken);
            return ToPassthroughReply(state);
        });
    }

    private VmPassthroughReply ToPassthroughReply(VmPassthroughState state)
    {
        VmPassthroughReply reply = new()
        {
            Name = state.Name,
            Uuid = state.Uuid,
            AgentId = agentIdentity!.AgentId,
        };
        reply.PciAddresses.AddRange(state.PciAddresses);
        reply.UsbVendorProducts.AddRange(state.UsbVendorProducts);
        return reply;
    }

    private async Task<T> AdvancedCallAsync<T>(string expectedAgentId, bool available, string unavailableMessage, Func<Task<T>> action)
    {
        if (!available || agentIdentity is null)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, unavailableMessage));
        }

        try
        {
            agentIdentity.RequireExpectedAgent(expectedAgentId);
            return await action();
        }
        catch (VirtualMachineNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Virtual machine was not found."));
        }
        catch (ArgumentException)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid network, migration, or passthrough request."));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or VirshCommandException or NotSupportedException)
        {
            logger.LogWarning("Advanced VM request was refused or could not be confirmed: {ReasonType}.", exception.GetType().Name);
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Operation precondition was not met."));
        }
    }
}
