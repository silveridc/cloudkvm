using Cluster.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Kvm.Protos;

namespace Cluster;

public sealed partial class ClusterAgentService
{
    public override async Task<ListStoragePoolsReply> ListStoragePools(ListStoragePoolsRequest request, ServerCallContext context)
    {
        return await StorageCallAsync(request.ExpectedAgentId, storagePools is not null, "Storage pool service is unavailable.", async () =>
        {
            IReadOnlyList<StoragePoolInfo> pools = await storagePools!.ListPoolsAsync(context.CancellationToken);
            ListStoragePoolsReply reply = new() { AgentId = agentIdentity!.AgentId };
            foreach (StoragePoolInfo pool in pools)
            {
                StoragePoolEntry entry = new()
                {
                    Name = pool.Name,
                    Kind = pool.Kind,
                    Path = pool.Path,
                    Available = pool.Available,
                };
                entry.Contents.AddRange(pool.Contents);
                if (pool.TotalBytes is { } total)
                {
                    entry.TotalBytes = total;
                }

                if (pool.AvailableBytes is { } available)
                {
                    entry.AvailableBytes = available;
                }

                reply.Pools.Add(entry);
            }

            return reply;
        });
    }

    public override async Task<ListIsoImagesReply> ListIsoImages(ListIsoImagesRequest request, ServerCallContext context)
    {
        return await StorageCallAsync(request.ExpectedAgentId, isoMedia is not null, "ISO media service is unavailable.", async () =>
        {
            IsoListResult result = await isoMedia!.ListIsosAsync(context.CancellationToken);
            ListIsoImagesReply reply = new()
            {
                AgentId = agentIdentity!.AgentId,
                Directory = result.Directory,
            };
            reply.Images.AddRange(result.Images.Select(item => new IsoImageEntry
            {
                FileName = item.FileName,
                SizeBytes = item.SizeBytes,
                ModifiedAtUnixSeconds = item.ModifiedAtUnixSeconds,
            }));
            return reply;
        });
    }

    public override async Task<VmMediaReply> GetVirtualMachineMedia(GetVmMediaRequest request, ServerCallContext context)
    {
        return await StorageCallAsync(request.ExpectedAgentId, isoMedia is not null, "ISO media service is unavailable.", async () =>
        {
            VmMediaStateResult result = await isoMedia!.GetMediaAsync(request.Name, request.ExpectedUuid, context.CancellationToken);
            return ToMediaReply(result);
        });
    }

    public override async Task<VmMediaReply> MountVirtualMachineIso(MountVmIsoRequest request, ServerCallContext context)
    {
        return await StorageCallAsync(request.ExpectedAgentId, isoMedia is not null, "ISO media service is unavailable.", async () =>
        {
            VmMediaStateResult result = await isoMedia!.MountIsoAsync(request.Name, request.ExpectedUuid, request.IsoFileName, request.ApplyLive, context.CancellationToken);
            return ToMediaReply(result);
        });
    }

    public override async Task<VmMediaReply> EjectVirtualMachineIso(EjectVmIsoRequest request, ServerCallContext context)
    {
        return await StorageCallAsync(request.ExpectedAgentId, isoMedia is not null, "ISO media service is unavailable.", async () =>
        {
            VmMediaStateResult result = await isoMedia!.EjectIsoAsync(request.Name, request.ExpectedUuid, request.ApplyLive, context.CancellationToken);
            return ToMediaReply(result);
        });
    }

    public override async Task<ListVmDataDisksReply> ListVirtualMachineDataDisks(ListVmDataDisksRequest request, ServerCallContext context)
    {
        return await StorageCallAsync(request.ExpectedAgentId, vmDataDisks is not null, "VM data disk service is unavailable.", async () =>
        {
            VmDataDiskListResult result = await vmDataDisks!.ListAsync(request.Name, request.ExpectedUuid, context.CancellationToken);
            ListVmDataDisksReply reply = new()
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
            };
            reply.Disks.AddRange(result.Disks.Select(ToDataDiskContract));
            return reply;
        });
    }

    public override async Task<VmDataDiskReply> CreateAndAttachDataDisk(CreateDataDiskRequest request, ServerCallContext context)
    {
        return await StorageCallAsync(request.ExpectedAgentId, vmDataDisks is not null, "VM data disk service is unavailable.", async () =>
        {
            VmDataDiskMutationResult result = await vmDataDisks!.CreateAndAttachAsync(request.Name, request.ExpectedUuid, request.DiskId, request.SizeGib, context.CancellationToken);
            return new VmDataDiskReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                Disk = ToDataDiskContract(result.Disk),
            };
        });
    }

    public override async Task<VmDataDiskReply> ResizeVirtualMachineDataDisk(ResizeDataDiskRequest request, ServerCallContext context)
    {
        return await StorageCallAsync(request.ExpectedAgentId, vmDataDisks is not null, "VM data disk service is unavailable.", async () =>
        {
            VmDataDiskMutationResult result = await vmDataDisks!.ResizeAsync(request.Name, request.ExpectedUuid, request.TargetDevice, request.SizeGib, context.CancellationToken);
            return new VmDataDiskReply
            {
                Name = result.Name,
                Uuid = result.Uuid,
                AgentId = agentIdentity!.AgentId,
                Disk = ToDataDiskContract(result.Disk),
            };
        });
    }

    public override async Task<Empty> DetachAndDeleteDataDisk(DetachDataDiskRequest request, ServerCallContext context)
    {
        return await StorageCallAsync(request.ExpectedAgentId, vmDataDisks is not null, "VM data disk service is unavailable.", async () =>
        {
            await vmDataDisks!.DetachAsync(request.Name, request.ExpectedUuid, request.TargetDevice, request.DeleteFile, context.CancellationToken);
            return new Empty();
        });
    }

    private VmMediaReply ToMediaReply(VmMediaStateResult result)
    {
        return new VmMediaReply
        {
            Name = result.Name,
            Uuid = result.Uuid,
            AgentId = agentIdentity!.AgentId,
            TargetDevice = result.TargetDevice,
            MountedIsoFileName = result.MountedIsoFileName,
            PersistentApplied = result.PersistentApplied,
            LiveApplied = result.LiveApplied,
        };
    }

    private static VmDataDiskEntry ToDataDiskContract(VmDataDiskInfo info)
    {
        return new VmDataDiskEntry
        {
            TargetDevice = info.TargetDevice,
            DiskId = info.DiskId,
            FileName = info.FileName,
            VirtualSizeBytes = info.VirtualSizeBytes,
            PhysicalSizeBytes = info.PhysicalSizeBytes,
            Format = info.Format,
            Managed = info.Managed,
            CanResize = info.CanResize,
        };
    }

    private async Task<T> StorageCallAsync<T>(string expectedAgentId, bool available, string unavailableMessage, Func<Task<T>> action)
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
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid storage or media request."));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or VirshCommandException or NotSupportedException)
        {
            logger.LogWarning("VM storage request was refused or could not be confirmed: {ReasonType}.", exception.GetType().Name);
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Storage or media precondition was not met."));
        }
    }
}
