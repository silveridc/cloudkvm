using Cluster.Images;
using Cluster.Interface;
using Cluster.Persistence;
using Cluster.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Kvm.Protos;
using System.Text.RegularExpressions;

namespace Cluster;

public sealed partial class ClusterAgentService(IVirshClient virshClient, IHostNetworkClient hostNetworkClient, IVirtualMachineProvisioner virtualMachineProvisioner, IVirtualMachineConfigurationManager virtualMachineConfigurationManager, IVncConsoleService vncConsoleService, INodeMetricsCollector nodeMetricsCollector, NodeInventoryService nodeInventoryService, VirtualMachineAdoptionService adoptionService, ILogger<ClusterAgentService> logger, AgentIdentityStore? agentIdentity = null, ProvisioningLifecycleService? provisioningLifecycle = null, ImageTransferService? imageTransfer = null, IOptions<Models.Options.LibvirtOptions>? networkLibvirt = null, VmOperationsService? vmOperations = null, VmResourceLimitService? vmResourceLimits = null, HostDiagnosticsService? hostDiagnostics = null, GuestCredentialsService? guestCredentials = null, RescueModeService? rescueMode = null, VirtualMachineLifecycleService? vmLifecycle = null, VirtualMachineTemplateService? vmTemplates = null, VmSnapshotService? vmSnapshots = null, VmBackupService? vmBackups = null, StoragePoolService? storagePools = null, IsoMediaService? isoMedia = null, VmDataDiskService? vmDataDisks = null, VmFirewallService? vmFirewall = null, VmMigrationService? vmMigration = null, HostPassthroughService? hostPassthrough = null) : Kvm.Protos.ClusterAgent.ClusterAgentBase
{
    public override async Task<HostStatusReply> GetHostStatus(HostStatusRequest request, ServerCallContext context)
    {
        try
        {
            VirshHostStatus status = await virshClient.GetHostStatusAsync(context.CancellationToken);
            return new HostStatusReply
            {
                HostName = status.HostName,
                LibvirtUri = status.LibvirtUri,
                HypervisorType = status.HypervisorType,
                HypervisorVersion = status.HypervisorVersion,
            };
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Unable to query local libvirt host status.");
            throw new RpcException(new Status(StatusCode.Unavailable, "The libvirt service is unavailable."));
        }
    }

    public override async Task<ListVirtualMachinesReply> ListVirtualMachines(ListVirtualMachinesRequest request, ServerCallContext context)
    {
        IReadOnlyList<VirshVirtualMachine> virtualMachines = await virshClient.ListVirtualMachinesAsync(context.CancellationToken);
        ListVirtualMachinesReply reply = new();
        reply.VirtualMachines.AddRange(virtualMachines.Select(ToContract));
        return reply;
    }

    public override async Task<VirtualMachineReply> GetVirtualMachine(VirtualMachineRequest request, ServerCallContext context)
    {
        ValidateName(request.Name);
        VirshVirtualMachine? virtualMachine = await virshClient.GetVirtualMachineAsync(request.Name, context.CancellationToken);

        if (virtualMachine is null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Virtual machine was not found."));
        }

        return new VirtualMachineReply { VirtualMachine = ToContract(virtualMachine) };
    }

    public override async Task<ChangePowerStateReply> ChangeVirtualMachinePowerState(ChangePowerStateRequest request, ServerCallContext context)
    {
        ValidateName(request.Name);
        VirshPowerAction action = request.Action switch
        {
            VirtualMachinePowerAction.Start => VirshPowerAction.Start,
            VirtualMachinePowerAction.Shutdown => VirshPowerAction.Shutdown,
            VirtualMachinePowerAction.Reboot => VirshPowerAction.Reboot,
            VirtualMachinePowerAction.ForceOff => VirshPowerAction.ForceOff,
            VirtualMachinePowerAction.Reset => VirshPowerAction.Reset,
            VirtualMachinePowerAction.Pause => VirshPowerAction.Pause,
            VirtualMachinePowerAction.Resume => VirshPowerAction.Resume,
            _ => throw new RpcException(new Status(StatusCode.InvalidArgument, "A supported power action is required.")),
        };
        VirshVirtualMachine virtualMachine = await virshClient.ChangePowerStateAsync(request.Name, action, context.CancellationToken);
        return new ChangePowerStateReply { VirtualMachine = ToContract(virtualMachine) };
    }

    public override async Task<ListNetworksReply> ListNetworks(ListNetworksRequest request, ServerCallContext context)
    {
        IReadOnlyList<HostBridge> bridges = await hostNetworkClient.ListBridgesAsync(context.CancellationToken);
        ListNetworksReply reply = new();
        reply.Networks.AddRange(bridges.Select(ToContract));
        return reply;
    }

    public override async Task<NetworkReply> CreateBridge(CreateBridgeRequest request, ServerCallContext context)
    {
        HostBridgeType type = request.Type switch
        {
            BridgeType.Linux => HostBridgeType.Linux,
            BridgeType.OpenVswitch => HostBridgeType.OpenVSwitch,
            _ => throw new RpcException(new Status(StatusCode.InvalidArgument, "A supported bridge type is required.")),
        };

        try
        {
            HostBridge bridge = await hostNetworkClient.CreateBridgeAsync(request.Name, type, request.Ports, context.CancellationToken);
            return new NetworkReply { Network = ToContract(bridge) };
        }
        catch (ArgumentException exception)
        {
            logger.LogWarning(exception, "Invalid cluster request parameters.");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Request parameters are invalid."));
        }
    }

    public override async Task<Empty> DeleteBridge(DeleteBridgeRequest request, ServerCallContext context)
    {
        HostBridgeType type = request.Type switch
        {
            BridgeType.Linux => HostBridgeType.Linux,
            BridgeType.OpenVswitch => HostBridgeType.OpenVSwitch,
            _ => throw new RpcException(new Status(StatusCode.InvalidArgument, "A supported bridge type is required.")),
        };

        try
        {
            await hostNetworkClient.DeleteBridgeAsync(request.Name, type, context.CancellationToken);
            return new Empty();
        }
        catch (ArgumentException exception)
        {
            logger.LogWarning(exception, "Invalid cluster request parameters.");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Request parameters are invalid."));
        }
    }

    public override async Task<ListNatRulesReply> ListNatRules(ListNatRulesRequest request, ServerCallContext context)
    {
        IReadOnlyList<HostNatRule> rules = await hostNetworkClient.ListNatRulesAsync(context.CancellationToken);
        ListNatRulesReply reply = new();
        reply.Rules.AddRange(rules.Select(ToContract));
        return reply;
    }

    public override async Task<NatRuleReply> CreateNatRule(CreateNatRuleRequest request, ServerCallContext context)
    {
        try
        {
            HostNatRule rule = await hostNetworkClient.CreateNatRuleAsync(
                request.Protocol.ToLowerInvariant(),
                request.ListenAddress,
                ToPort(request.ListenPort, nameof(request.ListenPort)),
                request.TargetAddress,
                ToPort(request.TargetPort, nameof(request.TargetPort)),
                context.CancellationToken);
            return new NatRuleReply { Rule = ToContract(rule) };
        }
        catch (ArgumentException exception)
        {
            logger.LogWarning(exception, "Invalid cluster request parameters.");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Request parameters are invalid."));
        }
    }

    public override async Task<Empty> DeleteNatRule(DeleteNatRuleRequest request, ServerCallContext context)
    {
        try
        {
            await hostNetworkClient.DeleteNatRuleAsync(request.Id, context.CancellationToken);
            return new Empty();
        }
        catch (ArgumentException exception)
        {
            logger.LogWarning(exception, "Invalid cluster request parameters.");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Request parameters are invalid."));
        }
    }

    public override async Task<VirtualMachineReply> CreateVirtualMachine(CreateVirtualMachineRequest request, ServerCallContext context)
    {
        try
        {
            VirtualMachineProvisionRequest provision = new(
                request.Name,
                request.MemoryMib,
                request.VirtualCpuCount,
                request.BaseImage,
                request.BridgeName,
                request.MacAddress,
                new CloudInitConfiguration(
                    request.CloudInit?.UserName ?? string.Empty,
                    request.CloudInit?.SshAuthorizedKeys ?? [],
                    request.CloudInit?.Ipv4Address ?? string.Empty,
                    request.CloudInit?.Ipv4Gateway ?? string.Empty,
                    request.CloudInit?.DnsServers ?? [],
                    request.CloudInit?.SearchDomain ?? string.Empty),
                request.Start);
            if (agentIdentity is null || provisioningLifecycle is null || imageTransfer is null)
            {
                throw new InvalidOperationException("Identity-aware provisioning is unavailable.");
            }

            agentIdentity.RequireExpectedAgent(request.ExpectedAgentId);
            await imageTransfer.VerifyReplicaAsync(request.ImageVersionId, request.ExpectedAgentId, request.ImageSha256, request.BaseImage, context.CancellationToken);
            ProvisioningIdentity identity = new(request.CreationId, request.PlannedUuid, request.ExpectedAgentId, request.RequestFingerprint, request.ImageVersionId, request.ImageSha256, request.IpBindingId, request.Attempt);
            VirshVirtualMachine virtualMachine = await provisioningLifecycle.CreateAsync(provision, identity, context.CancellationToken);
            return new VirtualMachineReply { VirtualMachine = ToContract(virtualMachine) };
        }
        catch (ArgumentException exception)
        {
            logger.LogWarning(exception, "Invalid cluster request parameters.");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Request parameters are invalid."));
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Cluster operation precondition failed.");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The cluster resource is not in the required state."));
        }
    }

    public override async Task<Empty> DeleteVirtualMachine(DeleteVirtualMachineRequest request, ServerCallContext context)
    {
        try
        {
            if (agentIdentity is null)
            {
                throw new InvalidOperationException("Agent identity is unavailable.");
            }

            agentIdentity.RequireExpectedAgent(request.ExpectedAgentId);
            if (!string.IsNullOrWhiteSpace(request.CreationId))
            {
                if (provisioningLifecycle is null)
                {
                    throw new InvalidOperationException("Provisioning receipts are unavailable.");
                }

                await provisioningLifecycle.DeleteAsync(request.Name, request.ExpectedUuid, request.CreationId, request.ExpectedAgentId, request.DeleteId, request.Force, request.DeleteStorage, context.CancellationToken);
            }
            else
            {
                await virtualMachineProvisioner.DeleteIfUuidMatchesAsync(request.Name, request.ExpectedUuid, request.Force, request.DeleteStorage, context.CancellationToken);
            }

            return new Empty();
        }
        catch (ArgumentException exception)
        {
            logger.LogWarning(exception, "Invalid cluster request parameters.");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Request parameters are invalid."));
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Cluster operation precondition failed.");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The cluster resource is not in the required state."));
        }
    }

    public override async Task<VirtualMachineConfigReply> GetVirtualMachineConfig(VirtualMachineRequest request, ServerCallContext context)
    {
        ValidateName(request.Name);
        try
        {
            VirshVirtualMachineConfig config = await virtualMachineConfigurationManager.GetConfigAsync(request.Name, context.CancellationToken);
            return new VirtualMachineConfigReply
            {
                Config = new VirtualMachineConfig
                {
                    Name = config.Name,
                    State = ToContractState(config.State),
                    Running = config.Running,
                    PersistentVirtualCpuCount = config.PersistentVirtualCpuCount,
                    PersistentMemoryMib = config.PersistentMemoryMiB,
                    LiveVirtualCpuCount = config.LiveVirtualCpuCount,
                    LiveMemoryMib = config.LiveMemoryMiB,
                    SystemDisk = config.SystemDisk is null ? null : ToContract(config.SystemDisk),
                    ConfigOnly = config.ConfigOnly,
                    FullAdopted = config.FullAdopted,
                },
            };
        }
        catch (VirtualMachineNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Virtual machine was not found."));
        }
        catch (ArgumentException exception)
        {
            logger.LogWarning(exception, "Invalid cluster request parameters.");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Request parameters are invalid."));
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Cluster operation precondition failed.");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The cluster resource is not in the required state."));
        }
    }

    // Omitted resources remain unchanged; persistent and live success are reported separately.
    public override async Task<UpdateVirtualMachineConfigReply> UpdateVirtualMachineConfig(UpdateVirtualMachineConfigRequest request, ServerCallContext context)
    {
        ValidateName(request.Name);
        uint? virtualCpuCount = request.HasVirtualCpuCount ? request.VirtualCpuCount : null;
        ulong? memoryMiB = request.HasMemoryMib ? request.MemoryMib : null;
        try
        {
            VirshVirtualMachineConfigUpdate update = await virtualMachineConfigurationManager.UpdateConfigAsync(
                request.Name,
                virtualCpuCount,
                memoryMiB,
                request.ApplyLive,
                context.CancellationToken);
            return new UpdateVirtualMachineConfigReply
            {
                PersistentApplied = update.PersistentApplied,
                LiveApplied = update.LiveApplied,
                LiveMessage = update.LiveMessage,
                PersistentVirtualCpuCount = update.PersistentVirtualCpuCount,
                PersistentMemoryMib = update.PersistentMemoryMiB,
                LiveVirtualCpuCount = update.LiveVirtualCpuCount,
                LiveMemoryMib = update.LiveMemoryMiB,
            };
        }
        catch (VirtualMachineNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Virtual machine was not found."));
        }
        catch (ArgumentException exception)
        {
            logger.LogWarning(exception, "Invalid cluster request parameters.");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Request parameters are invalid."));
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Cluster operation precondition failed.");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The cluster resource is not in the required state."));
        }
    }

    public override async Task<ResizeVirtualMachineDiskReply> ResizeVirtualMachineDisk(ResizeVirtualMachineDiskRequest request, ServerCallContext context)
    {
        ValidateName(request.Name);
        try
        {
            VirshVirtualMachineSystemDisk systemDisk = await virtualMachineConfigurationManager.ResizeSystemDiskAsync(
                request.Name,
                request.SizeGib,
                context.CancellationToken);
            return new ResizeVirtualMachineDiskReply { SystemDisk = ToContract(systemDisk) };
        }
        catch (VirtualMachineNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Virtual machine was not found."));
        }
        catch (ArgumentException exception)
        {
            logger.LogWarning(exception, "Invalid cluster request parameters.");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Request parameters are invalid."));
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Cluster operation precondition failed.");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The cluster resource is not in the required state."));
        }
    }

    public override async Task<OpenVncConsoleReply> OpenVncConsole(OpenVncConsoleRequest request, ServerCallContext context)
    {
        ValidateName(request.Name);
        try
        {
            VncConsoleOpenResult result = await vncConsoleService.OpenAsync(request.Name, context.CancellationToken);
            return new OpenVncConsoleReply { SessionId = result.SessionId, Password = result.Password };
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Cluster operation precondition failed.");
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The cluster resource is not in the required state."));
        }
    }

    public override async Task<NodeMetricsReply> GetNodeMetrics(NodeMetricsRequest request, ServerCallContext context)
    {
        try
        {
            // Missing measurements remain unset; cancellation and unexpected failures propagate.
            return await nodeMetricsCollector.GetNodeMetricsAsync(context.CancellationToken);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Unable to collect node metrics.");
            throw new RpcException(new Status(StatusCode.Unavailable, "Node metrics are unavailable."));
        }
    }

    public override async Task<NodeInventoryReply> GetNodeInventory(NodeInventoryRequest request, ServerCallContext context)
    {
        try
        {
            return await nodeInventoryService.GetAsync(context.CancellationToken);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            logger.LogWarning("Unable to collect or persist node inventory.");
            throw new RpcException(new Status(StatusCode.Unavailable, "Node inventory is unavailable."));
        }
    }

    public override async Task<AdoptionCandidatesReply> ListAdoptionCandidates(AdoptionCandidatesRequest request, ServerCallContext context)
    {
        AdoptionCandidatesReply reply = new() { Enabled = adoptionService.Enabled };
        IReadOnlyList<VirtualMachineAdoptionCandidate> candidates = await adoptionService.ListCandidatesAsync(context.CancellationToken);
        reply.Candidates.AddRange(candidates.Select(ToContract));
        return reply;
    }

    public override async Task<AdoptionPreviewReply> GetVirtualMachineAdoptionPreview(VirtualMachineRequest request, ServerCallContext context)
    {
        ValidateName(request.Name);
        try
        {
            VirtualMachineAdoptionPreview preview = await adoptionService.GetPreviewAsync(request.Name, context.CancellationToken);
            return new AdoptionPreviewReply
            {
                Candidate = ToContract(preview.Candidate),
                ConfigurationFingerprint = preview.ConfigurationFingerprint,
                PersistentVirtualCpuCount = preview.PersistentVirtualCpuCount,
                PersistentMemoryMib = preview.PersistentMemoryMiB,
                FullEligible = preview.FullEligible,
                FullReason = preview.FullReason,
                StorageFingerprint = preview.StorageFingerprint,
                Storage =
                {
                    (preview.Storage ?? []).Select(resource => new AdoptionStorageResource
                    {
                        Target = resource.Target,
                        File = resource.File,
                        Kind = resource.Kind,
                        Managed = resource.Managed,
                        CanResize = resource.CanResize,
                        Reason = resource.Reason,
                    }),
                },
            };
        }
        catch (VirtualMachineNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Virtual machine was not found."));
        }
        catch (InvalidOperationException)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Virtual machine adoption is disabled or the virtual machine is not eligible."));
        }
    }

    public override async Task<VirtualMachineReply> AdoptVirtualMachine(AdoptVirtualMachineRequest request, ServerCallContext context)
    {
        ValidateName(request.Name);
        try
        {
            VirshVirtualMachine virtualMachine = await adoptionService.AdoptAsync(request.Name, request.Uuid, request.ConfigurationFingerprint, context.CancellationToken, request.Full, request.StorageFingerprint);
            return new VirtualMachineReply { VirtualMachine = ToContract(virtualMachine) };
        }
        catch (VirtualMachineNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Virtual machine was not found."));
        }
        catch (ArgumentException)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "A valid UUID and configuration fingerprint are required."));
        }
        catch (InvalidOperationException)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Virtual machine adoption is disabled, ineligible or its preview is stale."));
        }
    }

    private static AdoptionCandidate ToContract(VirtualMachineAdoptionCandidate source)
    {
        return new AdoptionCandidate
        {
            Name = source.VirtualMachine.Name,
            Uuid = source.VirtualMachine.Uuid,
            State = ToContractState(source.VirtualMachine.State),
            Persistent = source.VirtualMachine.Persistent,
            Eligible = source.Eligible,
            Reason = source.Reason,
            ConfigOnly = source.VirtualMachine.ConfigOnly,
        };
    }

    private static Network ToContract(HostBridge source)
    {
        Network network = new()
        {
            Name = source.Name,
            Type = source.Type == HostBridgeType.Linux ? BridgeType.Linux : BridgeType.OpenVswitch,
            Up = source.Up,
        };
        network.Ports.AddRange(source.Ports);
        return network;
    }

    private static NatRule ToContract(HostNatRule source)
    {
        return new()
        {
            Id = source.Id,
            Protocol = source.Protocol,
            ListenAddress = source.ListenAddress,
            ListenPort = source.ListenPort,
            TargetAddress = source.TargetAddress,
            TargetPort = source.TargetPort,
        };
    }

    private static ushort ToPort(uint port, string parameterName)
    {
        if (port is 0 or > ushort.MaxValue)
        {
            throw new ArgumentException("A port from 1 through 65535 is required.", parameterName);
        }

        return (ushort)port;
    }

    private static VirtualMachineSystemDisk ToContract(VirshVirtualMachineSystemDisk source)
    {
        return new VirtualMachineSystemDisk
        {
            File = source.File,
            SizeGib = source.SizeGiB,
            Target = source.Target,
            CanResize = source.CanResize,
            ResizeReason = source.ResizeReason,
            Adopted = source.Adopted,
        };
    }

    private static VirtualMachineState ToContractState(VirshVirtualMachineState state)
    {
        return state switch
        {
            VirshVirtualMachineState.Running => VirtualMachineState.Running,
            VirshVirtualMachineState.Blocked => VirtualMachineState.Blocked,
            VirshVirtualMachineState.Paused => VirtualMachineState.Paused,
            VirshVirtualMachineState.Shutdown => VirtualMachineState.Shutdown,
            VirshVirtualMachineState.Shutoff => VirtualMachineState.Shutoff,
            VirshVirtualMachineState.Crashed => VirtualMachineState.Crashed,
            VirshVirtualMachineState.PowerManagementSuspended => VirtualMachineState.Pmsuspended,
            _ => VirtualMachineState.Unspecified,
        };
    }

    private static VirtualMachine ToContract(VirshVirtualMachine source)
    {
        return new VirtualMachine
        {
            Name = source.Name,
            Uuid = source.Uuid,
            Id = source.Id,
            State = ToContractState(source.State),
            MemoryMib = source.MemoryMiB,
            VirtualCpuCount = source.VirtualCpuCount,
            Persistent = source.Persistent,
            ConfigOnly = source.ConfigOnly,
            FullAdopted = source.FullAdopted,
        };
    }

    private static readonly Regex _virtualMachineNamePattern = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,62}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static void ValidateName(string name)
    {
        if (!_virtualMachineNamePattern.IsMatch(name))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Virtual machine name is invalid."));
        }
    }
}
