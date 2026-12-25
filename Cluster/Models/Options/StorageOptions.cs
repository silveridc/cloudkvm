namespace Cluster.Models.Options;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public string IsoDirectory { get; init; } = "/var/lib/kvmcontrol/isos";

    public int MaxDataDisksPerVm { get; init; } = 8;

    public uint MaxDataDiskGiB { get; init; } = 4096;

    public bool EnableLvmThinDiscovery { get; init; } = true;
}
