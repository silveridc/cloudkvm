using Cluster.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Kvm.Protos;

namespace Cluster;

public sealed partial class ClusterAgentService
{
    public override async Task<ListVmSnapshotsReply> ListVirtualMachineSnapshots(ListVmSnapshotsRequest request, ServerCallContext context)
    {
        return await ProtectionCallAsync(request.ExpectedAgentId, vmSnapshots is not null, "VM snapshot service is unavailable.", async () =>
        {
            VmSnapshotListResult result = await vmSnapshots!.ListAsync(request.Name, request.ExpectedUuid, context.CancellationToken);
            ListVmSnapshotsReply reply = new()
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
            };
            reply.Snapshots.AddRange(result.Snapshots.Select(ToSnapshotContract));
            return reply;
        });
    }

    public override async Task<VmSnapshotReply> CreateVirtualMachineSnapshot(CreateVmSnapshotRequest request, ServerCallContext context)
    {
        return await ProtectionCallAsync(request.ExpectedAgentId, vmSnapshots is not null, "VM snapshot service is unavailable.", async () =>
        {
            VmSnapshotMutationResult result = await vmSnapshots!.CreateAsync(
                request.Name,
                request.ExpectedUuid,
                request.SnapshotName,
                request.Description,
                context.CancellationToken);
            return new VmSnapshotReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                Snapshot = ToSnapshotContract(result.Snapshot),
            };
        });
    }

    public override async Task<VmSnapshotReply> RevertVirtualMachineSnapshot(VmSnapshotActionRequest request, ServerCallContext context)
    {
        return await ProtectionCallAsync(request.ExpectedAgentId, vmSnapshots is not null, "VM snapshot service is unavailable.", async () =>
        {
            VmSnapshotMutationResult result = await vmSnapshots!.RevertAsync(
                request.Name,
                request.ExpectedUuid,
                request.SnapshotName,
                context.CancellationToken);
            return new VmSnapshotReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                Snapshot = ToSnapshotContract(result.Snapshot),
            };
        });
    }

    public override async Task<Empty> DeleteVirtualMachineSnapshot(VmSnapshotActionRequest request, ServerCallContext context)
    {
        return await ProtectionCallAsync(request.ExpectedAgentId, vmSnapshots is not null, "VM snapshot service is unavailable.", async () =>
        {
            await vmSnapshots!.DeleteAsync(request.Name, request.ExpectedUuid, request.SnapshotName, context.CancellationToken);
            return new Empty();
        });
    }

    public override async Task<ListVmBackupsReply> ListVirtualMachineBackups(ListVmBackupsRequest request, ServerCallContext context)
    {
        return await ProtectionCallAsync(request.ExpectedAgentId, vmBackups is not null, "VM backup service is unavailable.", async () =>
        {
            VmBackupListResult result = await vmBackups!.ListAsync(request.Name, request.ExpectedUuid, context.CancellationToken);
            ListVmBackupsReply reply = new()
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
            };
            reply.Backups.AddRange(result.Backups.Select(ToBackupContract));
            return reply;
        });
    }

    public override async Task<VmBackupReply> CreateVirtualMachineBackup(CreateVmBackupRequest request, ServerCallContext context)
    {
        return await ProtectionCallAsync(request.ExpectedAgentId, vmBackups is not null, "VM backup service is unavailable.", async () =>
        {
            VmBackupMutationResult result = await vmBackups!.CreateAsync(
                request.Name,
                request.ExpectedUuid,
                request.BackupId,
                request.Description,
                context.CancellationToken);
            return new VmBackupReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                Backup = ToBackupContract(result.Backup),
            };
        });
    }

    public override async Task<VirtualMachineReply> RestoreVirtualMachineBackup(RestoreVmBackupRequest request, ServerCallContext context)
    {
        return await ProtectionCallAsync(request.ExpectedAgentId, vmBackups is not null, "VM backup service is unavailable.", async () =>
        {
            VirshVirtualMachine vm = await vmBackups!.RestoreAsync(
                request.Name,
                request.ExpectedUuid,
                request.BackupId,
                request.Force,
                request.Start,
                context.CancellationToken);
            return new VirtualMachineReply { VirtualMachine = ToContract(vm) };
        });
    }

    public override async Task<Empty> DeleteVirtualMachineBackup(DeleteVmBackupRequest request, ServerCallContext context)
    {
        return await ProtectionCallAsync(request.ExpectedAgentId, vmBackups is not null, "VM backup service is unavailable.", async () =>
        {
            await vmBackups!.DeleteAsync(request.Name, request.ExpectedUuid, request.BackupId, context.CancellationToken);
            return new Empty();
        });
    }

    private static VmSnapshotEntry ToSnapshotContract(VmSnapshotInfo info)
    {
        return new VmSnapshotEntry
        {
            Name = info.Name,
            Description = info.Description,
            State = info.State,
            CreatedAtUnixSeconds = info.CreatedAtUnixSeconds,
            IsCurrent = info.IsCurrent,
            ParentName = info.ParentName,
        };
    }

    private static VmBackupEntry ToBackupContract(VmBackupEntryInfo info)
    {
        return new VmBackupEntry
        {
            BackupId = info.BackupId,
            VmName = info.VmName,
            VmUuid = info.VmUuid,
            Description = info.Description,
            SizeBytes = info.SizeBytes,
            DiskSha256 = info.DiskSha256,
            CreatedAtUnixSeconds = info.CreatedAtUnixSeconds,
            OwnershipKind = info.OwnershipKind,
        };
    }

    private async Task<T> ProtectionCallAsync<T>(string expectedAgentId, bool available, string unavailableMessage, Func<Task<T>> action)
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
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid snapshot or backup request."));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or VirshCommandException or NotSupportedException)
        {
            logger.LogWarning("VM protection request was refused or could not be confirmed: {ReasonType}.", exception.GetType().Name);
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "VM protection precondition was not met."));
        }
    }
}
