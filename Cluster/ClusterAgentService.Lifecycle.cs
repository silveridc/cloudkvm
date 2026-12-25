using Cluster.Services;
using Grpc.Core;
using Kvm.Protos;

namespace Cluster;

public sealed partial class ClusterAgentService
{
    public override async Task<ResetVirtualMachineCredentialsReply> ResetVirtualMachineCredentials(ResetVirtualMachineCredentialsRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, guestCredentials is not null, "Guest credentials service is unavailable.", async () =>
        {
            string? password = request.HasPassword ? request.Password : null;
            GuestCredentialsResetResult result = await guestCredentials!.ResetAsync(
                request.Name,
                request.ExpectedUuid,
                request.UserName,
                password,
                request.SshAuthorizedKeys,
                context.CancellationToken);
            return new ResetVirtualMachineCredentialsReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                GuestAgent = result.GuestAgent,
                PasswordApplied = result.PasswordApplied,
                SshKeysApplied = result.SshKeysApplied,
            };
        });
    }

    public override async Task<VirtualMachineRescueStateReply> GetVirtualMachineRescueMode(GetVirtualMachineRescueModeRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, rescueMode is not null, "Rescue mode service is unavailable.", async () =>
        {
            RescueModeResult result = await rescueMode!.GetAsync(request.Name, request.ExpectedUuid, context.CancellationToken);
            return new VirtualMachineRescueStateReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                Enabled = result.Enabled,
                IsoPath = result.IsoPath,
                Rebooted = result.Rebooted,
            };
        });
    }

    public override async Task<VirtualMachineRescueStateReply> SetVirtualMachineRescueMode(SetVirtualMachineRescueModeRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, rescueMode is not null, "Rescue mode service is unavailable.", async () =>
        {
            RescueModeResult result = await rescueMode!.SetAsync(request.Name, request.ExpectedUuid, request.Enable, request.Reboot, context.CancellationToken);
            return new VirtualMachineRescueStateReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                Enabled = result.Enabled,
                IsoPath = result.IsoPath,
                Rebooted = result.Rebooted,
            };
        });
    }

    public override async Task<VirtualMachineReply> ReinstallVirtualMachine(ReinstallVirtualMachineRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, vmLifecycle is not null, "VM lifecycle service is unavailable.", async () =>
        {
            CloudInitConfiguration cloudInit = new(
                request.CloudInit?.UserName ?? string.Empty,
                request.CloudInit?.SshAuthorizedKeys ?? [],
                request.CloudInit?.Ipv4Address ?? string.Empty,
                request.CloudInit?.Ipv4Gateway ?? string.Empty,
                request.CloudInit?.DnsServers ?? [],
                request.CloudInit?.SearchDomain ?? string.Empty);
            ReinstallVmCommand command = new(
                request.Name,
                request.ExpectedUuid,
                request.CreationId,
                request.ImageVersionId,
                request.ImageSha256,
                request.BaseImage,
                cloudInit,
                request.Force,
                request.Start,
                request.ResetNvram);
            VirshVirtualMachine vm = await vmLifecycle!.ReinstallAsync(command, context.CancellationToken);
            return new VirtualMachineReply { VirtualMachine = ToContract(vm) };
        });
    }

    public override async Task<RecycleVirtualMachineReply> MoveVirtualMachineToRecycleBin(RecycleVirtualMachineRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, vmLifecycle is not null, "VM lifecycle service is unavailable.", async () =>
        {
            RecycleVmResult result = await vmLifecycle!.MoveToRecycleBinAsync(request.Name, request.ExpectedUuid, request.DeleteId, request.Force, context.CancellationToken);
            return new RecycleVirtualMachineReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                DeleteId = result.DeleteId,
                OwnershipKind = result.OwnershipKind,
                ManifestSha256 = result.ManifestSha256,
            };
        });
    }

    public override async Task<VirtualMachineReply> RestoreVirtualMachineFromRecycleBin(RestoreVirtualMachineRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, vmLifecycle is not null, "VM lifecycle service is unavailable.", async () =>
        {
            VirshVirtualMachine vm = await vmLifecycle!.RestoreFromRecycleBinAsync(request.Name, request.ExpectedUuid, request.DeleteId, request.Start, context.CancellationToken);
            return new VirtualMachineReply { VirtualMachine = ToContract(vm) };
        });
    }

    public override async Task<PurgeRecycledVirtualMachineReply> PurgeRecycledVirtualMachine(PurgeRecycledVirtualMachineRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, vmLifecycle is not null, "VM lifecycle service is unavailable.", async () =>
        {
            PurgeRecycledVmResult result = await vmLifecycle!.PurgeRecycledAsync(
                request.Name,
                request.ExpectedUuid,
                request.DeleteId,
                string.IsNullOrWhiteSpace(request.CreationId) ? null : request.CreationId,
                request.DeleteStorage,
                context.CancellationToken);
            return new PurgeRecycledVirtualMachineReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                DeleteId = result.DeleteId,
                StorageRemoved = result.StorageRemoved,
                CanRelease = result.CanRelease,
            };
        });
    }

    public override async Task<VirtualMachineTemplateReply> ConvertVirtualMachineToTemplate(ConvertVmToTemplateRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, vmTemplates is not null, "VM template service is unavailable.", async () =>
        {
            VmTemplateResult result = await vmTemplates!.ConvertToTemplateAsync(request.Name, request.ExpectedUuid, context.CancellationToken);
            return new VirtualMachineTemplateReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                IsTemplate = result.IsTemplate,
                MarkedAt = result.MarkedAtUtc,
            };
        });
    }

    public override async Task<VirtualMachineReply> CloneVirtualMachine(CloneVirtualMachineRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, vmTemplates is not null, "VM template service is unavailable.", async () =>
        {
            CloudInitConfiguration cloudInit = new(
                request.CloudInit?.UserName ?? string.Empty,
                request.CloudInit?.SshAuthorizedKeys ?? [],
                request.CloudInit?.Ipv4Address ?? string.Empty,
                request.CloudInit?.Ipv4Gateway ?? string.Empty,
                request.CloudInit?.DnsServers ?? [],
                request.CloudInit?.SearchDomain ?? string.Empty);
            CloneVmCommand command = new(
                request.SourceName,
                request.SourceExpectedUuid,
                request.TargetName,
                request.Linked,
                request.BridgeName,
                request.MacAddress,
                request.MemoryMib,
                request.VirtualCpuCount,
                cloudInit,
                request.Start);
            VirshVirtualMachine vm = await vmTemplates!.CloneAsync(command, context.CancellationToken);
            return new VirtualMachineReply { VirtualMachine = ToContract(vm) };
        });
    }

    public override async Task<VmHardwareOptionsReply> GetVirtualMachineHardwareOptions(VmHardwareOptionsRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, vmTemplates is not null, "VM hardware options service is unavailable.", async () =>
        {
            VmHardwareOptionsResult result = await vmTemplates!.GetHardwareOptionsAsync(request.Name, request.ExpectedUuid, context.CancellationToken);
            return ToHardwareOptionsReply(result);
        });
    }

    public override async Task<VmHardwareOptionsReply> UpdateVirtualMachineHardwareOptions(UpdateVmHardwareOptionsRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, vmTemplates is not null, "VM hardware options service is unavailable.", async () =>
        {
            VmHardwareOptionsUpdate update = new(
                request.ExpectedRevision,
                request.UpdateBootOrder ? request.BootOrder.ToArray() : null,
                request.HasMachineType ? request.MachineType : null,
                request.HasBios ? request.Bios : null,
                request.HasCpuMode ? request.CpuMode : null,
                request.HasCpuModel ? request.CpuModel : null);
            VmHardwareOptionsResult result = await vmTemplates!.UpdateHardwareOptionsAsync(request.Name, request.ExpectedUuid, update, context.CancellationToken);
            return ToHardwareOptionsReply(result);
        });
    }

    public override async Task<VmCloudInitReply> UpdateVirtualMachineCloudInit(UpdateVmCloudInitRequest request, ServerCallContext context)
    {
        return await LifecycleCallAsync(request.ExpectedAgentId, vmTemplates is not null, "VM Cloud-Init service is unavailable.", async () =>
        {
            CloudInitConfiguration cloudInit = new(
                request.CloudInit?.UserName ?? string.Empty,
                request.CloudInit?.SshAuthorizedKeys ?? [],
                request.CloudInit?.Ipv4Address ?? string.Empty,
                request.CloudInit?.Ipv4Gateway ?? string.Empty,
                request.CloudInit?.DnsServers ?? [],
                request.CloudInit?.SearchDomain ?? string.Empty);
            VmCloudInitUpdateResult result = await vmTemplates!.UpdateCloudInitAsync(request.Name, request.ExpectedUuid, cloudInit, context.CancellationToken);
            return new VmCloudInitReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                UserName = result.UserName,
                Ipv4Address = result.Ipv4Address,
                NetworkSha256 = result.NetworkSha256,
            };
        });
    }

    private VmHardwareOptionsReply ToHardwareOptionsReply(VmHardwareOptionsResult result)
    {
        VmHardwareOptionsReply reply = new()
        {
            Name = result.Name,
            Uuid = result.Uuid,
            AgentId = agentIdentity!.AgentId,
            Revision = result.Revision,
            MachineType = result.MachineType,
            Bios = result.Bios,
            CpuMode = result.CpuMode,
            CpuModel = result.CpuModel,
            IsTemplate = result.IsTemplate,
            ConfigOnly = result.ConfigOnly,
        };
        reply.BootOrder.AddRange(result.BootOrder);
        return reply;
    }

    private async Task<T> LifecycleCallAsync<T>(string expectedAgentId, bool available, string unavailableMessage, Func<Task<T>> action)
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
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid VM lifecycle request."));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or VirshCommandException or NotSupportedException)
        {
            logger.LogWarning("VM lifecycle request was refused or could not be confirmed: {ReasonType}.", exception.GetType().Name);
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "VM lifecycle precondition was not met."));
        }
    }
}
