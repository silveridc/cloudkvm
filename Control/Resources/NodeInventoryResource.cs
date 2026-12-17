using Kvm.Protos;

namespace Control.Resources;

public sealed record NodeImageResource(string File, ulong FileSizeBytes, string LastModifiedAt, bool Qcow2HeaderValid, ulong? VirtualSizeBytes);

public sealed record NodeToolResource(string Name, bool Available);

public sealed record NodeInventoryResource(
    string HostName,
    string AgentVersion,
    string ObservedAt,
    IReadOnlyList<NodeImageResource> Images,
    IReadOnlyList<string> AllowedBridges,
    IReadOnlyList<NodeToolResource> Tools,
    bool ImageDirectoryAvailable,
    bool StorageDirectoryAvailable,
    ulong? StorageTotalBytes,
    ulong? StorageAvailableBytes,
    ulong MaximumMemoryMiB,
    uint MaximumVirtualCpuCount,
    uint MaximumVirtualMachines,
    bool FirmwareAvailable,
    bool ImagesTruncated)
{
    public static NodeInventoryResource FromReply(NodeInventoryReply reply)
    {
        return new(
            reply.HostName,
            reply.AgentVersion,
            reply.ObservedAt,
            reply.Images.Select(image => new NodeImageResource(image.File, image.FileSizeBytes, image.LastModifiedAt, image.Qcow2HeaderValid, image.HasVirtualSizeBytes ? image.VirtualSizeBytes : null)).ToArray(),
            reply.AllowedBridges.ToArray(),
            reply.Tools.Select(tool => new NodeToolResource(tool.Name, tool.Available)).ToArray(),
            reply.ImageDirectoryAvailable,
            reply.StorageDirectoryAvailable,
            reply.HasStorageTotalBytes ? reply.StorageTotalBytes : null,
            reply.HasStorageAvailableBytes ? reply.StorageAvailableBytes : null,
            reply.MaximumMemoryMib,
            reply.MaximumVirtualCpuCount,
            reply.MaximumVirtualMachines,
            reply.FirmwareAvailable,
            reply.ImagesTruncated);
    }
}
