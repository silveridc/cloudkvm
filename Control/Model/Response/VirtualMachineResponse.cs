namespace Control.Model.Response;

public sealed record VirtualMachineResponse(
    string Name,
    string Uuid,
    int Id,
    VirtualMachineState State,
    ulong MemoryMiB,
    uint VirtualCpuCount,
    bool Persistent,
    bool ConfigOnly = false,
    bool FullAdopted = false)
{
    // Last background sample, or null when unavailable; never collected on demand.
    public ClusterVirtualMachineMetricsResponse? Metrics { get; init; }

    public string? NodeId { get; init; }

    public string? PrimaryIp { get; init; }

    public Resources.VirtualMachineMetadata? Metadata { get; init; }
}
