namespace Cluster.Services;

public sealed record VirshDomainDisk(string Device, string TargetDevice, string? SourceFile, string? DriverType, string SourceType = "file", bool ReadOnly = false);

public sealed record VirshDomainDefinition(
    string Uuid,
    ulong MaximumMemoryKiB,
    ulong CurrentMemoryKiB,
    uint VirtualCpuCount,
    IReadOnlyList<VirshDomainDisk> Disks,
    string? NvramPath = null);

public sealed record VirshDomainXml(string Xml, VirshDomainDefinition Definition);
